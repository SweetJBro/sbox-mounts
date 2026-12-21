using System;
using System.Collections.Generic;
using Box = (float X0, float Y0, float X1, float Y1);

namespace PerfectDark.Formats;

/// <summary>
/// The optional camera program stored alongside each level's portal table.
/// Resolve segmented vertex addresses once, before the per-view visibility pass.
/// </summary>
public sealed class PdBackground
{
	enum Op : byte
	{
		Or = 4, CameraRange = 0x14, Reset = 0x1e, Through = 0x1f, Show = 0x20,
		Disable = 0x24, DisableRange = 0x25, ReplaceTraversal = 0x28,
		Open = 0x29, Separate = 0x2a, If = 0x5a, EndIf = 0x5c
	}

	readonly List<(Op Code, int A, int B)> _commands = new();
	public int Count => _commands.Count;

	public static PdBackground Read( byte[] primary, IReadOnlyList<PdPortal> portals )
	{
		if ( primary is null || primary.Length < 16 ) return null;
		long start = (long)Be.U32( primary, 12 ) - 0x0f000000;
		if ( start < 16 || start > primary.Length - 8 || primary[start] == 0 ) return null;
		var program = new PdBackground();
		var branches = new Stack<int>();
		int values = 0;
		for ( int at = (int)start; at <= primary.Length - 8 && program.Count < 4096; )
		{
			var op = (Op)primary[at];
			if ( op == 0 ) return branches.Count == 0 && values == 0 ? program : null;
			int length = op switch
			{
				Op.CameraRange or Op.DisableRange => 3,
				Op.Through or Op.Show or Op.Open or Op.Separate or Op.Disable => 2,
				Op.If or Op.EndIf or Op.Or or Op.Reset or Op.ReplaceTraversal => 1,
				_ => 0
			};
			if ( length == 0 || primary[at + 1] != length || at > primary.Length - length * 8 ) return null;

			int a = 0, b = 0;
			if ( op is Op.Through or Op.Open )
			{
				if ( primary[at + 8] != 0x64 ) return null;
				int address = Be.S32( primary, at + 12 );
				while ( a < portals.Count && portals[a].VerticesAddress != address ) a++;
				if ( a == portals.Count || address == 0 ) return null;
			}
			else if ( length >= 2 )
			{
				a = Be.S32( primary, at + 12 );
				if ( primary[at + 8] != 0x65 || a < 1 || a > 4096 ) return null;
				if ( length == 3 )
				{
					b = Be.S32( primary, at + 20 );
					if ( primary[at + 16] != 0x65 || b < a || b > 4096 ) return null;
				}
			}

			// Jump over inactive branches without evaluating their nested conditions.
			// Reject incomplete programs before they can suppress normal visibility.
			switch ( op )
			{
				case Op.CameraRange: case Op.Open: values++; break;
				case Op.Or:
					if ( values < 2 ) return null;
					values--;
					break;
				case Op.If:
					if ( values != 1 ) return null;
					values = 0;
					branches.Push( program.Count );
					break;
				case Op.EndIf:
					if ( branches.Count == 0 || values != 0 ) return null;
					program._commands[branches.Pop()] = (Op.If, program.Count, 0);
					break;
			}
			program._commands.Add( (op, a, b) );
			at += length * 8;
		}
		return null;
	}

	internal sealed class Rules
	{
		internal readonly HashSet<int> Disabled = new();
		internal readonly HashSet<int> Separate = new();
		internal readonly Dictionary<int, Box> Forced = new();
		internal bool Replace;
	}

	internal Rules Evaluate( int cameraRoom, PdLevel level, IReadOnlyList<PdPortal> portals,
		Func<int, Box?> outline, Func<(float X, float Y, float Z), (float Right, float Up, float Forward)> view,
		IReadOnlyDictionary<int, int> roomFlags, float far )
	{
		var rules = new Rules();
		var values = new Stack<bool>();
		Box full = (-1, -1, 1, 1), box = full;
		bool result = true;
		for ( int i = 0; i < Count; i++ )
		{
			var (code, a, b) = _commands[i];
			switch ( code )
			{
				case Op.CameraRange: values.Push( cameraRoom >= a && cameraRoom <= b ); break;
				case Op.Open: values.Push( !portals[a].IsClosed ); break;
				case Op.Or: values.Push( values.Pop() | values.Pop() ); break;
				case Op.If: if ( !values.Pop() ) i = a; break;
				case Op.Reset: box = full; result = true; break;
				case Op.Through:
					if ( portals[a].IsClosed ) break;
					if ( outline( a ) is not { } opening ) { result = false; break; }
					box = (Math.Max( box.X0, opening.X0 ), Math.Max( box.Y0, opening.Y0 ),
						Math.Min( box.X1, opening.X1 ), Math.Min( box.Y1, opening.Y1 ));
					result = box.X1 > box.X0 && box.Y1 > box.Y0;
					break;
				case Op.Show:
					if ( !result || rules.Disabled.Contains( a ) ) break;
					if ( level.RoomBoxes.TryGetValue( a, out var extent ) && !Intersects( extent, box, view, far ) ) break;
					if ( roomFlags is not null && (roomFlags.GetValueOrDefault( a ) & 0x800) != 0 ) box = full;
					PdPortalView.Expand( rules.Forced, a, box );
					break;
				case Op.Disable: rules.Disabled.Add( a ); break;
				case Op.DisableRange: for ( int r = a; r <= b; r++ ) rules.Disabled.Add( r ); break;
				case Op.Separate: rules.Separate.Add( a ); break;
				case Op.ReplaceTraversal: rules.Replace = true; break;
			}
		}
		return rules;
	}

	// Test the corners in homogeneous coordinates so rooms spanning the eye
	// plane stay visible without dividing by zero or reversing a screen edge.
	static bool Intersects( float[] bounds, Box box,
		Func<(float X, float Y, float Z), (float Right, float Up, float Forward)> view, float far )
	{
		int outside = 63;
		for ( int i = 0; i < 8; i++ )
		{
			var (x, y, z) = view( (bounds[i & 1], bounds[2 + ((i >> 1) & 1)], bounds[4 + (i >> 2)]) );
			outside &= (z <= 0 ? 1 : 0) | (z >= far ? 2 : 0)
				| (x < box.X0 * z ? 4 : 0) | (x > box.X1 * z ? 8 : 0)
				| (y < box.Y0 * z ? 16 : 0) | (y > box.Y1 * z ? 32 : 0);
			if ( outside == 0 ) return true;
		}
		return false;
	}
}
