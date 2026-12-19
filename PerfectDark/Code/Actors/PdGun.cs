using PerfectDark.Formats;
namespace PerfectDark;

/// <summary>
/// A gun from the cartridge as an ordinary s&box weapon. The shooting is s&box's own: this says
/// where the gun sits in view and makes it jump when fired, by the amounts the cartridge gives.
/// </summary>
public sealed class PdGun : BaseCombatWeapon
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
	[Property] public float KickBack { get; set; }
	[Property] public float KickUp { get; set; }

	/// <summary>Ticks of a sixtieth of a second the kick takes going out and coming back.</summary>
	[Property] public int KickOutTicks { get; set; }
	[Property] public int KickBackTicks { get; set; }

	/// <summary>How loud the gun is, from its first function's noise settings.</summary>
	[Property] public float NoiseLeast { get; set; }
	[Property] public float NoiseMost { get; set; }
	[Property] public float NoiseStep { get; set; }
	[Property] public float NoiseFallBase { get; set; } = 1;
	[Property] public float NoiseFallRest { get; set; } = 6;
	PdNoise Noise => new( NoiseLeast, NoiseMost, NoiseStep, NoiseFallBase, NoiseFallRest );

	/// <summary>The gun as it lies in the world to be picked up. Not drawn while someone holds it.</summary>
	[Property] public ModelRenderer PickupRenderer { get; set; }

	/// <summary>A guard's shot lights the flash on the gun in its hand.</summary>
	protected override void OnShootEffects( ShotEffect shot )
	{
		base.OnShootEffects( shot );
		if ( Holder is PlayerController )
		{
			// The level's scripts hear the shot and notice where it went.
			if ( !shot.NoEvents ) PdDirector.Of( Scene )?.PlayerFired( Noise, shot.Origin ?? WorldPosition, shot.HitPosition, shot.HitObject );
			return;
		}
		GameObject.Parent?.Components.Get<PdGunfireFlash>( FindMode.EverythingInSelfAndDescendants )?.Flash();
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		// In someone's inventory, drawn or put away, it is shown by its view and held models instead.
		bool carried = IsHeld || Inventory.IsValid();
		if ( PickupRenderer.IsValid() && PickupRenderer.Enabled == carried ) PickupRenderer.Enabled = !carried;
	}

	/// <summary>How quickly the gun catches the view up, the most it may trail in degrees, and how much of that shows. This mount's figures.</summary>
	const float TrailCatchUp = 14, MostTrail = 12, TrailShare = 0.5f;

	Rotation _trail;
	bool _trailing;
	PdArms _arms;

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		if ( !ViewModel.IsValid() )
		{
			base.PlaceViewModel( camera, view );
			return;
		}

		// Out on a quarter sine, back on a half cosine, as the game times it.
		float kick = Formats.PdRecoil.Amount( KickOutTicks, KickBackTicks, TimeSinceShoot );

		// A little weight: the gun trails the view as it turns and catches up, hands and all.
		if ( !_trailing ) (_trail, _trailing) = (view.Rotation, true);
		_trail = Rotation.Slerp( _trail, view.Rotation, 1 - System.MathF.Exp( -Time.Delta * TrailCatchUp ) );
		float behind = _trail.Distance( view.Rotation );
		if ( behind > MostTrail ) _trail = Rotation.Slerp( view.Rotation, _trail, MostTrail / behind );
		var aim = Rotation.Slerp( view.Rotation, _trail, TrailShare );

		var rotation = aim * Rotation.FromPitch( -KickUp * kick );
		var position = view.Position + aim * ViewOffset - aim.Forward * (KickBack * kick);
		ViewModel.WorldTransform = new Transform( position, rotation );

		// Outside arms are placed from the gun, so they are placed again now that it has moved.
		if ( !_arms.IsValid() ) _arms = ViewModel.GetComponent<PdArms>();
		if ( _arms.IsValid() ) _arms.Pose();
	}
}
