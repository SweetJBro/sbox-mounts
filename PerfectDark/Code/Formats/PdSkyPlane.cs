using System;

namespace PerfectDark.Formats;

/// <summary>
/// The cloud or water plane as fixed geometry: a square grid around the level at the plane's
/// height. The game draws it each frame as the part of that infinite plane on screen (sky.c);
/// here it is a large square instead, its colour fading to the sky's toward the edge, where the
/// game fades by distance from the eye. Texture coordinates are the game's: the plane's x and z
/// in 1/32 texels.
/// </summary>
public static class PdSkyPlane
{
	/// <summary>Wind is stored in tenths of a game unit per 60 Hz tick.</summary>
	public static float Scroll( float previous, float seconds, int wind, int size )
		=> (previous + seconds * 6 * wind) % (32 * Math.Max( 1, size ));

	public readonly record struct Point( float X, float Y, float Z, float U, float V, float Fade );

	public sealed record Plane( Point[] Points, int[] Indices );

	/// <param name="coordinateScale">What the plane's x and z are multiplied by for texture coordinates: 0.1 for clouds, 1 for water (sky.c).</param>
	public static Plane Grid( float centreX, float centreZ, float radius, float height, int cells, int textureSize, float coordinateScale = 1 )
	{
		int side = cells + 1;
		var points = new Point[side * side];
		for ( int row = 0; row < side; row++ )
			for ( int col = 0; col < side; col++ )
			{
				float x = centreX - radius + 2 * radius * col / cells;
				float z = centreZ - radius + 2 * radius * row / cells;
				float fade = Math.Clamp( Math.Max( Math.Abs( x - centreX ), Math.Abs( z - centreZ ) ) / radius, 0, 1 );
				points[row * side + col] = new Point( x, height, z, x * coordinateScale / 32 / textureSize, z * coordinateScale / 32 / textureSize, fade );
			}

		var indices = new int[cells * cells * 6];
		int n = 0;
		for ( int row = 0; row < cells; row++ )
			for ( int col = 0; col < cells; col++ )
			{
				int a = row * side + col, b = a + 1, c = a + side, d = c + 1;
				indices[n++] = a; indices[n++] = c; indices[n++] = b;
				indices[n++] = b; indices[n++] = c; indices[n++] = d;
			}
		return new Plane( points, indices );
	}
}
