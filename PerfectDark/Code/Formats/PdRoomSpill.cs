using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>An opening between two rooms: the rooms either side, whether it starts closed, and its size.</summary>
public sealed class PdPortal
{
	public int Room1, Room2;
	public bool Closed;
	public int ScriptFlags;
	public bool IsClosed => (ScriptFlags & 5) == 1;
	public int VerticesAddress;
	public float Area;
	/// <summary>Its corners, in the level's own axes.</summary>
	public List<(float X, float Y, float Z)> Corners = new();

	/// <summary>The opening's plane (bgBuildTables, bgInitPortal): its normal, and the corners' least and greatest distance along it. Room 1 is on the low side.</summary>
	public (float X, float Y, float Z) Normal;
	public float Min, Max;
	public bool HasPlane;
}

public static class PdPortals
{
	const uint Space = 0x0F000000;

	/// <summary>
	/// The portals from a level's unpacked primary data. Header word 8 gives the list: 8-byte
	/// records of which group of corners is the portal's (counted from 1), the two rooms, and flags
	/// (bit 0 closed), ending at a zero record. The corner groups follow that, in order: a count
	/// padded to 4 bytes, then that many points of three floats; a count of 0 ends them.
	/// </summary>
	public static List<PdPortal> Read( byte[] primary )
	{
		var portals = new List<PdPortal>();
		var groups = new List<int>();
		if ( primary is null || primary.Length < 12 ) return portals;
		long list = (long)Be.U32( primary, 8 ) - Space;
		if ( list < 0 || list >= primary.Length ) return portals;

		long at = list;
		for ( ; at + 8 <= primary.Length && portals.Count < 4096; at += 8 )
		{
			int group = Be.U16( primary, (int)at );
			if ( group == 0 ) break;
			groups.Add( group );
			portals.Add( new PdPortal { Room1 = Be.S16( primary, (int)at + 2 ), Room2 = Be.S16( primary, (int)at + 4 ), Closed = (primary[at + 6] & 1) != 0 } );
		}

		// The corner groups, in storage order, from just past the zero record.
		var addresses = new List<int> { 0 };
		var areas = new List<float> { 0 };
		var corners = new List<List<(float, float, float)>> { new() };
		for ( long c = at + 8; c < primary.Length && areas.Count < 8192; )
		{
			int count = primary[c];
			if ( count == 0 ) break;
			var points = new List<(float, float, float)>();
			for ( int i = 0; i < count && c + 4 + i * 12 + 12 <= primary.Length; i++ )
			{
				int p = (int)(c + 4 + i * 12);
				points.Add( (Be.F32( primary, p ), Be.F32( primary, p + 4 ), Be.F32( primary, p + 8 )) );
			}
			addresses.Add( (int)(Space + c) );
			areas.Add( Area( points ) );
			corners.Add( points );
			c += 4 + count * 12;
		}

		for ( int i = 0; i < portals.Count; i++ )
			if ( groups[i] < areas.Count )
			{
				int group = groups[i];
				(portals[i].Area, portals[i].Corners, portals[i].VerticesAddress) = (areas[group], corners[group], addresses[group]);
			}
		return portals;
	}

	/// <summary>The area of a flat polygon, as a fan of triangles from its first corner.</summary>
	public static float Area( IReadOnlyList<(float X, float Y, float Z)> p )
	{
		float sum = 0;
		for ( int i = 2; i < p.Count; i++ )
		{
			float ax = p[i - 1].X - p[0].X, ay = p[i - 1].Y - p[0].Y, az = p[i - 1].Z - p[0].Z;
			float bx = p[i].X - p[i - 1].X, by = p[i].Y - p[i - 1].Y, bz = p[i].Z - p[i - 1].Z;
			float cx = ay * bz - az * by, cy = az * bx - ax * bz, cz = ax * by - ay * bx;
			sum += MathF.Sqrt( cx * cx + cy * cy + cz * cz ) * 0.5f;
		}
		return sum;
	}
}

/// <summary>
/// How much of each room's light reaches its neighbours, worked out once when the level loads as
/// the game does (lightsReset): each room's light, scaled by its size, flows out through its open
/// portals in proportion to each portal's share of the room's surface, room to room, until what
/// flows is too little (50) or it has gone twenty rooms. What arrives is scaled by the receiving
/// room's size. A room's brightness is then the sum of its neighbours' own brightness weighted by
/// how much of its light reaches them, at most full.
/// </summary>
public sealed class PdRoomSpill
{
	readonly int _rooms;
	readonly byte[] _weights;
	readonly List<(int Room, int Weight)>[] _from;

	PdRoomSpill( int rooms )
	{
		_rooms = rooms;
		_weights = new byte[rooms * rooms];
		_from = new List<(int, int)>[rooms];
	}

	public int Weight( int room, int other ) => room > 0 && room < _rooms && other >= 0 && other < _rooms ? _weights[room * _rooms + other] : 0;

