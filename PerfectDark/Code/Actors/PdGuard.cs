using PerfectDark.Formats;
using Sandbox.Npcs;

namespace PerfectDark;

/// <summary>
/// A character from the cartridge as an ordinary s&box NPC. What it does (looking, chasing,
/// shooting, taking damage) is s&box's stock behaviour; this picks which of the model's
/// animations to show for it, and leaves a body that falls over when it dies.
/// </summary>
public sealed partial class PdGuard : BaseCombatNpc, Component.IPressable
{
	/// <summary>For a character a level placed: the number its scripts know it by, the id of the script it starts on, and its side.</summary>
	[Property] public int Number { get; set; } = -1;
	[Property] public int Script { get; set; } = -1;

	/// <summary>Put there by a level (or one of its scripts), not spawned by hand from the menu.</summary>
	[Property] public bool IsCamSpy { get; set; }
	[Property] public bool Placed { get; set; }
	[Property] public int Team { get; set; }
	[Property] public int Squadron { get; set; }

	/// <summary>The idle animation its setup gives it, which scripts ask after.</summary>
	[Property] public int VerticalAngle { get; set; }
	[Property] public int TeamScanDistance { get; set; }
	[Property] public int NaturalAnim { get; set; }

	/// <summary>How far it can see, in hundreds of the game's units, as its level gives it.</summary>
	[Property] public int ViewDistance { get; set; } = 30;

	[Property] public PdBody Body { get; set; }
	[Property] public string IdleClip { get; set; }
	[Property] public float IdleRate { get; set; } = 1;
	[Property] public string WalkClip { get; set; }
	[Property] public string RunClip { get; set; }
	[Property] public string DeathClip { get; set; }

	/// <summary>Several ways of falling; one is picked each time. Empty leaves the one above.</summary>
	[Property] public List<string> DeathClips { get; set; } = new();

	/// <summary>
	/// The model's hit boxes, as the game tests a shot against them: the bone each hangs from, the
	/// part of the body it is (PdHits), and its corners in that bone's own frame.
	/// </summary>
	[Property] public List<string> HitBones { get; set; } = new();
	[Property] public List<int> HitParts { get; set; } = new();
	[Property] public List<Vector3> HitMins { get; set; } = new();
	[Property] public List<Vector3> HitMaxs { get; set; } = new();

	/// <summary>A person, who reacts to being shot by the game's tables; and whether a man, for the cries.</summary>
	[Property] public bool Person { get; set; }
	[Property] public bool Male { get; set; } = true;

	/// <summary>Cries and thuds are handed out in turn among everyone, as the game does.</summary>
	static readonly PdPainTurns Turns = new();

	int _struckPart = PdHits.Torso;
	Vector3 _struckFrom;
	SoundHandle _cry;

	/// <summary>Which part of the body a shot from here to there struck: the first hit box its line passes through.</summary>
	int Struck( Vector3 from, Vector3 at )
	{
		var renderer = Body.IsValid() ? Body.Renderer : null;
		if ( !renderer.IsValid() || HitBones.Count == 0 ) return PdHits.Torso;

		var line = at - from;
		if ( line.Length < 0.01f ) line = renderer.WorldRotation.Backward;
		var direction = line.Normal;

		int best = -1, nearest = -1;
		float bestEntry = float.MaxValue, nearestDistance = float.MaxValue;
		for ( int i = 0; i < HitBones.Count && i < HitParts.Count && i < HitMins.Count && i < HitMaxs.Count; i++ )
		{
			if ( !renderer.TryGetBoneTransform( HitBones[i], out var bone ) ) continue;
			var inverse = bone.Rotation.Inverse;
			var origin = inverse * (from - bone.Position);
			var heading = inverse * direction;
			Vector3 min = HitMins[i] - 1, max = HitMaxs[i] + 1;

			// Where the line enters and leaves the box, axis by axis.
			float enter = float.MinValue, leave = float.MaxValue;
			bool misses = false;
			for ( int axis = 0; axis < 3 && !misses; axis++ )
			{
				float o = origin[axis], d = heading[axis];
				if ( System.MathF.Abs( d ) < 1e-6f ) { misses = o < min[axis] || o > max[axis]; continue; }
				float t1 = (min[axis] - o) / d, t2 = (max[axis] - o) / d;
				if ( t1 > t2 ) (t1, t2) = (t2, t1);
				enter = System.MathF.Max( enter, t1 );
				leave = System.MathF.Min( leave, t2 );
			}
			if ( !misses && enter <= leave && leave >= 0 && enter < bestEntry ) (best, bestEntry) = (i, enter);

			var centre = bone.Position + bone.Rotation * ((HitMins[i] + HitMaxs[i]) * 0.5f);
			float distance = centre.Distance( at );
			if ( distance < nearestDistance ) (nearest, nearestDistance) = (i, distance);
		}

		int chosen = best >= 0 ? best : nearest;
		return chosen >= 0 ? HitParts[chosen] : PdHits.Torso;
	}

