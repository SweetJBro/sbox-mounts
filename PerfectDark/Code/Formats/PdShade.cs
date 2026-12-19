namespace PerfectDark.Formats;

/// <summary>
/// The colour the game blends a placed object toward, and by how much (its alpha), from the
/// floor colour under it and its room's brightness. The object is drawn with this as fog colour
/// in G_RM_FOG_PRIM_A, so each pixel becomes shade x alpha + pixel x (1 - alpha): dark floors and
/// dim rooms darken it toward a dim tint of the floor's hue.
///
/// Reference: propCalculateShadeColour and propCalculateShadeInfo in src/game/propobj.c. The
/// game tweens the drawn colour half way to this each frame; this is where it settles.
/// </summary>
public static class PdShade
{
	/// <summary>OBJFLAG_IGNOREFLOORCOLOUR and OBJFLAG_IGNOREROOMCOLOUR.</summary>
	public const uint IgnoreFloor = 0x400, IgnoreRoom = 0x1000;

	/// <summary>
	/// One frame's step of a moving thing's shade toward where it should settle: half the gap a
	/// channel (colourTween, propobj.c). Guards and the held gun are shaded this way as they move.
	/// </summary>
	public static (int R, int G, int B, int A) Tween( (int R, int G, int B, int A) now, (int R, int G, int B, int A) next )
		=> (now.R + ((next.R - now.R) >> 1), now.G + ((next.G - now.G) >> 1), now.B + ((next.B - now.B) >> 1), now.A + ((next.A - now.A) >> 1));

	/// <summary>The settled shade: red, green, blue and alpha, 0 to 255.</summary>
	/// <param name="floorColour">The floor tile's colour, four bits a channel (0x0rgb).</param>
	/// <param name="objectFlags">The object's flags, for the two ignore flags.</param>
	/// <param name="roomBrightness">The room's settled brightness, 0 to 255.</param>
	/// <param name="character">For characters and the held gun, which keep the tint at half
	/// (propCalculateShadeColour alone); placed objects halve it once more (propCalculateShadeInfo).</param>
	public static (int R, int G, int B, int A) Of( int floorColour, uint objectFlags, int roomBrightness, bool character = false )
	{
		var c = new int[4];
		if ( (objectFlags & IgnoreFloor) != 0 ) c[0] = c[1] = c[2] = c[3] = 0xff;
		else
		{
			int r = (floorColour >> 8) & 0xf, g = (floorColour >> 4) & 0xf, b = floorColour & 0xf;
			(c[0], c[1], c[2], c[3]) = (r << 4 | r, g << 4 | g, b << 4 | b, 0xff);
		}

		if ( (objectFlags & IgnoreRoom) == 0 )
		{
			int shade = roomBrightness;
			float alphaFrac = 1.0f - shade * (1.0f / 2550.0f);
			c[0] = (c[0] * shade) >> 8; c[1] = (c[1] * shade) >> 8; c[2] = (c[2] * shade) >> 8;
			int lum = (c[0] * 79 + c[1] * 156 + c[2] * 21) >> 8;
			c[3] = (byte)((0xff - lum) * alphaFrac);
		}
		else
		{
			int lum = (c[0] * 79 + c[1] * 156 + c[2] * 21) >> 8;
			c[3] = (byte)((0xff - lum) * 0.9f);
		}

		// Keep only the hue: the lowest channel to nothing, the highest to the spread, the middle scaled.
		int max = 0, min = 0, med = 0;
		if ( c[1] > c[0] ) max = 1; else min = 1;
		if ( c[2] > c[max] ) { med = max; max = 2; }
		else if ( c[2] > c[min] ) med = 2;
		else { med = min; min = 2; }

		if ( c[max] > 0 )
		{
			int mid = c[med] * (c[max] - c[min]) / c[max];
			int range = c[max] - c[min];
			c[min] = 0; c[med] = mid; c[max] = range;
		}

		// Halved once there, and for objects once more by the caller.
		for ( int i = 0; i < 3; i++ ) c[i] = character ? c[i] >> 1 : (c[i] >> 1) >> 1;
		return (c[0], c[1], c[2], c[3]);
	}
}
