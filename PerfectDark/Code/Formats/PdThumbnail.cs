using System;

namespace PerfectDark.Formats;

/// <summary>
/// Draws a small picture of a level from where you would stand in it, for the map list. It is a
/// plain software renderer: each triangle is cut where it passes behind the eye, projected, and
/// filled in its own colour with the nearest surface winning. The world is right-handed with y up.
/// </summary>
public static class PdThumbnail
{
	const float Near = 5;
	static readonly (byte R, byte G, byte B) Sky = (18, 20, 26);

	/// <summary>
	/// Triangles are nine numbers each (three corners), colours nine bytes each (red, green and
	/// blue for each corner). Yaw 0 looks along +z and grows towards +x. Also reports how much of
	/// the picture was filled and how far away what filled it was, on average.
	/// </summary>
	public static byte[] Render( float[] triangles, byte[] colours, int width, int height, float[] eye, float yaw, out float covered, out float meanDepth )
	{
		var image = new byte[width * height * 4];
		var depth = new float[width * height];
		for ( int i = 0; i < width * height; i++ )
		{
			(image[i * 4], image[i * 4 + 1], image[i * 4 + 2], image[i * 4 + 3]) = (Sky.R, Sky.G, Sky.B, 255);
			depth[i] = float.MaxValue;
		}

		float fx = MathF.Sin( yaw ), fz = MathF.Cos( yaw );
		float rx = -fz, rz = fx;                       // forward x up
		float halfAcross = 1, halfDown = (float)height / width;

		// A corner in view space: across, up, ahead, then its colour.
		Span<float> corners = stackalloc float[3 * 6];
		Span<float> cut = stackalloc float[4 * 6];

		int count = Math.Min( triangles.Length / 9, colours.Length / 9 );
		for ( int t = 0; t < count; t++ )
		{
			for ( int k = 0; k < 3; k++ )
			{
				float x = triangles[t * 9 + k * 3] - eye[0], y = triangles[t * 9 + k * 3 + 1] - eye[1], z = triangles[t * 9 + k * 3 + 2] - eye[2];
				corners[k * 6] = x * rx + z * rz;
				corners[k * 6 + 1] = y;
				corners[k * 6 + 2] = x * fx + z * fz;
				corners[k * 6 + 3] = colours[t * 9 + k * 3];
				corners[k * 6 + 4] = colours[t * 9 + k * 3 + 1];
				corners[k * 6 + 5] = colours[t * 9 + k * 3 + 2];
			}

			// Keep the part in front of the eye: walk the edges, adding a point wherever one crosses.
			int kept = 0;
			for ( int k = 0; k < 3; k++ )
			{
				var a = corners.Slice( k * 6, 6 );
				var b = corners.Slice( (k + 1) % 3 * 6, 6 );
				bool aIn = a[2] >= Near, bIn = b[2] >= Near;
				if ( aIn ) a.CopyTo( cut.Slice( kept++ * 6, 6 ) );
				if ( aIn != bIn )
				{
					float s = (Near - a[2]) / (b[2] - a[2]);
					var made = cut.Slice( kept++ * 6, 6 );
					for ( int c = 0; c < 6; c++ ) made[c] = a[c] + (b[c] - a[c]) * s;
				}
			}

			for ( int k = 1; k + 1 < kept; k++ )
				Fill( image, depth, width, height, halfAcross, halfDown, cut.Slice( 0, 6 ), cut.Slice( k * 6, 6 ), cut.Slice( (k + 1) * 6, 6 ) );
		}

		int filled = 0;
		double total = 0;
		foreach ( float d in depth )
			if ( d != float.MaxValue ) { filled++; total += d; }
		covered = (float)filled / (width * height);
		meanDepth = filled == 0 ? 0 : (float)(total / filled);
		return image;
	}

	static int Texel( PdImage source, float u, float v )
	{
		int x = Math.Clamp( (int)(u * source.Width), 0, source.Width - 1 );
		int y = Math.Clamp( (int)(v * source.Height), 0, source.Height - 1 );
		return (y * source.Width + x) * 4;
	}

