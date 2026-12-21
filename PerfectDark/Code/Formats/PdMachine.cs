using System;
using System.Collections.Generic;
using System.IO;

namespace PerfectDark.Formats;

/// <summary>What became of a command handed to the world.</summary>
public enum PdOutcome
{
	/// <summary>The world does not know this command. It is passed over and counted.</summary>
	NotHandled,

	/// <summary>Done; carry on with the next command.</summary>
	Done,

	/// <summary>A question whose answer is yes, or an attempt that worked: go to the command's label.</summary>
	True,

	/// <summary>A question whose answer is no, or an attempt that failed: carry on.</summary>
	False,

	/// <summary>Done, and nothing more this tick.</summary>
	Yield,
}

/// <summary>
/// Everything a script does that reaches outside the machine: asking about and acting on
/// characters, objects, doors, sound, the player. The machine itself only keeps the scripts'
/// own state.
/// </summary>
public interface IPdWorld
{
	PdOutcome Do( PdMachine machine, PdActor self, in PdCommand command );
}

/// <summary>
/// Whatever runs a script: a character, or one of the level's own unseen runners. Holds the
/// state scripts keep per runner.
/// </summary>
public sealed class PdActor
{
	/// <summary>The number scripts know it by.</summary>
	public int Number;

	/// <summary>The script it is running (-1 for none) and how far into it, in bytes.</summary>
	public int Script = -1, Offset;
	internal PdScript Instructions;

	/// <summary>Scripts to go to on "return", when shot, when aimed at, in the dark, and when the player dies. -1 for none.</summary>
	public int ReturnScript = -1, ShotScript = -1, AimedAtScript = -1, DarkScript = -1, PlayerDeadScript = -1, PunchDodgeScript = -1;

	/// <summary>Its script reached its end or could not be read. It stays so until given another.</summary>
	public bool Ended;

	/// <summary>One of the level's own runners, not a character.</summary>
	public bool Unseen;

	public bool IsPlayer;

	/// <summary>The device this player has switched on. A script can test either
	/// player's scanner independently without transferring their inventory.</summary>
	public int ActiveDevice = -1;
	public bool Subdued;
	public bool Respawning, SecondPlayer;
	public const uint CloakFlag = 0x20000000;
	public bool Cloaked => (HiddenFlags & CloakFlag) != 0 || IsPlayer && ActiveDevice == 49;

	/// <summary>The cloak is one of the flags queried by the character's scripts.
	/// The final operand requests the sound when the cloak switches.</summary>
	public int SetCloak( bool cloaked, bool audible )
	{
		bool wasCloaked = Cloaked;
		HiddenFlags = cloaked ? HiddenFlags | CloakFlag : HiddenFlags & ~CloakFlag;
		return !audible ? 0 : cloaked ? 0x5b : wasCloaked ? 0x5c : 0;
	}
	public int SearchRoom = -1;

	// The pad selects the entry effect. The script moves the actors with
	// chr_move_to_pad while the view is white, then sends 0 to fade back.
	public int TeleportPad { get; private set; }
	float _teleportTime;
	bool _entering;
	public void SetTeleport( int pad, float now )
	{
		_entering = pad != 0;
		if ( _entering ) TeleportPad = pad;
		_teleportTime = now;
	}

	public float TeleportAlpha( float now )
	{
		if ( TeleportPad == 0 ) return 0;
		float fade = Math.Clamp( (now - _teleportTime) * 4, 0, 1 );
		return _entering ? fade : 1 - fade;
	}

	public bool TeleportWhite( float now ) => _entering && TeleportAlpha( now ) >= 1;

	// chr_add_health subtracts from accumulated damage. It can put health
	// well above the base value, even before chr_set_max_damage is called.
	// Include the extra capacity in the engine maximum to avoid clamping.
	float _extraHealth;
	public (float Maximum, float Health) ChangeHealth( float maximum, float health, int value, bool add )
	{
		float damage = Math.Max( 0, maximum - health );
		float next = add ? maximum + value : Math.Max( 1, value ) + _extraHealth;
		if ( add ) _extraHealth += value;
		return (next, Math.Max( 1, next - damage ));
	}

	// The engine includes armour in MaxHealth. The script sees damage
	// relative to the underlying maximum, which can still be negative.
	public bool HasArmour( float maximum, float health ) => health > maximum - _extraHealth;

	public Func<(float Maximum, float Health, bool GunDropped, int Animation)> ShotState;
	internal bool CanRunShotList()
	{
		if ( Shield > 0 ) return false;
		if ( ShotState is null ) return true;
		var state = ShotState();
		// Leave the reaction pending while entering, holding or leaving
		// the prone sniping pose. A lost gun also triggers a reaction.
		return state.Animation is not (>= 0x269 and <= 0x26b)
			&& (state.GunDropped || !HasArmour( state.Maximum, state.Health ));
	}

