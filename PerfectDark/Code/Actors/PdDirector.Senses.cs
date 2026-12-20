using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>
/// What characters hear and see happen, as the game keeps it for its scripts: the player's
/// gunfire carried as far as the gun's noise radius (chrsCheckForNoise), shots that pass close
/// (the near-miss flag), and seeing a colleague shot or killed within 2000 units (chraction.c).
/// </summary>
public sealed partial class PdDirector
{
	/// <summary>The game's 60ths of a second within which a target seen or heard counts as "recently".</summary>
	const int RecentTicks = 600;

	/// <summary>How close a shot must pass a character to count as a near miss: the mount's figure for its width, in game units.</summary>
	const float NearMissUnits = 40;

	PdNoise _gunNoise = PdNoise.Silent;
	float _noiseRadius;
	bool _fired;
	int _kills;
	readonly HashSet<int> _hearing = new(), _nearMiss = new();
	readonly Dictionary<int, float> _heardAt = new(), _sawAt = new();
	readonly Dictionary<int, int> _sawShot = new(), _sawDie = new();

	/// <summary>The director of the scene, if a Perfect Dark level is running.</summary>
	public static PdDirector Of( Scene scene ) => scene?.GetAllComponents<PdDirector>().FirstOrDefault();

	/// <summary>The player fired a shot from one place toward another, with a gun this loud.</summary>
	public void PlayerFired( PdNoise noise, Vector3 from, Vector3 to, GameObject struck )
	{
		if ( _machine is null ) return;
		_gunNoise = noise;
		_fired = true;

		var line = to - from;
		float length = line.Length;
		if ( length < 1 ) return;
		var along = line / length;

		foreach ( var (number, guard) in _guards )
		{
			if ( !guard.IsValid() || guard.IsDead || !_machine.Actors.TryGetValue( number, out var actor ) ) continue;
			if ( struck.IsValid() && (struck == guard.GameObject || struck.IsDescendant( guard.GameObject )) ) continue;
			if ( _machine.Resolve( actor, PdMachine.TargetPerson ) is not { IsPlayer: true } ) continue;

			var centre = guard.WorldPosition + Vector3.Up * 40;
			float t = System.Math.Clamp( Vector3.Dot( centre - from, along ), 0, length );
			if ( (from + along * t).Distance( centre ) < Units( NearMissUnits ) ) _nearMiss.Add( number );
		}
	}

	/// <summary>Before each tick: the gun's noise grows or fades, and characters whose target is the player may hear it.</summary>
	void Listen()
	{
		_noiseRadius = _gunNoise.Tick( _noiseRadius, _fired, 1 );
		_fired = false;
		_hearing.Clear();
		if ( !Place( _player, out var playerAt ) ) return;

		foreach ( var (number, guard) in _guards )
		{
			if ( !guard.IsValid() || guard.IsDead || !_machine.Actors.TryGetValue( number, out var actor ) ) continue;
			if ( _machine.Resolve( actor, PdMachine.TargetPerson ) is not { IsPlayer: true } ) continue;
			float distance = guard.WorldPosition.Distance( playerAt ) / ModelBuilding.Inches;
			if ( !PdNoise.Heard( _noiseRadius, guard.HearScale / 1000f, distance ) ) continue;
			_hearing.Add( number );
			_heardAt[number] = _machine.StageSeconds;
		}
	}

	/// <summary>A character was shot or killed: up to seven others near enough that can see it take note (chraction.c).</summary>
	void Witnessed( PdActor victim, bool dying )
	{
		if ( _machine is null || Body( victim ) is not { } body ) return;
		int near = 0;
		foreach ( var (number, guard) in _guards )
		{
			if ( near >= 7 ) break;
			if ( number == victim.Number || !guard.IsValid() || guard.IsDead || !guard.GameObject.Enabled ) continue;
			var d = (guard.WorldPosition - body.WorldPosition) / ModelBuilding.Inches;
			if ( !PdSight.InWitnessRange( d.y, d.z, d.x ) ) continue;
			near++;
			if ( !CanSee( guard.GameObject, body ) ) continue;
			if ( dying ) _sawDie[number] = victim.Number; else _sawShot[number] = victim.Number;
		}
	}

	/// <summary>A guard was killed, by the player or not.</summary>
	/// <summary>A guard has shot a player: marked as having hurt its target, if that was its target (chrDamage).</summary>
	internal void HitPlayer( PdGuard shooter )
	{
		foreach ( var (number, guard) in _guards )
		{
			if ( guard != shooter || !_machine.Actors.TryGetValue( number, out var actor ) ) continue;
			if ( _machine.Resolve( actor, PdMachine.TargetPerson ) is { IsPlayer: true } ) actor.ChrFlags |= PdMachine.InjuredTarget;
			return;
		}
	}

