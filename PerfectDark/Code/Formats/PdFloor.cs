using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>
/// The floors of a level, from its collision tiles (the bg_*_tilesZ file), for settling placed
/// objects as the game does: the highest floor-flagged tile at or below a point, straight down
/// (cdFindClosestVertical and cd00026a04 in src/lib/collision.c). Objects already placed are
/// floors too: one dropped where another stands lands on its top (objFindByPos, propobj.c).
/// Coordinates are the game's: Y up.
///
/// The tiles file: a u32 room count, a u32 offset per room and one past the last, then each
/// room's tiles (struct geo and its kinds in src/include/types.h; tilesreset.c walks them).
/// </summary>
public sealed class PdFloor
{
	/// <summary>A floor's height, and whether it is the top of an object rather than the level's own floor.</summary>
	public readonly record struct Ground( float Y, bool OnObject )
	{
		/// <summary>The floor tile's colour, four bits a channel (0x0rgb), for shading what stands there; white if none.</summary>
		public int Colour { get; init; }
		// GEOFLAG_DIE. The movement code checks the last 20 cm, except
		// on ladders. A bridge can have a death tile far below it.
		public bool Pit { get; init; }
		public bool LethalAt( float feet, bool onLadder ) => Pit && !onLadder && feet - 20 < Y;
	}

	const int IntTile = 0, FloatTile = 1, Block = 2, Cylinder = 3;
	const int FloorFlags = 0x0001 | 0x0002;     // GEOFLAG_FLOOR1 | GEOFLAG_FLOOR2
	const float Cell = 512;

	// A ladder can be two adjoining triangles, a sloped quad or a player-only ledge.
	// Keep their geometry separate from walkable floors.
	public sealed record Face( int Room, float[] X, float[] Y, float[] Z, int Flags = 0 )
	{
		public float Bottom => System.Linq.Enumerable.Min( Y );

		// The collision mesh describes some boarding ladders as one steep
		// stair plane in addition to the individual treads. Keep the plane
		// walkable and provide a climb volume for the player controller.
		public bool SteepSteps
		{
			get
			{
				if ( (Flags & 0x2000) == 0 || Y.Length != 4 || Top - Bottom < 180 ) return false;
				float dx = 0, dz = 0;
				int high = 0;
				for ( int i = 0; i < 4; i++ )
				{
					bool upper = Top - Y[i] < 4;
					if ( upper ) high++;
					else if ( Y[i] - Bottom >= 4 ) return false;
					dx += upper ? X[i] : -X[i];
					dz += upper ? Z[i] : -Z[i];
				}
				float run = MathF.Sqrt( dx * dx + dz * dz ) * 0.5f;
				return high == 2 && run > 10 && Top - Bottom > 1.6f * run;
			}
		}
		// A low vertical boundary has a post (two vertices at the
		// same X/Z). Exclude sloping stair planes and ladder volumes.
		public bool IsRail
		{
			get
			{
				if ( Flags is not (4 or 0x1c) || Top - Bottom is < 60 or > 135 ) return false;
				for ( int i = 0; i < X.Length; i++ )
					for ( int j = 0; j < i; j++ )
						if ( X[i] == X[j] && Z[i] == Z[j] && MathF.Abs( Y[i] - Y[j] ) >= 60 ) return true;
				return false;
			}
		}

		public float Top => System.Linq.Enumerable.Max( Y );
		public float MinX => System.Linq.Enumerable.Min( X );
		public float MaxX => System.Linq.Enumerable.Max( X );
	}

	public bool HasPits { get; private set; }
	public List<Face> Climbs { get; } = new();
	public List<Face> Barriers { get; } = new();

	sealed class Tile
	{
		public float[] X, Y, Z;
		public float MinX, MaxX, MinZ, MaxZ, MinY;
		public int Room, Colour;
		public float Slope;
		public bool Pit;
	}

	readonly List<Tile> _tiles = new();
	readonly Dictionary<(int, int), List<Tile>> _cells = new();
	readonly List<(float X0, float X1, float Z0, float Z1, float Top, float Bottom)> _tops = new();

