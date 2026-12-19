using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>
/// A level's waypoints: the pads characters walk between and which of them join. From the pads
/// file's header word at 8, 16-byte records of a pad, where its neighbours are listed, its group and a working step,
/// ending at a negative pad. A neighbour's low 14 bits are its index; the 0x8000 bit marks a join
/// the game does not use for looking around someone.
/// </summary>
public sealed class PdWaypoints
{
	readonly List<int> _pads = new();
	readonly List<int[]> _neighbours = new();

	public int Count => _pads.Count;
	public int Pad( int i ) => _pads[i];
	public int[] Neighbours( int i ) => _neighbours[i];

	public void Add( int pad, int[] neighbours ) { _pads.Add( pad ); _neighbours.Add( neighbours ); }

	public static PdWaypoints Read( byte[] file )
	{
		var w = new PdWaypoints();
		if ( file is null || file.Length < 12 ) return w;
		long at = Be.U32( file, 8 );
		for ( int i = 0; at != 0 && i < 4096 && at + 16 <= file.Length; i++, at += 16 )
		{
			int pad = Be.S32( file, (int)at );
			if ( pad < 0 ) break;
			var list = new List<int>();
			long n = Be.U32( file, (int)at + 4 );
			for ( ; n != 0 && n + 4 <= file.Length && list.Count < 64; n += 4 )
			{
				int v = Be.S32( file, (int)n );
				if ( v < 0 ) break;
				list.Add( v );
			}
			w.Add( pad, list.ToArray() );
		}
		return w;
	}

	static int Index( int neighbour ) => neighbour & 0x3fff;

	/// <summary>Steps from a waypoint to every other, along joins (-1 where it cannot reach).</summary>
	int[] StepsFrom( int from )
	{
		var steps = new int[Count];
		Array.Fill( steps, -1 );
		if ( from < 0 || from >= Count ) return steps;
		var queue = new Queue<int>();
		steps[from] = 0; queue.Enqueue( from );
		while ( queue.Count > 0 )
		{
			int at = queue.Dequeue();
			foreach ( int n in _neighbours[at] )
			{
				int next = Index( n );
				if ( next >= Count || steps[next] >= 0 ) continue;
				steps[next] = steps[at] + 1;
				queue.Enqueue( next );
			}
		}
		return steps;
	}

	/// <summary>The waypoint nearest a place, in the game's axes, or -1.</summary>
	public int Closest( float x, float y, float z, Func<int, (float x, float y, float z)> place )
	{
		int best = -1; float bestSq = float.MaxValue;
		for ( int i = 0; i < Count; i++ )
		{
			var p = place( _pads[i] );
			float sq = (x - p.x) * (x - p.x) + (y - p.y) * (y - p.y) + (z - p.z) * (z - p.z);
			if ( sq < bestSq ) (best, bestSq) = (i, sq);
		}
		return best;
	}

	/// <summary>The pad of the next waypoint on the way from one to another; -1 for a route of fewer than three points.</summary>
	public int Towards( int from, int to )
	{
		var steps = StepsFrom( to );
		if ( from < 0 || from >= Count || steps[from] < 2 ) return -1;
		foreach ( int n in _neighbours[from] )
			if ( Index( n ) < Count && steps[Index( n )] == steps[from] - 1 ) return _pads[Index( n )];
		return -1;
	}

	/// <summary>The pad of a neighbour farther from the target than this waypoint is, or -1 if cornered.</summary>
	public int Away( int from, int target )
	{
		var steps = StepsFrom( target );
		if ( from < 0 || from >= Count || steps[from] < 0 ) return -1;
		foreach ( int n in _neighbours[from] )
			if ( Index( n ) < Count && steps[Index( n )] > steps[from] ) return _pads[Index( n )];
		return -1;
	}

	public const int Back = 0x01, Side1 = 0x02, Side2 = 0x04, Front = 0x08;

	// The game's own rounded angles.
	const float Pi = 3.141092f, Tau = 6.282185f, Quarter = 1.5705462694168f, ThreeQuarters = 4.7116389274597f;

	/// <summary>
	/// The pad of a waypoint in a quadrant around someone facing an angle (0 is +z, turning toward +x):
	/// the waypoint nearest them if it lies within a quarter turn of that way, else its first neighbour
	/// that does. -1 if none does.
	/// </summary>
	public int InQuadrant( float x, float y, float z, float facing, int quadrant, Func<int, (float x, float y, float z)> place )
	{
		int near = Closest( x, y, z, place );
		if ( near < 0 ) return -1;
		float angle = facing + quadrant switch { Back => Pi, Side1 => Quarter, Side2 => ThreeQuarters, _ => 0 };
		if ( angle >= Tau ) angle -= Tau;

		bool Within( int i )
		{
			var p = place( _pads[i] );
			float diff = angle - MathF.Atan2( p.x - x, p.z - z );
			if ( diff < 0 ) diff += Tau;
			return diff < Quarter || diff > ThreeQuarters;
		}

		if ( Within( near ) ) return _pads[near];
		foreach ( int n in _neighbours[near] )
			if ( (n & 0x8000) == 0 && Index( n ) < Count && Within( Index( n ) ) ) return _pads[Index( n )];
		return -1;
	}
}