	// Script values use tenths. A permanent shield retains one full unit
	// so the leader can enter the low-shield script without being killed.
	float _shield;
	public float Shield
	{
		get => _shield;
		set => _shield = Math.Max( (HiddenFlags & 0x10000000u) != 0 ? 10 : 0, value );
	}

	public float Absorb( float damage )
	{
		if ( (ChrFlags & 0x10u) != 0 ) return 0;
		if ( damage <= 0 || Shield <= 0 ) return damage;
		Shield -= damage;
		ChrFlags |= 0x02000000u;
		// The hit belongs to the shield even if the damage exceeds it.
		return 0;
	}

	public int Rand, Morale, Alertness, Team, Squadron;
	public int Action, Orders;

	// CHRCFLAG_KILLCOUNTABLE marks the personnel or enemies counted by
	// if_kill_count_gt. This counter is independent of player kill credit.
	public bool CountsAsCasualty => (ChrFlags & 0x00100000) != 0;

	/// <summary>Walking against an ally marked CHRCFLAG_PUSHABLE moves them at half the player's speed.</summary>
	public float PushStep( float travel ) => (ChrFlags & 0x01000000) != 0 && !Subdued && travel > 0 ? travel * 0.5f : 0;


	/// <summary>How often it has been shot, and whether that has happened since a script last asked.</summary>
	public int TimesShot;
	public bool JustInjured, ShotPending, DarkPending;

	/// <summary>The patrol route it has been given, by id. -1 for none.</summary>
	public int Route = -1;

	/// <summary>Three sets of flags scripts set and test by bit, and a fourth the game calls hidden.</summary>
	public uint Flags0, Flags1, HiddenFlags;
	uint _chrFlags;
	public Action<bool> VisibilityChanged;
	public Action<int, int> Renumbered;
	public uint ChrFlags
	{
		get => _chrFlags;
		set
		{
			const uint hidden = 0x400;
			uint changed = _chrFlags ^ value;
			_chrFlags = value;
			if ( (changed & hidden) != 0 ) VisibilityChanged?.Invoke( (value & hidden) == 0 );
		}
	}

	/// <summary>Counted in ticks of a sixtieth of a second while running.</summary>
	public float Timer;
	public bool TimerRunning;

	/// <summary>A pad, a character and a target it has been told to remember: scripts name them "preset" and "target". -1 for none.</summary>
	public int PadPreset = -1, PersonPreset = -1, Target = -1;
	public const uint EverOnScreen = 0x8;
	public PdActor Clone { get; private set; }

	/// <summary>The reinforcement belongs to its source, independently of
	/// subsequent preset, target and character number changes.</summary>
	public void LinkClone( PdActor clone, int spawnFlags )
	{
		Clone = clone;
		(clone.Flags0, clone.Flags1, clone.PadPreset) = (Flags0, Flags1, PadPreset);
		(clone.Team, clone.Squadron) = (Team, Squadron);
		if ( (spawnFlags & 0x1000) != 0 ) clone.ChrFlags |= 0x400;
	}

	/// <summary>The idle animation its setup gives it (packedchr's naturalanim).</summary>
	public int NaturalAnim, VerticalAngle, TeamScanDistance;

	/// <summary>Settings scripts give a character that only the world acts on (how far it sees, how well it shoots), by command number.</summary>
	public Dictionary<int, int> Settings = new();

	float _shotProgress;

	/// <summary>Campaign guards accumulate accuracy between bursts, even when
	/// switching weapons. Only rounds with an unobstructed line count.</summary>
	public bool AimAtPlayer( int weapon, bool automatic, float distanceCm, float angleDegrees, int difficulty, bool coop )
	{
		var limit = distanceCm switch
		{
			> 1600 => 1.074627f, > 800 => 2.155689f, > 400 => 4.285714f, > 200 => 8.571428f, _ => 14.4f
		};
		if ( MathF.Abs( angleDegrees ) >= limit ) return false;
		if ( (HiddenFlags & 0x8000) == 0 )
		{
			Settings.TryGetValue( 0x009A, out int value );
			int rating = unchecked((sbyte)value);
			float taper = weapon switch { 4 or 5 => 600, 21 or 22 => 1200, _ => 300 };
			float step = 0.16f * taper / Math.Max( taper, distanceCm );
			step *= rating > 0 ? 1 + rating * 0.1f : Math.Max( 0, 100 + rating ) * 0.01f;
			step *= coop ? difficulty switch { 0 => 0.6f, 1 => 0.75f, _ => 1.5f }
				: difficulty switch { 0 => 0.6f, 1 => 0.8f, 2 => 1.175f, _ => 1.1f };
			if ( !automatic ) step *= 2;
			if ( weapon == 19 ) step *= 2;
			_shotProgress += step;
			if ( _shotProgress < 1 ) return false;
		}
		_shotProgress = 0;
		return true;
	}