	/// <summary>The floor tiles of a level's tiles file, from every room.</summary>
	public static PdFloor FromTiles( byte[] file )
	{
		var floor = new PdFloor();
		if ( file is null || file.Length < 8 ) return floor;
		uint rooms = Be.U32( file, 0 );
		if ( rooms > 10000 || 4 + (rooms + 1) * 4 > file.Length ) return floor;
		for ( int room = 0; room < rooms; room++ )
		{
			int at = (int)Be.U32( file, 4 + room * 4 ), end = Math.Min( (int)Be.U32( file, 8 + room * 4 ), file.Length );
			floor.ReadRoom( file, room, at, end );
		}
		return floor;
	}

	void ReadRoom( byte[] file, int room, int at, int end )
	{
		while ( at >= 0 && at + 4 <= end )
		{
			int type = file[at], count = file[at + 1], flags = Be.U16( file, at + 2 );
			int size = type switch { IntTile => 0x0e + count * 6, FloatTile => 0x10 + count * 12, Block => 0x4c, Cylinder => 0x18, _ => -1 };
			if ( size < 0 || at + size > end ) break;

			if ( (flags & (FloorFlags | 0x8044)) != 0 && count >= 3 && type is IntTile or FloatTile )
			{
				var tile = new Tile { X = new float[count], Y = new float[count], Z = new float[count], Room = room, Pit = (flags & 0x4000) != 0, Colour = Be.U16( file, at + 0x0c ) };
				for ( int k = 0; k < count; k++ )
				{
					if ( type == IntTile )
						(tile.X[k], tile.Y[k], tile.Z[k]) = (Be.S16( file, at + 0x0e + k * 6 ), Be.S16( file, at + 0x10 + k * 6 ), Be.S16( file, at + 0x12 + k * 6 ));
					else
						(tile.X[k], tile.Y[k], tile.Z[k]) = (Float( file, at + 0x10 + k * 12 ), Float( file, at + 0x14 + k * 12 ), Float( file, at + 0x18 + k * 12 ));
				}
				if ( (flags & FloorFlags) != 0 )
				{
					HasPits |= tile.Pit;
					if ( count == 3 && (flags & 0xe044) == 0x2000 ) tile.Slope = GroundAngle( tile );
					Add( tile );
				}
				if ( (flags & 0xa044) != 0 )
				{
					var face = new Face( room, tile.X, tile.Y, tile.Z, flags );
					if ( (flags & 4) != 0 ) Barriers.Add( face );
					if ( (flags & 0x8040) != 0 && face.Top - face.Bottom >= 10 || face.SteepSteps ) Climbs.Add( face );
				}
			}
			at += size;
		}
	}

	static float Float( byte[] d, int at ) => BitConverter.Int32BitsToSingle( Be.S32( d, at ) );

	void Add( Tile tile )
	{
		(tile.MinX, tile.MaxX, tile.MinZ, tile.MaxZ, tile.MinY) = (float.MaxValue, float.MinValue, float.MaxValue, float.MinValue, float.MaxValue);
		for ( int k = 0; k < tile.X.Length; k++ )
		{
			tile.MinX = MathF.Min( tile.MinX, tile.X[k] ); tile.MaxX = MathF.Max( tile.MaxX, tile.X[k] );
			tile.MinZ = MathF.Min( tile.MinZ, tile.Z[k] ); tile.MaxZ = MathF.Max( tile.MaxZ, tile.Z[k] );
			tile.MinY = MathF.Min( tile.MinY, tile.Y[k] );
		}
		_tiles.Add( tile );
		int x0 = Index( tile.MinX ), x1 = Index( tile.MaxX ), z0 = Index( tile.MinZ ), z1 = Index( tile.MaxZ );
		if ( (long)(x1 - x0 + 1) * (z1 - z0 + 1) > 4096 ) return;
		for ( int x = x0; x <= x1; x++ )
			for ( int z = z0; z <= z1; z++ )
			{
				if ( !_cells.TryGetValue( (x, z), out var list ) ) _cells[(x, z)] = list = new List<Tile>();
				list.Add( tile );
			}
	}

	/// <summary>The top of an object already placed, over its extent seen from above.</summary>
	public void AddTop( float x0, float x1, float z0, float z1, float top, float bottom = float.MinValue ) => _tops.Add( (x0, x1, z0, z1, top, bottom) );