	void Killed( PdActor victim, bool byPlayer )
	{
		if ( byPlayer ) _kills++;

		// What it carried falls where it died (chrDropItems).
		if ( Body( victim ) is { } body )
			foreach ( var thing in _things.Values )
			{
				if ( !thing.IsValid() || thing.HeldBy != victim.Number || thing.Collected ) continue;
				thing.HeldBy = -1;
				thing.WorldPosition = body.WorldPosition + Vector3.Up * 2;
				thing.GameObject.Enabled = true;
			}
		Witnessed( victim, true );
	}

	/// <summary>Whether a guard is on the player's side, as the game's sight judges it (sightIsPropFriendly: the same team).</summary>
	internal bool FriendOfPlayer( PdGuard guard )
	{
		var player = _machine?.Actors.Values.FirstOrDefault( a => a.IsPlayer );
		foreach ( var (number, g) in _guards )
			if ( g == guard ) return _machine.Actors.TryGetValue( number, out var actor ) && Friends( player, actor );
		return false;
	}

	/// <summary>The character a search for an enemy settles on (aiDetectEnemy, aiDetectEnemyOnSameFloor): -1 for none.</summary>
	int NearestEnemy( PdActor self, float range, float? height, bool needSight )
	{
		if ( _machine is null || !Place( self, out var at ) ) return -1;
		static PdSight.Someone As( PdActor actor, Vector3 p, bool alive )
			=> new( actor.Number, actor.Team, p.y / ModelBuilding.Inches, p.z / ModelBuilding.Inches, p.x / ModelBuilding.Inches, alive, (actor.ChrFlags & 0x400) != 0 );
		var all = new List<PdSight.Someone>();
		var bodies = new Dictionary<int, GameObject>();
		foreach ( var (number, guard) in _guards )
		{
			if ( !guard.IsValid() || !guard.GameObject.Enabled || !_machine.Actors.TryGetValue( number, out var actor ) ) continue;
			all.Add( As( actor, guard.WorldPosition, !guard.IsDead ) );
			bodies[number] = guard.GameObject;
		}
		if ( _player is not null && Place( _player, out var playerAt ) )
		{
			all.Add( As( _player, playerAt, true ) );
			bodies[_player.Number] = Body( _player );
		}
		var me = As( self, at, true );
		var eyes = Body( self );
		return PdSight.NearestEnemy( me, all, range, height, needSight ? o => CanSee( eyes, bodies[o.Number] ) : null );
	}

	bool Friends( PdActor a, PdActor b ) => a is not null && b is not null && (a.Team & b.Team) != 0;

	/// <summary>chrSawInjury: kind 0 forgets it once asked, 1 counts only friends, anything else forgets it too.</summary>
	bool SawInjury( PdActor self, int kind )
	{
		if ( !_sawShot.TryGetValue( self.Number, out int victim ) ) return false;
		if ( kind == 1 ) return _machine.Actors.TryGetValue( victim, out var who ) is false || Friends( self, who );
		_sawShot.Remove( self.Number );
		return true;
	}

	/// <summary>chrSawDeath: as chrSawInjury, but kind 0 keeps it (the game's line that would forget it is commented out).</summary>
	bool SawDeath( PdActor self, int kind )
	{
		if ( !_sawDie.TryGetValue( self.Number, out int victim ) ) return false;
		if ( kind == 0 ) return true;
		if ( kind == 1 )
		{
			if ( !_machine.Actors.TryGetValue( victim, out var who ) || Friends( self, who ) ) return true;
			_sawDie.Remove( self.Number );
			return false;
		}
		_sawDie.Remove( self.Number );
		return true;
	}

	bool NearMiss( PdActor self ) => _nearMiss.Remove( self.Number );

	bool HeardRecently( PdActor self ) => _heardAt.TryGetValue( self.Number, out float at ) && (_machine.StageSeconds - at) * 60 < RecentTicks;
	bool SawRecently( PdActor self ) => _sawAt.TryGetValue( self.Number, out float at ) && (_machine.StageSeconds - at) * 60 < RecentTicks;

	/// <summary>Notes the time a character last saw its target, for "saw target recently".</summary>
	bool Seen( PdActor self, bool seen )
	{
		if ( seen ) _sawAt[self.Number] = _machine.StageSeconds;
		return seen;
	}

	/// <summary>The way a body faces, as the game's angle: the one whose sine is its x and cosine its z.</summary>
	float Facing( PdActor actor, GameObject body )
	{
		var forward = actor.IsPlayer && Scene.Camera.IsValid() ? Scene.Camera.WorldRotation.Forward : body.WorldRotation.Forward;
		float facing = System.MathF.Atan2( forward.y, forward.x );     // game x is s&box y, game z is s&box x
		return facing < 0 ? facing + PdSight.Tau : facing;
	}

