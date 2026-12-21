using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;

namespace PerfectDark.Formats;

/// <summary>What one room added to one of the level's meshes: its vertices and its indices, from and up to.</summary>
public readonly record struct PdRoomPart( int Mesh, int FirstVertex, int EndVertex, int FirstIndex, int EndIndex );

public sealed class PdLevel
{
	/// <summary>Each room's share of <see cref="Geometry"/>, by room number, so that each can be drawn on its own.</summary>
	public Dictionary<int, List<PdRoomPart>> RoomParts = new();

	/// <summary>Sky rooms draw behind the level and have no solid surfaces.
	/// The dataDyne shaft also overlaps the playable stairwell in rooms 69 and 72.
	/// Its upper walls stop at the top landing, independently of their render vertices.</summary>
	public IEnumerable<PdVertex> CollisionTriangles( string geometry )
	{
		var shaft = geometry == "ame" && RoomParts.TryGetValue( 99, out var parts ) ? parts : null;
		// Deep Sea's exterior rock face crosses the tunnel at waypoint
		// 139. Room 9 contains scenery beyond the windows, with no floor.
		// Keep it in the render geometry, outside the tunnel's physics.
		var exterior = geometry == "pam" && RoomParts.TryGetValue( 9, out var rock ) ? rock : null;
		for ( int m = 0; m < Geometry.Meshes.Count; m++ )
		{
			var mesh = Geometry.Meshes[m];
			if ( mesh.Surface == PdSurface.NoDepth ) continue;
			var ranges = shaft?.Where( p => p.Mesh == m ).ToArray();
			var outside = exterior?.Where( p => p.Mesh == m ).ToArray();
			for ( int i = 0; i + 2 < mesh.Indices.Count; i += 3 )
			{
				if ( outside is { Length: > 0 } && outside.Any( p => i >= p.FirstIndex && i < p.EndIndex ) ) continue;
				bool trim = false;
				if ( ranges is not null )
					foreach ( var r in ranges )
						if ( i >= r.FirstIndex && i < r.EndIndex ) { trim = true; break; }
				for ( int j = 0; j < 3; j++ )
				{
					var v = mesh.Vertices[mesh.Indices[i + j]];
					if ( trim ) v.Y = Math.Min( v.Y, -1275 );
					yield return v;
				}
			}
		}
	}

	/// <summary>One room's surfaces as a model of their own, sharing the level's joints.</summary>
	public PdModel RoomModel( int room )
	{
		var model = new PdModel { Joints = Geometry.Joints };
		if ( !RoomParts.TryGetValue( room, out var parts ) ) return model;
		foreach ( var part in parts )
		{
			var from = Geometry.Meshes[part.Mesh];
			var mesh = new PdMesh
			{
				Texture = from.Texture, Embedded = from.Embedded, Translucent = from.Translucent, Surface = from.Surface,
				EnvAlpha = from.EnvAlpha, TwoSided = from.TwoSided, Point = from.Point, Toggles = from.Toggles,
				ModeS = from.ModeS, ModeT = from.ModeT,
			};
			mesh.Vertices.AddRange( from.Vertices.GetRange( part.FirstVertex, part.EndVertex - part.FirstVertex ) );
			for ( int i = part.FirstIndex; i < part.EndIndex; i++ ) mesh.Indices.Add( from.Indices[i] - part.FirstVertex );
			model.Meshes.Add( mesh );
		}
		return model;
	}

	/// <summary>The dataDyne tower's exterior rooms also contain the surrounding
	/// city. A distant building can be visible past the edge of a rooftop portal.
	/// Keep meshes touching the tower footprint, including all connecting ledges,
	/// in their original room. Never use the detached intro set for the skyline.</summary>
	public static void SeparateSkyline( int room, PdModel model, PdModel city )
	{
		if ( room < 5 || room > 20 ) return;
		const int tower = 1500;
		foreach ( var mesh in model.Meshes.ToArray() )
		{
			if ( mesh.Vertices.Count == 0 || !mesh.Vertices.All( v => v.X > tower ) && !mesh.Vertices.All( v => v.X < -tower )
				&& !mesh.Vertices.All( v => v.Z > tower ) && !mesh.Vertices.All( v => v.Z < -tower ) ) continue;
			model.Meshes.Remove( mesh );
			city.Meshes.Add( mesh );
		}
	}