	protected override void OnDamaging( IDamageable.DamageEvent hit )
	{
		base.OnDamaging( hit );
		if ( IsDead ) return;
		if ( hit.DamageInfo is { } impact && impact.Tags.Contains( "fall" ) && GetComponent<BoxCollider>() is { } hull )
		{
			var offset = impact.Position - WorldPosition;
			if ( !PdHits.LocalFall( offset.x, offset.y, offset.z, hull.Scale.x * 0.5f, hull.Scale.z ) )
			{
				hit.Cancelled = true;
				hit.AcceptedDamage = 0;
				return;
			}
		}
		if ( Actor is { } actor && (actor.ChrFlags & 0x10) != 0 )
		{
			hit.AcceptedDamage = 0;
			return;
		}
		var shooter = hit.Instigator.IsValid() ? hit.Instigator : hit.DamageInfo.Attacker;
		bool general = false;
		if ( ScriptHit < 0 && !hit.DamageInfo.IsExplosion && Actor is { } recipient && shooter.IsValid() &&
			shooter.Components.GetInAncestorsOrSelf<PdGuard>() is { Scripted: true, Actor: { } gunner } other &&
			other != this && PdDirector.Of( Scene ) is { } stage && !stage.Stage.StartsWith( "mp_" ) )
		{
			if ( !PdHits.GuardImpact( gunner.ChrFlags, gunner.Team, recipient.Team, other.Enemy == GameObject ) )
			{
				hit.AcceptedDamage = 0;
				hit.Cancelled = true;
				return;
			}
			general = true;
		}
		if ( !Person || hit.DamageInfo is not { } info )
		{
			if ( Actor is not null ) hit.AcceptedDamage = Actor.Absorb( hit.AcceptedDamage );
			return;
		}

		// Where it struck decides how much it hurts (chrDamage), and the game's sound of a bullet striking.
		_struckPart = ScriptHit >= 0 ? ScriptHit : general ? PdHits.Torso : Struck( info.Origin, info.Position );
		_struckFrom = info.Origin;
		// The director already applies the campaign's outgoing damage scale.
		// Only a player shooting an unshielded character gets the x25 bonus.
		bool playerShot = !info.IsExplosion && shooter.IsValid() &&
			shooter.Components.GetInAncestorsOrSelf<PlayerController>().IsValid();
		int difficulty = Scripted ? 1 : PdGun.Difficulty;
		hit.AcceptedDamage *= PdHits.DamageScale( general ? PdHits.General : _struckPart, difficulty, playerShot, Actor is { Shield: > 0 } );
		if ( Actor is not null && ScriptHit != 200 ) hit.AcceptedDamage = Actor.Absorb( hit.AcceptedDamage );
		if ( !info.IsExplosion ) PdSfx.Play( PdHits.StruckSound, info.Position );
	}

