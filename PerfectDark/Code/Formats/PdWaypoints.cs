using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>
/// A level's waypoints: the pads characters walk between and which of them join. From the pads
/// file's header word at 8, 16-byte records of a pad, where its neighbours are listed, its group and a working step,
/// ending at a negative pad. The low 14 bits are the neighbour index. On a one-way connection
/// 0x4000 marks the way down, 0x8000 the reverse link used for a backwards search.
/// </summary>
public sealed class PdWaypoints
{
	/// <summary>Leave room for the physics contact at the top of a landing.
	/// The lowest ducking height is 135 cm. A lower obstacle still blocks the walk.</summary>
	public static float Headroom( float standing, float opening )
		=> opening >= 135 / 2.54f + 2 ? MathF.Min( standing, opening - 2 ) : standing;

	/// <summary>A follower may already be between the first two nodes of
	/// a refreshed route. Check the corridor and its floor, in inches.</summary>
	public static bool OnLink( float x, float y, float z, float dx, float dy, float dz )
	{
		float length2 = dx * dx + dy * dy;
		if ( length2 < 1 ) return false;
		float t = (x * dx + y * dy) / length2;
		if ( t < 0 || t > 1 || MathF.Abs( z - dz * t ) > 72 ) return false;
		x -= t * dx;
		y -= t * dy;
		return x * x + y * y < 36 * 36;
	}

	readonly List<int> _pads = new();
	readonly List<int[]> _neighbours = new();

	/// <summary>Use the same ground for a movement order and its arrival
	/// check. Some outdoor pads are more than a standing height above it.</summary>
	public static float WalkHeight( float marker, float? ground, float normal )
		=> ground is { } z && normal > 0.45f && marker - z is >= -5 and <= 128 ? z : marker;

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
				// This breadth-first search starts at the destination.
				if ( (n & 0x4000) != 0 || next >= Count || steps[next] >= 0 ) continue;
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

	/// <summary>Find the shortest walk through the directed links, including both endpoint pads.</summary>
	public int[] Route( int from, int to, Func<int, (float x, float y, float z)> place, Func<int, int, bool> walkable = null )
	{
		if ( from < 0 || from >= Count || to < 0 || to >= Count ) return Array.Empty<int>();
		var cost = new float[Count];
		Array.Fill( cost, float.PositiveInfinity );
		var previous = new int[Count];
		cost[from] = 0;
		previous[from] = -1;
		var queue = new PriorityQueue<int, float>();
		queue.Enqueue( from, 0 );
		while ( queue.TryDequeue( out int at, out float distance ) )
		{
			if ( distance > cost[at] ) continue;
			if ( at == to )
			{
				var route = new List<int>();
				for ( int i = at; i != -1; i = previous[i] ) route.Add( _pads[i] );
				route.Reverse();
				return route.ToArray();
			}
			var a = place( _pads[at] );
			foreach ( int neighbour in _neighbours[at] )
			{
				int next = Index( neighbour );
				if ( (neighbour & 0x8000) != 0 || next >= Count || walkable?.Invoke( _pads[at], _pads[next] ) == false ) continue;
				var b = place( _pads[next] );
				float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
				float travel = distance + MathF.Sqrt( dx * dx + dy * dy + dz * dz );
				if ( !(travel < cost[next]) ) continue;
				cost[next] = travel;
				previous[next] = at;
				queue.Enqueue( next, travel );
			}
		}
		return Array.Empty<int>();
	}

	/// <summary>The pad of the next waypoint on the way from one to another; -1 for a route of fewer than three points.</summary>
	public int Towards( int from, int to )
	{
		var steps = StepsFrom( to );
		if ( from < 0 || from >= Count || steps[from] < 2 ) return -1;
		foreach ( int n in _neighbours[from] )
			if ( (n & 0x8000) == 0 && Index( n ) < Count && steps[Index( n )] == steps[from] - 1 ) return _pads[Index( n )];
		return -1;
	}

	/// <summary>The pad of a neighbour farther from the target than this waypoint is, or -1 if cornered.</summary>
	public int Away( int from, int target )
	{
		var steps = StepsFrom( target );
		if ( from < 0 || from >= Count || steps[from] < 0 ) return -1;
		foreach ( int n in _neighbours[from] )
			if ( (n & 0x8000) == 0 && Index( n ) < Count && steps[Index( n )] > steps[from] ) return _pads[Index( n )];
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