	/// <summary>Give unlit corridors enough ambient light to navigate without
	/// the original game's night vision device. Only change the render copy.</summary>
	public static void IlluminatePassage( PdModel model )
	{
		foreach ( var mesh in model.Meshes )
			for ( int i = 0; i < mesh.Vertices.Count; i++ )
			{
				var v = mesh.Vertices[i];
				if ( v.Lit || v.A == 0 ) continue;
				v.R = Math.Max( v.R, (byte)48 );
				v.G = Math.Max( v.G, (byte)76 );
				v.B = Math.Max( v.B, (byte)68 );
				mesh.Vertices[i] = v;
			}
	}

	/// <summary>Every room's triangles, in level coordinates, grouped by texture.</summary>
	public PdModel Geometry = new();

	public int RoomCount;

	/// <summary>Rooms whose data would not unpack or made no sense. They are left out.</summary>
	public int FailedRooms;

	/// <summary>Each room's extent by its number: lowest and highest along x, y and z.</summary>
	public System.Collections.Generic.Dictionary<int, float[]> RoomBoxes = new();

	/// <summary>The openings between rooms, which light passes through (struct bgportal).</summary>
	public List<PdPortal> Portals = new();
	public PdBackground Background;

	/// <summary>Each room's light range by its number (struct bgroom's br_light_min and br_light_max).</summary>
	public System.Collections.Generic.Dictionary<int, (int Min, int Max)> RoomLights = new();

	/// <summary>
	/// Which room a point is in, going by the rooms' extents: the smallest one that holds it, with
	/// a little slack, since boxes of neighbouring rooms overlap. -1 if none does.
	/// </summary>
	public int RoomAt( float x, float y, float z, float slack = 0 )
	{
		int best = -1;
		float bestSize = float.MaxValue;
		foreach ( var (number, b) in RoomBoxes )
		{
			if ( x < b[0] - slack || x > b[1] + slack || y < b[2] - slack || y > b[3] + slack || z < b[4] - slack || z > b[5] + slack ) continue;
			float size = (b[1] - b[0]) * (b[3] - b[2] + 1) * (b[5] - b[4]);
			if ( size < bestSize ) (best, bestSize) = (number, size);
		}
		return best;
	}

	/// <summary>
	/// The camera's room, as the game finds it (bgFindRoomsByPos, then player.c's camera-room
	/// rule): of the rooms whose extent holds the point, or failing that those it is above, the one
	/// whose floor is nearest beneath it, else the first; rooms with openings to others first, then
	/// those without; and failing all that, the nearest room.
	/// </summary>
	public List<int> RoomsAt( float x, float y, float z, IReadOnlyList<PdPortal> portals, PdFloor floors = null )
	{
		// A shallow room (catwalk, landing or open terrace) may have a
		// bounding box lower than standing eye height. Prefer its floor
		// over an overlapping box with no ground beneath the camera.
		if ( floors is not null )
		{
			int under = floors.RoomBelow( x, y, z, RoomBoxes.Keys );
			if ( under > 0 && floors.Below( x, y, z, under ) is { Pit: false } supporting &&
				y - supporting.Y <= MaxEyeHeight && InRoom( under, x, supporting.Y, z, 2 ) &&
				portals.Any( p => p.Room1 == under || p.Room2 == under ) )
				return new List<int> { EyeRoom( under, supporting.Y, (x, y, z), portals ) };
		}

		var open = new HashSet<int>();
		foreach ( var p in portals ) { open.Add( p.Room1 ); open.Add( p.Room2 ); }

		foreach ( bool withOpenings in new[] { true, false } )
		{
			List<int> inside = new(), above = new();
			foreach ( var (number, b) in RoomBoxes )
			{
				if ( open.Contains( number ) != withOpenings ) continue;
				if ( x < b[0] || x > b[1] || z < b[4] || z > b[5] || y < b[2] ) continue;
				(y <= b[3] ? inside : above).Add( number );
			}
			// The game keeps one room for the camera: of those it is in (or else above), the one
			// whose floor is nearest beneath it, or the first (the camera-room rule in player.c).
			foreach ( var rooms in new[] { inside, above } )
			{
				if ( rooms.Count == 0 ) continue;
				int floor = floors?.RoomBelow( x, y, z, rooms ) ?? -1;
				return new List<int> { floor > 0 ? floor : rooms[0] };
			}
		}

		int nearest = -1;
		float best = float.MaxValue;
		var point = new[] { x, y, z };
		foreach ( var (number, b) in RoomBoxes )
		{
			float d = 0;
			for ( int k = 0; k < 3; k++ )
			{
				float under = b[k * 2] - point[k], over = point[k] - b[k * 2 + 1];
				float gap = System.Math.Max( 0, System.Math.Max( under, over ) );
				d += gap * gap;
			}
			if ( d < best ) (best, nearest) = (d, number);
		}
		return nearest < 0 ? new List<int>() : new List<int> { nearest };
	}