	/// <summary>A cry of pain, or now and then a gurgle for a shot to the head; not over one still sounding (chrChoke).</summary>
	void Cry()
	{
		if ( _cry.IsValid() && !_cry.IsStopped ) return;
		int sound = _struckPart == PdHits.Head && Game.Random.Int( 0, 7 ) == 0 ? Game.Random.FromArray( PdHits.Gurgles ) : Turns.Next( Male );
		_cry = PdSfx.Play( sound, WorldPosition + Vector3.Up * 60 );
	}

	/// <summary>Staggers from a hit, with the animation the game's table gives for that part of the body (chrBeginArgh).</summary>
	void Stagger()
	{
		var row = PdHits.ChooseStagger( _struckPart, Game.Random.Int( 0, 999 ) );
		int frames = row.EndFrame > 0 ? row.EndFrame : GameMount.Current?.Animations is { } all && row.Animation < all.All.Count ? all.All[row.Animation].Frames : 30;
		float rate = row.Speed / 0.5f;
		if ( Movement.IsValid() ) Movement.Stop();
		Play( row.Animation, frames / (30f * rate), rate );
	}

	/// <summary>Which way round from where it faces the shot came: 0 from in front, pi from behind.</summary>
	float AngleShotFrom()
	{
		var to = (_struckFrom - WorldPosition).WithZ( 0 );
		if ( to.Length < 0.01f ) return 0;
		return System.MathF.Acos( System.Math.Clamp( Vector3.Dot( to.Normal, WorldRotation.Forward.WithZ( 0 ).Normal ), -1, 1 ) );
	}

	/// <summary>Which of the game's four guard voices it speaks with: three men's and a woman's.</summary>
	[Property] public int Voice { get; set; }

	/// <summary>When it last said something, so that it does not talk over itself.</summary>
	public RealTimeSince LastSpoke { get; set; } = 100;

	/// <summary>How fast the walk and run animations cover ground at their own pace.</summary>
	[Property] public float WalkPace { get; set; } = 60;
	[Property] public float RunPace { get; set; } = 140;

	/// <summary>Run by a level's scripts: s&box's own decisions about what to do are switched off, and it does what the script says.</summary>
	internal int SpecialDeath;
	[Property] public int Chair { get; set; } = -1;
	internal int ScriptHit = -1;
	[Property] public int GunNumber { get; set; } = -1;
	internal int HeldNumber => Disarmed ? -1 : GunNumber;
	internal PdActor Actor { get; set; }
	public bool Scripted { get; set; }

	public bool IsDead { get; private set; }

	/// <summary>The gun prefab it lets fall when it dies, if the player could pick up what it carries.</summary>
	[Property] public string DropsGun { get; set; }

	/// <summary>Who a script has told it to fight, if anyone.</summary>
	public GameObject Enemy { get; private set; }

	internal Vector3 AimPoint( bool eyes = false )
	{
		if ( GetComponent<BoxCollider>() is not { } box ) return WorldPosition + Vector3.Up * (eyes ? 60 : 50);
		var bottom = box.Center - Vector3.Up * box.Scale.z * 0.5f;
		return WorldPosition + bottom + Vector3.Up * PdSight.AimHeight( box.Scale.z, eyes );
	}

	/// <summary>Whether it is in the middle of an attack a script started (the game's attack action), until stopped or told otherwise.</summary>
	public bool Attacking { get; set; }
	GameObject _aim;
	int _rounds = -1;
	TimeUntil _attackOver;

	/// <summary>Give control back to the script after a burst. Aiming alone
	/// waits for try_modify_attack. An obstructed shot must also time out.</summary>
	internal void Attack( GameObject target, int flags )
	{
		int rounds = PdAttackOrder.Shots( flags, Game.Random.Int( 0, 3 ) );
		Fight( rounds > 0 ? target : null );
		_aim = target;
		Attacking = true;
		if ( rounds == 0 ) return;
		_rounds = rounds;
		_attackOver = 2.5f;
	}

