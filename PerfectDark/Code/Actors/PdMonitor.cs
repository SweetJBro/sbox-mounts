using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>Each numbered screen runs independently, including the four panels on a console.</summary>
public sealed class PdMonitor : Component
{
	[Property] public List<int> Programs { get; set; } = new();
	internal ModelRenderer[] Screens { get; private set; } = System.Array.Empty<ModelRenderer>();
	readonly float[] _age = new float[4];
	readonly Color[] _from = new Color[4];
	ModelRenderer _case;
	GameMount _mount;
	int _file;

	protected override void OnStart()
	{
		_mount = GameMount.Current ?? Sandbox.Mounting.Directory.Get( "perfectdark" ) as GameMount;
		_case = Components.Get<ModelRenderer>( FindMode.EverythingInSelf );
		if ( _mount?.Rom is null || GetComponent<PdThing>() is not { } thing || !_case.IsValid() ) return;
		_file = thing.ModelFile;
		var view = Scene.GetAllComponents<PdRoomView>().FirstOrDefault();
		var look = GetComponent<PdLook>();
		Screens = new ModelRenderer[System.Math.Min( 4, Programs.Count )];
		for ( int slot = 0; slot < Screens.Length; slot++ )
		{
			var model = _mount.Materials.Screen( _file, slot, PdDisplay.Texture( Programs[slot] ) );
			if ( model is null ) continue;
			var panel = new GameObject( GameObject, true, $"Screen {slot}" );
			panel.LocalTransform = global::Transform.Zero;
			var renderer = Screens[slot] = panel.AddComponent<ModelRenderer>();
			renderer.Model = model;
			view?.RegisterScreen( look, renderer );
			_age[slot] = 10;
			Draw( slot, renderer );
		}
	}

	internal void SetImage( int slot, int program )
	{
		if ( slot < 0 || slot >= Programs.Count ) return;
		Programs[slot] = program;
		if ( slot >= Screens.Length || !Screens[slot].IsValid() ) return;
		var renderer = Screens[slot];
		_from[slot] = renderer.Tint;
		_age[slot] = 0;
		renderer.Model = _mount.Materials.Screen( _file, slot, PdDisplay.Texture( program ) );
		Draw( slot, renderer );
	}

	protected override void OnUpdate()
	{
		for ( int i = 0; i < Screens.Length; i++ )
		{
			if ( !Screens[i].IsValid() ) continue;
			_age[i] += Time.Delta * 60;
			Draw( i, Screens[i] );
		}
	}

	void Draw( int slot, ModelRenderer renderer )
	{
		int program = Programs[slot];
		renderer.Enabled = _case.Enabled;
		if ( !renderer.Enabled ) return;
		int ticks = (int)_age[slot];
		int rgb = PdDisplay.Colour( program, ticks );
		var colour = new Color( (rgb >> 16) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f );
		renderer.Tint = ticks < 10 && program is >= 17 and <= 19 ? Color.Lerp( _from[slot], colour, ticks / 10f ) : colour;
		var scroll = program switch
		{
			1 or 2 => new Vector2( ticks / 60f, 0 ),
			4 or 5 => new Vector2( 0, ticks / 160f ),
			6 or 7 => new Vector2( (ticks / 10) * 0.625f, 0 ),
			8 or >= 30 and <= 35 => new Vector2( (ticks / 10) * -0.625f, 0 ),
			0 or 3 or >= 9 and <= 14 => new Vector2( 0, -ticks / 160f ),
			_ => Vector2.Zero
		};
		renderer.Attributes.Set( "PdScroll", scroll );
	}
}
