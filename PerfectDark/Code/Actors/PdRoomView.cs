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
	public IReadOnlyList<PdPortal> Portals;
	public PdLevel Level;
	readonly Dictionary<int, ModelRenderer> _renderers = new();
	readonly HashSet<int> _shown = new();
	bool _all = true;

	protected override void OnStart()
	{
		foreach ( var room in Scene.GetAllComponents<PdRoom>() )
			if ( room.GetComponent<ModelRenderer>() is { } renderer ) _renderers[room.Number] = renderer;
	}

	protected override void OnPreRender()
	{
		if ( Portals is null || Level is null || _renderers.Count == 0 ) return;
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		var c = camera.WorldPosition / ModelBuilding.Inches;
		float gx = c.y, gy = c.z, gz = c.x;     // back to the game's axes
		var inside = Level.RoomsAt( gx, gy, gz, Portals );
		if ( inside.Count == 0 ) { ShowAll(); return; }     // a level with no rooms to go by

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
	}

	void ShowAll()
	{
		if ( _all ) return;
		_all = true;
		foreach ( var renderer in _renderers.Values ) if ( renderer.IsValid() ) renderer.Enabled = true;
	}
}