	/// <summary>An object as placed (its axes and position, as PdPlacement gives them) with its model's box.</summary>
	public void AddPlaced( float[] m, float[] box )
	{
		if ( m is null || box is null ) return;
		float x0 = float.MaxValue, x1 = float.MinValue, z0 = float.MaxValue, z1 = float.MinValue, top = float.MinValue, bottom = float.MaxValue;
		for ( int c = 0; c < 8; c++ )
		{
			float u = box[c & 1], v = box[2 + ((c >> 1) & 1)], w = box[4 + ((c >> 2) & 1)];
			float x = m[0] * u + m[3] * v + m[6] * w + m[9], y = m[1] * u + m[4] * v + m[7] * w + m[10], z = m[2] * u + m[5] * v + m[8] * w + m[11];
			(x0, x1, z0, z1, top) = (MathF.Min( x0, x ), MathF.Max( x1, x ), MathF.Min( z0, z ), MathF.Max( z1, z ), MathF.Max( top, y ));
			bottom = MathF.Min( bottom, y );
		}
		AddTop( x0, x1, z0, z1, top, bottom );
	}

	/// <summary>Setup pads are typically above a character's feet. Starting
	/// the entire collider there can put the head through the next deck.
	/// Keep large drops, pits and air spawns at the authored height.</summary>
	public float? StandingY( float x, float y, float z, int room )
		=> Below( x, y + 4, z, room ) is { Pit: false } ground && y - ground.Y <= 300 ? ground.Y : null;

	/// <summary>
	/// The highest floor at or below the point, straight down, in the room given if any; null if
	/// there is none. Given the height of an object being dropped there, an object already standing
	/// on that floor is its floor if it reaches above the floor and starts below the new object's
	/// top, as func0f06a730 decides; without one, only objects whose tops are at or below the point count.
	/// </summary>
	public Ground? Below( float x, float y, float z, int room = -1, float? height = null )
	{
		float? top = null;
		if ( height is null )
			foreach ( var t in _tops )
				if ( x >= t.X0 && x <= t.X1 && z >= t.Z0 && z <= t.Z1 && t.Top <= y && (top is null || t.Top > top) ) top = t.Top;

		Tile best = null;
		float bestY = 0;
		if ( _cells.TryGetValue( (Index( x ), Index( z )), out var list ) )
			foreach ( var tile in list )
			{
				if ( room >= 0 && tile.Room != room ) continue;
				if ( x < tile.MinX || x > tile.MaxX || z < tile.MinZ || z > tile.MaxZ || y < tile.MinY ) continue;
				if ( !Inside( tile, x, z ) || HeightAt( tile, x, z ) is not float h || h > y ) continue;
				if ( best is null || h > bestY ) (best, bestY) = (tile, h);
			}

		if ( height is float reach && best is not null )
			foreach ( var t in _tops )
				if ( x >= t.X0 && x <= t.X1 && z >= t.Z0 && z <= t.Z1 && t.Top > bestY && t.Bottom < bestY + reach && (top is null || t.Top > top) ) top = t.Top;

		// On an object the floor colour is still the floor's beneath it (the game reads it first).
		int colour = best?.Colour ?? 0x0fff;
		if ( top is float t2 && (best is null || t2 > bestY) ) return new Ground( t2, true ) { Colour = colour };
		return best is null ? null : new Ground( bestY, false ) { Colour = colour, Pit = best.Pit };
	}

	/// <summary>
	/// The room of the highest floor at or below the point, straight down, among the rooms given;
	/// -1 if none of them has a floor there (cdFindFloorRoomAtPos).
	/// </summary>
	public int RoomBelow( float x, float y, float z, ICollection<int> rooms )
	{
		int found = -1;
		float bestY = 0;
		if ( _cells.TryGetValue( (Index( x ), Index( z )), out var list ) )
			foreach ( var tile in list )
			{
				if ( !rooms.Contains( tile.Room ) ) continue;
				if ( x < tile.MinX || x > tile.MaxX || z < tile.MinZ || z > tile.MaxZ || y < tile.MinY ) continue;
				if ( !Inside( tile, x, z ) || HeightAt( tile, x, z ) is not float h || h > y ) continue;
				if ( found < 0 || h > bestY ) (found, bestY) = (tile.Room, h);
			}
		return found;
	}

