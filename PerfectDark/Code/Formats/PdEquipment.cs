using System.Collections.Generic;

namespace PerfectDark.Formats;

public static class PdEquipment
{
	/// <summary>Player-relative tracker coordinates, normalised to its rim.</summary>
	public static (float X, float Y) Bearing( float forward, float right )
	{
		float radius = System.MathF.Max( 640, System.MathF.Sqrt( forward * forward + right * right ) );
		return (right / radius, -forward / radius);
	}

	// The three mission bugs use the same reserve. Tracer and comms
	// versions are normally granted by the script after the intro.
	public static (int Ammo, int Model) Attachment( int weapon ) => weapon switch
	{
		32 => (14, 0x113), 33 => (13, 0x114), 34 => (12, 0x115),
		53 => (32, 0x116), 61 or 62 => (24, 0x12), 63 => (24, 0x1b1),
		_ => (-1, -1)
	};

	// The level's mineobj records start with timer240 == 1. They check
	// the player directly, without registering as newly thrown charges.
	public static bool TriggersMine( int weapon, float distanceCm ) => weapon == 33 && distanceCm < 250;

	// funcdef_throw.activatetime60 for the two mines with a fuse. The
	// timed fuse starts on release, even if the mine is still in the air.
	public static bool Detonate( int weapon, int ticks, bool near, bool remote ) => weapon switch
	{
		32 => ticks >= 240,
		33 => ticks >= 240 && near,
		34 => remote,
		_ => false
	};

	public static bool Spent( HashSet<(int Player, int Kind)> received, int player, int kind, int reserve, int threshold )
	{
		if ( reserve > 0 ) received.Add( (player, kind) );
		if ( kind is 11 or 12 or 14 or 24 or 32 && !received.Contains( (player, kind) ) ) return false;
		return reserve < threshold;
	}

	public static int NextDevice( IEnumerable<int> kit, int current )
	{
		int next = -1;
		foreach ( int item in kit )
			if ( item is 45 or 46 or 47 or 48 or 49 or 55 && item > current && (next < 0 || item < next) ) next = item;
		return next;
	}

	public static float FlightHeight( string stage, float cm )
		=> System.Math.Clamp( cm, stage is "g5building" or "citraining" ? 30 : 80, 160 );

	public static uint Disguise( int weapon, bool rescue ) => weapon is 64 or 65 ? (rescue ? 0x81000u : 0x80000u) : 0u;

	// A terminal script waits for Use, then checks the tool in the player's
	// hand, often repeatedly until the task completes. Bind once per Use site.
	public static IEnumerable<(int Tag, int Tool)> Terminals( IEnumerable<PdCommand> script )
	{
		int tag = -1;
		foreach ( var c in script )
		{
			if ( c.Number == 0x63 ) tag = c.Args[1];
			if ( c.Number != 0x60 || tag < 0 || c.Args[1] is not (54 or 57 or 58 or 59 or 77) ) continue;
			yield return (tag, c.Args[1]);
			tag = -1;
		}
	}

	// Ten slot markers in a multiplayer setup are indices into the match's
	// weapon set. Use a mixed set of the mount's supported weapons by default.
	static readonly int[] MatchGuns = { 2, 10, 17, 19, 11, 8, 14, 15, 21, 16 };
	public static int WeaponSlot( int number, bool multiplayer )
		=> multiplayer && number is >= 240 and <= 249 ? MatchGuns[number - 240] : number;

	public static Dictionary<int, int> Crate( byte[] file, int offset, int type )
	{
		var quantities = new Dictionary<int, int>();
		if ( offset < 0 || offset > file.Length - 0x60 ) return quantities;
		if ( type == PdPickup.AmmoCrate )
		{
			int kind = Be.S32( file, offset + 0x5c );
			if ( kind is >= 1 and <= 32 ) quantities[kind] = kind switch
			{
				1 or 2 or 3 or 4 => 10, 5 or 10 => 5, 15 => 200,
				17 => 4, 19 => 16, 20 => 1200, _ => 1,
			};
		}
		if ( type == PdPickup.MultiAmmoCrate && offset <= file.Length - 168 )
			for ( int slot = 1; slot <= 19; slot++ )
			{
				int at = offset + 0x5c + (slot - 1) * 4;
				int qty = Be.U16( file, at + 2 );
				if ( qty > 0 && Be.U16( file, at ) != 0xffff ) quantities[slot] = qty;
			}
		return quantities;
	}
}