	public const float LongestStep = 500;
	const float MaxEyeHeight = 180;

	/// <summary>
	/// The camera's room as the game keeps it from one frame to the next (player.c): from the room
	/// it was in, through any openings the move from there to here passed, the rooms reached whose
	/// extent holds it; one alone is taken, else the first the point is on the right side of every
	/// opening of. Failing that, or with no room before, RoomsAt.
	/// </summary>
	public List<int> CameraRoom( int previous, (float X, float Y, float Z) from, (float X, float Y, float Z) to, IReadOnlyList<PdPortal> portals, PdFloor floors = null )
	{
		// A camera cut or respawn can change floors inside an old room's
		// tall bounds (Complex 27/32) without crossing a connecting portal.
		// Reacquire the room on jumps taller than a standing player's eye.
		float dx = to.X - from.X, dy = to.Y - from.Y, dz = to.Z - from.Z;
		if ( MathF.Abs( dy ) > MaxEyeHeight || dx * dx + dy * dy + dz * dz > LongestStep * LongestStep ) previous = -1;

		if ( previous > 0 )
		{
			var reached = new List<int> { previous };
			for ( int i = 0; i < reached.Count && reached.Count < 8; i++ )
				foreach ( var portal in portals )
				{
					int other = portal.Room1 == reached[i] ? portal.Room2 : portal.Room2 == reached[i] ? portal.Room1 : -1;
					if ( other < 0 || reached.Contains( other ) || !Crosses( portal, from, to ) ) continue;
					reached.Add( other );
				}

			var holding = reached.Where( r => InRoom( r, to.X, to.Y, to.Z ) ).ToList();
			if ( holding.Count == 1 )
			{
				// A box may extend past the room's actual floor. When the camera
				// misses a narrow portal, a neighbouring room can be the only
				// one with a supporting tile under the player.
				if ( floors is not null && floors.Below( to.X, to.Y, to.Z, holding[0] ) is null )
				{
					int under = floors.RoomBelow( to.X, to.Y, to.Z, RoomBoxes.Keys );
					if ( under > 0 && InRoom( under, to.X, to.Y, to.Z ) &&
						portals.Any( p => (p.Room1 == holding[0] && p.Room2 == under) || (p.Room2 == holding[0] && p.Room1 == under) ) )
					{
						if ( floors.Below( to.X, to.Y, to.Z, under ) is { } tile )
							under = EyeRoom( under, tile.Y, to, portals );
						return new List<int> { under };
					}
				}
				return holding;
			}
			foreach ( int room in holding )
				if ( OnRoomSide( room, to, portals ) ) return new List<int> { room };
		}
		return RoomsAt( to.X, to.Y, to.Z, portals, floors );
	}

	// On a manhole in Chicago or a sloping roof at the Villa, the tile
	// belongs to the space underneath. Follow the vertical segment from
	// just inside the tile to the eye, including openings flush with it.
	int EyeRoom( int under, float floor, (float X, float Y, float Z) eye, IReadOnlyList<PdPortal> portals )
	{
		foreach ( var portal in portals )
		{
			int other = portal.Room1 == under ? portal.Room2 : portal.Room2 == under ? portal.Room1 : -1;
			if ( other <= 0 || portal.IsClosed || !InRoom( other, eye.X, eye.Y, eye.Z ) ) continue;
			if ( portal.HasPlane && (portal.Room1 == under ? portal.Normal.Y <= 0 : portal.Normal.Y >= 0) ) continue;
			if ( Crosses( portal, (eye.X, floor - 2, eye.Z), eye ) ) return other;
		}
		return under;
	}