	/// <summary>Whatever the world wants to keep with it.</summary>
	public object Tag;
}

/// <summary>
/// Runs level scripts. Sixty times a second each runner carries on from where it stopped until a
/// command yields. The machine does the scripts' own bookkeeping itself: jumps and labels,
/// switching and returning between scripts, each runner's flags, morale, alertness, timer and
/// remembered pad, character and target, and the level's flags, countdown and clock. Every other
/// command is handed to the world. A command the world does not know is passed over and counted;
/// if it was a question, the answer is taken as no.
///
/// Rules taken from the game: a jump looks for its label forward from where it is, or from the
/// top for the other kind, a label number may repeat, and a label not found before the script's
/// end means the top of the script; switching one's own script carries
/// straight on in the new one; a script from 0x1000 up starts itself on a runner of its own.
///
/// Reference for those rules: chraiExecute and chraiGoToLabel in src/game/chrai.c, and the
/// command documentation in src/include/commands.h, fgsfdsfgs/perfect_dark.
/// </summary>
public sealed class PdMachine
{
	/// <summary>The numbers scripts use for characters that are not fixed: myself, my target, my preset, the player.</summary>
	public const int Self = 0xFD, PresetPerson = 0xFC, TargetPerson = 0xF6, Player = 0xF8, PadPreset = 9000;

	/// <summary>How many commands one runner may run in a tick before it is cut off for that tick.</summary>
	const int Budget = 2000;

	readonly Dictionary<int, PdScript> _scripts = new();
	readonly List<PdScript> _runners = new();
	readonly ushort[] _lengths;
	readonly IPdWorld _world;
	readonly Random _random;
	readonly List<PdActor> _order = new();

	public Dictionary<int, PdActor> Actors { get; } = new();

	/// <summary>How often each command was met that nothing could act on.</summary>
	public Dictionary<int, int> NotHandled { get; } = new();

	/// <summary>How often each command ran at all.</summary>
	public Dictionary<int, long> Ran { get; } = new();

	/// <summary>Times a runner was cut off for running too long without yielding.</summary>
	public int Runaways;

	public uint StageFlags;
	public HashSet<int> SaveFlags { get; } = new();

	/// <summary>0 to 3, easiest to hardest.</summary>
	public int Difficulty;

	/// <summary>Seconds since the level began.</summary>
	public float StageSeconds;
	public PdTitle Title { get; } = new();
	public int TitleMode => Title.Mode;
	public bool TitleChanging { get => Title.Changing; set => Title.Changing = value; }
	public void Forget( PdActor actor )
	{
		foreach ( var other in Actors.Values )
		{
			if ( other.PersonPreset == actor.Number ) other.PersonPreset = -1;
			if ( other.Target == actor.Number ) other.Target = -1;
		}
	}

	public bool AlarmActive;

	public float CountdownSeconds;
	public bool CountdownRunning, CountdownShown;

	/// <summary>The level's objectives, and how the world answers what they need of objects and places.</summary>
	public List<PdObjective> Objectives { get; } = new();
	public Func<int, int, bool> ObjectState;

	/// <summary>
	/// Where the objective with this number stands, for scripts. One that does not exist, or is
	/// not asked of this difficulty, is neither complete nor failed (aiIfObjectiveComplete).
	/// </summary>
	public int ObjectiveStatus( int index )
	{
		foreach ( var objective in Objectives )
			if ( objective.Index == index && objective.Applies( Difficulty ) ) return objective.Status( StageFlags, Difficulty, ObjectState );
		return PdObjective.Incomplete;
	}

	public bool AllObjectivesComplete()
	{
		foreach ( var objective in Objectives )
			if ( objective.Applies( Difficulty ) && objective.Status( StageFlags, Difficulty, ObjectState ) != PdObjective.Complete ) return false;
		return true;
	}

	public PdMachine( IEnumerable<PdScript> level, IEnumerable<PdScript> shared, ushort[] lengths, IPdWorld world, int seed = 0 )
	{
		foreach ( var script in shared ) _scripts[script.Id] = script;
		foreach ( var script in level )
		{
			_scripts[script.Id] = script;
			// Attack Ship has two different 0x1019 entries. One animates
			// the shuttle while the other watches the shield consoles.
			if ( script.StartsItself ) _runners.Add( script );
		}
		_lengths = lengths;
		_world = world;
		_random = seed == 0 ? new Random() : new Random( seed );
	}

	public bool HasScript( int id ) => _scripts.ContainsKey( id );

	/// <summary>Adds a runner. A script of -1 leaves it idle.</summary>
	public PdActor Add( int number, int script )
	{
		var actor = new PdActor { Number = number };
		Actors[number] = actor;
		_order.Add( actor );
		Assign( actor, script );
		return actor;
	}

	public PdActor AddPlayer( int number )
	{
		var actor = Add( number, -1 );
		actor.IsPlayer = true;
		actor.Team = 0x10;
		return actor;
	}

