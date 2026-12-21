using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

public enum PdAim { Target, Player, Character, Pad, Direction, Forward }

/// <summary>Standing, crouching, prone and modified attacks share the same target and hold-fire flags.</summary>
public readonly record struct PdAttackOrder( PdAim Aim, int Id, bool Fires, bool Turn )
{
	/// <summary>chrTryAttack selects a new burst for each firing order.
	/// Aiming without firing is held until the script releases the shot.</summary>
	public static int Shots( int flags, int roll ) => (flags & 0x20) != 0 ? 0 : (flags & 0x80) != 0 ? 1 : 2 + (roll & 3);

	// Holding fire can last indefinitely, but only while its target exists.
	// Attacks aimed at a direction or a pad have no entity to wait for.
	public static bool Finished( bool targeted, bool available, bool burstComplete ) => burstComplete || targeted && !available;

	public static PdAttackOrder Read( int op, int flags, int id )
	{
		PdAim aim = (flags & 1) != 0 ? PdAim.Player : (flags & 2) != 0 ? PdAim.Forward :
			(flags & 4) != 0 ? PdAim.Character : (flags & 8) != 0 ? PdAim.Pad :
			(flags & 16) != 0 ? PdAim.Direction : PdAim.Target;
		return new PdAttackOrder( aim, id, op != 0x0018 && (flags & 0x20) == 0, (flags & 0x40) == 0 );
	}
}

/// <summary>One row of the game's tables of how a person staggers or falls.</summary>
public readonly record struct PdHitRow( int Animation, bool Flip, int EndFrame = -1, float Speed = 0.5f, int Thud1 = -1, int Thud2 = -1 );

/// <summary>
/// How a person reacts to being shot, as the game decides it. Which part of the body was struck
/// comes from the model's own hit boxes; from that the damage is scaled, and a stagger or a fall
/// is picked from that part's table.
///
/// These rules and tables are the game's code, not data on the cartridge, so they are taken from
/// the reference: chrDamage, chrBeginArgh, chrBeginDeath and the g_InjuryAnimsHuman* and
/// g_DeathAnimsHuman* tables in src/game/chraction.c, and chrChoke and chrTickDie for sounds,
/// fgsfdsfgs/perfect_dark.
///
/// Speeds are the game's: 0.5 is the thirty frames a second the clips are made at. Rows the game
/// plays mirrored ("flip") are played as they are, since mirroring needs the skeleton's left-right
/// pairing, which is not read.
/// </summary>
public static class PdHits
{
	// Some host NPCs receive a fall event from another body in the scene.
	// Require the contact to overlap this body, allowing for one simulation step.
	public static bool LocalFall( float x, float y, float z, float radius, float height ) =>
		MathF.Abs( x ) <= radius + 8 && MathF.Abs( y ) <= radius + 8 && z >= -16 && z <= height + 8;


	public const int LeftFoot = 1, LeftShin = 2, LeftThigh = 3, RightFoot = 4, RightShin = 5, RightThigh = 6, Pelvis = 7, Head = 8,
		LeftHand = 9, LeftForearm = 10, LeftBicep = 11, RightHand = 12, RightForearm = 13, RightBicep = 14, Torso = 15, Gun = 100, Hat = 110,
		General = 200, GeneralHalf = 201;

	// For a scripted exchange, a bystander hit only counts when the gunner
	// can distinguish the other team. This applies to ordinary gunfire.
	public static bool GuardImpact( uint flags, int team, int victimTeam, bool intended )
		=> (flags & 0x40) != 0 ? (team & victimTeam) == 0 : intended;

	/// <summary>
	/// How much a player's shot is multiplied by for where it struck and the difficulty (0 the
	/// easiest): a headshot x4 x25, the torso x2, nothing for a gun or hat, and on the easiest
	/// difficulty everything twice over (g_PlayerDamageTxScale).
	/// </summary>
	public static float DamageScale( int hitPart, int difficulty, bool playerShot = true, bool shielded = false )
	{
		float scale = hitPart switch { Head => playerShot && !shielded ? 100 : 4, Torso => 2, GeneralHalf => 0.5f, Gun or Hat => 0, _ => 1 };
		return scale * (playerShot && difficulty <= 0 ? 2 : 1);
	}

	// Setup durability counts 250 points per game damage unit. The weapon
	// adapter uses ten s&box points for that same unit.
	public static float ObjectHealth( int max, int damage, int kind )
		=> max <= 0 ? 100 : Math.Max( 1, max - damage ) / (kind == PdPlacedObject.Chopper ? 6.25f : 25f);

	public static float ScriptAmount( int raw, int operation ) => raw * (operation == 1 ? -10f : 10f) / 32f;

