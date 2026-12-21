using PerfectDark.Formats;
namespace PerfectDark;

/// <summary>
/// A gun from the cartridge as an ordinary s&box weapon. The shooting is s&box's own: this says
/// where the gun sits in view and makes it jump when fired, by the amounts the cartridge gives.
/// </summary>
public sealed partial class PdGun : BaseCombatWeapon
{
	/// <summary>s&box's own first-person arms, which "sandbox" stands for in the setting below.</summary>
	public const string SandboxArms = "weapons/shared/first_person/v_first_person_arms_human.vmdl";

	/// <summary>
	/// Which hands hold the guns in view. "sandbox" for s&box's own arms; the path of any arms model
	/// with the same bones (a .vmdl); the name of one of the cartridge's hand models; or "game" for
	/// the cartridge's usual ones.
	/// </summary>
	[ConVar( "perfectdark.hands", ConVarFlags.Saved, Help = "Hands holding Perfect Dark guns: sandbox, a first-person arms .vmdl path, game, or a hand model from the game such as hand_jofrock (the log lists them when the mount loads)." )]
	public static string Hands { get; set; } = "sandbox";

	/// <summary>Whether levels run their scripts. Off leaves a level as its rooms, objects and people with nothing happening.</summary>
	[ConVar( "perfectdark.scripts", ConVarFlags.Saved, Help = "Run Perfect Dark levels' own scripts (1) or leave levels still (0). Takes effect when a level is loaded." )]
	public static bool Scripts { get; set; } = true;

	/// <summary>Which difficulty levels are played at: it decides which objectives and which placed characters a level has.</summary>
	[ConVar( "perfectdark.difficulty", ConVarFlags.Saved, Help = "Difficulty for Perfect Dark levels: 0 Agent, 1 Special Agent, 2 Perfect Agent. Takes effect when a level is loaded." )]
	public static int Difficulty { get; set; } = 0;

	/// <summary>The outside arms model the setting asks for, or null if it asks for the game's own hands.</summary>
	public static string OutsideArms
	{
		get
		{
			// Nothing set means the default. (An earlier build saved an empty value; it must not win.)
			string value = (Hands ?? "").Trim();
			if ( value.Length == 0 || value.Equals( "sandbox", System.StringComparison.OrdinalIgnoreCase ) ) return SandboxArms;
			bool plain = value.Length is > 5 and <= 256 && value.EndsWith( ".vmdl", System.StringComparison.OrdinalIgnoreCase ) && !value.Contains( ".." )
				&& value.All( c => char.IsAsciiLetterOrDigit( c ) || c is '_' or '-' or '.' or '/' or ':' );
			return plain ? value : null;
		}
	}

	/// <summary>Where the gun is held in view: forward, left and up from the eye.</summary>
	[Property] public Vector3 ViewOffset { get; set; }

	/// <summary>How far back the gun jumps on a shot, and how many degrees its muzzle rises.</summary>
	/// <summary>How soon a fresh press of the trigger may fire again; negative for an automatic, which only fires at its rate.</summary>
	[Property] public float TapDelay { get; set; } = -1;

	protected override void OnControl()
	{
		if ( Holder is PlayerController player && PdDirector.Of( Scene ) is { } director &&
			(director.Passive || director.Piloting || director.Throwing || director.Cinematic || director.UnderDirection( player )) ) return;
		// A fresh press of a single-shot gun may come before a held trigger would fire again.
		if ( _secondLeft == 0 && !IsReloading && Input.Pressed( "attack1" ) && NextPrimaryFire > 0 && PdWeapon.MayTapEarly( TimeSinceShoot, TapDelay, PrimaryDelay, NextPrimaryFire, _shotPending ) ) SetNextPrimaryFire( 0 );
		base.OnControl();
	}

	[Property] public float KickBack { get; set; }
	[Property] public float KickUp { get; set; }

