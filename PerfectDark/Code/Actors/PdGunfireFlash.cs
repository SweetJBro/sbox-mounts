using PerfectDark.Formats;
using Sandbox;

namespace PerfectDark;

/// <summary>
/// The flash on a gun someone else is firing: a quad facing the eye at each of the gun model's
/// gunfire points, shown for one game frame per shot at 75% to 125% of its size
/// (modelRenderNodeChrGunfire, model.c). The quads are built when the scene starts, from what
/// each <see cref="PdGunfireQuad"/> keeps, since a saved scene cannot hold models made in code.
/// </summary>
public sealed class PdGunfireFlash : Component
{
	const float Shown = 1f / 30f;

	readonly List<GameObject> _quads = new();
	TimeUntil _hide;

	/// <summary>Adds the flashes a gun model has, placed in its renderer's space. Returns null if it has none.</summary>
	internal static PdGunfireFlash Add( GameObject gun, PdModel model, float toInches )
	{
		if ( model.Gunfires.Count == 0 ) return null;
		var flash = gun.AddComponent<PdGunfireFlash>();
		foreach ( var fire in model.Gunfires )
		{
			var (x, y, z) = fire.Centre( model );
			var quad = new GameObject( gun, false, "Gunfire" ) { LocalPosition = ModelBuilding.Point( x, y, z, toInches ) };
			var spec = quad.AddComponent<PdGunfireQuad>();
			(spec.Texture, spec.Width, spec.Height) = (fire.TextureNumber, fire.Width * toInches, fire.Height * toInches);
		}
		return flash;
	}

	protected override void OnStart()
	{
		_quads.Clear();
		foreach ( var spec in GameObject.Components.GetAll<PdGunfireQuad>( FindMode.EverythingInDescendants ) )
		{
			spec.Build();
			_quads.Add( spec.GameObject );
		}
	}

	/// <summary>Shows the flashes for this shot.</summary>
	public void Flash()
	{
		_hide = Shown;
		float size = 0.75f + Game.Random.Int( 0, 127 ) / 256f;
		foreach ( var quad in _quads )
		{
			if ( !quad.IsValid() ) continue;
			quad.LocalScale = size;
			quad.Enabled = true;
		}
	}

	protected override void OnUpdate()
	{
		bool on = _hide > 0;
		var eye = Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : Vector3.Zero;
		foreach ( var quad in _quads )
		{
			if ( !quad.IsValid() ) continue;
			if ( quad.Enabled != on ) quad.Enabled = on;
			if ( on ) quad.WorldRotation = Rotation.LookAt( (eye - quad.WorldPosition).Normal, Vector3.Up );
		}
	}
}

/// <summary>One gunfire quad: its game texture and size, made into a model when the scene starts.</summary>
public sealed class PdGunfireQuad : Component
{
	[Property] public int Texture { get; set; } = -1;
	[Property] public float Width { get; set; }
	[Property] public float Height { get; set; }

	internal void Build()
	{
		if ( GameMount.Current?.Materials is not { } materials || Width <= 0 || Height <= 0 ) return;
		var renderer = GameObject.Components.Get<ModelRenderer>( FindMode.EverythingInSelf ) ?? GameObject.AddComponent<ModelRenderer>();
		renderer.Model = Quad( materials.Numbered( Texture, false, false, MaterialCache.Draw.Blend ), Width, Height );
	}

	/// <summary>A square facing along +x, both faces, the texture once over it.</summary>
	static Model Quad( Material material, float width, float height )
	{
		float w = width / 2, h = height / 2;
		var vertices = new PdModelVertex[4];
		var corners = new[] { new Vector3( 0, -w, -h ), new Vector3( 0, w, -h ), new Vector3( 0, w, h ), new Vector3( 0, -w, h ) };
		var uvs = new[] { new Vector2( 0, 1 ), new Vector2( 1, 1 ), new Vector2( 1, 0 ), new Vector2( 0, 0 ) };
		for ( int i = 0; i < 4; i++ )
			vertices[i] = new PdModelVertex
			{
				Position = corners[i], Normal = Vector3.Forward, Tangent = new Vector4( 0, 1, 0, 1 ), TexCoord = uvs[i],
				Color = new Color32( 255, 255, 255, 255 ), BlendIndices = new Color32( 0, 0, 0, 0 ), BlendWeights = new Color32( 255, 0, 0, 0 ),
			};

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer<PdModelVertex>( 4, vertices );
		mesh.CreateIndexBuffer( 12, new[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 } );
		mesh.Bounds = BBox.FromPoints( corners );
		return Model.Builder.AddMesh( mesh ).Create();
	}
}
