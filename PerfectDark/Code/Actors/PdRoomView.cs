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

	public IReadOnlyList<PdPortal> Portals;
	public PdLevel Level;
	readonly Dictionary<int, ModelRenderer> _renderers = new();
	readonly HashSet<int> _shown = new();
	bool _all = true;

	protected override void OnStart()
	{
		if ( Level is null && GeometryFile >= 0 && (GameMount.Current ?? Sandbox.Mounting.Directory.Get( "perfectdark" ) as GameMount)?.Rom is { } rom )
		{
			try
			{
				Level = PdLevelReader.Read( rom.RawFile( GeometryFile ).ToArray(), _ => (0, 0) );
				Portals = Level.Portals;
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
		var inside = Level.RoomsAt( gx, gy, gz, Portals );
		if ( inside.Count == 0 ) { ShowAll(); return _renderers.Count; }     // a level with no rooms to go by

		var transform = camera.WorldTransform;
		float tanX = System.MathF.Tan( camera.FieldOfView * 0.5f * System.MathF.PI / 180f ) * 1.1f;
		float tanY = tanX * Screen.Height / System.Math.Max( Screen.Width, 1f );
		var seen = PdPortalView.Visible( Portals, inside, p =>
		{
			var local = transform.PointToLocal( ModelBuilding.Point( p.X, p.Y, p.Z, ModelBuilding.Inches ) );
			if ( local.x < 1 ) return (true, 0, 0);
			return (false, -local.y / (local.x * tanX), local.z / (local.x * tanY));
		} );

		_all = false;
		foreach ( var (number, renderer) in _renderers )
		{
			bool show = seen.Contains( number );
			if ( renderer.IsValid() && renderer.Enabled != show ) renderer.Enabled = show;
		}
		return seen.Count;
	}

	internal void ShowAll()
	{
		if ( _all ) return;
		_all = true;
		foreach ( var renderer in _renderers.Values ) if ( renderer.IsValid() ) renderer.Enabled = true;
	}
}