	internal void Fired()
	{
		if ( _rounds > 0 ) _attackOver = --_rounds > 0 ? 1.5f : 0.08f;
	}

	bool _saidFight;
	string _clip;
	TimeUntil _clipDone;

	public bool IsMoving => !IsDead && (HoverPatrol && (IsPatrolling || _hoverGoal.HasValue) || _walk is not null || Movement.IsValid() && Movement.IsMoving);

	// A fixed marker replaces the previous patrol. After combat the native
	// agent may have no route for a frame, or the authored route may only
	// contain the destination. The script must still see an active order.
	internal void GoToPad( Vector3 place, float speed )
	{
		_route = null;
		GoTo( place, speed, true );
	}

	/// <summary>Walk, jog or run to a place.</summary>
	public void GoTo( Vector3 place, float speed ) => GoTo( place, speed, false );

	void GoTo( Vector3 place, float speed, bool fixedPad )
	{
		if ( Attacking || Enemy.IsValid() ) Fight( null );
		if ( IsDead || !Movement.IsValid() ) return;
		if ( HoverPatrol )
		{
			_hoverPosition ??= WorldPosition;
			_hoverGoal = place;
			_walkSpeed = speed;
			_route = null;
			Movement.Stop();
			return;
		}
		if ( _walk is not null && _walk[^1].At.Distance( place ) < 18 && _walkSpeed == speed ) return;
		_walk = Scripted ? PdDirector.Of( Scene )?.WalkRoute( WorldPosition, place ) : null;
		if ( fixedPad && _walk is null ) _walk = new() { (place, null) };
		_walkIndex = 0;
		_walkSpeed = speed;
		if ( _walk is null ) Movement.MoveTo( place, 12, speed, null );
		else StartLeg();
	}

	public void Halt()
	{
		if ( Attacking || Enemy.IsValid() ) Fight( null );
		if ( Movement.IsValid() ) Movement.Stop();
		_clip = null;
		_route = null;
		_hoverGoal = null;
		_walk = null;
	}

	/// <summary>The files of its body and head, so that a script can make another like it. 0 for a head picked to suit.</summary>
	[Property] public int BodyFile { get; set; }
	[Property] public int HeadFile { get; set; }

	/// <summary>Told when it is hurt, so that whoever runs its script can switch it to the one for that.</summary>
	public System.Action Hurt { get; set; }

	/// <summary>Told when it dies, and whether the player killed it.</summary>
	public System.Action Died { get; set; }

	/// <summary>How well it hears, in thousandths (the setup's hear scale); 1000 is the game's usual.</summary>
	[Property] public int HearScale { get; set; } = 1000;

	List<Vector3> _route;
	int _next;
	Vector3? _hoverPosition, _hoverGoal;

	internal void MoveToMark( Vector3 point )
	{
		if ( HoverPatrol ) _hoverPosition = point;
		WorldPosition = point;
		if ( GetComponent<NavMeshAgent>() is { } agent && agent.Active ) agent.SetAgentPosition( point );
	}

	[Property] public bool HoverPatrol { get; set; }
	public bool IsPatrolling => _route is not null;

	/// <summary>Walk a round of places, over and over.</summary>
	public void Patrol( List<Vector3> route )
	{
		if ( Attacking || Enemy.IsValid() ) Fight( null );
		if ( route is null || route.Count == 0 ) return;
		(_route, _next) = (route, 0);
		if ( HoverPatrol )
		{
			_hoverPosition = WorldPosition;
			_hoverGoal = null;
			Fight( null );
			Movement?.Stop();
			_walk = null;
			return;
		}
		GoTo( _route[0], WalkPace );
	}

