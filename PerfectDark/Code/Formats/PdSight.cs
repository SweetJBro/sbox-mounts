using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>
/// How loud a gun is (struct noisesettings, invitems.c): the radius it is heard over grows by a
/// step with each shot fired, up to the most, and fades back toward the least when not firing.
/// </summary>
public readonly record struct PdNoise( float Least, float Most, float Step, float FallBase, float FallRest )
{
	/// <summary>invnoisesettings_silent, the game's own for a gun with none.</summary>
	public static readonly PdNoise Silent = new( 0, 0, 0, 1, 6 );

	/// <summary>bgunDecreaseNoiseRadius for one hand, over the given number of 60ths of a second.</summary>
	public float Tick( float radius, bool firing, float ticks )
	{
		if ( firing ) radius = Math.Min( radius + Step, Most );
		float fall = ticks * Step / (FallBase * 60);
		float rest = (radius - Least) * ticks / (FallRest * 60);
		radius -= Math.Max( fall, rest );
		return Math.Max( radius, Least );
	}

	/// <summary>chrsCheckForNoise: whether a guard with this hearing hears a radius at this distance.</summary>
	public static bool Heard( float radius, float hearing, float distance )
		=> (distance == 0 ? 2 : radius * 100 * hearing * 1.075f / distance) > 1;
}

/// <summary>The game's angles between characters and what they face (chraction.c).</summary>
public static class PdSight
{
	// Aim inside the present hull, including after a character crouches or
	// goes under a low lintel. Compact robots have no humanoid head bone.
	public static float AimHeight( float height, bool eyes )
		=> Math.Min( eyes ? 60 : 50, height * (eyes ? 0.85f : 0.7f) );

	/// <summary>How safe the guard feels given injuries, nearby backup and the player's weapon.</summary>
	public static int Safety( bool hurt, int weapon, int backup )
	{
		int threat = weapon switch
		{
			>= 2 and <= 9 or 27 => 0,
			>= 10 and <= 19 or 21 => 1,
			20 or 22 or 23 or 24 or 25 => 2,
			_ => -1
		};
		int score = 6 - (hurt ? 2 : 0) - threat - Math.Max( 0, 2 - backup );
		return backup > 0 ? Math.Max( 3, score ) : score;
	}

	public const float Tau = 3.141092641f * 2;

	/// <summary>A 256th of a turn, as chrIsInTargetsFovX counts angles.</summary>
	const float Step = 0.024539785459638f;

	/// <summary>
	/// chrGetAngleToPos: how far round from the way it faces something at (fromX, fromZ) has to
	/// turn to face (toX, toZ), 0 to tau. Facing is the angle whose sine is x and cosine z.
	/// </summary>
	public static float Turn( float fromX, float fromZ, float facing, float toX, float toZ )
	{
		float to = MathF.Atan2( toX - fromX, toZ - fromZ );
		float turn = to - facing;
		if ( to < facing ) turn += Tau;
		return turn;
	}

	/// <summary>chrIsInTargetsFovX's test: an angle within this many 256ths of a turn either side.</summary>
	public static bool Within( float angle, int sixteenths256 )
		=> (angle < sixteenths256 * Step && angle < MathF.PI) || (angle > Tau - sixteenths256 * Step && angle > MathF.PI);

	/// <summary>chrGetVerticalAngleToTarget: the angle up or down from one to the other, 0 to tau.</summary>
	public static float Rise( float dx, float dy, float dz )
	{
		float a = MathF.Atan2( dy, MathF.Sqrt( dx * dx + dz * dz ) );
		return a < 0 ? a + Tau : a;
	}

	/// <summary>Whether a character sees another hurt or killed from this far (under 2000 units, chraction.c).</summary>
	public static bool InWitnessRange( float dx, float dy, float dz ) => dx * dx + dy * dy + dz * dz < 4000000;

	/// <summary>A character as the search for an enemy sees it: its number, team bits and place in the game's axes (y up).</summary>
	public readonly record struct Someone( int Number, int Team, float X, float Y, float Z, bool Alive, bool Hidden );

	/// <summary>
	/// Whether a character counts as stopped (chrIsStopped): standing, or on patrol, and not in the
	/// middle of an attack, a scripted animation, or a trip somewhere.
	/// </summary>
	public static bool Stopped( bool attacking, bool moving, bool patrolling, bool playing )
		=> !attacking && !playing && (patrolling || !moving);

	/// <summary>The team bit of onlookers, who are no one's enemy.</summary>
	public const int NonCombat = 0x80;

	/// <summary>Same-floor searches use centimetres, with two special values in the setup byte.</summary>
	public static int ScanRange( int value ) => value switch { 0 => 1500, 255 => 9999, _ => value * 40 };

