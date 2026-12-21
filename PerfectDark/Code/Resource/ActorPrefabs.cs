using PerfectDark.Formats;
using Sandbox.Npcs;
using Sandbox.Npcs.Layers;

namespace PerfectDark;

/// <summary>What the prefab loaders share: a named, empty prefab to fill in.</summary>
internal abstract class ActorPrefab( string title, string previewModel ) : ResourceLoader<GameMount>
{
	protected sealed override object Load() => Loading.Try( Path, () =>
	{
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title );
		if ( previewModel is not null ) builder = builder.WithMetadata( "PreviewModel", previewModel );

		bool built;
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var go = new GameObject( true, title ) { NetworkMode = NetworkMode.Object };
			built = Build( go );
		}

		if ( !built ) return null;
		Log.Info( $"Perfect Dark: built {Path}" );
		return builder.Create();
	} );

	/// <summary>Fill in the prefab. False means it cannot be made, and why has been logged.</summary>
	protected abstract bool Build( GameObject go );

	/// <summary>The sound event for one of the cartridge's numbered sound effects.</summary>
	protected SoundEvent Effect( int number )
		=> number >= 1 ? GameResource.Load<SoundEvent>( $"mount://{Host.Ident}/sounds/sfx/{number:0000}.vsnd/play.sound" ) : null;

	/// <summary>The damage a shot does, from the game's own figure. The scale is this mount's choice: a pistol takes about ten hits to kill.</summary>
	protected static float Damage( float games ) => System.Math.Clamp( games * 10, 2, 100 );
}

/// <summary>
/// A gun you can pick up and fire. Which guns there are, whether each is automatic, how fast it
/// fires, what it sounds like, how many rounds its magazine holds and what kind they are come
/// from the cartridge's own weapon table. In your own view it is the game's first-person model
/// with hands (see <see cref="GunViewLoader"/>); in the world it is the model characters carry.
/// </summary>
internal sealed class GunPrefab( PdWeapon weapon, string title, int worldFile, string worldPath ) : ActorPrefab( title, worldPath )
{
	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		// The gun in view, with the usual hands ("view.vmdl") or a named pair ("view.hand_jofrock.vmdl").
		if ( name.StartsWith( "view." ) && name.EndsWith( ".vmdl" ) )
		{
			type = ResourceType.Model;
			if ( name == "view.vmdl" ) return new GunViewLoader( weapon, Host.HandFile );
			if ( name == "view.none.vmdl" ) return new GunViewLoader( weapon, 0 );   // the bare gun, for arms from outside
			return Host.HandNamed( name[5..^5] ) is int hands and > 0 ? new GunViewLoader( weapon, hands ) : null;
		}