	/// <summary>Draw both sides of a doorway while the camera straddles its plane.
	/// Keep the tracked room unchanged and restrict the overlap to the actual opening.</summary>
	public static void IncludeDoorways( List<int> rooms, IReadOnlyList<PdPortal> portals, float x, float y, float z, bool openDeck = false )
	{
		if ( rooms.Count == 0 ) return;
		foreach ( var portal in portals )
		{
			int other = portal.Room1 == rooms[0] ? portal.Room2 : portal.Room2 == rooms[0] ? portal.Room1 : -1;
			if ( other <= 0 || rooms.Contains( other ) || portal.Corners is not { Count: >= 3 } corners ) continue;
			var n = Normal( corners );
			if ( MathF.Abs( n.Y ) > 0.7f ) continue; // Do not expose stacked floors.
			// Around the open pits and terraces the wall mesh can extend
			// outside its portal. Draw the adjacent shell across eye-level
			// openings and let the depth buffer occlude it. Never recurse.
			if ( openDeck && corners.Any( p => p.Y <= y ) && corners.Any( p => p.Y >= y ) )
			{
				rooms.Add( other );
				continue;
			}
			const float reach = 40;
			var offset = (X: n.X * reach, Y: n.Y * reach, Z: n.Z * reach);
			if ( Crosses( portal, (x - offset.X, y - offset.Y, z - offset.Z), (x + offset.X, y + offset.Y, z + offset.Z) ) )
				rooms.Add( other );
		}
	}

	/// <summary>Does the move from one point to another pass through the opening?</summary>
	static bool Crosses( PdPortal portal, (float X, float Y, float Z) a, (float X, float Y, float Z) b )
	{
		if ( portal.Corners is not { Count: >= 3 } c ) return false;
		var n = Normal( c );
		float da = n.X * (a.X - c[0].X) + n.Y * (a.Y - c[0].Y) + n.Z * (a.Z - c[0].Z);
		float db = n.X * (b.X - c[0].X) + n.Y * (b.Y - c[0].Y) + n.Z * (b.Z - c[0].Z);
		if ( (da > 0) == (db > 0) || da == db ) return false;
		float t = da / (da - db);
		float px = a.X + (b.X - a.X) * t, py = a.Y + (b.Y - a.Y) * t, pz = a.Z + (b.Z - a.Z) * t;
		// Inside the outline: on the same side of every edge, about the normal.
		int sign = 0;
		for ( int i = 0; i < c.Count; i++ )
		{
			var p = c[i]; var q = c[(i + 1) % c.Count];
			float ex = q.X - p.X, ey = q.Y - p.Y, ez = q.Z - p.Z, wx = px - p.X, wy = py - p.Y, wz = pz - p.Z;
			float side = n.X * (ey * wz - ez * wy) + n.Y * (ez * wx - ex * wz) + n.Z * (ex * wy - ey * wx);
			if ( side == 0 ) continue;
			int s = side > 0 ? 1 : -1;
			if ( sign == 0 ) sign = s; else if ( s != sign ) return false;
		}
		return true;
	}

	/// <summary>
	/// bgTestPosInRoomCheap: past the far side of one of the room's openings, the point is not in it.
	/// </summary>
	bool OnRoomSide( int room, (float X, float Y, float Z) at, IReadOnlyList<PdPortal> portals )
	{
		foreach ( var portal in portals )
		{
			if ( portal.Room1 != room && portal.Room2 != room || !portal.HasPlane ) continue;
			var n = portal.Normal;
			float v = n.X * at.X + n.Y * at.Y + n.Z * at.Z;
			if ( v < portal.Min && room != portal.Room1 ) return false;
			if ( v > portal.Max && room != portal.Room2 ) return false;
		}
		return true;
	}

	static (float X, float Y, float Z) Normal( List<(float X, float Y, float Z)> c )
	{
		// Newell's method: steady for any flat outline.
		float x = 0, y = 0, z = 0;
		for ( int i = 0; i < c.Count; i++ )
		{
			var p = c[i]; var q = c[(i + 1) % c.Count];
			x += (p.Y - q.Y) * (p.Z + q.Z); y += (p.Z - q.Z) * (p.X + q.X); z += (p.X - q.X) * (p.Y + q.Y);
		}
		float len = MathF.Sqrt( x * x + y * y + z * z );
		return len < 1e-9f ? (0, 1, 0) : (x / len, y / len, z / len);
	}