	/// <summary>
	/// The nearest living character on no team of mine, nearer than range, that is not hidden and
	/// not an onlooker (aiDetectEnemy, aiDetectEnemyOnSameFloor). With a height, only those within
	/// it up or down count; with a sight test, only those it passes. -1 when there is none.
	/// </summary>
	public static int NearestEnemy( Someone me, IEnumerable<Someone> all, float range, float? height, Func<Someone, bool> seen, int verticalAngle = 0 )
	{
		int best = -1;
		float nearest = float.MaxValue;
		foreach ( var other in all )
		{
			if ( other.Number == me.Number || !other.Alive || other.Hidden || other.Team == NonCombat || (other.Team & me.Team) != 0 ) continue;
			if ( height is { } h && Math.Abs( me.Y - other.Y ) >= h ) continue;
			float dx = other.X - me.X, dy = other.Y - me.Y, dz = other.Z - me.Z;
			float d = MathF.Sqrt( dx * dx + dy * dy + dz * dz );
			if ( d >= range || d >= nearest || d == 0 ) continue;
			if ( verticalAngle != 0 && !Within( Rise( dx, dy, dz ), verticalAngle ) ) continue;
			if ( seen is not null && !seen( other ) ) continue;
			nearest = d;
			best = other.Number;
		}
		return best;
	}
}

/// <summary>What the player picks up by walking to it, and from how near (objTestForPickup, propobj.c).</summary>
public static class PdPickup
{
	public const int Key = 0x04, AmmoCrate = 0x07, Weapon = 0x08, Hat = 0x11, MultiAmmoCrate = 0x14, Shield = 0x15, EscalatorStep = 0x3b;
	const uint Collect = 0x00040000, NeverCollect = 0x00100000;

	/// <summary>Whether a placed object of this kind with these flags can be picked up at all.</summary>
	public static bool Collectable( int kind, uint flags )
	{
		bool usually = kind is Key or AmmoCrate or Weapon or MultiAmmoCrate or Shield or EscalatorStep;
		return usually ? (flags & NeverCollect) == 0 : (flags & Collect) != 0;
	}

	/// <summary>Within 100 units across and 200 up or down, in game units.</summary>
	public static bool InReach( float dx, float dy, float dz ) => dx * dx + dz * dz <= 100 * 100 && dy >= -200 && dy <= 200;
}

/// <summary>Keys and the doors they open (doorIsUnlocked, propobj.c; invHasKeyFlags, inv.c).</summary>
public static class PdKeys
{
	const uint LockedFront = 0x08000000, LockedBack = 0x10000000;

	/// <summary>A key's flags, the word after the common object fields (struct keyobj).</summary>
	public static uint ReadKeyFlags( byte[] file, int at ) => at + 0x60 <= file.Length ? Be.U32( file, at + 0x5c ) : 0;

	/// <summary>Whether a door asking for these key flags opens for someone holding those, standing on that side of it.</summary>
	public static bool Unlocked( uint doorKeys, uint heldKeys, bool inFront, uint flags2 )
	{
		if ( doorKeys == 0 || (doorKeys & heldKeys) == doorKeys ) return true;
		bool back = (flags2 & LockedBack) != 0, front = (flags2 & LockedFront) != 0;
		return inFront ? back && !front : !back && front;
	}

	/// <summary>posIsInFrontOfDoor: on the side of the door's pad its normal (up x look) points to, the other way if flipped.</summary>
	public static bool InFront( float x, float y, float z, PdPad pad, bool flip )
	{
		float nx = pad.UpY * pad.LookZ - pad.LookY * pad.UpZ;
		float ny = pad.UpZ * pad.LookX - pad.LookZ * pad.UpX;
		float nz = pad.UpX * pad.LookY - pad.LookX * pad.UpY;
		float side = (x - pad.X) * nx + (y - pad.Y) * ny + (z - pad.Z) * nz;
		if ( flip ) side = -side;
		return side >= 0;
	}

}

/// <summary>Ten samples per second per actor. A script can retarget more than once per tick.</summary>
public sealed class PdRangeHistory
{
	sealed class Track
	{
		public readonly Queue<(int Tick, (float X, float Y, float Z) At)> History = new();
		public (float X, float Y, float Z) Latest;
		public int Tick;
	}
	readonly Dictionary<int, Track> _tracks = new();

	public void Add( int actor, int tick, (float X, float Y, float Z) point )
	{
		if ( !_tracks.TryGetValue( actor, out var track ) ) _tracks[actor] = track = new();
		track.Latest = point;
		track.Tick = tick;
		track.History.Enqueue( (tick, point) );
		while ( track.History.Peek().Tick < tick - 60 ) track.History.Dequeue();
	}

	static float Distance( (float X, float Y, float Z) a, (float X, float Y, float Z) b )
	{
		float x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
		return MathF.Sqrt( x * x + y * y + z * z );
	}

	public float? Change( int actor, int target )
	{
		if ( !_tracks.TryGetValue( actor, out var a ) || !_tracks.TryGetValue( target, out var b ) ||
			a.Tick != b.Tick || a.History.Count < 2 || b.History.Count < 2 ) return null;
		int common = Math.Max( a.History.Peek().Tick, b.History.Peek().Tick );
		var earlierA = a.History.Peek().At;
		foreach ( var sample in a.History ) if ( sample.Tick >= common ) { earlierA = sample.At; break; }
		var earlierB = b.History.Peek().At;
		foreach ( var sample in b.History ) if ( sample.Tick >= common ) { earlierB = sample.At; break; }
		return Distance( a.Latest, b.Latest ) - Distance( earlierA, earlierB );
	}
}
