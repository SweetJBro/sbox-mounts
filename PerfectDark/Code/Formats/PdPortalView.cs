using System;
using System.Collections.Generic;
using System.Linq;
using Box = (float X0, float Y0, float X1, float Y1);

namespace PerfectDark.Formats;

/// <summary>
/// Which rooms the camera can see, and through which part of the screen, as the game decides what
/// to draw (bgTickPortals and the walk it makes, bgConsumeSnakeItem): from the room the camera is
/// in, out through each opening that shows on screen and that the camera is on this room's side
/// of, with the view narrowed to that opening's outline for whatever lies past it. Each room keeps
/// the box of screen it was seen through (bgSetRoomOnscreen), and only that part of it is drawn.
/// </summary>
public static class PdPortalView
{
	/// <summary>Half-width and half-height at unit depth, for projecting portals and clipping their rooms.</summary>
	public static (float X, float Y) Tangents( float degrees, bool vertical, float aspect )
	{
		float t = MathF.Tan( degrees * MathF.PI / 360 );
		return vertical ? (t * aspect, t) : (t, t / aspect);
	}

	/// <summary>Camera tracks in the ROM store vertical angles.</summary>
	public static float CameraFov( float verticalDegrees, bool vertical, float aspect ) =>
		vertical ? verticalDegrees : MathF.Atan( Tangents( verticalDegrees, true, aspect ).X ) * 360 / MathF.PI;

	/// <summary>The most openings looked through in one go, so a level with a great many cannot stall a frame.</summary>
	public const int MostSteps = 20000;

	/// <summary>How near in front of the camera an opening's outline is cut off.</summary>
	const float Near = 0.01f;

	/// <summary>The rooms seen, and for each the part of the screen (-1 to 1 each way, up positive) it is seen through.</summary>
	public sealed class Sight
	{
		public HashSet<int> Rooms = new();
		public HashSet<int> Standby = new();
		public Dictionary<int, (float X0, float Y0, float X1, float Y1)> Boxes = new();
	}

	/// <param name="camera">Where the camera is, in the level's axes.</param>
	/// <param name="backdrop">The stage's always-drawn room, or -1.</param>
	/// <param name="view">A point in the level's axes in the camera's own: right and up scaled so that
	/// right / forward and up / forward run -1 to 1 across the screen, and forward.</param>
	public static Sight Visible( IReadOnlyList<PdPortal> portals, IEnumerable<int> cameraRooms, (float X, float Y, float Z) camera, Func<(float X, float Y, float Z), (float Right, float Up, float Forward)> view, int backdrop = -1, IReadOnlyDictionary<int, int> roomFlags = null, PdLevel level = null, float far = float.MaxValue )
	{
		var byRoom = new Dictionary<int, List<int>>();
		for ( int p = 0; p < portals.Count; p++ )
		{
			Add( byRoom, portals[p].Room1, p );
			Add( byRoom, portals[p].Room2, p );
		}

		// A room is looked out of again from the second step on only so many times: as many as the
		// most openings any room has (bgAddToSnake and the limit bgBuildTables keeps).
		int most = 1;
		foreach ( var list in byRoom.Values ) most = Math.Max( most, list.Count );

		// Each opening's outline on screen, worked out once: null when wholly behind or too thin.
		var outline = new (float X0, float Y0, float X1, float Y1)?[portals.Count];
		var done = new bool[portals.Count];
		(float, float, float, float)? Outline( int p )
		{
			if ( done[p] ) return outline[p];
			done[p] = true;
			return outline[p] = Bounds( portals[p].Corners, view );
		}

		// Which side of each opening's plane the camera is on: 1 low, 0 high, 2 within (bgConsumeSnakeItem).
		int Side( PdPortal portal )
		{
			if ( !portal.HasPlane ) return 2;
			float v = portal.Normal.X * camera.X + portal.Normal.Y * camera.Y + portal.Normal.Z * camera.Z;
			return v < portal.Min ? 1 : v > portal.Max ? 0 : 2;
		}

		var rules = level?.Background?.Evaluate( cameraRooms.FirstOrDefault(), level, portals, Outline, view, roomFlags, far );
		var sight = new Sight();
		var stack = new Stack<(int Room, (float X0, float Y0, float X1, float Y1) View, int Through, int Depth)>();
		var times = new Dictionary<int, int>();
		foreach ( int room in cameraRooms )
		{
			if ( rules is not null && (rules.Replace || rules.Disabled.Contains( room )) ) continue;
			sight.Rooms.Add( room );
			sight.Boxes[room] = (-1, -1, 1, 1);
			stack.Push( (room, (-1, -1, 1, 1), -1, 1) );
		}

		// Some stages have a backdrop room (a skyline, a moon, a planet) the game draws every frame,
		// whatever the openings, and uncut (the always-drawn room in bgRenderScene).
		if ( backdrop > 0 )
		{
			sight.Rooms.Add( backdrop );
			sight.Boxes[backdrop] = (-1, -1, 1, 1);
		}

		int steps = 0;
		while ( stack.Count > 0 && steps < MostSteps )
		{
			var (room, view2, through, depth) = stack.Pop();
			if ( !byRoom.TryGetValue( room, out var mine ) ) continue;
			foreach ( int p in mine )
			{
				if ( p == through || ++steps > MostSteps ) continue;
				var portal = portals[p];
				// SKIP (8) excludes standby loading, not visibility. Only a closed
				// portal blocks the view, unless FORCEOPEN has been set.
				if ( portal.IsClosed ) continue;

				// Looking out of room 1 needs the camera not past the plane's high side; out of room 2, not past its low side.
				int side = Side( portal );
				int next;
				if ( portal.Room1 == room ) { if ( side == 0 ) continue; next = portal.Room2; }
				else { if ( side == 1 ) continue; next = portal.Room1; }

				if ( rules?.Disabled.Contains( next ) == true ) continue;
				var opening = (portal.ScriptFlags & 2) != 0 ? view2 : Outline( p );
				if ( opening is not { } o ) continue;
				var narrowed = (Math.Max( view2.X0, o.Item1 ), Math.Max( view2.Y0, o.Item2 ), Math.Min( view2.X1, o.Item3 ), Math.Min( view2.Y1, o.Item4 ));
				if ( !(narrowed.Item1 < narrowed.Item3) || !(narrowed.Item2 < narrowed.Item4) ) continue;

				// bgSetRoomOnscreen can replace the box before it passes to bgAddToQueue.
				if ( roomFlags is not null && (roomFlags.GetValueOrDefault( next ) & 0x800) != 0 )
					narrowed = (-1, -1, 1, 1);
				sight.Rooms.Add( next );
				// A scripted separate queue entry must be traversed even if the
				// combined box already encloses this opening between two others.
				if ( !Expand( sight.Boxes, next, narrowed ) && rules?.Separate.Contains( next ) != true ) continue;

				if ( depth >= 1 )
				{
					int t = times.GetValueOrDefault( next ) + 1;
					times[next] = t;
					if ( t > most ) continue;
				}
				stack.Push( (next, narrowed, p, depth + 1) );
			}
		}
		// Forced rooms draw in the requested rectangle but do not seed
		// traversal, nor should they suppress an independently visible route.
		if ( rules is not null )
			foreach ( var (room, box) in rules.Forced )
			{
				sight.Rooms.Add( room );
				Expand( sight.Boxes, room, box );
			}
		// Prepare neighbours even behind a closed door. A SKIP opening
		// (common on the dataDyne exterior) never requests standby work.
		foreach ( var portal in portals )
		{
			if ( (portal.ScriptFlags & 8) != 0 ) continue;
			bool first = sight.Rooms.Contains( portal.Room1 );
			if ( first == sight.Rooms.Contains( portal.Room2 ) ) continue;
			sight.Standby.Add( first ? portal.Room2 : portal.Room1 );
		}
		return sight;
	}