		type = ResourceType.PrefabFile;
		return name is "view.prefab" or "held.prefab" ? new Presentation( weapon, worldFile, name == "view.prefab" ) : null;
	}

	protected override bool Build( GameObject go )
	{
		if ( Host.ModelPath( worldFile ) is not { } path || Model.Load( path ) is not { IsError: false } model )
		{
			Log.Warning( $"Perfect Dark: {Path}: its model would not load" );
			return false;
		}

		go.Tags.Add( "nocollide_props" );
		var pickup = new GameObject( go, true, "Pickup model" ).AddComponent<ModelRenderer>();
		pickup.Model = model;
		var solid = go.AddComponent<BoxCollider>();
		solid.Center = model.Bounds.Center;
		solid.Scale = model.Bounds.Size;
		go.AddComponent<Rigidbody>();

		var gun = go.AddComponent<PdGun>();
		gun.PickupRenderer = pickup;
		Configure( gun, Host, weapon, model, Effect( PdSoundMap.Resolve( Host.Rom.DataSegment, weapon.Sound ) ) );
		gun.DisplayName = title;

		// A magazine of the game's size, fed from a supply shared by guns that take the same rounds.
		// How much you start with and can carry are this mount's own figures.
		if ( weapon.ClipSize > 0 )
		{
			gun.UsesAmmo = true;
			gun.UsesClips = true;
			gun.ClipMaxSize = weapon.ClipSize;
			gun.StartingAmmo = weapon.ClipSize * 3;
			gun.PrimaryAmmoType = GameResource.Load<BaseAmmoResource>( $"mount://{Host.Ident}/ammo/{weapon.AmmoKind}.ammo" );
			gun.AutoReload = true;
			float reload = GunViewLoader.Seconds( Host, weapon.ReloadAnimation, weapon.ReloadRate );
			gun.ReloadTime = reload > 0.3f ? System.Math.Min( reload, 6 ) : 1.5f;

			// A script that repeats until the gun is full loads a round at a time. The time for
			// each round is this mount's figure: the script's own loop points are not read.
			if ( weapon.ReloadsOneAtATime )
			{
				gun.IncrementalReloading = true;
				gun.ReloadTime = 0.6f;
			}
		}

		gun.ViewModelPrefab = GameObject.GetPrefab( $"{Path}/view.prefab" );
		gun.WorldModelPrefab = GameObject.GetPrefab( $"{Path}/held.prefab" );

		// The cartridge gives centimetres right, up and towards the viewer.
		gun.ViewOffset = new Vector3( -weapon.ViewZ, -weapon.ViewX, weapon.ViewY ) * ModelBuilding.Inches;

		// The kick, as bgun0f09aba4 in src/game/bondgun.c works it out: the muzzle rises by the full
		// recoil angle in degrees, and the gun moves back towards the eye by the recoil distance per
		// thousand of the way from where it is held to a point 1000 units ahead.
		gun.KickBack = (1000 + weapon.ViewZ) * weapon.RecoilDistance / 1000 * ModelBuilding.Inches;
		(gun.NoiseLeast, gun.NoiseMost, gun.NoiseStep, gun.NoiseFallBase, gun.NoiseFallRest) = (weapon.Noise.Least, weapon.Noise.Most, weapon.Noise.Step, weapon.Noise.FallBase, weapon.Noise.FallRest);
		gun.KickUp = weapon.RecoilAngle;
		(gun.KickOutTicks, gun.KickBackTicks) = (weapon.RecoilOutTicks, weapon.RecoilBackTicks);
		gun.Automatic = weapon.Automatic;
		gun.ShotWait = System.Math.Clamp( weapon.ShotWait, 0, 1 );
		// A single-shot gun's first function fires one round a pull in this mount; an automatic's least burst holds.
		gun.Burst = weapon.Automatic ? weapon.Burst : 1;
		gun.SecondBurst = weapon.SecondAutomatic ? 1 : weapon.SecondBurst;
		gun.BurstGap = PdWeapon.BurstGap( weapon.Number );
		(gun.InitialRpm, gun.TopRpm, gun.SpinUp, gun.SpinDown) = (weapon.InitialRpm, weapon.TopRpm, weapon.SpinUp, weapon.SpinDown);
		if ( weapon.SpinUp > 0 && weapon.InitialRpm > 0 ) gun.PrimaryDelay = PdWeapon.ShotGap( weapon.InitialRpm, weapon.TopRpm, 0 );
		gun.Shake = new Vector3( weapon.ShakeZ, weapon.ShakeX, weapon.ShakeY ) * ModelBuilding.Inches;     // forward, side, up
		return true;
	}

	/// <summary>Sets up how a gun shoots, for a player's gun or one an NPC is born with.</summary>
	internal static void Configure( PdGun gun, GameMount host, PdWeapon weapon, Model model, SoundEvent sound )
	{
		gun.UsesAmmo = false;
		gun.UsesClips = false;
		gun.DeployTime = System.Math.Min( PdWeapon.EquipSeconds( host is null ? 0 : GunViewLoader.Seconds( host, weapon.EquipAnimation, weapon.EquipRate ) ), 3 );
		// Held, every gun fires again: an automatic at its rate, a single-shot gun once its kick and
		// recovery are over (bondgun.c). A single-shot gun pressed afresh may fire sooner.
		gun.PrimaryAutomatic = true;
		gun.PrimaryDelay = System.Math.Clamp( weapon.Delay, 0.03f, 2 );
		gun.TapDelay = weapon.Automatic ? -1 : System.Math.Clamp( weapon.TapDelay, 0.03f, 2 );
		gun.AttackSound = sound;
		gun.HoldType = model is not null && model.Bounds.Size.Length > 22 ? WeaponHolds.Rifle : WeaponHolds.Pistol;

		gun.GameNumber = weapon.Number;

		// The right mouse button: the gun's second function, shooting another way or swinging.
		gun.Second = weapon.Second;
		gun.PrimaryProjectile = weapon.Projectile is not null;
		gun.MeleeRange = weapon.MeleeRange * ModelBuilding.Inches;
		gun.ExplosiveShells = weapon.ExplosiveShells;
		gun.SecondaryAmmoType = weapon.SecondAmmo > 0 && host is not null
			? GameResource.Load<BaseAmmoResource>( $"mount://{host.Ident}/ammo/{weapon.SecondAmmo}.ammo" ) : null;
		gun.SecondaryAutomatic = weapon.SecondAutomatic;
		gun.SecondaryDelay = System.Math.Clamp( weapon.SecondDelay, 0.03f, 2 );
		gun.SecondDamage = Damage( weapon.SecondDamage );
		gun.SecondRange = weapon.SecondRange * ModelBuilding.Inches;
		gun.SecondSound = weapon.Second is PdWeapon.SecondShoots or PdWeapon.SecondProjectile && weapon.SecondSound != weapon.Sound && host is not null ? SecondSoundOf( host, weapon.SecondSound ) : null;

		var shots = gun.Ballistics;
		shots.Damage = Damage( weapon.Damage );
		shots.Pellets = PdWeapon.PelletsOf( weapon.Number );
		// The game's own cone, with no bloom: its spread does not grow as you keep firing.
		float cone = PdWeapon.ConeDegrees( weapon.Spread );
		shots.SpreadBase = new Vector2( cone, cone );
		shots.SpreadGrowth = 0;
		gun.Ballistics = shots;
	}

	/// <summary>The clink a spent case makes as it lands (SFX_8051).</summary>
	const int CasingClink = 0x8051;

	static SoundEvent SecondSoundOf( GameMount host, int sound )
	{
		int number = PdSoundMap.Resolve( host.Rom.DataSegment, sound );
		return number >= 1 ? GameResource.Load<SoundEvent>( $"mount://{host.Ident}/sounds/sfx/{number:0000}.vsnd/play.sound" ) : null;
	}

	/// <summary>The gun as you see it: in your own view, or in a holder's hand.</summary>
	sealed class Presentation( PdWeapon weapon, int worldFile, bool view ) : ResourceLoader<GameMount>
	{
		protected override object Load() => Loading.Try( Path, () => view ? View() : Held() );

		/// <summary>
		/// What the gun throws out: a case each round from its eject point, the Reaper's from its two in
		/// turn (bgunCreateFx); the magnum's six as it reloads, from the places its reload script names.
		/// </summary>
		void Casings( PdGunModel shown, PdWeapon weapon )
		{
			if ( PdCasing.ModelFile( weapon.Casing ) is not { } file || Host.Rom.FindFile( file ) is not (int casingFile and > 0) || Host.ModelPath( casingFile ) is not { } path ) return;
			shown.CasingModel = path;
			shown.CasingWeapon = weapon.Number;
			shown.Clink = SecondSoundOf( Host, CasingClink );
			const int Dy357 = 0x08, Dy357Lx = 0x09, Reaper = 0x14;
			if ( weapon.Number is Dy357 or Dy357Lx )
			{
				foreach ( int j in GunViewLoader.Joints( Host, weapon, 0x0a, 0x0b, 0x0c, 0x0d, 0x0e, 0x0f ) ) shown.ReloadCasingBones.Add( ModelBuilding.JointName( j ) );
				foreach ( int frame in weapon.ReloadCasingFrames ) shown.ReloadCasingTimes.Add( frame / weapon.ReloadRate );
				return;
			}
			var points = weapon.Number == Reaper ? GunViewLoader.Joints( Host, weapon, 0x30, 0x31 ) : GunViewLoader.Joints( Host, weapon, 0x3c );
			foreach ( int j in points ) shown.CasingBones.Add( ModelBuilding.JointName( j ) );
		}

		/// <summary>The first-person gun: the game's own view model, facing the way characters do.</summary>
		object View()
		{
			string path = $"{Parent.Path}/view.vmdl";
			if ( Model.Load( path ) is not { IsError: false } model )
			{
				Log.Warning( $"Perfect Dark: {Path}: its first-person model would not load" );
				return null;
			}

			var builder = new PrefabBuilder().WithName( Path );
			using ( builder.Scope() )
			{
				Game.ActiveScene.Enabled = false;
				var go = new GameObject( true, "View model" );
				var renderer = go.AddComponent<SkinnedModelRenderer>();
				renderer.Model = model;
				renderer.UseAnimGraph = false;
				renderer.RenderOptions.Game = false;
				renderer.RenderOptions.Overlay = true;

				var shown = go.AddComponent<PdGunModel>();
				shown.Renderer = renderer;
				go.AddComponent<PdShaded>();
				shown.IdleClip = GunViewLoader.Idle;
				shown.EquipClip = weapon.EquipAnimation >= 0 ? GunViewLoader.Equip : null;
				shown.FireClip = weapon.FireAnimation >= 0 ? GunViewLoader.Fire : null;
				shown.Automatic = weapon.Automatic;
				Casings( shown, weapon );
				if ( weapon.SlideTravel > 0 && GunViewLoader.SlideJoint( Host, weapon ) is int slide and >= 0 )
				{
					shown.SlideBone = ModelBuilding.JointName( slide );
					shown.SlideTravel = weapon.SlideTravel * GameMount.BodyScale * ModelBuilding.Inches;
				}
				shown.ReloadClip = weapon.ReloadAnimation >= 0 ? GunViewLoader.Reload : null;
				shown.ModelBase = Parent.Path;
				Sounds( weapon.EquipSounds, shown.EquipSounds, shown.EquipTimes, weapon.EquipRate );
				Sounds( weapon.FireSounds, shown.FireSounds, shown.FireTimes, weapon.FireRate );
				Sounds( weapon.ReloadSounds, shown.ReloadSounds, shown.ReloadTimes, weapon.ReloadRate );

				PdGunView.Parts( weapon, out _, out var startHidden, out _ );
				shown.HiddenAtRest = startHidden.ToList();
				shown.Flashes = weapon.Flashes;
				Switches( weapon.EquipParts, shown.EquipPartTimes, shown.EquipParts, shown.EquipPartShown, weapon.EquipRate );
				Switches( weapon.FireParts, shown.FirePartTimes, shown.FireParts, shown.FirePartShown, weapon.FireRate );
				Switches( weapon.ReloadParts, shown.ReloadPartTimes, shown.ReloadParts, shown.ReloadPartShown, weapon.ReloadRate );

				AddArms( go, shown, renderer );

				// s&box's stock flash and casing fly from a muzzle and a port this model does not mark.
				shown.MuzzleEffect = null;
				shown.EjectBrass = null;
			}
			return builder.Create();
		}

		/// <summary>
		/// Tells the arms component which of the gun skeleton's bones are each hand's elbow, wrist,
		/// thumb and fingers. In every gun with hands the right arm is parts 1 and 2 with the thumb
		/// on part 3, and the left is parts 17 and 18 with the thumb on part 19.
		/// </summary>
		void AddArms( GameObject go, PdGunModel shown, SkinnedModelRenderer renderer )
		{
			var skeleton = PdModelReader.Read( Host.Rom.ReadFile( weapon.ViewFile ), Host.Materials.Size );
			string Bone( int part )
			{
				int joint = skeleton.Joints.FindIndex( j => j.Part == part );
				return joint < 0 ? null : ModelBuilding.JointName( joint );
			}
			List<string> Fingers( int wristPart, int thumbPart, int end )
			{
				int wrist = skeleton.Joints.FindIndex( j => j.Part == wristPart );
				var names = new List<string>();
				for ( int i = 0; i < skeleton.Joints.Count; i++ )
					if ( skeleton.Joints[i].Parent == wrist && skeleton.Joints[i].Part != thumbPart && skeleton.Joints[i].Part > wristPart && skeleton.Joints[i].Part <= end )
						names.Add( ModelBuilding.JointName( i ) );
				return names;
			}

			if ( Bone( 2 ) is null || Bone( 18 ) is null || Bone( 3 ) is null || Bone( 19 ) is null ) return;   // a gun with no hands in its skeleton

			var arms = go.AddComponent<PdArms>();
			arms.Source = renderer;
			(arms.RightElbow, arms.RightWrist, arms.RightThumb, arms.RightFingers) = (Bone( 1 ), Bone( 2 ), Bone( 3 ), Fingers( 2, 3, 16 ));
			(arms.LeftElbow, arms.LeftWrist, arms.LeftThumb, arms.LeftFingers) = (Bone( 17 ), Bone( 18 ), Bone( 19 ), Fingers( 18, 19, 32 ));
			shown.Arms = arms;
		}

		/// <summary>A script's part switches in the order they happen, each with the time its frame falls at.</summary>
		static void Switches( List<(int Frame, int Part, bool Show)> from, List<float> times, List<int> parts, List<bool> shown, float rate )
		{
			foreach ( var (frame, part, show) in from.OrderBy( x => x.Frame ) )
			{
				times.Add( frame / System.Math.Max( rate, 1 ) );
				parts.Add( part );
				shown.Add( show );
			}
		}

		/// <summary>A script's sounds as events, each with the time its frame falls at.</summary>
		void Sounds( List<(int Frame, int Sound)> from, List<SoundEvent> events, List<float> times, float rate )
		{
			foreach ( var (frame, sound) in from.OrderBy( x => x.Frame ) )
			{
				int number = PdSoundMap.Resolve( Host.Rom.DataSegment, sound );
				if ( number < 1 || GameResource.Load<SoundEvent>( $"mount://{Host.Ident}/sounds/sfx/{number:0000}.vsnd/play.sound" ) is not { } loaded ) continue;
				events.Add( loaded );
				times.Add( frame / System.Math.Max( rate, 1 ) );
			}
		}

		object Held()
		{
			if ( Host.ModelPath( worldFile ) is not { } path || Model.Load( path ) is not { IsError: false } model ) return null;

			var builder = new PrefabBuilder().WithName( Path );
			using ( builder.Scope() )
			{
				Game.ActiveScene.Enabled = false;
				var go = new GameObject( true, "Held model" );

				// Turn the model so that its barrel, wherever it was made to point, points forward.
				var b = model.Bounds;
				PdGunAxes.Find( new[] { b.Mins.x, b.Maxs.x, b.Mins.y, b.Maxs.y, b.Mins.z, b.Maxs.z }, out var f, out var u );
				var turned = new GameObject( go, true, "Model" )
				{
					LocalRotation = Rotation.LookAt( new Vector3( f[0], f[1], f[2] ), new Vector3( u[0], u[1], u[2] ) ).Inverse,
				};

				var renderer = turned.AddComponent<SkinnedModelRenderer>();
				renderer.Model = model;
				go.AddComponent<PdShaded>();

				var presentation = go.AddComponent<BaseWeaponModel>();
				presentation.Renderer = renderer;
			}
			return builder.Create();
		}
	}
}