	internal static void Fill( byte[] image, float[] depth, int width, int height, float halfAcross, float halfDown, ReadOnlySpan<float> a, ReadOnlySpan<float> b, ReadOnlySpan<float> c, PdImage texture = null, PdImage firstTexture = null, float blend = 1 )
	{
		float ax = (0.5f + a[0] / (a[2] * 2 * halfAcross)) * width, ay = (0.5f - a[1] / (a[2] * 2 * halfDown)) * height;
		float bx = (0.5f + b[0] / (b[2] * 2 * halfAcross)) * width, by = (0.5f - b[1] / (b[2] * 2 * halfDown)) * height;
		float cx = (0.5f + c[0] / (c[2] * 2 * halfAcross)) * width, cy = (0.5f - c[1] / (c[2] * 2 * halfDown)) * height;

		float area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
		if ( MathF.Abs( area ) < 1e-6f || float.IsNaN( area ) ) return;

		int x0 = (int)Math.Clamp( MathF.Floor( MathF.Min( ax, MathF.Min( bx, cx ) ) ), 0, width - 1 );
		int x1 = (int)Math.Clamp( MathF.Ceiling( MathF.Max( ax, MathF.Max( bx, cx ) ) ), 0, width - 1 );
		int y0 = (int)Math.Clamp( MathF.Floor( MathF.Min( ay, MathF.Min( by, cy ) ) ), 0, height - 1 );
		int y1 = (int)Math.Clamp( MathF.Ceiling( MathF.Max( ay, MathF.Max( by, cy ) ) ), 0, height - 1 );

		for ( int y = y0; y <= y1; y++ )
		{
			for ( int x = x0; x <= x1; x++ )
			{
				float px = x + 0.5f, py = y + 0.5f;
				float wa = ((bx - px) * (cy - py) - (by - py) * (cx - px)) / area;
				float wb = ((cx - px) * (ay - py) - (cy - py) * (ax - px)) / area;
				float wc = 1 - wa - wb;
				if ( wa < 0 || wb < 0 || wc < 0 ) continue;

				float ahead = wa * a[2] + wb * b[2] + wc * c[2];
				int at = y * width + x;
				if ( ahead >= depth[at] ) continue;
				// The title reuses this rasterizer with per-vertex light
				// and environment-map coordinates on its 3D models.
				if ( texture is not null )
				{
					float u = wa * a[4] + wb * b[4] + wc * c[4], v = wa * a[5] + wb * b[5] + wc * c[5];
					int texel = Texel( texture, u, v );
					int from = firstTexture is null ? 0 : Texel( firstTexture, u, v );
					if ( texture.Rgba[texel + 3] < 16 && (firstTexture is null || firstTexture.Rgba[from + 3] < 16) ) continue;
					float brightness = wa * a[3] + wb * b[3] + wc * c[3];
					for ( int k = 0; k < 3; k++ )
					{
						float colour = texture.Rgba[texel + k];
						if ( firstTexture is not null ) colour = firstTexture.Rgba[from + k] * (1 - blend) + colour * blend;
						image[at * 4 + k] = (byte)Math.Clamp( colour * brightness, 0, 255 );
					}
					depth[at] = ahead;
					continue;
				}
				depth[at] = ahead;

				// A little darker with distance, so that depth reads.
				float shade = 1 / (1 + ahead / 4000);
				image[at * 4] = (byte)Math.Clamp( (wa * a[3] + wb * b[3] + wc * c[3]) * shade, 0, 255 );
				image[at * 4 + 1] = (byte)Math.Clamp( (wa * a[4] + wb * b[4] + wc * c[4]) * shade, 0, 255 );
				image[at * 4 + 2] = (byte)Math.Clamp( (wa * a[5] + wb * b[5] + wc * c[5]) * shade, 0, 255 );
			}
		}
	}

	/// <summary>How high above the floor the eye is, and the room it needs to stand, in the game's units.</summary>
	const float EyeHeight = 160, Headroom = 203;

	/// <summary>
	/// A level's picture: from a spot with room to stand near its middle, each surface in its
	/// texture's average colour times the lighting baked into its vertices. Null if there is nothing to draw.
	/// </summary>
	public static byte[] OfLevel( System.Collections.Generic.List<PdMesh> meshes, Func<int, (int R, int G, int B)> textureColour, int width, int height )
	{
		int corners = 0;
		foreach ( var mesh in meshes ) corners += mesh.Indices.Count - mesh.Indices.Count % 3;
		if ( corners == 0 ) return null;

		var triangles = new float[corners * 3];
		var colours = new byte[corners * 3];
		int at = 0;
		foreach ( var mesh in meshes )
		{
			var tint = textureColour( mesh.Texture );
			for ( int i = 0; i + 2 < mesh.Indices.Count; i += 3 )
			{
				for ( int k = 0; k < 3; k++, at += 3 )
				{
					int index = mesh.Indices[i + k];
					var v = index >= 0 && index < mesh.Vertices.Count ? mesh.Vertices[index] : default;
					(triangles[at], triangles[at + 1], triangles[at + 2]) = (v.X, v.Y, v.Z);
					(colours[at], colours[at + 1], colours[at + 2]) = ((byte)(v.R * tint.R / 255), (byte)(v.G * tint.G / 255), (byte)(v.B * tint.B / 255));
				}
			}
		}

		if ( !PdSpawn.Find( triangles, 1, Headroom, out var stand ) ) return null;
		stand[1] += EyeHeight;
		return Best( triangles, colours, width, height, stand );
	}

	/// <summary>The picture looking whichever of eight ways fills the most of it with the longest view.</summary>
	public static byte[] Best( float[] triangles, byte[] colours, int width, int height, float[] eye )
	{
		int smallW = Math.Max( width / 4, 16 ), smallH = Math.Max( height / 4, 9 );
		float bestYaw = 0, bestScore = -1;
		for ( int i = 0; i < 8; i++ )
		{
			float yaw = i * MathF.PI / 4;
			Render( triangles, colours, smallW, smallH, eye, yaw, out float covered, out float depth );
			float score = covered * MathF.Min( depth, 6000 );
			if ( score > bestScore ) (bestYaw, bestScore) = (yaw, score);
		}
		return Render( triangles, colours, width, height, eye, bestYaw, out _, out _ );
	}
}