	// Steep terrain, including the bank out of the Crash Site tunnels,
	// is explicitly marked as traversable floor. Ignore near-vertical
	// scenery, walls, pits and dedicated climb volumes.
	static float GroundAngle( Tile t )
	{
		float ax = t.X[1] - t.X[0], ay = t.Y[1] - t.Y[0], az = t.Z[1] - t.Z[0];
		float bx = t.X[2] - t.X[0], by = t.Y[2] - t.Y[0], bz = t.Z[2] - t.Z[0];
		float x = ay * bz - az * by, y = az * bx - ax * bz, z = ax * by - ay * bx;
		float degrees = MathF.Atan2( MathF.Sqrt( x * x + z * z ), MathF.Abs( y ) ) * (180 / MathF.PI);
		return degrees is >= 45 and <= 65 ? degrees + 1 : 0;
	}

	/// <summary>Walking angle needed by floor triangles within a footstep of the player's hull.</summary>
	public float SlopeAt( float x, float y, float z, float radius )
	{
		float angle = 0;
		for ( int i = Index( x - radius ); i <= Index( x + radius ); i++ )
			for ( int j = Index( z - radius ); j <= Index( z + radius ); j++ )
			{
				if ( !_cells.TryGetValue( (i, j), out var tiles ) ) continue;
				foreach ( var t in tiles )
				{
					if ( t.Slope <= angle || x < t.MinX - radius || x > t.MaxX + radius || z < t.MinZ - radius || z > t.MaxZ + radius ) continue;
					if ( Inside( t, x, z ) && HeightAt( t, x, z ) is float height && MathF.Abs( height - y ) <= radius + 20 )
						angle = t.Slope;
					// A capsule reaches the slope before its centre crosses the
					// edge. Compare with the closest point on each edge in 3D.
					for ( int a = 0; a < 3 && t.Slope > angle; a++ )
					{
						int b = (a + 1) % 3;
						float dx = t.X[b] - t.X[a], dz = t.Z[b] - t.Z[a];
						float length = dx * dx + dz * dz;
						if ( length <= 0 ) continue;
						float u = Math.Clamp( ((x - t.X[a]) * dx + (z - t.Z[a]) * dz) / length, 0, 1 );
						float sx = t.X[a] + u * dx - x, sz = t.Z[a] + u * dz - z;
						if ( sx * sx + sz * sz > radius * radius ) continue;
						if ( MathF.Abs( t.Y[a] + u * (t.Y[b] - t.Y[a]) - y ) <= radius + 20 ) angle = t.Slope;
					}
				}
			}
		return angle;
	}

	static int Index( float v ) => (int)MathF.Floor( v / Cell );

	/// <summary>cdIs2dPointInIntTile: on the same side of every edge, seen from above.</summary>
	static bool Inside( Tile t, float x, float z )
	{
		int side = -1, n = t.X.Length;
		for ( int i = 0; i < n; i++ )
		{
			int next = (i + 1) % n;
			float value = (t.Z[next] - t.Z[i]) * (x - t.X[i]) - (t.X[next] - t.X[i]) * (z - t.Z[i]);
			if ( value == 0 ) continue;
			if ( side < 0 ) side = value > 0 ? 1 : 0;
			else if ( (side == 1 && value < 0) || (side == 0 && value > 0) ) return false;
		}
		return side >= 0;
	}

	/// <summary>The tile's height over (x, z): the fan triangle from its first corner that holds the point.</summary>
	static float? HeightAt( Tile t, float x, float z )
	{
		float? any = null;
		for ( int k = 1; k + 1 < t.X.Length; k++ )
		{
			float ax = t.X[0], az = t.Z[0], bx = t.X[k], bz = t.Z[k], cx = t.X[k + 1], cz = t.Z[k + 1];
			float d = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
			if ( MathF.Abs( d ) < 1e-6f ) continue;
			float u = ((bz - cz) * (x - cx) + (cx - bx) * (z - cz)) / d;
			float v = ((cz - az) * (x - cx) + (ax - cx) * (z - cz)) / d;
			float w = 1 - u - v;
			// Interpolate relative to one corner so a level deck stays
			// exactly at its authored height, even at large coordinates.
			float baseY = t.Y[k + 1];
			float h = baseY + u * (t.Y[0] - baseY) + v * (t.Y[k] - baseY);
			const float Edge = -1e-4f;
			if ( u >= Edge && v >= Edge && w >= Edge ) return h;
			any ??= h;
		}
		return any;
	}
}