	/// <summary>Ticks of a sixtieth of a second the kick takes going out and coming back.</summary>
	/// <summary>Whether the gun is an automatic: it shakes while firing and kicks once when it stops.</summary>
	[Property] public bool Automatic { get; set; }

	/// <summary>How far an automatic shakes each way while firing: forward, side, up.</summary>
	[Property] public Vector3 Shake { get; set; }

	bool _firing;
	TimeSince _stopped = 999;

	/// <summary>Still firing: the trigger is held and the last round went no longer ago than the gun's rate allows.</summary>
	bool Firing => Automatic && Input.Down( "attack1" ) && TimeSinceShoot < PrimaryDelay * 2 + 0.05f;

	[Property] public int KickOutTicks { get; set; }
	[Property] public int KickBackTicks { get; set; }

	/// <summary>How loud the gun is, from its first function's noise settings.</summary>
	[Property] public float NoiseLeast { get; set; }
	[Property] public float NoiseMost { get; set; }
	[Property] public float NoiseStep { get; set; }
	[Property] public float NoiseFallBase { get; set; } = 1;
	[Property] public float NoiseFallRest { get; set; } = 6;
	PdNoise Noise => new( NoiseLeast, NoiseMost, NoiseStep, NoiseFallBase, NoiseFallRest );

	/// <summary>The game's number for the weapon (its place in the game's weapon list), or -1. Scripts ask after it.</summary>
	[Property] public int GameNumber { get; set; } = -1;

	/// <summary>What the right mouse button does, from the gun's second function: nothing, shoot another way, deploy, or swing (PdWeapon's Second).</summary>
	[Property] public int Second { get; set; }
	[Property] public float SecondDamage { get; set; } = 10;
	[Property] public SoundEvent SecondSound { get; set; }

	/// <summary>How far a swing reaches.</summary>
	[Property] public float SecondRange { get; set; } = 24;

	[Property] public float MeleeRange { get; set; }
	[Property] public bool PrimaryProjectile { get; set; }
	[Property] public bool ExplosiveShells { get; set; }
	bool _deliveredGrenades;

	public override bool CanSecondaryAttack()
	{
		if ( _shotPending || _burstLeft != 0 || _secondLeft != 0 || Second == PdWeapon.SecondNone || NextSecondaryFire > 0 || IsReloading ) return false;
		if ( Second == PdWeapon.SecondDeploy ) return Holder is PlayerController && NextPrimaryFire <= 0;
		if ( Second == PdWeapon.SecondSwings ) return true;
		if ( Second == PdWeapon.SecondProjectile && SecondaryAmmoType is not null ) return Ammo2 > 0 && NextPrimaryFire <= 0;
		return CanPrimaryAttack();
	}

	bool LaunchRound( bool alternate )
	{
		if ( PdDirector.Of( Scene ) is not { } mission || !mission.LaunchRound( GameNumber, alternate, Attacker, AimRay ) ) return false;
		if ( alternate && SecondaryAmmoType is not null ) TakeReserveAmmo( SecondaryAmmoType, 1 );
		else if ( UsesAmmo ) TakePrimaryAmmo( 1 );
		SetNextFire( alternate ? SecondaryDelay : PrimaryDelay );
		ViewModel?.GetComponent<PdGunModel>()?.StartFire();
		ShootEffects();
		if ( Holder is PlayerController ) mission.PlayerFired( Noise, AimRay.Position, AimRay.Position + AimRay.Forward * 700, null );
		return true;
	}

	// A scripted guard can fire at another NPC without the native NPC
	// schedule acquiring an aim point. The holder's fallback ray starts at
	// its feet in that case. Keep player aim, spread and ballistics intact.
	Ray? _guardRound;
	public override Ray AimRay
	{
		get
		{
			if ( _guardRound.HasValue ) return _guardRound.Value;
			if ( Holder is not PlayerController && Components.GetInAncestorsOrSelf<PdGuard>() is { Scripted: true, Attacking: true } guard &&
				guard.Enemy.IsValid() && guard.Enemy.GetComponent<PdGuard>() is { IsDead: false } enemy )
			{
				var from = guard.AimPoint( true );
				var delta = enemy.AimPoint() - from;
				if ( delta.Length > 0.01f ) return new Ray( from, delta.Normal );
			}
			return base.AimRay;
		}
	}

