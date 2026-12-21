using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>
/// A hovercar or hoverbot from the level. It runs its own script, which the director runs for it
/// (hovercarTick calls chraiExecute), and the director moves it along its path each tick.
/// </summary>
public sealed class PdHovercar : Component
{
	/// <summary>The script it runs, and whether it is a hoverbot (which hugs the ground and steps on sooner).</summary>
	[Property] public int Script { get; set; } = -1;
	[Property] public bool Hoverbot { get; set; }
	[Property] public float ModelScale { get; set; } = 1;
	[Property] public Vector3 Barrel { get; set; }

	public PdHovercarMotion Motion { get; } = new();
	internal PdChopper Flight;
	internal PdThing Object;
	internal float NextSound;
	internal int Shots;
}