	public void PreparePortals()
	{
		// A wide opening can shift the middle of a valley room across
		// the next portal. Orient planes from the original room bounds.
		InitPortalPlanes();
		GrowRoomsToPortals();
	}

	/// <summary>Grows each room's extent to take in every corner of its openings (bgExpandRoomToPortals).</summary>
	public void GrowRoomsToPortals()
	{
		foreach ( var portal in Portals )
			foreach ( int room in new[] { portal.Room1, portal.Room2 } )
			{
				if ( !RoomBoxes.TryGetValue( room, out var b ) ) continue;
				foreach ( var (x, y, z) in portal.Corners )
				{
					b[0] = Math.Min( b[0], x ); b[1] = Math.Max( b[1], x );
					b[2] = Math.Min( b[2], y ); b[3] = Math.Max( b[3], y );
					b[4] = Math.Min( b[4], z ); b[5] = Math.Max( b[5], z );
				}
			}
	}

	/// <summary>
	/// Each opening's plane as the game sets it up. The normal is the outline's own (Newell's
	/// method), turned round; Min and Max are the corners' least and greatest distance along it
	/// (bgBuildTables). Then, as bgInitPortal does: if room 1's middle lies past Max, the rooms are
	/// swapped, and swapped back if room 2's middle lies low of the plane turned round. The plane
	/// itself is kept as first worked out. Middles are the rooms' extents' (bgReset).
	/// </summary>
	public void InitPortalPlanes()
	{
		foreach ( var p in Portals )
		{
			if ( p.Corners is not { Count: >= 3 } c ) continue;
			var n = Normal( c );
			n = (-n.X, -n.Y, -n.Z);
			float min = float.MaxValue, max = float.MinValue;
			foreach ( var v in c ) { float d = n.X * v.X + n.Y * v.Y + n.Z * v.Z; min = MathF.Min( min, d ); max = MathF.Max( max, d ); }
			int room1 = p.Room1, room2 = p.Room2;
			// Only the rooms are swapped: the plane kept is the one worked out above. The plane turned
			// round is used just to decide whether to swap them back.
			if ( Middle( room1 ) is { } m1 && n.X * m1.X + n.Y * m1.Y + n.Z * m1.Z > max )
			{
				(room1, room2) = (room2, room1);
				if ( Middle( p.Room2 ) is { } m2 && -(n.X * m2.X + n.Y * m2.Y + n.Z * m2.Z) <= -max ) (room1, room2) = (room2, room1);
			}
			(p.Room1, p.Room2, p.Normal, p.Min, p.Max, p.HasPlane) = (room1, room2, n, min, max, true);
		}
	}

	(float X, float Y, float Z)? Middle( int room )
		=> RoomBoxes.TryGetValue( room, out var b ) ? ((b[0] + b[1]) / 2, (b[2] + b[3]) / 2, (b[4] + b[5]) / 2) : null;

	/// <summary>Pads with room -1 are resolved at runtime. Only assign a
	/// room when its floor and bounds agree, especially on stacked decks.</summary>
	public int PadRoom( PdPad pad, PdFloor floor )
	{
		if ( pad.Room > 0 || floor is null ) return pad.Room;
		int room = floor.RoomBelow( pad.X, pad.Y + 8, pad.Z, RoomBoxes.Keys );
		if ( room <= 0 || !InRoom( room, pad.X, pad.Y, pad.Z, 20 ) ) return -1;
		return floor.Below( pad.X, pad.Y + 8, pad.Z, room ) is { Pit: false } tile && pad.Y - tile.Y <= 300 ? room : -1;
	}

	/// <summary>Is this point inside that room's extent?</summary>
	public bool InRoom( int room, float x, float y, float z, float slack = 0 )
		=> RoomBoxes.TryGetValue( room, out var b ) && x >= b[0] - slack && x <= b[1] + slack && y >= b[2] - slack && y <= b[3] + slack && z >= b[4] - slack && z <= b[5] + slack;
}

