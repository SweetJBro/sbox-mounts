using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>Timed positions for one flight of steps. Positions are in game
/// coordinates, measured at sixty ticks a second (escastep_tick).</summary>
public sealed class PdEscalator
{
	public const int Spacing = 40;
	public const uint AlignedZ = 0x10000000;
	public readonly List<(int Time, float X, float Y, float Z)> Keys = new();
	public int Period => Keys[^1].Time;

	public static PdEscalator Read( byte[] data, int at )
	{
		if ( data is null || at < 0 ) return null;
		var path = new PdEscalator();
		for ( int n = 0; n < 32 && at <= data.Length - 16; n++, at += 16 )
		{
			int frame = Be.S32( data, at );
			if ( frame == -1 ) return n >= 2 ? path : null;
			if ( n == 0 ? frame != 0 : frame <= path.Period ) return null;
			float x = Be.F32( data, at + 4 ), y = Be.F32( data, at + 8 ), z = Be.F32( data, at + 12 );
			if ( !float.IsFinite( x ) || !float.IsFinite( y ) || !float.IsFinite( z ) ) return null;
			path.Keys.Add( (frame, x, y, z) );
		}
		return null;
	}

	public (float X, float Y, float Z) At( float frame )
	{
		frame %= Period;
		if ( frame < 0 ) frame += Period;
		int i = 1;
		while ( i < Keys.Count - 1 && Keys[i].Time <= frame ) i++;
		var a = Keys[i - 1];
		var b = Keys[i];
		float t = (frame - a.Time) / (b.Time - a.Time);
		return (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);
	}
}
