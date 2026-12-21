using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>
/// Draws only the rooms the camera can see through the openings between them (PdPortalView), as
/// the game does, so a room beneath or inside another never shows through it. Only drawing
/// changes: every room stays solid.
/// </summary>
public sealed partial class PdRoomView : Component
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

	[Property] public bool Atrium { get; set; }
	PdAtrium _atrium;
	readonly List<ModelRenderer> _behindFloor = new();

	[Property] public bool OpenDeck { get; set; }
	[Property] public ModelRenderer Skyline { get; set; }
	internal readonly Dictionary<int, int> RoomFlags = new();
	HashSet<int> _standby;
	internal bool PrepareLighting( int room ) => _all || _standby is null || Boxes.ContainsKey( room ) || _standby.Contains( room );
	public bool RoomVisible( int room ) => _renderers.ContainsKey( room ) && (_all || Boxes.ContainsKey( room ));

	/// <summary>The part of the screen each room drawn was seen through, -1 to 1 each way, up positive.</summary>
	public System.Collections.Generic.Dictionary<int, (float X0, float Y0, float X1, float Y1)> Boxes = new();
	readonly Dictionary<int, ModelRenderer> _renderers = new();
	ModelRenderer _horizon;
	float _skyRadius;
	readonly List<(PdLook Look, ModelRenderer Renderer)> _fixtures = new();
	internal void RegisterScreen( PdLook look, ModelRenderer screen )
	{
		if ( look.IsValid() && _renderers.ContainsKey( look.Room ) ) _fixtures.Add( (look, screen) );
	}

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
		if ( Atrium && Level is not null ) _atrium = new PdAtrium( Level.Geometry );
		foreach ( var room in Scene.GetAllComponents<PdRoom>() )
			if ( room.GetComponent<ModelRenderer>() is { } renderer )
			{
				_renderers[room.Number] = renderer;
				if ( !room.Horizon || renderer.Model is not { } model ) continue;
				_horizon = renderer;
				_skyRadius = model.Bounds.Center.Length + model.Bounds.Size.Length / 2;
			}
		// Fixed props otherwise shine through hidden storeys. Moving objects may leave their pad's room.
		_fixtures.Clear();
		foreach ( var look in Scene.GetAllComponents<PdLook>() )
		{
			if ( !_renderers.ContainsKey( look.Room ) || look.GetComponent<PdDoorMover>() is not null ||
				look.GetComponent<PdLiftMover>() is not null || look.GetComponent<PdHovercar>() is not null ||
				look.GetComponent<PdMovable>() is not null || look.GetComponent<PdThing>()?.Kind == PdPickup.EscalatorStep ) continue;
			if ( look.Components.Get<ModelRenderer>( FindMode.EverythingInSelf ) is { } prop ) _fixtures.Add( (look, prop) );
			if ( look.GetComponent<PdMonitor>() is { } monitor )
				foreach ( var screen in monitor.Screens )
					if ( screen.IsValid() ) RegisterScreen( look, screen );
		}
	}

	CameraComponent _activeCamera;
	float _near;
	const float NearLimit = 2;

	internal static float Aspect( CameraComponent camera )
	{
		var rect = camera.ScreenRect;
		return rect.Width > 0 && rect.Height > 0 ? rect.Width / rect.Height : 1f;
	}

	internal static (float X, float Y) Tangents( CameraComponent camera ) =>
		PdPortalView.Tangents( camera.FieldOfView, camera.FovAxis == CameraComponent.Axis.Vertical, Aspect( camera ) );

	// An ordinary player can stand eight inches from a wall. At a diagonal
	// the corners of the default near plane reach through it into other rooms.
	void KeepWallsInView( CameraComponent camera )
	{
		if ( _activeCamera != camera )
		{
			if ( _activeCamera.IsValid() && _activeCamera.ZNear == NearLimit && _near > NearLimit )
				_activeCamera.ZNear = _near;
			_activeCamera = camera;
			_near = 0;
		}
		if ( !camera.IsValid() || camera.ZNear <= NearLimit ) return;
		_near = camera.ZNear;
		camera.ZNear = NearLimit;
	}

	protected override void OnDisabled()
	{
		ClearVision();
		KeepWallsInView( null );
		ShowAll();
	}

	protected override void OnPreRender() => Apply( Scene.Camera );

	/// <summary>Shows the rooms this camera sees and hides the rest. Returns how many are shown.</summary>
	internal int Apply( CameraComponent camera )
	{
		RestoreBasement();
		if ( _renderers.Count == 0 ) OnStart();
		if ( Portals is null || Level is null || _renderers.Count == 0 || !camera.IsValid() ) return -1;

		KeepWallsInView( camera );
		// A backdrop is authored around the viewer, even in levels that extend far
		// beyond the box itself. Keep it outside the playable scene and inside ZFar.
		if ( _horizon.IsValid() && _skyRadius > 0 )
		{
			_horizon.WorldPosition = camera.WorldPosition;
			_horizon.WorldScale = Vector3.One * (camera.ZFar * 0.96f / _skyRadius);
		}
		var c = camera.WorldPosition / ModelBuilding.Inches;
		float gx = c.y, gy = c.z, gz = c.x;     // back to the game's axes
		// The camera's room is followed from frame to frame, as the game keeps it.
		var inside = Level.CameraRoom( _lastRoom, _lastAt, (gx, gy, gz), Portals, Floors );
		_lastRoom = inside.Count > 0 ? inside[0] : -1;
		_lastAt = (gx, gy, gz);
		int mode = PdDirector.Of( Scene )?.VisionMode ?? 0;
		bool scanning = mode is PdScanner.XRay or PdScanner.FarSight && ScanMaterial is not null;
		if ( mode != _vision ) ClearVision();
		if ( inside.Count == 0 && !scanning )
		{
			ShowAll();
			if ( mode != 0 ) ApplyVision( mode, default );
			return _renderers.Count;
		}     // a level with no rooms to go by

		PdLevel.IncludeDoorways( inside, Portals, gx, gy, gz, OpenDeck );
		var transform = camera.WorldTransform;
		var (tanX, tanY) = Tangents( camera );
		var focus = camera.WorldPosition + camera.WorldRotation.Forward * (500 * ModelBuilding.Inches);
		var point = focus / ModelBuilding.Inches;
		var sight = scanning ? Scanner.Visible( Level, (point.y, point.z, point.x) )
			: PdPortalView.Visible( Portals, inside, (gx, gy, gz), p =>
		{
			var local = transform.PointToLocal( ModelBuilding.Point( p.X, p.Y, p.Z, ModelBuilding.Inches ) );
			return (-local.y / tanX, local.z / tanY, local.x);
		}, Backdrop, RoomFlags, Level, camera.ZFar );
		var seen = sight.Rooms;
		Boxes = sight.Boxes;
		_standby = sight.Standby;

		// Rooms 162 onwards are the separate set for the opening sequence.
		if ( Skyline.IsValid() ) Skyline.Enabled = !scanning && _lastRoom is > 0 and < 162;
		_all = false;
		foreach ( var (number, renderer) in _renderers )
		{
			bool show = seen.Contains( number );
			if ( !renderer.IsValid() ) continue;
			if ( renderer.Enabled != show ) renderer.Enabled = show;
			// Only the part of the screen the room was seen through is drawn.
			if ( show ) Clip( renderer, Boxes.TryGetValue( number, out var b ) ? b : (-1, -1, 1, 1), transform, tanX, tanY );
		}
		foreach ( var (look, prop) in _fixtures )
		{
			if ( !prop.IsValid() || !look.IsValid() ) continue;
			int number = look.Room;
			if ( scanning || !_renderers.ContainsKey( number ) ) { Unclip( prop ); continue; }
			// Shader clipping leaves script visibility, object state and collisions alone.
			if ( !seen.Contains( number ) ) prop.Attributes.Set( ClipNames[0], new Vector4( 0, 0, 0, -1 ) );
			else if ( Boxes.TryGetValue( number, out var box ) ) Clip( prop, box, transform, tanX, tanY );
			else Unclip( prop );
		}
		if ( !scanning && _atrium is not null && gy > 0 )
		{
			foreach ( var prop in Scene.GetAllComponents<ModelRenderer>() )
			{
				var bounds = prop.Bounds;
				if ( bounds.Maxs.z >= -2 || prop.GetComponent<PdRoom>() is not null ) continue;
				var t = bounds.Center / ModelBuilding.Inches;
				if ( !_atrium.Occludes( (gx, gy, gz), (t.y, t.z, t.x) ) ) continue;
				prop.Attributes.Set( ClipNames[0], new Vector4( 0, 0, 0, -1 ) );
				_behindFloor.Add( prop );
			}
		}
		if ( mode != 0 ) ApplyVision( mode, focus );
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

	void RestoreBasement()
	{
		foreach ( var prop in _behindFloor )
			if ( prop.IsValid() ) prop.Attributes.Set( ClipNames[0], Vector4.Zero );
		_behindFloor.Clear();
	}

	internal void ShowAll()
	{
		RestoreBasement();
		if ( _all ) return;
		_all = true;
		if ( Skyline.IsValid() ) Skyline.Enabled = true;
		Boxes.Clear();
		foreach ( var (_, prop) in _fixtures ) if ( prop.IsValid() ) Unclip( prop );
		foreach ( var renderer in _renderers.Values )
			if ( renderer.IsValid() ) { renderer.Enabled = true; Unclip( renderer ); }
	}
}