	public void Remove( PdActor actor )
	{
		if ( Actors.TryGetValue( actor.Number, out var held ) && held == actor ) Actors.Remove( actor.Number );
		if ( _order.Remove( actor ) && actor.IsPlayer )
			foreach ( var member in _order ) member.SecondPlayer = false;
		Forget( actor );
		actor.Ended = true;     // it may still be in this tick's round
	}

	/// <summary>Gives every script that starts itself a runner of its own, numbered as the game numbers them.</summary>
	public void StartLevelScripts()
	{
		for ( int i = 0; i < _runners.Count; i++ )
		{
			var script = _runners[i];
			int number = script.Id >= 0x1400 ? script.Id - 0x460 : script.Id - 0x60;
			// Keep the public number for the entry selected by a lookup.
			// Earlier entries get private runner numbers, never character ids.
			if ( script != _scripts[script.Id] ) number = -0x1000 - i;
			if ( Actors.ContainsKey( number ) ) continue;
			var runner = Add( number, script.Id );
			runner.Instructions = script;
			runner.Unseen = true;
		}
	}

	/// <summary>Puts a runner at the top of a script.</summary>
	public void Assign( PdActor actor, int script )
	{
		actor.Script = script;
		actor.Offset = 0;
		actor.Instructions = _scripts.GetValueOrDefault( script );
		actor.Ended = script < 0 || actor.Instructions is null;
	}

	/// <summary>
	/// For the world, while it is doing a command: put a runner at the top of a script. If it is
	/// the runner whose command this is, it carries straight on in the new script.
	/// </summary>
	public void SwitchScript( PdActor running, PdActor who, int script )
	{
		if ( who == running ) Switch( who, script ); else Assign( who, script );
	}

	/// <summary>The world says this runner has been shot: it goes to the script set for that, if any.</summary>
	/// <summary>Its room's lights have gone down (the darkroomthing chraction sets).</summary>
	public void Darkened( PdActor actor ) => actor.DarkPending = true;

	/// <summary>Set on a character that has hurt its target (CHRCFLAG_INJUREDTARGET).</summary>
	public const uint InjuredTarget = 0x80000000;

	const uint InDarkRoom = 0x00000400, SearchSameRoom = 0x10000000;     // CHRFLAG1_INDARKROOM, CHRFLAG1_SEARCHSAMEROOM

	public void Shot( PdActor actor )
	{
		actor.TimesShot++;
		actor.JustInjured = true;
		actor.ShotPending = true;
	}

	const uint Hidden = 0x400, NeverSleeps = 0x40000;

	/// <summary>Who a character number in a script means, for this runner. Null if there is no such character.</summary>
	public PdActor Resolve( PdActor self, int reference )
	{
		if ( reference == Self ) return self;
		if ( reference == 0xf9 ) return self.Clone;
		int number = reference switch
		{
			PresetPerson => self.PersonPreset,
			TargetPerson => self.Target,
			_ => reference,
		};

		// CHR_BOND and CHR_COOP are absolute. CHR_P1P2 and CHR_ANTI_P1P2
		// depend on which player this particular script last selected.
		if ( reference == Player || reference is 0xF1 or 0xF2 or 0xF5 || (reference == TargetPerson && self.Target < 0) )
		{
			bool skip = reference == 0xF5 || reference == 0xF2 && self.SecondPlayer || reference == 0xF1 && !self.SecondPlayer;
			foreach ( var actor in _order )
				if ( actor.IsPlayer )
				{
					if ( !skip ) return actor;
					skip = false;
				}
			return null;
		}
		return number >= 0 && Actors.TryGetValue( number, out var found ) ? found : null;
	}

	/// <summary>One sixtieth of a second for every runner.</summary>
	public void Tick()
	{
		StageSeconds += 1f / 60;
		Title.Tick();
		if ( CountdownRunning ) CountdownSeconds = Math.Max( CountdownSeconds - 1f / 60, 0 );

		// Runners may be added or removed by what runs, so the list is walked by index over a copy.
		var order = _order.ToArray();
		foreach ( var actor in order )
		{
			// A hidden character neither runs nor counts time unless it is marked never to sleep.
			if ( actor.Subdued ) continue;
			if ( (actor.ChrFlags & Hidden) != 0 && (actor.ChrFlags & NeverSleeps) == 0 ) continue;

			if ( actor.TimerRunning ) actor.Timer += 1;

			// Shot since its last turn: it goes to the script set for that now (chraiExecute).
			if ( actor.ShotPending )
			{
				if ( actor.ShotScript < 0 ) actor.ShotPending = false;
				else if ( actor.CanRunShotList() )
				{
					actor.ShotPending = false;
					Assign( actor, actor.ShotScript );
				}
			}
			// Or its room went dark: once, to its dark-room script, searching its own room and no longer alert.
			else if ( actor.DarkPending && (actor.Flags1 & InDarkRoom) == 0 && actor.Script != actor.DarkScript )
			{
				actor.DarkPending = false;
				if ( actor.DarkScript >= 0 )
				{
					actor.Flags1 |= InDarkRoom | SearchSameRoom;
					actor.Alertness = 0;
					Assign( actor, actor.DarkScript );
				}
			}

			if ( !actor.Ended && actor.Script >= 0 ) Run( actor );
		}
	}

