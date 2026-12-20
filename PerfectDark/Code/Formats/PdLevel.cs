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

	/// <summary>Every room's triangles, in level coordinates, grouped by texture.</summary>
	public PdModel Geometry = new();

	public int RoomCount;

	/// <summary>Rooms whose data would not unpack or made no sense. They are left out.</summary>
	public int FailedRooms;

	/// <summary>Each room's extent by its number: lowest and highest along x, y and z.</summary>
	public System.Collections.Generic.Dictionary<int, float[]> RoomBoxes = new();

	/// <summary>The openings between rooms, which light passes through (struct bgportal).</summary>
	public List<PdPortal> Portals = new();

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
	/// The rooms a point is in, as the game finds them (bgFindRoomsByPos): those whose extent holds
	/// it; failing that, those it is above; rooms with openings to others first, then those
	/// without; and failing all that, the nearest room.
	/// </summary>
	public List<int> RoomsAt( float x, float y, float z, IReadOnlyList<PdPortal> portals )
	{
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
			if ( inside.Count > 0 ) return inside;
			if ( above.Count > 0 ) return above;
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
		var origin = new PdJoint { Part = -1 };
		level.Geometry.Joints.Add( origin );

		var reader = new PdModelReader.Reader { TextureSize = textureSize, Model = level.Geometry };
		reader.JointByMatrix[0] = (0, false);

		// Row 0 is unused. The last row before a blank one only marks where the final room ends.
		for ( int n = 1; n < MaxRooms; n++ )
		{
			long row = table + (long)n * RoomRow;
			if ( row + RoomRow * 2 > primary.Length ) break;

			uint address = Be.U32( primary, (int)row );
			uint next = Be.U32( primary, (int)row + RoomRow );
			if ( address == 0 || next == 0 ) break;

			level.RoomCount++;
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