	protected override void OnDamaged( IDamageable.DamageEvent hit )
	{
		base.OnDamaged( hit );
		if ( PdDirector.TraceCharacter >= 0 && Actor is { } actor &&
			(actor.Number == PdDirector.TraceCharacter || actor.CountsAsCasualty) && hit.AcceptedDamage > 0 )
			Log.Info( $"Perfect Dark: #{actor.Number} took {hit.AcceptedDamage} from {hit.DamageInfo.Attacker?.Name}, health {Health}" );
		if ( Scripted && hit.AcceptedDamage > 0 ) Hurt?.Invoke();

		// Every hit draws a cry; one that does not kill draws a stagger too.
		if ( Person && hit.AcceptedDamage > 0 && !IsDead )
		{
			Cry();
			// An armour hit must not stop the current walk or cancel a
			// scripted interaction, particularly while opening a door.
			if ( Health >= 1 && Actor?.HasArmour( MaxHealth, Health ) != true ) Stagger();
		}
	}

	/// <summary>Start, or stop, fighting someone. Null stops.</summary>
	public void Fight( GameObject enemy )
	{
		_aim = enemy;
		_rounds = -1;
		Attacking = enemy.IsValid();
		if ( Enemy == enemy ) return;
		Enemy = enemy;
		if ( enemy.IsValid() ) _walk = null;
		if ( enemy.IsValid() ) SetRelationship( enemy, Disposition.Hostile, 10 );
		if ( enemy.IsValid() && !_saidFight )
		{
			_saidFight = true;
			Log.Info( $"Perfect Dark: {GameObject.Name} told to fight {enemy.Name}; weapon {(Weapon.IsValid() ? Weapon.GameObject.Name : "none")}" );
		}
		EndCurrentSchedule();
	}

	/// <summary>Play one of the body's animations by the game's number for it, for this long.</summary>
	public void Play( int animation, float seconds, float rate = 1 )
	{
		if ( Attacking || Enemy.IsValid() ) Fight( null );
		_clipNumber = animation;
		(_clip, _clipDone, _clipRate) = ($"anim_{animation:x4}", seconds, rate);
	}

	int _clipNumber;
	internal int CurrentAnimation => IsPlaying ? _clipNumber : NaturalAnim;
	float _clipRate = 1;

	public bool IsPlaying => _clip is not null && !_clipDone;

	protected override Sandbox.Npcs.Schedules.BaseSchedule SelectSchedule()
	{
		if ( !Scripted ) return base.SelectSchedule();

		if ( !Disarmed && Enemy.IsValid() && Weapon.IsValid() )
		{
			var fight = GetSchedule<Sandbox.Npcs.Schedules.CombatEngageSchedule>();
			fight.Target = Enemy;
			fight.Weapon = Weapon;
			return fight;
		}
		return GetSchedule<PdStandBy>();
	}

	internal bool Subdued { get; private set; }
	internal System.Action KnockedOut { get; set; }

	// A finishing pistol strike can subdue a human without firing their
	// death script or incrementing the kill count.
	internal bool TrySubdue( float damage )
	{
		if ( IsProxy || IsDead || Subdued || !Person || !Scripted || Health > damage ||
			damage <= 0 || DeathClip is null || !Body.IsValid() || !Body.Renderer.IsValid() ) return false;
		Subdued = true;
		Halt();
		DropGun();
		KnockedOut?.Invoke();
		CreateRagdoll();
		GameObject.Enabled = false;
		return true;
	}

	protected override void OnDeath( IDamageable.DeathEvent death )
	{
		if ( Person && !IsDead ) Cry();
		if ( !IsDead ) Died?.Invoke();
		if ( !IsDead ) DropGun();
		IsDead = true;
		base.OnDeath( death );
	}