	/// <summary>chrGetAngleToTarget: how far round this one must turn to face its target.</summary>
	bool TurnToTarget( PdActor self, out float turn )
	{
		turn = 0;
		if ( Body( self ) is not { } me || Body( _machine.Resolve( self, PdMachine.TargetPerson ) ) is not { } them ) return false;
		turn = PdSight.Turn( me.WorldPosition.y, me.WorldPosition.x, Facing( self, me ), them.WorldPosition.y, them.WorldPosition.x );
		return true;
	}

	/// <summary>chrIsInTargetsFovX: within this many 256ths of a turn of where its target faces.</summary>
	bool InTargetsView( PdActor self, int angle )
	{
		var target = _machine.Resolve( self, PdMachine.TargetPerson );
		if ( Body( self ) is not { } me || Body( target ) is not { } them ) return false;
		float turn = PdSight.Turn( them.WorldPosition.y, them.WorldPosition.x, Facing( target, them ), me.WorldPosition.y, me.WorldPosition.x );
		return PdSight.Within( turn, angle );
	}

	/// <summary>chrIsVerticalAngleToTargetWithin.</summary>
	bool LevelWithTarget( PdActor self, int angle )
	{
		if ( Body( self ) is not { } me || Body( _machine.Resolve( self, PdMachine.TargetPerson ) ) is not { } them ) return false;
		var d = me.WorldPosition - them.WorldPosition;
		return PdSight.Within( PdSight.Rise( d.y, d.z, d.x ), angle );
	}

	/// <summary>
	/// chrIsTargetAimingAtMe. A character target: it can be seen and faces this one within 20
	/// 256ths. The player: there is a clear line and the aim passes within the character's width.
	/// </summary>
	bool TargetAimingAtMe( PdActor self )
	{
		var target = _machine.Resolve( self, PdMachine.TargetPerson );
		if ( Body( self ) is not { } me || Body( target ) is not { } them ) return false;
		if ( !target.IsPlayer ) return CanSee( me, them ) && InTargetsView( self, 20 );
		if ( !Scene.Camera.IsValid() || !CanSee( them, me ) ) return false;

		var eye = Scene.Camera.WorldPosition;
		var aim = Scene.Camera.WorldRotation.Forward;
		var centre = me.WorldPosition + Vector3.Up * 40;
		float t = Vector3.Dot( centre - eye, aim );
		return t > 0 && (eye + aim * t).Distance( centre ) < Units( NearMissUnits );
	}

	/// <summary>
	/// chrIsNearlyInTargetsSight: whether the target would see this one if it stood up to this far
	/// to either side. A clear line from the target to this one, or to a place that far off each way.
	/// </summary>
	bool NearlyInTargetsSight( PdActor self, int distance )
	{
		if ( Body( self ) is not { } me || Body( _machine.Resolve( self, PdMachine.TargetPerson ) ) is not { } them ) return false;
		if ( CanSee( them, me ) ) return true;
		var side = Vector3.Cross( (me.WorldPosition - them.WorldPosition).WithZ( 0 ).Normal, Vector3.Up ) * Units( distance );
		return ClearLine( them, me.WorldPosition + side ) || ClearLine( them, me.WorldPosition - side );
	}

	/// <summary>aiIncreaseSquadronAlertness: the rest of its team in its squadron (any, for squadron 255), within 1000 units unless flagged to alert at any distance.</summary>
	void RaiseSquadAlert( PdActor self, int amount )
	{
		const uint AnyDistance = 0x00080000;     // CHRFLAG0_SQUADALERTANYDIST
		Place( self, out var mine );
		foreach ( var other in _machine.Actors.Values )
		{
			if ( other == self || other.IsPlayer || other.Unseen || Dead( other ) ) continue;
			if ( other.Team != self.Team ) continue;     // the game walks its team's list
			if ( self.Squadron != 255 && other.Squadron != self.Squadron ) continue;
			if ( (self.Flags0 & AnyDistance) == 0 && (!Place( other, out var theirs ) || mine.Distance( theirs ) >= Units( 1000 )) ) continue;
			other.Alertness = System.Math.Min( other.Alertness + amount, 255 );
		}
	}

	/// <summary>aiIfNumChrsInSquadronGreaterThan: those of a squadron still alive.</summary>
	int SquadCount( int squadron )
	{
		int count = 0;
		foreach ( var other in _machine.Actors.Values )
			if ( !other.IsPlayer && !other.Unseen && other.Squadron == squadron && !Dead( other ) ) count++;
		return count;
	}

	bool ClearLine( GameObject from, Vector3 to )
	{
		var trace = Scene.Trace.Ray( from.WorldPosition + Vector3.Up * 60, to + Vector3.Up * 50 ).IgnoreGameObjectHierarchy( from ).WithoutTags( "trigger" ).Run();
		return !trace.Hit;
	}
}