	void ShootPrimary()
	{
		if ( MeleeRange > 0 )
		{
			SetNextFire( PrimaryDelay );
			if ( ShotWait <= 0 ) ViewModel?.GetComponent<PdGunModel>()?.StartFire();
			var aim = AimRay;
			var hit = Scene.Trace.Ray( aim, MeleeRange ).Radius( 3 )
				.IgnoreGameObjectHierarchy( Owner?.GameObject ?? GameObject ).WithoutTags( "trigger" ).Run();
			if ( hit.Hit && hit.GameObject?.Components.GetInAncestorsOrSelf<IDamageable>() is { } victim )
			{
				float damage = Ballistics.Damage;
				if ( GameNumber == 26 && hit.GameObject.Components.GetInAncestorsOrSelf<PdGuard>() is { Actor.Alertness: < 100 } unaware &&
					Vector3.Dot( unaware.WorldRotation.Forward, aim.Forward ) > 0.5f ) damage *= 1000;
				victim.OnDamage( new DamageInfo( damage, Attacker, GameObject ) { Origin = aim.Position, Position = hit.HitPosition } );
			}
		}
		else if ( !PrimaryProjectile && Holder is not PlayerController &&
			Components.GetInAncestorsOrSelf<PdGuard>() is { Scripted: true, Attacking: true } guard &&
			PdDirector.Of( Scene )?.GuardRound( guard, this, base.AimRay ) is { } ray )
		{
			// The guard's accuracy has already selected a hit or a miss.
			// Player fire and shots at other guards retain the weapon's cone.
			var shots = Ballistics;
			var aimed = shots;
			aimed.SpreadBase = Vector2.Zero;
			_guardRound = ray;
			Ballistics = aimed;
			try { base.PrimaryAttack(); }
			finally { _guardRound = null; Ballistics = shots; }
		}
		else if ( !PrimaryProjectile || !LaunchRound( false ) ) base.PrimaryAttack();
		if ( Holder is not PlayerController ) Components.GetInAncestorsOrSelf<PdGuard>()?.Fired();
	}

	/// <summary>How long after the trigger the round goes off: the fire animation starts at once, the shot at its marked frame.</summary>
	[Property] public float ShotWait { get; set; }

	TimeUntil _shotDue;
	bool _shotPending;

	public override void PrimaryAttack()
	{
		// A round already waiting for its frame is the one this pull fires.
		if ( _shotPending ) return;
		// A fresh pull starts a burst; each round after it counts down what is left.
		if ( _burstLeft > 0 ) _burstLeft--;
		else if ( Holder is PlayerController && Input.Pressed( "attack1" ) ) _burstLeft = System.Math.Max( 0, Burst - 1 );
		// Guards fire at once: the wait belongs to the player's own animation.
		if ( ShotWait <= 0 || Holder is not PlayerController ) { ShootPrimary(); return; }
		// The animation goes first; the round follows when it reaches its frame (bondgun.c waits on the fire script).
		_shotPending = true;
		_shotDue = ShotWait;
		SetNextPrimaryFire( ShotWait + PrimaryDelay );
		ViewModel?.GetComponent<PdGunModel>()?.StartFire();
	}

	void FireWhenDue()
	{
		if ( !_shotPending ) return;
		if ( !MayGoOn ) { _shotPending = false; _burstLeft = 0; return; }
		if ( !_shotDue ) return;
		_shotPending = false;
		ShootPrimary();
	}

	/// <summary>Rounds one pull fires with each function: an automatic's least burst, a single-shot gun's whole burst (bondgun.c).</summary>
	[Property] public int Burst { get; set; } = 1;
	[Property] public int SecondBurst { get; set; } = 1;

