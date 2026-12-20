using PerfectDark.Formats;
using Sandbox.Npcs;

namespace PerfectDark;

/// <summary>
/// A character from the cartridge as an ordinary s&box NPC. What it does (looking, chasing,
/// shooting, taking damage) is s&box's stock behaviour; this picks which of the model's
/// animations to show for it, and leaves a body that falls over when it dies.
/// </summary>
public sealed class PdGuard : BaseCombatNpc
{
	/// <summary>For a character a level placed: the number its scripts know it by, the id of the script it starts on, and its side.</summary>
	[Property] public int Number { get; set; } = -1;
	[Property] public int Script { get; set; } = -1;

	/// <summary>Put there by a level (or one of its scripts), not spawned by hand from the menu.</summary>
	[Property] public bool Placed { get; set; }
	[Property] public int Team { get; set; }
	[Property] public int Squadron { get; set; }

	/// <summary>The idle animation its setup gives it, which scripts ask after.</summary>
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
		if ( !Person || hit.DamageInfo is not { } info || IsDead ) return;

		// Where it struck decides how much it hurts (chrDamage), and the game's sound of a bullet striking.
		_struckPart = Struck( info.Origin, info.Position );
		_struckFrom = info.Origin;
		hit.AcceptedDamage *= PdHits.DamageScale( _struckPart, PdGun.Difficulty );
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
	public bool Scripted { get; set; }

	public bool IsDead { get; private set; }

	/// <summary>The gun prefab it lets fall when it dies, if the player could pick up what it carries.</summary>
	[Property] public string DropsGun { get; set; }

	/// <summary>Who a script has told it to fight, if anyone.</summary>
	public GameObject Enemy { get; private set; }

	/// <summary>Whether it is in the middle of an attack a script started (the game's attack action), until stopped or told otherwise.</summary>
	public bool Attacking { get; set; }

	bool _saidFight;
	string _clip;
	TimeUntil _clipDone;

	public bool IsMoving => Movement.IsValid() && Movement.IsMoving;

	/// <summary>Walk, jog or run to a place.</summary>
	public void GoTo( Vector3 place, float speed )
	{
		Attacking = false;     // a new order ends an attack
		if ( IsDead || !Movement.IsValid() ) return;
		Movement.MoveTo( place, 12, speed, null );
	}

	public void Halt()
	{
		Attacking = false;     // a new order ends an attack
		if ( Movement.IsValid() ) Movement.Stop();
		_clip = null;
		_route = null;
	}

	/// <summary>The files of its body and head, so that a script can make another like it. 0 for a head picked to suit.</summary>
	[Property] public int BodyFile { get; set; }
	[Property] public int HeadFile { get; set; }

	/// <summary>Told when it is hurt, so that whoever runs its script can switch it to the one for that.</summary>
	public System.Action Hurt { get; set; }

	/// <summary>Told when it dies, and whether the player killed it.</summary>
	public System.Action<bool> Died { get; set; }

	/// <summary>How well it hears, in thousandths (the setup's hear scale); 1000 is the game's usual.</summary>
	[Property] public int HearScale { get; set; } = 1000;

	List<Vector3> _route;
	int _next;

	public bool IsPatrolling => _route is not null;

	/// <summary>Walk a round of places, over and over.</summary>
	public void Patrol( List<Vector3> route )
	{
		Attacking = false;     // a new order ends an attack
		if ( route is null || route.Count == 0 ) return;
		(_route, _next) = (route, 0);
		GoTo( _route[0], WalkPace );
	}

	protected override void OnDamaged( IDamageable.DamageEvent hit )
	{
		base.OnDamaged( hit );
		if ( Scripted && hit.AcceptedDamage > 0 ) Hurt?.Invoke();

		// Every hit draws a cry; one that does not kill draws a stagger too.
		if ( Person && hit.AcceptedDamage > 0 && !IsDead )
		{
			Cry();
			if ( Health >= 1 ) Stagger();
		}
	}

	/// <summary>Start, or stop, fighting someone. Null stops.</summary>
	public void Fight( GameObject enemy )
	{
		Attacking = enemy.IsValid();
		if ( Enemy == enemy ) return;
		Enemy = enemy;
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
		Attacking = false;     // a new order ends an attack
		(_clip, _clipDone, _clipRate) = ($"anim_{animation:x4}", seconds, rate);
	}

	float _clipRate = 1;

	public bool IsPlaying => _clip is not null && !_clipDone;

	protected override Sandbox.Npcs.Schedules.BaseSchedule SelectSchedule()
	{
		if ( !Scripted ) return base.SelectSchedule();

		if ( Enemy.IsValid() && Weapon.IsValid() )
		{
			var fight = GetSchedule<Sandbox.Npcs.Schedules.CombatEngageSchedule>();
			fight.Target = Enemy;
			fight.Weapon = Weapon;
			return fight;
		}
		return GetSchedule<PdStandBy>();
	}

	protected override void OnDeath( IDamageable.DeathEvent death )
	{
		if ( Person && !IsDead ) Cry();
		if ( !IsDead ) Died?.Invoke( death.DamageInfo?.Attacker?.Components.GetInAncestorsOrSelf<PlayerController>() is not null );
		if ( !IsDead ) DropGun();
		IsDead = true;
		base.OnDeath( death );
	}

	/// <summary>Lets the gun in its hand fall where it stands, as one the player can pick up (chrDropItems).</summary>
	void DropGun()
	{
		if ( string.IsNullOrEmpty( DropsGun ) || IsProxy ) return;
		var at = new Transform( WorldPosition + Vector3.Up * 30 + WorldRotation.Forward * 10, WorldRotation );
		var dropped = GameObject.Clone( DropsGun, at, null, true, "Dropped gun" );
		if ( dropped.IsValid() && Body.IsValid() && Body.Gun.IsValid() ) Body.Gun.Enabled = false;
		DropsGun = null;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( IsProxy || !Body.IsValid() ) return;

		// On patrol: on arriving at one place, set off for the next.
		if ( _route is not null && !IsDead && !Enemy.IsValid() && WorldPosition.Distance( _route[_next] ) < 40 )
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
			var row = PdHits.ChooseFall( _struckPart, AngleShotFrom(), Game.Random.Int( 0, 4 ), Game.Random.Int( 0, 999 ) );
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