	public static PdHitRow? SpecialFall( int kind, bool softChair, int choice ) => kind switch
	{
		1 => new PdHitRow( 0x261, false, Thud1: 149, Thud2: 175 ),
		2 => new PdHitRow( 0x262, false, Thud1: 115, Thud2: 152 ),
		3 => new PdHitRow( 0x263, false, Thud1: 115, Thud2: 152 ),
		4 => new PdHitRow( 0x267, false, Thud1: 115, Thud2: 152 ),
		5 => new PdHitRow( 0x268, false, Thud1: 83, Thud2: 99 ),
		6 => new PdHitRow( softChair ? 0x22b : 0x22c + (choice & 1), false ),
		_ => null
	};

	static readonly PdHitRow[] Lean22 = { new( 0x22, false, 20 ), new( 0x22, true, 20 ) };
	static readonly PdHitRow[] Lean1A = { new( 0x1A, false, 15 ), new( 0x1A, true, 15 ) };

	static readonly Dictionary<int, PdHitRow[]> StaggerRows = new()
	{
		[LeftFoot] = new PdHitRow[] { new( 0x14, false ), new( 0x15, true ) },
		[LeftShin] = new PdHitRow[] { new( 0x14, false ), new( 0x15, true ), new( 0xBC, false ), new( 0xBD, false ) },
		[LeftThigh] = new PdHitRow[] { new( 0x14, false ), new( 0x15, true ), new( 0x39, true, 20, 0.4f ), new( 0xBA, false ) },
		[RightFoot] = new PdHitRow[] { new( 0x15, false ), new( 0x14, true ), new( 0x236, false ) },
		[RightShin] = new PdHitRow[] { new( 0x15, false ), new( 0x14, true ), new( 0xBE, false ) },
		[RightThigh] = new PdHitRow[] { new( 0x15, false ), new( 0x14, true ), new( 0x39, false, 20, 0.4f ), new( 0xBF, false ) },
		[Pelvis] = new PdHitRow[] { Lean22[0], Lean22[1], Lean1A[0], Lean1A[1], new( 0x23, false, 10, 0.25f ), new( 0x23, true, 10, 0.25f ), new( 0xDA, false ), new( 0xF4, false ) },
		[Head] = new PdHitRow[] { Lean22[0], Lean22[1], Lean1A[0], Lean1A[1], new( 0xF8, false ), new( 0xFB, false ), new( 0x101, false ), new( 0x113, false ) },
		[LeftHand] = new PdHitRow[] { new( 0x12, false ), new( 0x13, true ), new( 0xB8, false ) },
		[LeftForearm] = new PdHitRow[] { new( 0x10, false ), new( 0x11, true ), new( 0xB4, false ), new( 0x21B, false ) },
		[LeftBicep] = new PdHitRow[] { new( 0x0E, false ), new( 0x0F, true ), Lean22[0], new( 0xB0, false ), new( 0xB1, false ), new( 0x21C, false ), new( 0xB5, false ) },
		[RightHand] = new PdHitRow[] { new( 0x13, false ), new( 0x12, true ), new( 0xB9, false ) },
		[RightForearm] = new PdHitRow[] { new( 0x11, false ), new( 0x10, true ) },
		[RightBicep] = new PdHitRow[] { new( 0x0F, false ), new( 0x0E, true ), Lean22[1], new( 0x190, false ), new( 0xB2, false ), new( 0xB3, false ), new( 0xB6, false ), new( 0xB7, false ) },
		[Torso] = new PdHitRow[] { Lean22[0], Lean22[1], Lean1A[0], Lean1A[1], new( 0x114, true ), new( 0x130, false ) },
		[Gun] = new PdHitRow[] { Lean22[0], Lean22[1], Lean1A[0], Lean1A[1] },
	};

	static PdHitRow[] Both( params PdHitRow[] rows )
	{
		var all = new List<PdHitRow>();
		foreach ( var r in rows ) { all.Add( r ); all.Add( r with { Flip = !r.Flip } ); }
		return all.ToArray();
	}

	static readonly PdHitRow F1A = new( 0x1A, false, -1, 0.5f, 55, 39 ), F1C = new( 0x1C, false, -1, 0.5f, 29 ), F20 = new( 0x20, false, -1, 0.5f, 26 ),
		F21 = new( 0x21, false, -1, 0.5f, 97, 64 ), F22 = new( 0x22, false, -1, 0.5f, 94, 66 ), F23 = new( 0x23, false, -1, 0.5f, 31 ),
		F24 = new( 0x24, false, -1, 0.5f, 36 ), F25 = new( 0x25, false, -1, 0.5f, 28 );