	internal static bool Expand( Dictionary<int, Box> boxes, int room, Box next )
	{
		if ( boxes.TryGetValue( room, out var b ) )
		{
			if ( b.X0 <= next.X0 && b.Y0 <= next.Y0 && b.X1 >= next.X1 && b.Y1 >= next.Y1 ) return false;
			next = (Math.Min( b.X0, next.X0 ), Math.Min( b.Y0, next.Y0 ), Math.Max( b.X1, next.X1 ), Math.Max( b.Y1, next.Y1 ));
		}
		boxes[room] = next;
		return true;
	}

	/// <summary>
	/// An outline's box on screen. Corners behind the camera are cut away at a plane just in front
	/// of it, so that an opening running back past the camera reaches the screen's edge only on the
	/// side it really reaches over (portalConvertCoordinates). Null when nothing is in front.
	/// </summary>
	static (float, float, float, float)? Bounds( List<(float X, float Y, float Z)> corners, Func<(float X, float Y, float Z), (float Right, float Up, float Forward)> view )
	{
		if ( corners is not { Count: > 0 } ) return null;
		var points = new List<(float R, float U, float F)>( corners.Count );
		foreach ( var c in corners ) points.Add( view( c ) );

		float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
		bool any = false;
		void Take( float r, float u, float f )
		{
			float x = r / f, y = u / f;
			x0 = Math.Min( x0, x ); y0 = Math.Min( y0, y ); x1 = Math.Max( x1, x ); y1 = Math.Max( y1, y );
			any = true;
		}
		for ( int i = 0; i < points.Count; i++ )
		{
			var a = points[i];
			var b = points[(i + 1) % points.Count];
			bool aIn = a.F >= Near, bIn = b.F >= Near;
			if ( aIn ) Take( a.R, a.U, a.F );
			if ( aIn != bIn )
			{
				float t = (Near - a.F) / (b.F - a.F);
				Take( a.R + (b.R - a.R) * t, a.U + (b.U - a.U) * t, Near );
			}
		}
		if ( !any ) return null;
		// The game widens the box by half a pixel each way (bgGetPortalScreenBbox), so an opening seen
		// edge-on still shows a sliver; about half a pixel of a 240-line screen here.
		const float Pad = 1f / 240, Edge = 1000;
		return (Math.Clamp( x0 - Pad, -Edge, Edge ), Math.Clamp( y0 - Pad, -Edge, Edge ), Math.Clamp( x1 + Pad, -Edge, Edge ), Math.Clamp( y1 + Pad, -Edge, Edge ));
	}

	/// <summary>
	/// A screen box as four planes through the camera, each as its normal in the camera's own axes
	/// (forward, left, up): a point is inside the box when it is on the positive side of all four.
	/// Tested against the point itself rather than its place on screen, a room is cut along the
	/// very lines the opening's edges make, whatever shape or field of view the picture has.
	/// </summary>
	public static (float F, float L, float U)[] Planes( (float X0, float Y0, float X1, float Y1) box, float tanX, float tanY ) => new[]
	{
		(-box.X0 * tanX, -1f, 0f),     // right of the left edge
		(box.X1 * tanX, 1f, 0f),       // left of the right edge
		(-box.Y0 * tanY, 0f, 1f),      // above the bottom edge
		(box.Y1 * tanY, 0f, -1f),      // below the top edge
	};

	static void Add( Dictionary<int, List<int>> byRoom, int room, int portal )
	{
		if ( !byRoom.TryGetValue( room, out var list ) ) byRoom[room] = list = new List<int>();
		list.Add( portal );
	}
}