	void Run( PdActor actor )
	{
		int began = actor.Offset;
		for ( int step = 0; step < Budget; step++ )
		{
			if ( actor.Ended || actor.Instructions is not { } script )
			{
				actor.Ended = true;
				return;
			}

			PdCommand command;
			try
			{
				command = PdScripts.ReadAt( script, actor.Offset, _lengths );
			}
			catch ( InvalidDataException )
			{
				actor.Ended = true;
				return;
			}

			Ran[command.Number] = (Ran.TryGetValue( command.Number, out long ran ) ? ran : 0) + 1;

			_switched = false;
			_jumpTo = -1;
			var outcome = Own( actor, script, command );
			if ( outcome == PdOutcome.NotHandled )
			{
				outcome = _world.Do( this, actor, command );
				if ( outcome == PdOutcome.NotHandled ) NotHandled[command.Number] = (NotHandled.TryGetValue( command.Number, out int n ) ? n : 0) + 1;
			}

			// This runner's own script was switched: it is already at the top of the new one.
			if ( _switched )
			{
				if ( outcome == PdOutcome.Yield ) return;
				continue;
			}

			if ( _jumpTo >= 0 )
			{
				actor.Offset = _jumpTo;
				continue;
			}

			if ( outcome == PdOutcome.True )
			{
				int label = LabelOf( command );
				// As in the game: a label that is not there before the script's end means the top.
				actor.Offset = label < 0 ? actor.Offset + command.Length : Math.Max( PdScripts.FindLabel( script, actor.Offset, label, _lengths ), 0 );
				continue;
			}

			// The end of a script ends the turn without moving on (aiEndList): next turn starts where this one did.
			if ( command.Number == PdScripts.End )
			{
				actor.Offset = began;
				return;
			}

			actor.Offset += command.Length;
			if ( outcome == PdOutcome.Yield ) return;
		}

		Runaways++;
	}

	sealed class Listening : IPdWorld
	{
		public bool Asked;
		public PdOutcome Do( PdMachine machine, PdActor self, in PdCommand command ) { Asked = true; return PdOutcome.Done; }
	}

	/// <summary>
	/// Which commands the machine does itself and never hands to the world, found by trying each
	/// one on its own with every argument zero and seeing whether the world was asked.
	/// </summary>
	public static HashSet<int> OwnCommands( ushort[] lengths )
	{
		var own = new HashSet<int>();
		for ( int number = 0; number < lengths.Length; number++ )
		{
			if ( number == PdScripts.Print ) { own.Add( number ); continue; }
			if ( lengths[number] < 2 ) continue;

			var bytes = new byte[lengths[number] + 2];
			bytes[0] = (byte)(number >> 8);
			bytes[1] = (byte)number;
			bytes[^1] = PdScripts.End;
			var world = new Listening();
			var machine = new PdMachine( new[] { new PdScript { Id = 1, Bytes = bytes, Start = 0 } }, Array.Empty<PdScript>(), lengths, world, 1 );
			machine.Add( 1, 1 );
			machine.Tick();
			if ( !world.Asked ) own.Add( number );
		}
		return own;
	}

	/// <summary>The label a command goes to when it is true: its last argument of that kind.</summary>
	static int LabelOf( in PdCommand command )
	{
		if ( !PdScriptCatalog.TryGet( command.Number, out var shape ) || shape.Arguments.Length != command.Args.Length ) return -1;
		for ( int i = shape.Arguments.Length - 1; i >= 0; i-- )
			if ( shape.Arguments[i] == 'L' ) return command.Args[i];
		return -1;
	}

	static PdOutcome If( bool yes ) => yes ? PdOutcome.True : PdOutcome.False;

	static uint Bits( int value ) => unchecked((uint)value);

	bool _switched;
	int _jumpTo;

	/// <summary>Restarts the running runner at the top of a script, and says so to the loop (the id may be the same one).</summary>
	void Switch( PdActor actor, int script )
	{
		Assign( actor, script );
		_switched = true;
	}