	/// <summary>The time between a single-shot burst's rounds.</summary>
	[Property] public float BurstGap { get; set; } = 3 / 60f;

	/// <summary>An automatic's rounds a minute when it starts and at full speed, and the ticks it takes to spin up and down.</summary>
	[Property] public float InitialRpm { get; set; }
	[Property] public float TopRpm { get; set; }
	[Property] public int SpinUp { get; set; }
	[Property] public int SpinDown { get; set; }

	float _spin;

	/// <summary>A gun that spins up, like the Reaper, fires faster the longer the trigger is held (bondgun.c).</summary>
	void SpinUpOrDown()
	{
		if ( SpinUp <= 0 || TopRpm <= InitialRpm || InitialRpm <= 0 || Holder is not PlayerController ) return;
		bool firing = IsHeld && !IsReloading && HasPrimaryAmmo() && Input.Down( "attack1" );
		_spin = PdWeapon.Spin( _spin, firing, SpinUp, SpinDown, Time.Delta );
		float previousDelay = PrimaryDelay;
		PrimaryDelay = PdWeapon.ShotGap( InitialRpm, TopRpm, _spin );
		// The game builds its rounds up frame by frame at the rate of the moment, so a wait set at a
		// slower rate is cut to what the rate now allows.
		if ( firing && !_shotPending && _secondLeft == 0 && PdWeapon.MayAccelerate( TimeSinceShoot, previousDelay, PrimaryDelay, NextPrimaryFire ) ) SetNextPrimaryFire( System.Math.Max( 0, PrimaryDelay - TimeSinceShoot ) );
	}

	int _burstLeft, _secondLeft;
	TimeUntil _secondNext;

	/// <summary>Whether a burst may go on: the gun is in hand, loaded, and not reloading.</summary>
	bool MayGoOn => IsHeld && !IsReloading && HasPrimaryAmmo() && Holder is PlayerController;

	/// <summary>Fires the rest of a burst once its rounds are due, whether or not the trigger is still held.</summary>
	void GoOnWithBursts()
	{
		if ( _burstLeft > 0 && !MayGoOn ) _burstLeft = 0;
		if ( _secondLeft > 0 && !MayGoOn ) _secondLeft = 0;
		if ( _burstLeft > 0 && NextPrimaryFire <= 0 && !_shotPending ) PrimaryAttack();
		if ( _secondLeft > 0 && _secondNext )
		{
			_secondLeft--;
			_secondNext = BurstGap;
			FireSecond();
		}
	}

	/// <summary>One round shot the second way: its own damage, sound and rate, from the same magazine.</summary>
	void FireSecond()
	{
		var (shots, sound, delay) = (Ballistics, AttackSound, PrimaryDelay);
		var second = shots;
		second.Damage = SecondDamage;
		(Ballistics, AttackSound, PrimaryDelay) = (second, SecondSound ?? sound, SecondaryDelay);
		try { base.PrimaryAttack(); }
		finally { (Ballistics, AttackSound, PrimaryDelay) = (shots, sound, delay); }
	}

