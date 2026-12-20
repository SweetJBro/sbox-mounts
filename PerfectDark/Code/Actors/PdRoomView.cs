using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>
/// Draws only the rooms the camera can see through the openings between them (PdPortalView), as
/// the game does, so a room beneath or inside another never shows through it. Only drawing
/// changes: every room stays solid.
/// </summary>
public sealed class PdRoomView : Component
{
	/// <summary>The level's geometry file, read from the ROM when it starts: a level is saved and loaded again before it runs, and only properties come through that.</summary>
	[Property] public int GeometryFile { get; set; } = -1;

	/// <summary>The level's collision tiles file, for the floor beneath the camera that settles which room it is in.</summary>
	[Property] public int TilesFile { get; set; } = -1;

	public IReadOnlyList<PdPortal> Portals;
	public PdLevel Level;
	public PdFloor Floors;

	/// <summary>The stage's backdrop room, drawn every frame whatever the openings; -1 for none.</summary>
	[Property] public int Backdrop { get; set; } = -1;

	/// <summary>The room the camera was last found in, -1 for none.</summary>
	public int LastRoom => _lastRoom;

	/// <summary>The part of the screen each room drawn was seen through, -1 to 1 each way, up positive.</summary>
	public System.Collections.Generic.Dictionary<int, (float X0, float Y0, float X1, float Y1)> Boxes = new();
	readonly Dictionary<int, ModelRenderer> _renderers = new();
	readonly HashSet<int> _shown = new();
	bool _all = true;
	int _lastRoom = -1;
	(float X, float Y, float Z) _lastAt;

	protected override void OnStart()
	{
		if ( Level is null && GeometryFile >= 0 && (GameMount.Current ?? Sandbox.Mounting.Directory.Get( "perfectdark" ) as GameMount)?.Rom is { } rom )
		{
			try
			{
				Level = PdLevelReader.Read( rom.RawFile( GeometryFile ).ToArray(), _ => (0, 0) );
				Portals = Level.Portals;
				if ( TilesFile >= 0 ) Floors = PdFloor.FromTiles( rom.ReadFile( TilesFile ) );
			}
			catch ( System.Exception e ) { Log.Warning( $"Perfect Dark: room view: {e.Message}" ); }
		}
		foreach ( var room in Scene.GetAllComponents<PdRoom>() )
			if ( room.GetComponent<ModelRenderer>() is { } renderer ) _renderers[room.Number] = renderer;
	}

	protected override void OnPreRender() => Apply( Scene.Camera );

	/// <summary>Shows the rooms this camera sees and hides the rest. Returns how many are shown.</summary>
	internal int Apply( CameraComponent camera )
	{
		if ( _renderers.Count == 0 ) OnStart();
		if ( Portals is null || Level is null || _renderers.Count == 0 || !camera.IsValid() ) return -1;

		var c = camera.WorldPosition / ModelBuilding.Inches;
		float gx = c.y, gy = c.z, gz = c.x;     // back to the game's axes
		// The camera's room is followed from frame to frame, as the game keeps it.
		var inside = Level.CameraRoom( _lastRoom, _lastAt, (gx, gy, gz), Portals, Floors );
		_lastRoom = inside.Count > 0 ? inside[0] : -1;
		_lastAt = (gx, gy, gz);
		if ( inside.Count == 0 ) { ShowAll(); return _renderers.Count; }     // a level with no rooms to go by

		var transform = camera.WorldTransform;
		float tanX = System.MathF.Tan( camera.FieldOfView * 0.5f * System.MathF.PI / 180f );
		float tanY = tanX * Screen.Height / System.Math.Max( Screen.Width, 1f );
		var sight = PdPortalView.Visible( Portals, inside, (gx, gy, gz), p =>
		{
			var local = transform.PointToLocal( ModelBuilding.Point( p.X, p.Y, p.Z, ModelBuilding.Inches ) );
			return (-local.y / tanX, local.z / tanY, local.x);
		}, Backdrop );
		var seen = sight.Rooms;
		Boxes = sight.Boxes;

		_all = false;
		foreach ( var (number, renderer) in _renderers )
		{
			bool show = seen.Contains( number );
			if ( !renderer.IsValid() ) continue;
			if ( renderer.Enabled != show ) renderer.Enabled = show;
			// Only the part of the screen the room was seen through is drawn.
			if ( show ) Clip( renderer, Boxes.TryGetValue( number, out var b ) ? b : (-1, -1, 1, 1), transform, tanX, tanY );
		}
		return seen.Count;
	}

	static readonly string[] ClipNames = { "PdClip0", "PdClip1", "PdClip2", "PdClip3" };

	/// <summary>
	/// Only the part of the room inside the screen box it was seen through is drawn: the box goes to
	/// the shader as four planes through the camera, in world space. A room seen across the whole
	/// screen is not cut at all.
	/// </summary>
	static void Clip( ModelRenderer renderer, (float X0, float Y0, float X1, float Y1) box, Transform camera, float tanX, float tanY )
	{
		if ( box.X0 <= -1 && box.Y0 <= -1 && box.X1 >= 1 && box.Y1 >= 1 ) { Unclip( renderer ); return; }
		var planes = PdPortalView.Planes( box, tanX, tanY );
		for ( int i = 0; i < 4; i++ )
		{
			var n = camera.Rotation * new Vector3( planes[i].F, planes[i].L, planes[i].U );
			renderer.Attributes.Set( ClipNames[i], new Vector4( n.x, n.y, n.z, -Vector3.Dot( n, camera.Position ) ) );
		}
	}

	static void Unclip( ModelRenderer renderer )
	{
		foreach ( var name in ClipNames ) renderer.Attributes.Set( name, Vector4.Zero );
	}

	internal void ShowAll()
	{
		if ( _all ) return;
		_all = true;
		foreach ( var renderer in _renderers.Values )
			if ( renderer.IsValid() ) { renderer.Enabled = true; Unclip( renderer ); }
	}
}
