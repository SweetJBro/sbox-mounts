using System;

namespace PerfectDark.Formats;

/// <summary>Weapon sight selection and sizing in the original 320 by 240 layout.
/// Scale both axes equally and extend the guides to the current viewport.</summary>
public readonly record struct PdReticle( PdReticle.Style Shape, float Unit, float Box, float CornerGap )
{
	public enum Style { Target, Boxed, Scope, Skedar, Maian, Classic }
	public float Gap => 2 * Unit;
	public float Arm => 6 * Unit;
	public bool Ticks => Shape is Style.Target or Style.Boxed or Style.Scope;
	public float MaianRadius => 4 * Unit;
	public float ClassicSize => 32 * Unit;
	public const float LockSeconds = 48f / 240;
	public float Wedge( float from, float seconds ) =>
		from + (2 * Unit - from) * Math.Clamp( seconds / LockSeconds, 0, 1 );

	public static PdReticle For( int weapon, bool aiming, bool acquired, float width, float height )
	{
		float u = Math.Max( 1, Math.Min( width / 320, height / 240 ) );
		var shape = !aiming ? Style.Target : weapon switch
		{
			4 or 5 or (>= 14 and <= 18) or 21 => Style.Scope,
			6 or 20 => Style.Skedar,
			7 or 12 or 22 => Style.Maian,
			>= 36 and <= 43 => Style.Classic,
			_ => Style.Boxed
		};
		float box = shape is Style.Boxed or Style.Scope ? u * (acquired ? 6 : 8) : 0;
		return new( shape, u, box, box > 0 ? box - u * 3 : 0 );
	}
}