	public override void SecondaryAttack()
	{
		if ( Second == PdWeapon.SecondDeploy )
		{
			if ( Holder is PlayerController controller )
				PdDirector.Of( Scene )?.DeployGun( this, controller, AimRay );
			return;
		}
		if ( Second == PdWeapon.SecondProjectile )
		{
			LaunchRound( true );
			return;
		}
		if ( Second == PdWeapon.SecondShoots )
		{
			FireSecond();
			if ( ExplosiveShells && PdDirector.Of( Scene ) is { } mission )
			{
				var ray = AimRay;
				var shell = Scene.Trace.Ray( ray, 8192 ).IgnoreGameObjectHierarchy( Owner?.GameObject ?? GameObject ).WithoutTags( "trigger" ).Run();
				if ( shell.Hit ) mission.ShellImpact( shell.HitPosition + shell.Normal, Attacker );
			}
			// A burst: the rest of its rounds follow on their own, a few ticks apart.
			_secondLeft = Holder is PlayerController ? System.Math.Max( 0, SecondBurst - 1 ) : 0;
			_secondNext = BurstGap;
			SetNextSecondaryFire( SecondaryDelay + _secondLeft * BurstGap );
			if ( _secondLeft > 0 ) SetNextPrimaryFire( SecondaryDelay + _secondLeft * BurstGap );
			return;
		}

		// A swing: whatever is just ahead, within its reach, is struck.
		SetNextSecondaryFire( SecondaryDelay );
		SetNextPrimaryFire( SecondaryDelay );
		var aim = AimRay;
		var hit = Scene.Trace.Ray( aim, SecondRange ).IgnoreGameObjectHierarchy( Owner?.GameObject ?? GameObject ).WithoutTags( "trigger" ).Run();
		if ( !hit.Hit || !hit.GameObject.IsValid() ) return;
		if ( Holder is PlayerController && GameNumber is >= 2 and <= 9 &&
			hit.GameObject.Components.GetInAncestorsOrSelf<PdGuard>() is { } guard && guard.TrySubdue( SecondDamage ) ) return;
		if ( hit.GameObject.Components.GetInAncestorsOrSelf<IDamageable>() is { } struck )
			struck.OnDamage( new DamageInfo( SecondDamage, Attacker, GameObject ) { Position = hit.HitPosition } );
	}

	PdGuard OnSomeone()
	{
		var aim = AimRay;
		var hit = Scene.Trace.Ray( aim, 20000 ).IgnoreGameObjectHierarchy( Owner?.GameObject ?? GameObject ).WithoutTags( "trigger" ).Run();
		return hit.Hit && hit.GameObject.IsValid() && hit.GameObject.Components.GetInAncestorsOrSelf<PdGuard>() is { IsDead: false, Subdued: false, IsCamSpy: false } guard ? guard : null;
	}

	/// <summary>The gun as it lies in the world to be picked up. Not drawn while someone holds it.</summary>
	[Property] public ModelRenderer PickupRenderer { get; set; }

	float _lastRoundFrame = -1;

	/// <summary>A guard's shot lights the flash on the gun in its hand.</summary>
	protected override void OnShootEffects( ShotEffect shot )
	{
		base.OnShootEffects( shot );
		if ( Holder is PlayerController )
		{
			// Effects come once a pellet; a round's slide and case come once a round.
			if ( _lastRoundFrame != Time.Now && ViewModel?.GetComponent<PdGunModel>() is { } drawn ) { drawn.StartSlide(); drawn.EjectCasing(); }
			_lastRoundFrame = Time.Now;
			// The level's scripts hear the shot and notice where it went.
			if ( !shot.NoEvents ) PdDirector.Of( Scene )?.PlayerFired( Noise, shot.Origin ?? WorldPosition, shot.HitPosition, shot.HitObject );
			return;
		}
		if ( PdDirector.TraceCharacter >= 0 && Components.GetInAncestorsOrSelf<PdGuard>() is { } traced && traced.Number == PdDirector.TraceCharacter )
			Log.Info( $"Perfect Dark: shot #{traced.Number} at {traced.Enemy?.Name} {traced.Enemy?.WorldPosition} from {shot.Origin} hit {shot.HitObject?.Name} at {shot.HitPosition}" );
		GameObject.Parent?.Components.Get<PdGunfireFlash>( FindMode.EverythingInSelfAndDescendants )?.Flash();

		// A guard's shot that strikes a player: its scripts may ask whether it hurt its target.
		if ( !shot.NoEvents && shot.HitObject.IsValid() && shot.HitObject.Components.GetInAncestorsOrSelf<PlayerController>() is not null
			&& Components.GetInAncestorsOrSelf<PdGuard>() is { } shooter )
			PdDirector.Of( Scene )?.HitPlayer( shooter );
	}

