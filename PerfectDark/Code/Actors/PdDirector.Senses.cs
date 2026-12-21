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
			if ( !PdNoise.Heard( _noiseRadius, actor.Settings.GetValueOrDefault( 0x0092, guard.HearScale ) / 1000f, distance ) ) continue;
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

	void Killed( PdActor victim )
	{
		if ( victim.CountsAsCasualty ) _kills++;
		DropItems( victim );
		Witnessed( victim, true );
	}

	void DropItems( PdActor victim )
	{
		// What it carried falls where it died (chrDropItems).
		if ( Body( victim ) is { } body )
			foreach ( var thing in _things.Values )
			{
				if ( !thing.IsValid() || thing.HeldBy != victim.Number || thing.Collected ) continue;
				// The visible weapon is already dropped by PdGuard.OnDeath.
				// Keep the tag record hidden so a second gun never appears.
				if ( thing.Kind == PdPickup.Weapon && !thing.MissionPickup && !string.IsNullOrEmpty( Guard( victim )?.DropsGun ) ) continue;
				thing.HeldBy = -1;
				thing.WorldPosition = body.WorldPosition + Vector3.Up * 2;
				thing.GameObject.Enabled = true;
			}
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
		PdSight.Someone As( PdActor actor, Vector3 p, bool alive )
		{
			const uint Disguised = 0x80000, AntiOnly = 0x40000000, DontShoot = 0x08000000, Psychosis = 0x80000000;
			bool hidden = actor.Unseen || actor.Cloaked || actor.Subdued || (actor.ChrFlags & 0x400) != 0;
			if ( needSight && (actor.HiddenFlags & Disguised) != 0 ) hidden = true;
			if ( (actor.HiddenFlags & AntiOnly) != 0 && (!needSight || (self.HiddenFlags & Psychosis) != 0 && (actor.HiddenFlags & DontShoot) == 0) )
				hidden = true;
			return new( actor.Number, actor.Team, p.y / ModelBuilding.Inches, p.z / ModelBuilding.Inches, p.x / ModelBuilding.Inches, alive, hidden );
		}
		var all = new List<PdSight.Someone>();
		var bodies = new Dictionary<int, GameObject>();
		foreach ( var (number, guard) in _guards )
		{
			if ( !guard.IsValid() || !guard.GameObject.Enabled || !_machine.Actors.TryGetValue( number, out var actor ) ) continue;
			all.Add( As( actor, guard.WorldPosition, !guard.IsDead ) );
			bodies[number] = guard.GameObject;
		}
		void AddPlayer( PdActor actor )
		{
			if ( actor is null || !Place( actor, out var playerAt ) ) return;
			all.Add( As( actor, playerAt, !actor.Subdued ) );
			bodies[actor.Number] = Body( actor );
		}
		AddPlayer( _player );
		AddPlayer( _partner );
		var me = As( self, at, true );
		var eyes = Body( self );
		return PdSight.NearestEnemy( me, all, range, height, needSight ? o => CanSee( eyes, bodies[o.Number] ) : null, needSight ? self.VerticalAngle : 0 );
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

	int HeldWeapon( PdActor who = null )
	{
		who ??= _player;
		int tool = UsingTool( who );
		if ( tool >= 0 ) return tool;
		var hands = Inventory( who );
		var held = hands?.ActiveItem;
		return held is null ? Unarmed : held is PdGun gun ? gun.GameNumber : -1;
	}

	IEnumerable<PdActor> SquadNear( PdActor self, float range )
	{
		if ( !Place( self, out var origin ) ) yield break;
		foreach ( var mate in _machine.Actors.Values )
		{
			if ( mate == self || mate.IsPlayer || mate.Unseen || mate.Team != self.Team || Dead( mate ) ) continue;
			if ( self.Squadron != 255 && self.Squadron != mate.Squadron ) continue;
			if ( Place( mate, out var pos ) && pos.Distance( origin ) < Units( range ) ) yield return mate;
		}
	}

	bool SuspiciousItem( PdActor self )
	{
		if ( Body( self ) is not { } guard ) return false;
		foreach ( var thing in _things.Values )
		{
			if ( !thing.IsValid() || thing.Collected || !(thing.Destroyed || thing.Health <= 0) ) continue;
			if ( thing.Pad < 0 || thing.Pad >= _pads.Count || !InRoom( self, guard.WorldPosition, _pads[thing.Pad].Room ) ) continue;
			if ( CanSee( guard, thing.GameObject ) ) return true;
		}
		return false;
	}

	// Sample at 10 Hz. Script branches can execute many times in a single
	// tick, so their frequency cannot serve as the movement clock.
	bool OnScreen( PdGuard guard, bool testSpawn = false )
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() || !guard.IsValid() || !testSpawn && !guard.GameObject.Active ) return false;
		var point = guard.WorldPosition + Vector3.Up * 36;
		var local = camera.WorldTransform.PointToLocal( point );
		float half = local.x * System.MathF.Tan( camera.FieldOfView * System.MathF.PI / 360 );
		if ( local.x <= 0 || System.MathF.Abs( local.y ) > half ||
			System.MathF.Abs( local.z ) > half * Screen.Height / System.Math.Max( 1f, Screen.Width ) ) return false;
		var ray = Scene.Trace.Ray( camera.WorldPosition, point ).IgnoreGameObjectHierarchy( guard.GameObject ).WithoutTags( "trigger" );
		if ( PlayerObject() is { } player ) ray = ray.IgnoreGameObjectHierarchy( player );
		return !ray.Run().Hit;
	}

	readonly PdRangeHistory _ranges = new();
	int _rangeTick, _sampleTick;
	void SampleTargets( int ticks )
	{
		_rangeTick += ticks;
		if ( _rangeTick < _sampleTick ) return;
		_sampleTick = _rangeTick + 6;
		foreach ( var actor in _machine.Actors.Values )
		{
			if ( !Place( actor, out var position ) ) continue;
			var p = position / ModelBuilding.Inches;
			_ranges.Add( actor.Number, _rangeTick, (p.x, p.y, p.z) );
			if ( (actor.ChrFlags & (PdActor.EverOnScreen | 0x400)) == 0 && Guard( actor ) is { IsDead: false } guard && OnScreen( guard ) )
				actor.ChrFlags |= PdActor.EverOnScreen;
		}
	}

	float? RangeChange( PdActor actor ) => actor is not null && _machine.Resolve( actor, PdMachine.TargetPerson ) is { } target
		? _ranges.Change( actor.Number, target.Number ) : null;

	readonly Dictionary<int, Vector3> _cover = new();
	readonly Dictionary<int, float> _lastSpoke = new();

	// Navigation uses s&box collision. Check both headroom and footing
	// before giving a movement order, including on elevated walkways.
	bool StepTo( PdGuard guard, Vector3 requested, out Vector3 feet )
	{
		feet = default;
		var start = guard.WorldPosition;
		var offset = Vector3.Up * 32;
		var move = Scene.Trace.Ray( start + offset, requested + offset ).Radius( 12 )
			.IgnoreGameObjectHierarchy( guard.GameObject ).WithoutTags( "trigger" ).Run();
		if ( move.StartedSolid || move.Hit ) return false;
		var down = Scene.Trace.Ray( requested + offset, requested - offset )
			.IgnoreGameObjectHierarchy( guard.GameObject ).WithoutTags( "trigger" ).Run();
		if ( !down.Hit || down.Normal.z < 0.7f ) return false;
		feet = down.EndPosition;
		return true;
	}

	// Match the issuing guard's current manoeuvre with a complementary
	// order for available squadmates. The script decides when to act on it.
	bool GiveOrders( PdActor self )
	{
		const int Wait = 4, Cover = 5, Break = 6, SeenAtCover = 7, Left = 8, Right = 9,
			Dodge = 10, Grenade = 11, SeenWaiting = 12, Withdraw = 13, Shoot = 14;
		bool assigned = false;
		foreach ( var other in SquadNear( self, 3500 ) )
		{
			if ( other.Action > Wait || other.Orders != 0 ) continue;
			int order = self.Action switch
			{
				Cover or Break or SeenAtCover => Shoot,
				Left => Right,
				Right => Left,
				Dodge or SeenWaiting => InTargetsView( other, 30 ) ? Withdraw : Shoot,
				Grenade => assigned ? Withdraw : Wait,
				Withdraw => Withdraw,
				_ => 0
			};
			if ( order == 0 ) continue;
			other.Orders = order;
			assigned = true;
		}
		return assigned;
	}

	List<PdCover> _coverPoints;
	readonly List<(PdCover Data, Vector3 Point, Vector3 Feet, int Room)> _shelters = new();

	void IndexCover()
	{
		if ( _coverPoints is null || _rooms is null ) return;
		foreach ( var point in _coverPoints )
		{
			if ( point.Special ) continue;
			var at = ModelBuilding.Point( point.X, point.Y, point.Z, ModelBuilding.Inches );
			var floor = _view?.Floors?.Below( point.X, point.Y + 10, point.Z );
			if ( floor is { Pit: true } ) continue;
			var feet = floor is { } ground ? at.WithZ( Units( ground.Y ) + 0.1f ) : at;
			_shelters.Add( (point, at, feet, RoomOf( at )) );
		}
		_coverPoints = null;
	}

	bool SeekCover( PdActor self, int flags )
	{
		bool hadCover = _cover.Remove( self.Number, out var last );
		if ( Guard( self ) is not { IsDead: false } guard || Body( _machine.Resolve( self, PdMachine.TargetPerson ) ) is not { } foe ) return false;
		IndexCover();
		var origin = guard.WorldPosition;
		var target = foe.WorldPosition;
		bool retreat = flags == PdCover.Retreat;
		bool byTarget = (flags & 8) != 0;
		if ( _shelters.Count > 0 )
		{
			bool fromTarget = (flags & 0x800) == 0 && (byTarget || (flags & 0x400) != 0);
			int room = RoomOf( (fromTarget ? target : origin) + Vector3.Up * 38 );
			var adjacent = new HashSet<int>();
			if ( (flags & 0x180) != 0 && _view?.Portals is { } portals )
				foreach ( var portal in portals )
				{
					if ( portal.Room1 == room ) adjacent.Add( portal.Room2 );
					if ( portal.Room2 == room ) adjacent.Add( portal.Room1 );
				}
			var candidates = new List<(float Sort, Vector3 Point, Vector3 Feet)>();
			foreach ( var (point, spot, feet, sector) in _shelters )
			{
				if ( !PdCover.InRange( flags, room == sector, adjacent.Contains( sector ) ) ) continue;
				if ( hadCover && (flags & 0x10) != 0 && last.Distance( feet ) < 1 ) continue;
				if ( (flags & 0x2000) != 0 ? !point.Omnidirectional :
					spot.z > origin.z + Units( 170 ) || _cover.Values.Any( used => used.Distance( feet ) < 16 ) ) continue;
				float distance = (byTarget ? target : origin).Distance( spot );
				candidates.Add( ((flags & 2) == 0 ? distance : -distance, spot, feet) );
			}
			// A hard cover position has to hide the character's width,
			// while a soft one only needs to hide the centre.
			foreach ( var candidate in candidates.OrderBy( c => c.Sort ) )
			{
				var eye = target + Vector3.Up * 48;
				bool Exposed( Vector3 to ) => !Scene.Trace.Ray( eye, to )
					.IgnoreGameObjectHierarchy( foe ).IgnoreGameObjectHierarchy( guard.GameObject ).WithoutTags( "trigger" ).Run().Hit;
				if ( Exposed( candidate.Point ) ) continue;
				if ( (flags & 0x8000) == 0 )
				{
					var side = Vector3.Cross( candidate.Point - eye, Vector3.Up ).Normal * Units( 50 );
					if ( Exposed( candidate.Point + side ) || Exposed( candidate.Point - side ) ) continue;
				}
				_cover[self.Number] = candidate.Feet;
				return true;
			}
			if ( retreat ) return false;
		}

		// Dynamic cover can also be provided by movable level objects.
		for ( int distance = 60; distance <= 240; distance += 60 )
			for ( int i = 0; i < 12; i++ )
			{
				var spot = guard.WorldPosition + Rotation.FromYaw( 30 * i ).Forward * distance;
				if ( !StepTo( guard, spot, out var feet ) || ClearLine( foe, feet ) ) continue;
				if ( _cover.Values.Any( other => other.Distance( feet ) < 32 ) ) continue;
				_cover[self.Number] = feet;
				return true;
			}
		return false;
	}

	void Retreat( PdActor self, int pace, int mode )
	{
		if ( Guard( self ) is not { IsDead: false } guard || !Place( _machine.Resolve( self, PdMachine.TargetPerson ), out var danger ) ) return;
		float speed = (pace & 3) switch { 0 => guard.WalkPace, 1 => (guard.WalkPace + guard.RunPace) * 0.5f, _ => guard.RunPace };
		if ( mode > 1 )
		{
			if ( SeekCover( self, PdCover.Retreat ) ) guard.GoTo( _cover[self.Number], speed );
			return;
		}
		var from = guard.WorldPosition;
		var away = (from - danger).WithZ( 0 ).Normal;
		if ( away.LengthSquared < 0.01f ) return;
		float range = Units( mode == 0 && (pace & 0x10) != 0 ? 400 : 10000 );
		var chest = from + Vector3.Up * 32;
		var wall = Scene.Trace.Ray( chest, chest + away * range ).Radius( 12 )
			.IgnoreGameObjectHierarchy( guard.GameObject ).WithoutTags( "trigger" ).Run();
		float travel = wall.Hit ? wall.Distance - 4 : range;
		for ( ; travel > 12; travel *= 0.75f )
		{
			if ( !StepTo( guard, from + away * travel, out var feet ) ) continue;
			guard.GoTo( feet, speed );
			break;
		}
	}

	bool Sidestep( PdActor self, float distance, bool run )
	{
		if ( Guard( self ) is not { IsDead: false } guard ) return false;
		var side = guard.WorldRotation.Left.WithZ( 0 ).Normal * distance;
		if ( !StepTo( guard, guard.WorldPosition + side, out var feet ) &&
			!StepTo( guard, guard.WorldPosition - side, out feet ) ) return false;
		guard.GoTo( feet, run ? guard.RunPace : guard.WalkPace );
		return true;
	}

	void Flank( PdActor self, int angle, int pace, bool closest )
	{
		if ( Guard( self ) is not { IsDead: false } guard || Body( _machine.Resolve( self, PdMachine.TargetPerson ) ) is not { } foe ) return;
		var centre = foe.WorldPosition.WithZ( guard.WorldPosition.z );
		float radius = centre.Distance( guard.WorldPosition );
		Vector3 At( float degrees ) => centre + Rotation.FromYaw( foe.WorldRotation.Yaw() + degrees ).Forward * radius;
		var a = At( angle );
		var b = At( -angle );
		if ( closest && guard.WorldPosition.Distance( b ) < guard.WorldPosition.Distance( a ) ) (a, b) = (b, a);
		if ( StepTo( guard, a, out var feet ) || (closest && StepTo( guard, b, out feet )) )
			guard.GoTo( feet, pace == 0 ? guard.WalkPace : guard.RunPace );
	}

	bool LookingAt( PdActor actor, PdThing thing )
	{
		if ( thing is null || !thing.GameObject.Active || Body( actor ) is not { } body ) return false;
		var eye = body.WorldPosition + Vector3.Up * 60;
		var direction = body.WorldRotation.Forward;
		if ( actor.IsPlayer && Scene.Camera.IsValid() )
			(eye, direction) = (Scene.Camera.WorldPosition, Scene.Camera.WorldRotation.Forward);
		var hit = Scene.Trace.Ray( eye, eye + direction * 2000 ).IgnoreGameObjectHierarchy( body ).WithoutTags( "trigger" ).Run();
		return hit.Hit && hit.GameObject == thing.GameObject;
	}
}
