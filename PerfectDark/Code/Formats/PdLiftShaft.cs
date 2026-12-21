using System;
using System.Collections.Generic;
using System.Linq;

namespace PerfectDark.Formats;

/// <summary>The Area 51 control lift shares a three-storey shaft across four
/// setups. Each provides its own doors and the car only serves some floors.
/// The room display list supplies the frame, the tiles supply the well.</summary>
public static class PdLiftShaft
{
	public static void Complete( PdLevel level, PdFloor floor, IEnumerable<PdPad> doors )
	{
		const int room = 81;
		if ( !level.RoomParts.TryGetValue( room, out var parts ) ) return;
		var walls = floor.Barriers.Where( w => w.Room == room && w.Y.Length == 4 && w.Top - w.Bottom > 1800 ).ToList();
		if ( walls.Count != 3 ) return;
		var sides = new PdMesh { Texture = 0x120, TwoSided = true };
		var closed = new PdMesh { Texture = 0x130, TwoSided = true };
		foreach ( var w in walls )
		{
			for ( int i = 0; i < 4; i++ )
				Vertex( sides, w.X[i], w.Y[i], w.Z[i], (w.X[i] + w.Z[i]) / 150f, -w.Y[i] / 150f, 108 );
			Quad( sides );
		}

		float left = walls.Min( w => w.MinX ), right = walls.Max( w => w.MaxX );
		float back = walls.Min( w => w.Z.Min() ), front = walls.Max( w => w.Z.Max() );
		foreach ( float height in new[] { walls[0].Bottom - 1, walls[0].Top + 1 } )
		{
			Vertex( sides, left, height, back, 0, 0, 88 );
			Vertex( sides, left, height, front, 0, 2, 88 );
			Vertex( sides, right, height, front, 2, 2, 88 );
			Vertex( sides, right, height, back, 2, 0, 88 );
			Quad( sides );
		}

		// The doors are paired, each pad is on its own half. Match the
		// portal at the landing, then recess only unused panels to the jamb.
		var leaves = doors.ToArray();
		foreach ( var portal in level.Portals )
		{
			if ( portal.Room1 != room && portal.Room2 != room || portal.Corners is not { Count: 4 } c ) continue;
			float x0 = c.Min( v => v.X ), x1 = c.Max( v => v.X ), y0 = c.Min( v => v.Y ), y1 = c.Max( v => v.Y );
			if ( x1 <= x0 || y1 <= y0 || leaves.Any( p => p.X >= x0 && p.X <= x1 && p.Y >= y0 && p.Y <= y1 &&
				Math.Abs( p.Z - c[0].Z ) <= 10 ) ) continue;
			foreach ( var v in c )
				Vertex( closed, v.X, v.Y, front, (v.X - x0) / (x1 - x0), (y1 - v.Y) / (y1 - y0), 156 );
			Quad( closed );
		}

		foreach ( var mesh in new[] { sides, closed } )
		{
			if ( mesh.Indices.Count == 0 ) continue;
			parts.Add( new PdRoomPart( level.Geometry.Meshes.Count, 0, mesh.Vertices.Count, 0, mesh.Indices.Count ) );
			level.Geometry.Meshes.Add( mesh );
		}
	}

	static void Vertex( PdMesh mesh, float x, float y, float z, float u, float v, byte shade )
		=> mesh.Vertices.Add( new PdVertex { X = x, Y = y, Z = z, U = u, V = v, R = shade, G = shade, B = shade, A = 255 } );

	static void Quad( PdMesh mesh )
	{
		int i = mesh.Vertices.Count - 4;
		mesh.Indices.AddRange( new[] { i, i + 1, i + 2, i, i + 2, i + 3 } );
	}
}