	/// <summary>The commands that are the scripts' own bookkeeping. Anything else is NotHandled, for the world.</summary>
	PdOutcome Own( PdActor self, PdScript script, in PdCommand c )
	{
		var a = c.Args;
		switch ( c.Number )
		{
			// Going about a script
			case 0x0000:
			{
				_jumpTo = Math.Max( PdScripts.FindLabel( script, self.Offset, a[0], _lengths ), 0 );
				return PdOutcome.Done;
			}
			case 0x0001:
			{
				_jumpTo = Math.Max( PdScripts.FindLabel( script, 0, a[0], _lengths ), 0 );
				return PdOutcome.Done;
			}
			case 0x0002: return PdOutcome.Done;
			case 0x0003: return PdOutcome.Yield;
			case 0x0004: return PdOutcome.Done;
			case 0x00B5: return PdOutcome.Done;

			case 0x0005:
			{
				var who = Resolve( self, a[0] );
				if ( who == self ) Switch( self, a[1] );
				else if ( who is not null ) Assign( who, a[1] );
				return PdOutcome.Done;
			}
			case 0x0006: { if ( Resolve( self, a[0] ) is { } who ) who.ReturnScript = a[1]; return PdOutcome.Done; }
			case 0x0007: self.ShotScript = a[0]; return PdOutcome.Done;
			case 0x0008: Switch( self, self.ReturnScript ); return PdOutcome.Done;
			case 0x01C1: self.PunchDodgeScript = a[0]; return PdOutcome.Done;
			case 0x01C2: self.AimedAtScript = a[0]; return PdOutcome.Done;
			case 0x01C3: self.DarkScript = a[0]; return PdOutcome.Done;
			// if_chrpresets_target_is_different: it has a target, and it is not its preset character.
			case 0x0169: return If( self.NaturalAnim == a[0] );
			// if_chr_target_eq: whether a character (never the player) targets another, or anyone (aiIfChrTarget).
			case 0x0108:
			{
				var who = Resolve( self, a[0] );
				if ( who is null || who.IsPlayer || a[0] == Player ) return PdOutcome.False;
				if ( a[2] != 0 ) return If( who.Target != -1 );
				return If( Resolve( self, a[1] ) is { } aimedAt && who.Target == aimedAt.Number );
			}
			case 0x0107: return If( self.Target != -1 && self.PersonPreset != self.Target );
			case 0x0165:
			{
				// if_chr_injured_target: asked, and forgotten (aiIfChrInjured).
				var who = Resolve( self, a[0] );
				if ( who is null || (who.ChrFlags & InjuredTarget) == 0 ) return PdOutcome.False;
				who.ChrFlags &= ~InjuredTarget;
				return PdOutcome.True;
			}
			case 0x01C4: self.PlayerDeadScript = a[0]; return PdOutcome.Done;
			case 0x014A: return PdOutcome.True;

			// Chance
			case 0x0036: self.Rand = _random.Next( 256 ); return PdOutcome.Done;
			case 0x0037: return If( self.Rand < a[0] );
			case 0x0038: return If( self.Rand > a[0] );

			// Morale and alertness
			case 0x0084: self.Morale = a[0]; return PdOutcome.Done;
			case 0x0085: self.Morale = Math.Min( self.Morale + a[0], 255 ); return PdOutcome.Done;
			case 0x0086: { if ( Resolve( self, a[0] ) is { } who ) who.Morale = Math.Min( who.Morale + a[1], 255 ); return PdOutcome.Done; }
			case 0x0087: self.Morale = Math.Max( self.Morale - a[0], 0 ); return PdOutcome.Done;
			case 0x0088: return If( self.Morale < a[0] );
			case 0x0089: return If( self.Morale < self.Rand );
			case 0x008A: self.Alertness = a[0]; return PdOutcome.Done;
			case 0x008B: self.Alertness = Math.Min( self.Alertness + a[0], 255 ); return PdOutcome.Done;
			case 0x008C: { if ( Resolve( self, a[1] ) is { } who ) who.Alertness = Math.Min( who.Alertness + a[0], 255 ); return PdOutcome.Done; }
			case 0x008D: self.Alertness = Math.Max( self.Alertness - a[0], 0 ); return PdOutcome.Done;
			case 0x008E: return If( a[1] == 0 ? self.Alertness < a[0] : self.Alertness > a[0] );
			case 0x008F: return If( Resolve( self, a[1] ) is { } other && other.Alertness < a[0] );
			case 0x0090: return If( self.Alertness < self.Rand );

			// Flags on characters
			case 0x009B: if ( a[1] == 0 ) self.Flags0 |= Bits( a[0] ); else self.Flags1 |= Bits( a[0] ); return PdOutcome.Done;
			case 0x009C: if ( a[1] == 0 ) self.Flags0 &= ~Bits( a[0] ); else self.Flags1 &= ~Bits( a[0] ); return PdOutcome.Done;
			case 0x009D: return If( (((a[2] == 0 ? self.Flags0 : self.Flags1) & Bits( a[0] )) != 0) == (a[1] != 0) );
			case 0x009E: { if ( Resolve( self, a[0] ) is { } who ) { if ( a[2] == 0 ) who.Flags0 |= Bits( a[1] ); else who.Flags1 |= Bits( a[1] ); } return PdOutcome.Done; }
			case 0x009F: { if ( Resolve( self, a[0] ) is { } who ) { if ( a[2] == 0 ) who.Flags0 &= ~Bits( a[1] ); else who.Flags1 &= ~Bits( a[1] ); } return PdOutcome.Done; }
			case 0x00A0: return If( Resolve( self, a[0] ) is { } has && ((a[2] == 0 ? has.Flags0 : has.Flags1) & Bits( a[1] )) != 0 );
			case 0x00A4: self.ChrFlags |= Bits( a[0] ); return PdOutcome.Done;
			case 0x00A5: self.ChrFlags &= ~Bits( a[0] ); return PdOutcome.Done;
			case 0x00A6: return If( (self.ChrFlags & Bits( a[0] )) == Bits( a[0] ) );
			case 0x00A7: { if ( Resolve( self, a[0] ) is { } who ) who.ChrFlags |= Bits( a[1] ); return PdOutcome.Done; }
			case 0x00A8: { if ( Resolve( self, a[0] ) is { } who ) who.ChrFlags &= ~Bits( a[1] ); return PdOutcome.Done; }
			case 0x00A9: return If( Resolve( self, a[0] ) is { } flagged && (flagged.ChrFlags & Bits( a[1] )) == Bits( a[1] ) );
			case 0x011B: { if ( Resolve( self, a[0] ) is { } who ) who.HiddenFlags |= Bits( a[1] ); return PdOutcome.Done; }
			case 0x011C: { if ( Resolve( self, a[0] ) is { } who ) who.HiddenFlags &= ~Bits( a[1] ); return PdOutcome.Done; }
			case 0x011D: return If( Resolve( self, a[0] ) is { } hid && (hid.HiddenFlags & Bits( a[1] )) == Bits( a[1] ) );

			// The level's own flags, and those kept between levels
			case 0x00A1: StageFlags |= Bits( a[0] ); return PdOutcome.Done;
			case 0x00A2: StageFlags &= ~Bits( a[0] ); return PdOutcome.Done;
			case 0x00A3: return If( ((StageFlags & Bits( a[0] )) != 0) == (a[1] != 0) );
			case 0x0190: SaveFlags.Add( a[0] ); return PdOutcome.Done;
			case 0x0191: SaveFlags.Remove( a[0] ); return PdOutcome.Done;
			case 0x0192: return If( SaveFlags.Contains( a[0] ) );
			case 0x0193: return If( !SaveFlags.Contains( a[0] ) );

			// What a runner has been told to remember
			case 0x00B0: self.PersonPreset = Resolve( self, a[0] )?.Number ?? -1; return PdOutcome.Done;
			case 0x00B1: { if ( Resolve( self, a[0] ) is { } who ) who.PersonPreset = Resolve( self, a[1] )?.Number ?? -1; return PdOutcome.Done; }
			case 0x00B2: self.PadPreset = a[0]; return PdOutcome.Done;
			case 0x00B3: { if ( Resolve( self, a[0] ) is { } who ) who.PadPreset = a[1]; return PdOutcome.Done; }
			case 0x00B4: { if ( Resolve( self, a[0] ) is { } from && Resolve( self, a[1] ) is { } to ) to.PadPreset = from.PadPreset; return PdOutcome.Done; }
			case 0x01C8: Title.Start( a[0] ); return PdOutcome.Done;
			case 0x01C9: return If( Title.TryExit() );
			case 0x0176:
				bool respawning = self.Respawning;
				self.Respawning = false;
				return If( respawning );
			case 0x01E0: Forget( self ); return PdOutcome.Done;
			case 0x01BE:
				return If( Resolve( self, a[0] ) is { IsPlayer: true } user && user.ActiveDevice == a[1] );
			case 0x01B3:
				if ( Resolve( self, a[0] ) is { } selected && Resolve( selected, 0xF1 ) is { Subdued: false } )
					selected.SecondPlayer = !selected.SecondPlayer;
				return PdOutcome.Done;
			case 0x01B5:
				if ( Resolve( self, 0xF5 ) is { } partner && Resolve( self, a[0] ) is { } recipient
					&& Resolve( self, a[1] ) is { IsPlayer: true, Subdued: false } player )
					recipient.SecondPlayer = player == partner;
				return PdOutcome.Done;
			case 0x010E: self.Shield = a[0]; self.Settings[0x010E] = a[0]; return PdOutcome.Done;
			case 0x010F: return If( Resolve( self, a[0] ) is { } low && low.Shield < a[1] );
			case 0x0110: return If( Resolve( self, a[0] ) is { } high && high.Shield > a[1] );
			case 0x0168:
				if ( Resolve( self, a[0] ) is not { } hit || (hit.ChrFlags & 0x02000000u) == 0 ) return PdOutcome.False;
				hit.ChrFlags &= ~0x02000000u;
				return PdOutcome.True;
			case 0x0106: self.Target = Resolve( self, a[0] )?.Number ?? -1; return PdOutcome.Done;
			case 0x010B: { if ( Resolve( self, a[0] ) is { } who ) who.Team = a[1]; return PdOutcome.Done; }
			case 0x0132:
				self.Action = a[0];
				if ( a[1] == 0 ) self.Orders = 0;
				return PdOutcome.Done;
			case 0x0134: return If( self.Orders == a[1] );
			case 0x0135: return If( self.Orders != 0 );
			case 0x013B: self.Squadron = a[0]; return PdOutcome.Done;
			case 0x0095:
				int previous = self.Number;
				if ( Actors.TryGetValue( self.Number, out var me ) && me == self ) Actors.Remove( self.Number );
				self.Number = a[0];
				Actors[self.Number] = self;
				if ( previous != self.Number ) self.Renumbered?.Invoke( previous, self.Number );
				return PdOutcome.Done;

			// Each runner's timer, in ticks
			case 0x00B6: self.Timer = 0; self.TimerRunning = true; return PdOutcome.Done;
			case 0x00B7: self.Timer = 0; return PdOutcome.Done;
			case 0x00B8: self.TimerRunning = false; return PdOutcome.Done;
			case 0x00B9: self.TimerRunning = true; return PdOutcome.Done;
			case 0x00BA: return If( !self.TimerRunning );
			case 0x00BB: return If( self.Timer > self.Rand );
			case 0x00BC: return If( self.Timer < (a[0] << 16 | a[1]) );
			case 0x00BD: return If( self.Timer > (a[0] << 16 | a[1]) );

			// The level's clock, countdown and difficulty
			case 0x0077: return If( Difficulty < a[0] );
			case 0x0078: return If( Difficulty > a[0] );
			case 0x0079: return If( StageSeconds < a[0] );
			case 0x007A: return If( StageSeconds > a[0] );
			case 0x00BE: CountdownShown = true; return PdOutcome.Done;
			case 0x00BF: CountdownShown = false; return PdOutcome.Done;
			case 0x00C0: CountdownSeconds = a[0]; return PdOutcome.Done;
			case 0x00C1: CountdownRunning = false; return PdOutcome.Done;
			case 0x00C2: CountdownRunning = true; return PdOutcome.Done;
			case 0x00C3: return If( !CountdownRunning );
			case 0x00C4: return If( CountdownSeconds < a[0] );
			case 0x00C5: return If( CountdownSeconds > a[0] );

			// The alarm, and being shot
			case 0x0028: AlarmActive = true; return PdOutcome.Done;
			case 0x0029: AlarmActive = false; return PdOutcome.Done;
			case 0x0039: case 0x003A: return If( AlarmActive );
			case 0x007D: return If( self.TimesShot < a[0] );
			case 0x007E: return If( self.TimesShot > a[0] );
			case 0x0083:
			{
				if ( Resolve( self, a[0] ) is not { JustInjured: true } hurt ) return PdOutcome.False;
				hurt.JustInjured = false;
				return PdOutcome.True;
			}

			// Taking on another's side and settings, as a newly spawned character does from the one it was made after
			case 0x0173:
			{
				if ( Resolve( self, a[0] ) is not { } like ) return PdOutcome.False;
				// What aiTryInheritProperties copies: senses, presets, both flag sets, side and squad.
				(self.Team, self.Squadron, self.Flags0, self.Flags1) = (like.Team, like.Squadron, like.Flags0, like.Flags1);
				(self.PadPreset, self.PersonPreset) = (like.PadPreset, like.PersonPreset);
				(self.NaturalAnim, self.VerticalAngle, self.TeamScanDistance) = (like.NaturalAnim, like.VerticalAngle, like.TeamScanDistance);
				foreach ( int sense in new[] { 0x0092, 0x0093 } )
					if ( like.Settings.TryGetValue( sense, out int value ) ) self.Settings[sense] = value;
				return PdOutcome.True;
			}
			case 0x0021: self.Route = a[0]; return PdOutcome.Done;

			// Objectives
			case 0x0073: return If( ObjectiveStatus( a[0] ) == PdObjective.Complete );
			case 0x0074: return If( ObjectiveStatus( a[0] ) == PdObjective.Failed );
			case 0x00F7: return If( AllObjectivesComplete() );

			// Settings only the world acts on: kept for it to read
			case 0x0092: case 0x0093: case 0x0094: case 0x0098: case 0x0099: case 0x009A: case 0x01C6: case 0x01C7:
				self.Settings[c.Number] = a.Length > 0 ? a[0] : 0;
				return PdOutcome.Done;

			// Commands the game itself leaves empty
			case 0x0091: case 0x00D8: case 0x00D9: case 0x00DB: case 0x0100: case 0x0101: case 0x010D: case 0x016C: case 0x01BB:
				return PdOutcome.Done;
		}
		return PdOutcome.NotHandled;
	}
}