/// <summary>
/// Reads a level's geometry file (bgdata/bg_*.seg).
///
/// The file starts with three sizes: the primary block unpacked, the whole first section, and the
/// primary block packed. The primary block follows, packed. It holds a table of rooms, each with an
/// address and a position. Addresses live in one space based at 0x0f000000 in which the unpacked
/// primary block comes first and the rooms follow; in the file the rooms follow the packed primary
/// block instead, each packed on its own.
///
/// A room is a header, a list of blocks, vertices, colours and display lists. A leaf block names a
/// display list with its vertices (segment e) and colours (segment d); a parent block names a child
/// chain. One list of blocks is opaque, the other translucent. Vertices are relative to the room.
///
/// Format reference: port/src/preprocess/filebg.c and src/game/bg.c in fgsfdsfgs/perfect_dark.
/// </summary>
public static class PdLevelReader
{
	const uint Space = 0x0F000000;
	const int RoomRow = 0x14, BlockSize = 0x14, MaxRooms = 4096, MaxBlocks = 8192;

	public static PdLevel Read( byte[] file, Func<int, (int W, int H)> textureSize )
	{
		if ( file is null || file.Length < 12 + Rzip.HeaderSize ) throw new InvalidDataException( "level file is too small" );

		int primarySize = Be.S32( file, 0 );
		int primaryPacked = Be.S32( file, 8 );
		if ( !Rzip.Is1173( file, 12 ) ) throw new InvalidDataException( "level file does not start with a packed block" );

		byte[] primary = Rzip.Inflate( file, 12, out _ );
		if ( primary.Length < 0x18 ) throw new InvalidDataException( "level header is too small" );

		long table = (long)Be.U32( primary, 4 ) - Space;
		if ( table < 0x18 || table + RoomRow * 2 > primary.Length ) throw new InvalidDataException( "level has no room table" );

		var level = new PdLevel();
		try { level.Portals = PdPortals.Read( primary ); } catch ( IndexOutOfRangeException ) { }
		level.Background = PdBackground.Read( primary, level.Portals );
		var origin = new PdJoint { Part = -1 };
		level.Geometry.Joints.Add( origin );

		var reader = new PdModelReader.Reader { TextureSize = textureSize, Model = level.Geometry };
		reader.JointByMatrix[0] = (0, false);

		var positions = new Dictionary<int, (float X, float Y, float Z)>();

		// Row 0 is unused. The last row before a blank one only marks where the final room ends.
		for ( int n = 1; n < MaxRooms; n++ )
		{
			long row = table + (long)n * RoomRow;
			if ( row + RoomRow * 2 > primary.Length ) break;

			uint address = Be.U32( primary, (int)row );
			uint next = Be.U32( primary, (int)row + RoomRow );
			if ( address == 0 || next == 0 ) break;

			level.RoomCount++;
			positions[n] = (Be.F32( primary, (int)row + 4 ), Be.F32( primary, (int)row + 8 ), Be.F32( primary, (int)row + 12 ));
			level.RoomLights[n] = (primary[(int)row + 0x10], primary[(int)row + 0x11]);
			origin.WorldX = Be.F32( primary, (int)row + 4 );
			origin.WorldY = Be.F32( primary, (int)row + 8 );
			origin.WorldZ = Be.F32( primary, (int)row + 12 );

			long at = (long)address - Space - primarySize + primaryPacked + 12;
			try
			{
				if ( at < 12 || at + Rzip.HeaderSize > file.Length || !Rzip.Is1173( file, (int)at ) )
					throw new InvalidDataException( "room data is not where the table says" );

				reader.D = Rzip.Inflate( file, (int)at, out _ );

				var meshes = level.Geometry.Meshes;
				var had = new int[meshes.Count];
				var hadIndices = new int[meshes.Count];
				for ( int m = 0; m < had.Length; m++ ) (had[m], hadIndices[m]) = (meshes[m].Vertices.Count, meshes[m].Indices.Count);

				ReadRoom( reader, address );

				// Whatever the room added to any mesh is the room.
				float[] box = null;
				for ( int m = 0; m < meshes.Count; m++ )
				{
					for ( int v = m < had.Length ? had[m] : 0; v < meshes[m].Vertices.Count; v++ )
					{
						var p = meshes[m].Vertices[v];
						box ??= new[] { p.X, p.X, p.Y, p.Y, p.Z, p.Z };
						box[0] = Math.Min( box[0], p.X ); box[1] = Math.Max( box[1], p.X );
						box[2] = Math.Min( box[2], p.Y ); box[3] = Math.Max( box[3], p.Y );
						box[4] = Math.Min( box[4], p.Z ); box[5] = Math.Max( box[5], p.Z );
					}
				}
				if ( box is not null ) level.RoomBoxes[n] = box;

				var parts = new List<PdRoomPart>();
				for ( int m = 0; m < meshes.Count; m++ )
				{
					int v0 = m < had.Length ? had[m] : 0, i0 = m < hadIndices.Length ? hadIndices[m] : 0;
					if ( meshes[m].Indices.Count > i0 ) parts.Add( new PdRoomPart( m, v0, meshes[m].Vertices.Count, i0, meshes[m].Indices.Count ) );
				}
				level.RoomParts[n] = parts;
			}
			catch ( Exception e ) when ( e is InvalidDataException or EndOfStreamException or IndexOutOfRangeException or ArgumentOutOfRangeException or ArgumentException )
			{
				level.FailedRooms++;
			}
		}

		origin.WorldX = origin.WorldY = origin.WorldZ = 0;

		// The game's own room extents (the third section's table), grown to the rooms' openings:
		// what it uses to find rooms by position and to size them for light.
		ReadRoomExtents( file, level, positions );
		level.PreparePortals();
		return level;
	}