	/// <summary>Lets the gun in its hand fall where it stands, as one the player can pick up (chrDropItems).</summary>
	internal void DropGun()
	{
		if ( Disarmed || string.IsNullOrEmpty( DropsGun ) || IsProxy ) return;
		var at = new Transform( WorldPosition + Vector3.Up * 30 + WorldRotation.Forward * 10, WorldRotation );
		// The path overload of Clone only sees local files. GetPrefab
		// resolves the mounted resource and loads the pickup into this scene.
		var template = GameObject.GetPrefab( DropsGun );
		var dropped = template.IsValid() ? template.Clone( at, null, true, template.Name ) : null;
		if ( !dropped.IsValid() ) return;
		// A loose pickup can be knocked aside, even in a narrow corridor.
		// Walking traces must not repeatedly hit a gun being pushed along.
		dropped.Tags.Add( "pd_loose_gun" );
		LooseGun = dropped;
		Disarmed = true;
		if ( Body.IsValid() && Body.Gun.IsValid() ) Body.Gun.Enabled = false;
		EndCurrentSchedule();
	}

	internal bool Disarmed { get; private set; }
	internal void Rearm()
	{
		Disarmed = false;
		LooseGun = null;
		EndCurrentSchedule();
	}

	public bool CanPress( Component.IPressable.Event e )
	{
		if ( IsDead || Subdued || Disarmed || !Person || !Scripted || string.IsNullOrEmpty( DropsGun ) ) return false;
		var player = e.Source?.GameObject?.Components.GetInAncestorsOrSelf<PlayerController>();
		return player.IsValid() && player.WorldPosition.Distance( WorldPosition ) <= 62
			&& PdDirector.Of( Scene )?.FriendOfPlayer( this ) == false;
	}