/// <summary>
/// A character as an NPC: a body from the cartridge, a head to suit it, and s&box's stock
/// behaviour. It stands, walks, runs and falls with the animations that the motion in the
/// cartridge's animation data picks out for those, and carries a pistol it was born with.
/// </summary>
internal sealed class GuardPrefab( int bodyFile, string title, string bodyPath ) : ActorPrefab( title, bodyPath )
{
	protected override bool Build( GameObject go ) => GuardBuilder.Build( Host, go, Path, bodyFile, 0, title ) is not null;
}

/// <summary>Builds a character as an NPC onto an object: for the NPC prefabs, and for the people a level places.</summary>
internal static class GuardBuilder
{

	/// <summary>
	/// Fills in the object and returns its NPC component, or null (with the reason logged) if it
	/// cannot be made. A head file of zero means one picked to suit the body.
	/// </summary>
	public static PdGuard Build( GameMount Host, GameObject go, string Path, int bodyFile, int headFile, string title )
	{
		string bodyPath = Host.ModelPath( bodyFile );
		if ( bodyPath is null || Model.Load( bodyPath ) is not { IsError: false } model )
		{
			Log.Warning( $"Perfect Dark: {Path}: its model would not load" );
			return null;
		}

		var source = PdModelReader.Read( Host.Rom.ReadFile( bodyFile ), Host.Materials.Size );
		int parts = 0;
		foreach ( var joint in source.Joints ) parts = System.Math.Max( parts, joint.Part + 1 );

		// A few files named like bodies are odd pieces (a faceplate) with no skeleton to animate.
		bool camera = Host.Rom.FileName( bodyFile ) == "CeyespyZ";
		bool robot = camera || Host.Rom.FileName( bodyFile ) is "CdrcarrollZ" or "CchicrobZ";
		if ( parts < 15 && !robot )
		{
			Log.Info( $"Perfect Dark: {Path}: not a body ({parts} parts); no NPC made" );
			return null;
		}

		// Compact robots navigate on the same scripted paths, without humanoid clips or equipment.
		var roles = robot ? new PdRoles { Idle = -1, Walk = -1, Run = -1, Death = -1 } : Host.Roles( parts );
		if ( !robot && (roles.Idle < 0 || roles.Walk < 0) )
		{
			Log.Warning( $"Perfect Dark: {Path}: no standing and walking animations fit its {parts} parts" );
			return null;
		}

		// How far a frame carries the body: its animation's travel, scaled as the body is drawn.
		float rowScale = 1, rowAnim = 1;
		foreach ( var row in Host.Bodies ) if ( row.File == bodyFile ) { (rowScale, rowAnim) = (row.Scale, row.AnimScale); break; }
		float perFrame = GameMount.BodyScale * rowScale * rowAnim * ModelBuilding.Inches * ModelLoader.FrameRate;
		float walk = roles.WalkPerFrame * perFrame, run = roles.Run >= 0 && roles.Run != roles.Walk ? roles.RunPerFrame * perFrame : walk;
		// A human's collision cylinder is independent of the extremes of the animated
		// mesh. A raised hand or weapon must not catch the top of a doorway.
		// Leave a little headroom for physics contacts. The rendered
		// lintels in Air Force One are 184 cm above the walking surface.
		float height = parts == 15 ? 180 * ModelBuilding.Inches : System.Math.Clamp( model.Bounds.Maxs.z + 8, 40, 110 );
		float radius = parts == 15 ? 20 * ModelBuilding.Inches : 14;

		if ( robot ) { walk = 48; run = 96; }
		if ( camera ) (height, radius) = (30 * ModelBuilding.Inches, 26 * ModelBuilding.Inches);
		go.Tags.Add( "passaudio" );
		var hull = go.AddComponent<BoxCollider>();
		hull.Center = Vector3.Up * (height * 0.5f);
		hull.Scale = new Vector3( radius * 2, radius * 2, height );
		hull.Surface = Surface.FindByName( robot ? "metal" : "flesh" );
		var body = go.AddComponent<Rigidbody>();
		body.Locking = new() { Roll = true, Pitch = true };
		body.EnableImpactDamage = false;

		var agent = go.AddComponent<NavMeshAgent>();
		agent.Height = height;
		agent.Radius = radius;
		agent.Acceleration = run * 6;
		var legs = go.AddComponent<NavigationLayer>();
		legs.WalkSpeed = walk;
		legs.RunSpeed = run;

		var eyes = go.AddComponent<SensesLayer>();
		eyes.SightRange = 2048;

		var visual = new GameObject( go, true, "Body" );
		var renderer = visual.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;

		var shown = visual.AddComponent<PdBody>();
		shown.Renderer = renderer;
		shown.Clip = robot ? null : Clip( roles.Idle );

		// Human bodies end at the neck, which is always the third part.
		string headPath = headFile > 0 ? Host.ModelPath( headFile ) : Host.HeadFor( bodyFile );
		if ( parts == 15 && headPath is not null && Model.Load( headPath ) is { IsError: false } headModel )
		{
			int neck = source.Joints.FindIndex( j => j.Part == 2 );
			if ( neck >= 0 )
			{
				var head = new GameObject( visual, true, "Head" ).AddComponent<ModelRenderer>();
				head.Model = headModel;
				shown.Head = head;
				shown.HeadBone = ModelBuilding.JointName( neck );
			}
		}

		// The right hand, for a gun: the joint the model file itself numbers 3, which is how the game finds it.
		const int rightHand = 3;
		int hand = source.Joints.FindIndex( j => j.Number == rightHand );
		if ( !robot && hand >= 0 ) shown.HandBone = ModelBuilding.JointName( hand );
		shown.SkedarGrip = Host.Rom.FileName( bodyFile ) is "CskedarZ" or "CskedarkingZ";

		go.AddComponent<PdShaded>();
		var guard = go.AddComponent<PdGuard>();

		// The game's hit boxes, each in the frame of the bone it hangs from (see PdGuard.Struck).
		if ( parts == 15 )
		{
			guard.Person = true;
			float boxScale = GameMount.BodyScale * rowScale * ModelBuilding.Inches;
			foreach ( var box in source.HitBoxes )
			{
				if ( box.Joint < 0 ) continue;
				guard.HitBones.Add( ModelBuilding.JointName( box.Joint ) );
				guard.HitParts.Add( box.HitPart );
				guard.HitMins.Add( ModelBuilding.Point( box.Box[0], box.Box[2], box.Box[4], boxScale ) );
				guard.HitMaxs.Add( ModelBuilding.Point( box.Box[1], box.Box[3], box.Box[5], boxScale ) );
			}
			foreach ( var row in Host.Bodies ) if ( row.File == bodyFile ) { guard.Male = row.Male; break; }
		}
		guard.DisplayName = title;
		guard.BodyFile = bodyFile;
		guard.HeadFile = headFile;
		// The game's guards take four of a pistol's shots to the body unless a script says otherwise.
		guard.Health = guard.MaxHealth = 40;

		foreach ( int fall in roles.Deaths ?? System.Array.Empty<int>() ) guard.DeathClips.Add( Clip( fall ) );

		bool male = true;
		foreach ( var row in Host.Bodies ) if ( row.File == bodyFile ) male = row.Male;
		guard.Voice = male ? Game.Random.Int( 0, 2 ) : 3;     // as the game does: one of three men's voices at random, or the woman's
		guard.EyeHeight = (parts == 15 && !camera ? 185 * ModelBuilding.Inches : height) - 6;
		guard.Renderer = renderer;
		guard.Body = shown;
		guard.HoverPatrol = Host.Rom.FileName( bodyFile ) == "CchicrobZ";
		if ( guard.HoverPatrol || camera )
		{
			body.Gravity = false;
			agent.UpdatePosition = false;
			agent.UpdateRotation = false;
		}
		guard.IdleClip = shown.Clip;
		if ( parts == 15 ) guard.IdleRate = PdGaits.PersonIdleRate;
		guard.WalkClip = robot ? null : Clip( roles.Walk );
		guard.RunClip = roles.Run >= 0 ? Clip( roles.Run ) : null;
		guard.DeathClip = roles.Death >= 0 ? Clip( roles.Death ) : null;
		guard.WalkPace = walk;
		guard.RunPace = run;

		go.AddComponent<BaseNpcInventory>();
		if ( !robot && Host.Sidearm is { } sidearm )
		{
			var gun = new GameObject( go, true, "Sidearm" ).AddComponent<PdGun>();
			int shot = PdSoundMap.Resolve( Host.Rom.DataSegment, sidearm.Sound );
			GunPrefab.Configure( gun, Host, sidearm, null, shot >= 1 ? GameResource.Load<SoundEvent>( $"mount://{Host.Ident}/sounds/sfx/{shot:0000}.vsnd/play.sound" ) : null );
			gun.PrimaryDelay = 0.5f;
			gun.Npc = new() { MaxRange = 1500, BurstMin = 1, BurstMax = 3, RestMin = 0.5f, RestMax = 1.5f };
			guard.Weapon = gun;
		}
		return guard;
	}

	static string Clip( int animation ) => $"anim_{animation:x4}";
}