	static void ReadRoom( PdModelReader.Reader r, uint roomAddress )
	{
		var d = r.D;
		if ( d.Length < 0x18 ) throw new InvalidDataException( "room is too small" );

		int budget = MaxBlocks;
		WalkBlocks( r, roomAddress, Be.U32( d, 8 ), false, ref budget );
		WalkBlocks( r, roomAddress, Be.U32( d, 12 ), true, ref budget );
	}

	static int Local( byte[] d, uint roomAddress, uint address, int need )
	{
		long o = (long)address - roomAddress;
		if ( o < 0 || o + need > d.Length ) throw new InvalidDataException( "room address is outside the room" );
		return (int)o;
	}

	/// <summary>
	/// The file's second section follows the first (a u16 size, a u16 packed size, then the packed
	/// bytes); the third follows the second the same way and starts with six s16 a room, its extent
	/// from the room's position (bgReset in bg.c). Rooms without one keep their triangles' extent.
	/// </summary>
	static void ReadRoomExtents( byte[] file, PdLevel level, Dictionary<int, (float X, float Y, float Z)> positions )
	{
		try
		{
			int second = Be.S32( file, 4 ) + 0xc;
			int third = second + Be.U16( file, second + 2 ) + 4;
			if ( third + 4 + Rzip.HeaderSize > file.Length || !Rzip.Is1173( file, third + 4 ) ) return;
			var table = Rzip.Inflate( file, third + 4, out _ );
			for ( int n = 1; n <= level.RoomCount; n++ )
			{
				int o = (n - 1) * 12;
				if ( o + 12 > table.Length || !positions.TryGetValue( n, out var at ) ) break;
				level.RoomBoxes[n] = new[]
				{
					Be.S16( table, o ) + at.X, Be.S16( table, o + 6 ) + at.X,
					Be.S16( table, o + 2 ) + at.Y, Be.S16( table, o + 8 ) + at.Y,
					Be.S16( table, o + 4 ) + at.Z, Be.S16( table, o + 10 ) + at.Z,
				};
			}
		}
		catch ( InvalidDataException ) { }
		catch ( IndexOutOfRangeException ) { }
	}

	static void WalkBlocks( PdModelReader.Reader r, uint roomAddress, uint block, bool translucent, ref int budget )
	{
		var d = r.D;
		while ( block != 0 )
		{
			if ( --budget < 0 ) throw new InvalidDataException( "room block list does not end" );

			int o = Local( d, roomAddress, block, BlockSize );
			uint next = Be.U32( d, o + 4 );
			uint first = Be.U32( d, o + 8 );

			if ( d[o] == 0 )
			{
				uint vertices = Be.U32( d, o + 12 ), colours = Be.U32( d, o + 16 );
				if ( first != 0 && vertices != 0 )
				{
					int vertexBase = Local( d, roomAddress, vertices, 0 );
					int colourBase = colours != 0 ? Local( d, roomAddress, colours, 0 ) : vertexBase;
					var state = new PdModelReader.DrawState { VertexBase = vertexBase, ColourBase = colourBase, ColourTable = colourBase };
					PdModelReader.Run( r, state, Local( d, roomAddress, first, 8 ), translucent, 0 );
				}
			}
			else if ( first != 0 )
			{
				WalkBlocks( r, roomAddress, first, translucent, ref budget );
			}

			block = next;
		}
	}
}