	static readonly Dictionary<int, PdHitRow[]> FallRows = new()
	{
		[LeftFoot] = new[] { F20 },
		[LeftShin] = new[] { F20 },
		[LeftThigh] = new PdHitRow[] { F20, new( 0x39, true ), new( 0x92, true, -1, 0.4f, 42, 103 ), new( 0x258, true, -1, 0.5f, 43, 100 ) },
		[RightFoot] = new[] { F20 with { Flip = true } },
		[RightShin] = new[] { F20 with { Flip = true } },
		[RightThigh] = new PdHitRow[] { F20 with { Flip = true }, new( 0x39, false ), new( 0x92, false, -1, 0.4f, 42, 103 ), new( 0x258, false, -1, 0.5f, 43, 100 ) },
		[Pelvis] = Both( F1A, F1C, F21, F23, F24, F25, new( 0x90, false, -1, 0.6f, 157, 234 ), new( 0x91, false, -1, 0.6f, 75, 265 ), new( 0x250, false, -1, 0.5f, 65, 105 ) ),
		[Head] = Both( F1A, F1C, F20, F21, F22, F23, F24, F25, new( 0x38, false ), new( 0x251, false, -1, 0.5f, 132, 201 ), new( 0x252, false, -1, 0.5f, 83, 150 ), new( 0x256, false, -1, 0.5f, 63 ) ),
		[LeftHand] = new[] { F20 },
		[LeftForearm] = new[] { F20 },
		[LeftBicep] = new PdHitRow[] { F20, new( 0x8F, true, -1, 0.45f, 52 ) },
		[RightHand] = new[] { F20 with { Flip = true } },
		[RightForearm] = new[] { F20 with { Flip = true } },
		[RightBicep] = new PdHitRow[] { F20 with { Flip = true }, new( 0x8F, false, -1, 0.45f, 52 ) },
		[Torso] = Both( F1A, F1C, F20, F21, F22, F23, F24, F25, new( 0x24E, false, -1, 0.4f, 60 ), new( 0x24F, false, -1, 0.5f, 49, 80 ), new( 0x253, false, -1, 0.5f, 22 ), new( 0x254, false, -1, 0.5f, 52, 75 ) ),
		[Gun] = Both( F1A, F1C, F21, F22, F23, F24, F25 ),
	};

	public static PdHitRow[] Staggers( int hitPart ) => StaggerRows.TryGetValue( hitPart, out var rows ) ? rows : StaggerRows[Torso];
	public static PdHitRow[] Falls( int hitPart ) => FallRows.TryGetValue( hitPart, out var rows ) ? rows : FallRows[Torso];

	/// <summary>
	/// Which way a person falls. Shot from behind (135 to 225 degrees round from where they face),
	/// two times in five they fall forward (roll is a number 0 to 4); otherwise a row of the part's
	/// table (pick is any number, taken modulo the rows).
	/// </summary>
	public static PdHitRow ChooseFall( int hitPart, float angleFromFront, int roll, int pick = 0 )
	{
		float a = angleFromFront % (MathF.PI * 2);
		if ( a < 0 ) a += MathF.PI * 2;
		if ( a > 2.3561945f && a < 3.9269908f && roll < 2 )
			return hitPart is LeftBicep or RightBicep ? new PdHitRow( 0x5B, hitPart == LeftBicep, -1, 0.6f, 27 ) : new PdHitRow( 0x255, pick % 2 == 1, -1, 0.5f, 25 );

		var rows = Falls( hitPart );
		return rows[(pick % rows.Length + rows.Length) % rows.Length];
	}

	/// <summary>A stagger for a part (pick taken modulo the rows). A hand holding a gun staggers as its forearm would.</summary>
	public static PdHitRow ChooseStagger( int hitPart, int pick )
	{
		if ( hitPart == LeftHand ) hitPart = LeftForearm;
		if ( hitPart == RightHand ) hitPart = RightForearm;
		var rows = Staggers( hitPart );
		return rows[(pick % rows.Length + rows.Length) % rows.Length];
	}

	/// <summary>The sound of a bullet striking a body (SFX_HIT_CHR), as the game names sounds.</summary>
	public const int StruckSound = 0x8076;

	/// <summary>Sounds a person struck in the head may make instead of a cry, one time in eight.</summary>
	public static readonly int[] Gurgles = { 0x34E, 0x5B1, 0x5B2 };
}

/// <summary>
/// The game hands out cries of pain and the thuds of bodies landing in turn, from one count shared
/// by everyone, rather than at random (chrChoke, chrTickDie).
/// </summary>
public sealed class PdPainTurns
{
	int _man, _woman, _thud;

	public int Next( bool male ) => male ? 0x86 + _man++ % 25 : 0x0D + _woman++ % 3;

	public int Thud() => 0x808D + _thud++ % 11;

	/// <summary>The second thud a fall makes is always this one.</summary>
	public const int SecondThud = 0x808E;
}