	protected override void OnHolstered()
	{
		// A holstered weapon may stop updating before the scheduled shot is due.
		_shotPending = _firing = _trailing = false;
		_burstLeft = _secondLeft = 0;
		_spin = 0;
		if ( SpinUp > 0 && InitialRpm > 0 ) PrimaryDelay = 60f / InitialRpm;
		base.OnHolstered();
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( Inventory.IsValid() && GameObject.Tags.Has( "pd_loose_gun" ) ) GameObject.Tags.Remove( "pd_loose_gun" );
		// A SuperDragon pickup includes five rounds for its under-barrel launcher.
		if ( !_deliveredGrenades && !IsProxy && GameNumber == 18 && Holder is PlayerController && Inventory.IsValid() && SecondaryAmmoType is { } pool )
		{
			_deliveredGrenades = true;
			Inventory.SetAmmo( pool, System.Math.Min( pool.MaxReserve, Inventory.GetAmmo( pool ) + 5 ) );
		}
		FireWhenDue();
		GoOnWithBursts();
		if ( ViewModel?.GetComponent<PdGunModel>() is { } shown ) shown.Loaded = HasPrimaryAmmo();
		SpinUpOrDown();
		// In someone's inventory, drawn or put away, it is shown by its view and held models instead.
		bool carried = IsHeld || Inventory.IsValid();
		if ( PickupRenderer.IsValid() && PickupRenderer.Enabled == carried ) PickupRenderer.Enabled = !carried;
	}

	/// <summary>How quickly the gun catches the view up, the most it may trail in degrees, and how much of that shows. This mount's figures.</summary>
	const float TrailCatchUp = 14, MostTrail = 12, TrailShare = 0.5f;

	Rotation _trail;
	bool _trailing, _hiddenForSpy;
	PdArms _arms;

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		if ( !ViewModel.IsValid() )
		{
			base.PlaceViewModel( camera, view );
			return;
		}

		if ( PdDirector.Of( Scene ) is { Piloting: true } or { Throwing: true } or { Cinematic: true } )
		{
			if ( ViewModel.Enabled ) { ViewModel.Enabled = false; _hiddenForSpy = true; }
			return;
		}
		if ( _hiddenForSpy ) { ViewModel.Enabled = true; _hiddenForSpy = false; }
		// Out on a quarter sine, back on a half cosine, as the game times it.
		bool firing = Firing;
		if ( _firing && !firing ) _stopped = 0;
		_firing = firing;
		float kick = Formats.PdRecoil.Kick( Automatic, firing, TimeSinceShoot, _stopped, KickOutTicks, KickBackTicks );

		// A little weight: the gun trails the view as it turns and catches up, hands and all.
		if ( !_trailing ) (_trail, _trailing) = (view.Rotation, true);
		_trail = Rotation.Slerp( _trail, view.Rotation, 1 - System.MathF.Exp( -Time.Delta * TrailCatchUp ) );
		float behind = _trail.Distance( view.Rotation );
		if ( behind > MostTrail ) _trail = Rotation.Slerp( view.Rotation, _trail, MostTrail / behind );
		var aim = Rotation.Slerp( view.Rotation, _trail, TrailShare );

		var rotation = aim * Rotation.FromPitch( -KickUp * kick );
		var position = view.Position + aim * ViewOffset - aim.Forward * (KickBack * kick);
		// While an automatic fires, it shakes a little every frame (bondgun.c, the hand's position while firing).
		if ( firing ) position += aim * new Vector3( Shake.x * (Game.Random.Float() - 0.5f), Shake.y * (Game.Random.Float() - 0.5f), Shake.z * (Game.Random.Float() - 0.5f) );
		ViewModel.WorldTransform = new Transform( position, rotation );

		// Outside arms are placed from the gun, so they are placed again now that it has moved.
		if ( !_arms.IsValid() ) _arms = ViewModel.GetComponent<PdArms>();
		if ( _arms.IsValid() ) _arms.Pose();
	}
}