	public bool Press( Component.IPressable.Event e )
	{
		if ( IsProxy || !CanPress( e ) || PdDirector.Of( Scene ) is not { } director ) return false;
		var player = e.Source.GameObject.Components.GetInAncestorsOrSelf<PlayerController>();
		var hand = WorldPosition + Vector3.Up * 40;
		if ( Scene.Trace.Ray( player.EyePosition, hand ).IgnoreGameObjectHierarchy( player.GameObject )
			.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger" ).Run().Hit ) return false;
		if ( !director.Disarm( this, player ) ) return false;
		Disarmed = true;
		if ( Body.IsValid() && Body.Gun.IsValid() ) Body.Gun.Enabled = false;
		Fight( null );
		Halt();
		EndCurrentSchedule();
		return true;
	}

	internal GameObject LooseGun { get; private set; }
	internal bool GunAvailable => LooseGun.IsValid() && LooseGun.Active &&
		LooseGun.GetComponent<PdGun>() is { } gun && !gun.Inventory.IsValid();

	internal bool RecoverGun()
	{
		if ( IsDead || IsProxy || !GunAvailable || WorldPosition.Distance( LooseGun.WorldPosition ) > 90 ) return false;
		LooseGun.Destroy();
		LooseGun = null;
		Disarmed = false;
		if ( Body.IsValid() && Body.Gun.IsValid() ) Body.Gun.Enabled = true;
		EndCurrentSchedule();
		return true;
	}

	GameObject _prey;
	Vector3 _launch, _landing;
	TimeSince _launched;
	float _duration;
	bool _struck;

	// Mini Skedar command 018e. Verify the landing and sweep the arc each
	// frame so the attack cannot go through a closing door.
	internal bool TryPounce( GameObject target, int minimum, int maximum )
	{
		if ( IsDead || _prey.IsValid() || !target.IsValid() || !GameObject.Active ) return false;
		var delta = (target.WorldPosition - WorldPosition).WithZ( 0 );
		if ( delta.Length < minimum * 10 || delta.Length > maximum * 10 ) return false;
		var aim = target.WorldPosition - delta.Normal * 24;
		var ground = Scene.Trace.Ray( aim + Vector3.Up * 30, aim - Vector3.Up * 30 )
			.IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( target ).WithoutTags( "trigger" ).Run();
		if ( !ground.Hit || ground.Normal.z < 0.7f || System.MathF.Abs( ground.EndPosition.z - WorldPosition.z ) > 30 ) return false;
		Halt();
		_launch = WorldPosition;
		_landing = ground.EndPosition;
		_duration = System.Math.Clamp( delta.Length / 300, 0.25f, 0.55f );
		_prey = target;
		_launched = 0;
		_struck = false;
		return true;
	}

	void Pounce()
	{
		float t = System.Math.Clamp( _launched / _duration, 0, 1 );
		var next = _launch + (_landing - _launch) * t + Vector3.Up * (4 * 32 * t * (1 - t));
		var chest = Vector3.Up * 16;
		var hit = Scene.Trace.Ray( WorldPosition + chest, next + chest ).Radius( 10 )
			.IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( _prey ).WithoutTags( "trigger" ).Run();
		if ( hit.Hit || hit.StartedSolid ) { _prey = null; return; }
		WorldPosition = next;
		if ( !_struck && t > 0.5f && next.Distance( _prey.WorldPosition ) < 48 &&
			_prey.Components.GetInAncestorsOrSelf<IDamageable>() is { } victim )
		{
			var line = Scene.Trace.Ray( next + chest, _prey.WorldPosition + chest ).IgnoreGameObjectHierarchy( GameObject )
				.IgnoreGameObjectHierarchy( _prey ).WithoutTags( "trigger" ).Run();
			if ( !line.Hit )
			{
				_struck = true;
				victim.OnDamage( new DamageInfo( 10, GameObject, GameObject ) { Position = next } );
			}
		}
		if ( t >= 1 ) _prey = null;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( IsProxy || !Body.IsValid() ) return;

		// Flying devices are guided by their own controls or the cartridge's
		// aerial path. The ground agent and dynamic body must not pull them off it.
		if ( (IsCamSpy || HoverPatrol) && !IsDead && GetComponent<Rigidbody>()?.PhysicsBody is { } rigid && rigid.MotionEnabled )
			rigid.MotionEnabled = false;

		if ( !IsDead && Attacking )
		{
			bool available = _aim.IsValid() && _aim.Active && _aim.GetComponent<PdGuard>() is not ( { IsDead: true } or { Subdued: true } );
			if ( PdAttackOrder.Finished( _aim is not null, available, _rounds >= 0 && _attackOver ) ) Fight( null );
		}
		if ( !IsDead && _prey.IsValid() ) { Pounce(); return; }

		if ( !IsDead && _standingHeight > 0 ) FitUnderCeiling( Vector3.Zero );
		if ( !IsDead && _walk is not null && Movement.IsValid() ) ContinueWalk();

		// On patrol: on arriving at one place, set off for the next.
		if ( HoverPatrol && !IsDead )
		{
			// The Chicago robot's route is overhead, up to 217 cm above the
			// pavement. Ground navigation cannot arrive at those patrol points.
			// A kinematic body's contact velocity can outlive the last turn.
			// Integrate from the path position, independent of ground physics.
			var pos = _hoverPosition ?? WorldPosition;
			var goal = _route is not null ? _route[_next] : _hoverGoal ?? pos;
			var to = goal - pos;
			float pace = _route is not null ? WalkPace : _walkSpeed;
			float step = System.Math.Min( pace * Time.Delta, to.Length );
			if ( to.Length > 0.1f )
			{
				var direction = to.Normal;
				var next = pos + direction * step;
				if ( _hoverGoal.HasValue )
				{
					var trace = Scene.Trace.Ray( pos, next ).Radius( 10 ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger" ).Run();
					if ( trace.Hit || trace.StartedSolid ) { _hoverGoal = null; next = pos; }
				}
				pos = next;
				if ( to.WithZ( 0 ).Length > 0.1f ) WorldRotation = Rotation.LookAt( to.WithZ( 0 ).Normal );
			}
			WorldPosition = pos;
			_hoverPosition = pos;
			if ( to.Length <= step + 1 )
			{
				if ( _route is not null ) _next = (_next + 1) % _route.Count;
				else _hoverGoal = null;
			}
		}
		else if ( _route is not null && !IsDead && !Enemy.IsValid() &&
			(_route[_next] - WorldPosition).WithZ( 0 ).Length < 25 && System.Math.Abs( _route[_next].z - WorldPosition.z ) < 64 )
		{
			_next = (_next + 1) % _route.Count;
			GoTo( _route[_next], WalkPace );
		}

		if ( _clip is not null )
		{
			if ( _clipDone ) _clip = null;
			else
			{
				(Body.Clip, Body.Rate, Body.Loop) = (_clip, _clipRate, false);
				return;
			}
		}

		float speed = GetVelocity( GameObject ).WithZ( 0 ).Length;
		if ( speed < 5 || WalkClip is null )
		{
			(Body.Clip, Body.Rate) = (IdleClip, IdleRate);
		}
		else if ( RunClip is null || speed < (WalkPace + RunPace) * 0.5f )
		{
			(Body.Clip, Body.Rate) = (WalkClip, System.Math.Clamp( speed / System.Math.Max( WalkPace, 1 ), 0.5f, 2 ));
		}
		else
		{
			(Body.Clip, Body.Rate) = (RunClip, System.Math.Clamp( speed / System.Math.Max( RunPace, 1 ), 0.5f, 2 ));
		}
		Body.Loop = true;
	}

	protected override GameObject CreateRagdoll()
	{
		// These models have no physics bodies to go limp with, so the body plays its falling
		// animation where it stood and is cleared away after a while.
		if ( DeathClip is null || !Body.IsValid() || !Body.Renderer.IsValid() ) return base.CreateRagdoll();

		var corpse = new GameObject( true, $"{DisplayName} body" ) { WorldTransform = Body.Renderer.WorldTransform };
		var skin = corpse.AddComponent<SkinnedModelRenderer>();
		skin.Model = Body.Renderer.Model;

		corpse.AddComponent<PdShaded>();
		var fallen = corpse.AddComponent<PdBody>();
		fallen.Renderer = skin;
		fallen.Loop = false;

		if ( Person )
		{
			// A fall for where the shot struck and where it came from, with thuds as the body lands
			// (chrBeginDeath, chrTickDie). The game leaves the dead where they fall.
			var row = PdDirector.Of( Scene )?.DeathRow( this ) ?? PdHits.ChooseFall( _struckPart, AngleShotFrom(), Game.Random.Int( 0, 4 ), Game.Random.Int( 0, 999 ) );
			float rate = row.Speed / 0.5f;
			fallen.Clip = $"anim_{row.Animation:x4}";
			fallen.Rate = rate;
			if ( row.Thud1 >= 0 ) { fallen.ThudTimes.Add( row.Thud1 / (30f * rate) ); fallen.ThudSounds.Add( Turns.Thud() ); }
			if ( row.Thud2 >= 0 ) { fallen.ThudTimes.Add( row.Thud2 / (30f * rate) ); fallen.ThudSounds.Add( PdPainTurns.SecondThud ); }
		}
		else
		{
			fallen.Clip = DeathClips.Count > 0 ? Game.Random.FromList( DeathClips ) : DeathClip;
			fallen.Lifetime = 30;
		}

		if ( Body.Head.IsValid() )
		{
			var head = new GameObject( corpse, true, "Head" ).AddComponent<ModelRenderer>();
			head.Model = Body.Head.Model;
			fallen.Head = head;
			fallen.HeadBone = Body.HeadBone;
		}

		if ( Networking.IsActive ) corpse.NetworkSpawn();
		return corpse;
	}
}

/// <summary>What a scripted character does between orders: nothing. Its script moves it.</summary>
public sealed class PdStandBy : Sandbox.Npcs.Schedules.BaseSchedule
{
	// Something to be doing, so that the character is not asked what to do next every frame.
	protected override void OnStart() => AddTask( new Sandbox.Npcs.Tasks.WaitTask( 1 ) );
}
