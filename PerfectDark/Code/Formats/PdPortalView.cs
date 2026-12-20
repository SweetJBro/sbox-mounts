using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>
/// Which rooms the camera can see, as the game decides what to draw: from the room the camera is
/// in, through each opening that shows on screen, with the view narrowed to that opening's
/// outline for whatever lies past it. A room under or inside another is not drawn unless an
/// opening shows it.
/// </summary>
public static class PdPortalView
{
	/// <summary>The most openings looked through in one go, so a level with a great many cannot stall a frame.</summary>
	public const int MostSteps = 20000;

	/// <param name="project">Where a point in the level's axes lands on screen, -1 to 1 each way, or that it is behind the camera.</param>
	public static HashSet<int> Visible( IReadOnlyList<PdPortal> portals, IEnumerable<int> cameraRooms, Func<(float X, float Y, float Z), (bool Behind, float X, float Y)> project )
	{
		var byRoom = new Dictionary<int, List<int>>();
		for ( int p = 0; p < portals.Count; p++ )
		{
			Add( byRoom, portals[p].Room1, p );
			Add( byRoom, portals[p].Room2, p );
		}

		// Each opening's outline on screen, worked out once: null when wholly behind.
		var outline = new (float X0, float Y0, float X1, float Y1)?[portals.Count];
		var done = new bool[portals.Count];
		(float, float, float, float)? Outline( int p )
		{
			if ( done[p] ) return outline[p];
			done[p] = true;
			int behind = 0;
			float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
			foreach ( var corner in portals[p].Corners )
			{
				var (back, x, y) = project( corner );
				if ( back ) { behind++; continue; }
				x0 = Math.Min( x0, x ); y0 = Math.Min( y0, y ); x1 = Math.Max( x1, x ); y1 = Math.Max( y1, y );
			}
			if ( portals[p].Corners.Count == 0 || behind == portals[p].Corners.Count ) return outline[p] = null;
			// Partly behind the camera: it could be anywhere on screen.
			if ( behind > 0 ) return outline[p] = (float.MinValue, float.MinValue, float.MaxValue, float.MaxValue);
			return outline[p] = (x0, y0, x1, y1);
		}

		var seen = new HashSet<int>();
		var reached = new Dictionary<int, (float X0, float Y0, float X1, float Y1)>();
		var stack = new Stack<(int Room, (float X0, float Y0, float X1, float Y1) View, int Through)>();
		foreach ( int room in cameraRooms )
		{
			seen.Add( room );
			stack.Push( (room, (-1, -1, 1, 1), -1) );
		}

		int steps = 0;
		while ( stack.Count > 0 && steps < MostSteps )
		{
			var (room, view, through) = stack.Pop();
			if ( !byRoom.TryGetValue( room, out var mine ) ) continue;
			foreach ( int p in mine )
			{
				if ( p == through || ++steps > MostSteps ) continue;
				if ( Outline( p ) is not { } o ) continue;
				var narrowed = (Math.Max( view.X0, o.Item1 ), Math.Max( view.Y0, o.Item2 ), Math.Min( view.X1, o.Item3 ), Math.Min( view.Y1, o.Item4 ));
				if ( narrowed.Item1 > narrowed.Item3 || narrowed.Item2 > narrowed.Item4 ) continue;
				int next = portals[p].Room1 == room ? portals[p].Room2 : portals[p].Room1;
				seen.Add( next );

				// Look on past it only for a part of the screen not already looked through there.
				if ( reached.TryGetValue( next, out var had ) && had.X0 <= narrowed.Item1 && had.Y0 <= narrowed.Item2 && had.X1 >= narrowed.Item3 && had.Y1 >= narrowed.Item4 ) continue;
				reached[next] = reached.TryGetValue( next, out had )
					? (Math.Min( had.X0, narrowed.Item1 ), Math.Min( had.Y0, narrowed.Item2 ), Math.Max( had.X1, narrowed.Item3 ), Math.Max( had.Y1, narrowed.Item4 ))
					: narrowed;
				stack.Push( (next, narrowed, p) );
			}
		}
		return seen;
	}

	static void Add( Dictionary<int, List<int>> byRoom, int room, int portal )
	{
		if ( !byRoom.TryGetValue( room, out var list ) ) byRoom[room] = list = new List<int>();
		list.Add( portal );
	}
}
