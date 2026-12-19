using PerfectDark.Formats;
using Sandbox;

namespace PerfectDark;

/// <summary>
/// Shades what moves (guards, their bodies, the held gun) as the game does each frame: by the
/// colour of the floor tile under it and its room's brightness, stepping half way toward the new
/// shade every game frame (propCalculateShadeColour and colourTween; chr.c, bondgun.c). A room counts
/// as fully lit until the level's scripts change its lights.
/// </summary>
public sealed class PdShaded : Component
{
	/// <summary>The floor of the level being played, set when it is built.</summary>
	public static PdFloor Floor { get; set; }

	/// <summary>Where to look for the floor from, if not this object (the held gun uses the player).</summary>
	public GameObject From { get; set; }

	/// <summary>The game's frame rate for the tween.</summary>
	const float GameFrame = 1f / 30f;

	(int R, int G, int B, int A) _shade;
	float _since;
	bool _started;
	List<Renderer> _renderers;

	protected override void OnUpdate()
	{
		if ( Floor is null ) return;
		_since += Time.Delta;
		if ( _started && _since < GameFrame ) return;

		var at = (From.IsValid() ? From : GameObject).WorldPosition;
		// World to the game's axes: ModelBuilding.Point puts game (x, y, z) at (z, x, y).
		float s = 1f / ModelBuilding.Inches;
		var under = Floor.Below( at.y * s, at.z * s + 1, at.x * s );
		int room = PdDirector.Of( Scene )?.BrightnessAt( at ) ?? LevelLoader.FullBrightness;
		var next = PdShade.Of( under?.Colour ?? 0x0fff, 0, room, character: true );

		if ( !_started ) _shade = next;
		else for ( ; _since >= GameFrame; _since -= GameFrame ) _shade = PdShade.Tween( _shade, next );
		_since = System.MathF.Min( _since, GameFrame );
		_started = true;

		var value = new Vector4( _shade.R, _shade.G, _shade.B, _shade.A ) / 255f;
		// The renderers are found once; a gun's flash is left as it is, as the game draws it unshaded.
		_renderers ??= GameObject.Components.GetAll<Renderer>( FindMode.EverythingInSelfAndDescendants )
			.Where( r => r.Components.Get<PdGunfireQuad>( FindMode.EverythingInSelf ) is null ).ToList();
		foreach ( var r in _renderers )
			if ( r.IsValid() ) r.Attributes.Set( "PdShade", value );
	}
}
