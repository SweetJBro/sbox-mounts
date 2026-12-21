using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>
/// The Institute draws its mirrored walls beneath a translucent tiled floor. The
/// reflections are part of the room geometry. Real basement props must not join them.
/// </summary>
public sealed class PdAtrium
{
	readonly List<(PdVertex A, PdVertex B, PdVertex C)> _tiles = new();

	public PdAtrium( PdModel geometry )
	{
		foreach ( var mesh in geometry.Meshes )
		{
			if ( mesh.Texture != 0x286 ) continue;
			for ( int i = 0; i + 2 < mesh.Indices.Count; i += 3 )
			{
				var a = mesh.Vertices[mesh.Indices[i]];
				var b = mesh.Vertices[mesh.Indices[i + 1]];
				var c = mesh.Vertices[mesh.Indices[i + 2]];
				if ( MathF.Abs( a.Y ) > 0.1f || MathF.Abs( b.Y ) > 0.1f || MathF.Abs( c.Y ) > 0.1f ) continue;
				if ( Edge( a, b, c.X, c.Z ) != 0 ) _tiles.Add( (a, b, c) );
			}
		}
	}

	public bool Occludes( (float X, float Y, float Z) eye, (float X, float Y, float Z) target )
	{
		if ( eye.Y <= 0 || target.Y >= 0 ) return false;
		float t = eye.Y / (eye.Y - target.Y);
		float x = eye.X + (target.X - eye.X) * t, z = eye.Z + (target.Z - eye.Z) * t;
		foreach ( var (a, b, c) in _tiles )
		{
			float ab = Edge( a, b, x, z ), bc = Edge( b, c, x, z ), ca = Edge( c, a, x, z );
			if ( ab >= 0 && bc >= 0 && ca >= 0 || ab <= 0 && bc <= 0 && ca <= 0 ) return true;
		}
		return false;
	}

	static float Edge( PdVertex a, PdVertex b, float x, float z ) =>
		(b.X - a.X) * (z - a.Z) - (b.Z - a.Z) * (x - a.X);
}