	/// <summary>A room's brightness (0-255) from every room's own brightness.</summary>
	public int Regional( int room, Func<int, int> local )
	{
		if ( room <= 0 || room >= _rooms ) return local( room );
		int sum = 0;
		foreach ( var (other, weight) in _from[room] ) sum += (int)(weight / 255f * local( other ));
		return Math.Min( sum, 255 );
	}

	const float Least = 50, Rooms = 20;

	/// <summary>
	/// The most steps one room's light may take. The game has no such limit; it is here because a
	/// room box measured from a few triangles can be smaller than a portal in it, and then the
	/// light would grow instead of fading as it goes.
	/// </summary>
	public const int MostSteps = 20000;

	/// <summary>Rooms whose light ran into <see cref="MostSteps"/>.</summary>
	public int Cut { get; private set; }

	public static PdRoomSpill Build( int roomCount, IReadOnlyDictionary<int, float[]> boxes, IReadOnlyDictionary<int, (int Min, int Max)> lights, IReadOnlyList<PdPortal> portals )
	{
		var spill = new PdRoomSpill( Math.Max( roomCount, 1 ) );
		int n = spill._rooms;

		// Each room's size: the volume of its box in metres-ish (hundreds of units), plus one, at
		// most 60; and the surface of its box.
		var volume = new float[n];
		var surface = new float[n];
		for ( int r = 0; r < n; r++ )
		{
			(volume[r], surface[r]) = (1, 1);
			bool whole = boxes.TryGetValue( r, out var b );
			if ( whole )
			{
				for ( int k = 0; k < 3; k++ )
				{
					float d = b[k * 2 + 1] - b[k * 2];
					if ( d > 0 ) volume[r] *= d / 100f; else whole = false;
				}
			}
			volume[r] = Math.Min( volume[r] + 1, 60 );
			if ( whole )
			{
				float x = Math.Abs( b[1] - b[0] ), y = Math.Abs( b[3] - b[2] ), z = Math.Abs( b[5] - b[4] );
				surface[r] = 2 * (x * y + x * z + y * z);
			}
			else surface[r] = 20000000;
		}

		var byRoom = new List<int>[n];
		for ( int r = 0; r < n; r++ ) byRoom[r] = new List<int>();
		for ( int p = 0; p < portals.Count; p++ )
		{
			if ( portals[p].Room1 >= 0 && portals[p].Room1 < n ) byRoom[portals[p].Room1].Add( p );
			if ( portals[p].Room2 >= 0 && portals[p].Room2 < n ) byRoom[portals[p].Room2].Add( p );
		}

		var light = new float[n];
		int Across( int p, int room ) => portals[p].Room1 == room ? portals[p].Room2 : portals[p].Room1;

		int steps = 0;
		void Flow( int room, float amount, int depth, int cameThrough )
		{
			if ( ++steps > MostSteps ) return;
			int cameFrom = cameThrough >= 0 ? Across( cameThrough, room ) : -1;
			foreach ( int p in byRoom[room] )
			{
				if ( portals[p].Closed ) continue;
				int next = Across( p, room );
				if ( next == cameFrom || next < 0 || next >= n ) continue;
				float entered = cameThrough >= 0 ? portals[cameThrough].Area : 0;
				float flow = portals[p].Area / (surface[room] - entered) * amount;
				if ( flow > Least && depth < Rooms )
				{
					light[room] = Math.Max( light[room] - flow, 0 );
					light[next] += flow;
					Flow( next, flow, depth + 1, p );
				}
			}
		}

		for ( int i = 1; i < n; i++ )
		{
			Array.Clear( light );
			light[i] = MathF.Sqrt( volume[i] ) * 255;
			steps = 0;
			if ( byRoom[i].Count > 0 ) Flow( i, light[i], 0, -1 );
			if ( steps > MostSteps ) spill.Cut++;

			float openings = 0;
			foreach ( int p in byRoom[i] ) openings += portals[p].Area;
			float walled = (surface[i] - openings) / surface[i];

			for ( int r = 1; r < n; r++ ) light[r] *= 3 / MathF.Sqrt( volume[r] );
			light[i] = Math.Min( light[i], 255 );

			// A room that is nearly all opening lights at its own most.
			if ( walled < 0.1f ) light[i] = lights.TryGetValue( i, out var range ) ? range.Max : 255;

			for ( int j = 1; j < n; j++ )
			{
				if ( light[i] < light[j] ) light[j] = light[i];
				spill._weights[i * n + j] = (byte)Math.Clamp( (int)light[j], 0, 255 );
			}
		}

		for ( int i = 0; i < n; i++ )
		{
			spill._from[i] = new List<(int, int)>();
			for ( int j = 1; j < n; j++ ) if ( spill._weights[i * n + j] != 0 ) spill._from[i].Add( (j, spill._weights[i * n + j]) );
		}
		return spill;
	}
}
