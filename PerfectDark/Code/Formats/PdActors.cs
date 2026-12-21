using System;
using System.Collections.Generic;
using System.IO;

namespace PerfectDark.Formats;

/// <summary>What the game's own table says about a gun that shoots bullets.</summary>
public sealed class PdWeapon
{
	/// <summary>Only shorten the remaining interval of the previous shot. Equip and secondary delays stand.</summary>
	public static bool MayAccelerate( float sinceShot, float oldGap, float newGap, float remaining ) =>
		newGap < oldGap && sinceShot >= 0 && sinceShot < oldGap &&
		remaining > Math.Max( 0, newGap - sinceShot ) && remaining <= oldGap - sinceShot + 0.02f;

	public const int Shotgun = 0x13;     // WEAPON_SHOTGUN

	/// <summary>
	/// Whether a fresh press of a single-shot gun may fire before a held trigger would: only inside the
	/// wait its own last shot set, once the tap time is past, and not while a shot waits for its frame.
	/// A longer wait than that one was set by something else (drawing it, a swing, a burst) and stands.
	/// </summary>
	public static bool MayTapEarly( float sinceShot, float tapDelay, float heldDelay, float waitLeft, bool shotPending ) =>
		tapDelay >= 0 && !shotPending && sinceShot >= tapDelay && sinceShot < heldDelay && waitLeft <= heldDelay - sinceShot + 0.02f;

	/// <summary>
	/// A slide after a shot: back a quarter of its travel a tick until it is all the way back, then
	/// forward a sixth a tick, but only while a round is loaded; an empty gun's slide stays back (bgunUpdateSlide).
	/// </summary>
	public static (float Back, bool Going) Slide( float back, bool going, float travel, bool loaded, float seconds )
	{
		float ticks = seconds * 60;
		if ( going )
		{
			back += travel * 0.25f * ticks;
			return back >= travel ? (travel, false) : (back, true);
		}
		if ( loaded ) back = Math.Max( 0, back - travel / 6 * ticks );
		return (back, false);
	}

	/// <summary>
	/// How far an automatic has spun up, from 0 to 1: firing adds a tick's worth over its acceleration
	/// ticks, not firing takes it away over its deceleration ticks; with none, at once (bondgun.c).
	/// </summary>
	public static float Spin( float spin, bool firing, int accel, int decel, float seconds )
	{
		float ticks = seconds * 60;
		if ( firing ) return accel > 0 ? Math.Min( 1, spin + ticks / accel ) : 1;
		return decel > 0 ? Math.Max( 0, spin - ticks / decel ) : 0;
	}

	/// <summary>The time between an automatic's rounds at a spin: its rate goes from the initial to the top rate.</summary>
	public static float ShotGap( float initialRpm, float topRpm, float spin ) => 60 / (initialRpm + (topRpm - initialRpm) * spin);

	/// <summary>An automatic's rounds a minute when it starts and at full speed, and its spin-up and spin-down ticks.</summary>
	public float InitialRpm, TopRpm;
	public int SpinUp, SpinDown;

	/// <summary>
	/// How long a newly drawn gun takes before it can be used: a tick and then its equip animation,
	/// or with none, the 23 ticks it takes to swing up (bgunTickIncChangeGun).
	/// </summary>
	public static float EquipSeconds( float animation ) => animation > 0 ? animation + 1 / 60f : 23 / 60f;

	/// <summary>Rounds one pull of the trigger fires, from a function's burst flags (bgun0f09a3f8).</summary>
	public static int BurstOf( uint flags ) =>
		(flags & 0x00020000) != 0 ? 5 : (flags & 0x00000002) != 0 ? 3 : (flags & 0x00001000) != 0 ? 2 : 1;

	/// <summary>The time between a burst's rounds: three ticks, thirteen for the shotgun (bgun0f09a3f8).</summary>
	public static float BurstGap( int number ) => (number == Shotgun ? 13 : 3) / 60f;

	/// <summary>Rounds a pull fires with each function.</summary>
	public int Burst = 1, SecondBurst = 1;

	/// <summary>
	/// The width in degrees of the cone a gun's shots fall in. The game moves the aim by up to a
	/// quarter of the spread in degrees either way, whatever the field of view
	/// (bgunCalculatePlayerShotSpread), so the cone is half the spread wide.
	/// </summary>
	public static float ConeDegrees( float spread ) => float.IsFinite( spread ) && spread > 0 ? spread / 2 : 0;

	/// <summary>Shots a pull of the trigger makes: six for the shotgun, one for any other gun (handTickAttack).</summary>
	public static int PelletsOf( int number ) => number == Shotgun ? 6 : 1;

	/// <summary>How long after the trigger the shot goes off, in seconds: when its fire animation reaches the frame its script marks.</summary>
	public float ShotWait;

	/// <summary>Which cartridge its spent cases are, or -1 for none, and the fire animation's frames at which one pops out.</summary>
	public int Casing = -1;
	public List<int> CasingFrames = new(), ReloadCasingFrames = new();

	/// <summary>How far the slide goes back when the gun fires, in the game's units; 0 for a gun without one.</summary>
	public float SlideTravel;

	/// <summary>The spread figure of the gun's first function.</summary>
	public float Spread;

	/// <summary>How far an automatic shakes while it fires, each way in the game's units: side, up, forward (recoilsettings).</summary>
	public float ShakeX, ShakeY, ShakeZ;

	/// <summary>
	/// How long after a single shot the next can come, in seconds (bgun0f09aba4). The hand kicks for
	/// kickOut + kickBack ticks; with the trigger held it fires again once recovery ticks more have
	/// passed. A fresh press may come once the kick is done if cutOver is not negative, or sooner on
	/// guns that cut the kick short: pressed cutAfter ticks in, it eases out over cutOver more.
	/// </summary>
	public static (float Held, float Tapped) ShotTimes( int kickOut, int kickBack, int cutAfter, int cutOver, int recovery )
	{
		int kick = Math.Max( 0, kickOut + kickBack );
		int held = kick + Math.Max( 0, recovery );
		int tapped = held;
		if ( cutOver >= 0 )
		{
			tapped = kick;
			if ( cutAfter > 0 && cutAfter + cutOver < kick ) tapped = cutAfter + cutOver;
		}
		return (held / 60f, tapped / 60f);
	}

	/// <summary>The file holding the model you see in your hand.</summary>
	public int ViewFile;

	public bool Automatic;
	public float MeleeRange;

	/// <summary>For a gun that fires one shot a press: how soon a fresh press may fire again, in seconds.</summary>
	public float TapDelay;

	/// <summary>In the game's own units, where an ordinary pistol is 1.</summary>
	public float Damage;

	/// <summary>The sound it makes, as the game names it: see <see cref="PdSoundMap"/>.</summary>
	public int Sound;

	/// <summary>Seconds between shots.</summary>
	public float Delay;

	/// <summary>Where the game holds it in view: right, up and towards the viewer, in centimetres.</summary>
	public float ViewX, ViewY, ViewZ;

	/// <summary>The animations for taking it out, firing and reloading, or -1.</summary>
	public int EquipAnimation = -1, FireAnimation = -1, ReloadAnimation = -1;

	/// <summary>Frames a second each plays at. The script's frame numbers for sounds and parts are on the same clock.</summary>
	public float EquipRate = PdWeaponTable.GunFrameRate, FireRate = PdWeaponTable.GunFrameRate, ReloadRate = PdWeaponTable.GunFrameRate;

	/// <summary>Sounds each of those scripts plays: the animation frame it comes on, and the sound as the game names it.</summary>
	public List<(int Frame, int Sound)> EquipSounds = new(), FireSounds = new(), ReloadSounds = new();

	/// <summary>Numbered parts each script shows or hides part-way through: the frame, the part, and which.</summary>
	public List<(int Frame, int Part, bool Show)> EquipParts = new(), FireParts = new(), ReloadParts = new();

	/// <summary>Its reload script repeats until the gun is full: rounds go in one at a time.</summary>
	public bool ReloadsOneAtATime;

	/// <summary>How far back and how far up the gun jumps when fired, in the game's own figures.</summary>
	public float RecoilDistance, RecoilAngle;

	/// <summary>How loud it is, from its first function's noise settings.</summary>
	public PdNoise Noise = PdNoise.Silent;

	/// <summary>How many ticks of a sixtieth of a second the kick takes going out and coming back.</summary>
	public int RecoilOutTicks, RecoilBackTicks;

	/// <summary>Whether firing shows a muzzle flash: unless the trigger's function says not (FUNCFLAG_NOMUZZLEFLASH).</summary>
	public bool Flashes = true;

	/// <summary>How far the muzzle flash is stretched along the barrel (struct weapon's muzzlez).</summary>
	public float MuzzleZ = 1;

	/// <summary>WEAPONFLAG_00008000, "special environment mapping": the gun is lit from the other side.</summary>
	public bool SpecialLight;
	public bool OneHanded;

	/// <summary>The game's number for the weapon (its place in g_Weapons), or -1 if the list was not found; and where its record is.</summary>
	public int Number = -1, Record;

	public PdProjectile Projectile, SecondProjectileInfo;
	public int SecondAmmo;
	public bool ExplosiveShells;

	public const int SecondNone = 0, SecondShoots = 1, SecondProjectile = 2, SecondSwings = 3, SecondDeploy = 4;
	public int DeployModel = -1, ArmTicks;
	public int Second;

	/// <summary>The second function's damage, time between uses, whether it keeps firing, its sound, and a swing's reach in game units.</summary>
	public float SecondDamage = 1, SecondDelay = 0.25f, SecondRange;
	public bool SecondAutomatic;
	public int SecondSound;

	/// <summary>Rounds in a magazine (0 if it has none) and the game's number for the kind of round.</summary>
	public int ClipSize, AmmoKind;

	/// <summary>The numbered parts of the view model that are not shown: spare magazines, attachments it does not have.</summary>
	public List<int> HiddenParts = new();
}

/// <summary>
/// Which way a gun model points, from its size alone. A carried gun's origin is where it is held,
/// so the barrel is the long way from there, and the grip is the part that hangs furthest off the
/// remaining tall axis. A guess, but one that needs no list of guns.
/// </summary>
public static class PdGunAxes
{
	/// <summary>The box is lowest and highest along each of the three axes in turn.</summary>
	public static void Find( float[] box, out float[] forward, out float[] up )
	{
		int longest = 0, thinnest = 0;
		for ( int a = 1; a < 3; a++ )
		{
			if ( Size( box, a ) > Size( box, longest ) ) longest = a;
			if ( Size( box, a ) <= Size( box, thinnest ) ) thinnest = a;
		}
		if ( thinnest == longest ) thinnest = (longest + 1) % 3;
		int tall = 3 - longest - thinnest;

		forward = new float[3];
		up = new float[3];
		forward[longest] = Math.Abs( box[longest * 2 + 1] ) >= Math.Abs( box[longest * 2] ) ? 1 : -1;
		up[tall] = Math.Abs( box[tall * 2 + 1] ) >= Math.Abs( box[tall * 2] ) ? -1 : 1;
	}

	static float Size( float[] box, int axis ) => box[axis * 2 + 1] - box[axis * 2];
}

/// <summary>
/// The game's weapon records, found in its data segment. A record starts with the file numbers of
/// the gun's two models and holds pointers to what its two triggers do; a trigger that shoots
/// carries the damage, the sound, and for an automatic the rounds a minute. Only the first trigger
/// is read, and only if it shoots bullets: thrown, swung and rocket-firing weapons are left out.
///
/// Format reference: struct weapon and struct weaponfunc_shoot in src/include/types.h,
/// fgsfdsfgs/perfect_dark.
/// </summary>
public static class PdWeaponTable
{
	const int RecordBytes = 0x50, FunctionBytes = 0x48;

	/// <summary>
	/// A gun animation at the script's usual speed advances a frame every tick of the game's
	/// sixty a second: twice the rate characters' animations play at.
	/// </summary>
	public const float GunFrameRate = 60;
	const uint ShootsOnce = 0x001, ShootsOn = 0x101, Launches = 0x201, NoMuzzleFlash = 0x2000;

	// funcdef_shootprojectile extends the normal shoot record past +0x40.
	static PdProjectile Projectile( byte[] data, int f )
	{
		if ( f < 0 || f > data.Length - 0x62 || Be.U32( data, f ) != Launches ) return null;
		int model = Be.S32( data, f + 0x40 );
		if ( model is < 1 or > 0xffff ) return null;
		return new PdProjectile( model, Be.U32( data, f + 0x10 ), Float( data, f + 0x48 ),
			Be.S32( data, f + 0x4c ), Float( data, f + 0x50 ), Be.S32( data, f + 0x54 ),
			Be.S32( data, f + 0x58 ), Float( data, f + 0x5c ), Be.U16( data, f + 0x60 ) );
	}

	public static List<PdWeapon> Read( byte[] data, Func<int, bool> isGunFile, bool variants = false )
	{
		var guns = new List<PdWeapon>();
		var seen = new HashSet<int>();

		for ( int o = 0; o + RecordBytes <= data.Length; o += 4 )
		{
			int view = Be.U16( data, o );
			if ( !isGunFile( view ) || !isGunFile( Be.U16( data, o + 2 ) ) ) continue;

			long function = (long)Be.U32( data, o + 0x14 ) - PdRomLayout.DataAddress;
			if ( function < 0 || function + FunctionBytes > data.Length ) continue;

			int f = (int)function;
			uint type = Be.U32( data, f );
			var launch = Projectile( data, f );
			bool melee = type == Swings && Float( data, f + 0x14 ) is > 0 and < 1000 && Float( data, f + 0x18 ) is > 0 and < 2000;
			if ( type != ShootsOnce && type != ShootsOn && launch is null && !melee ) continue;
			if ( !variants && !seen.Add( view ) ) continue;

			float damage = BitConverter.Int32BitsToSingle( Be.S32( data, f + 0x1c ) );
			float perMinute = type == ShootsOn ? BitConverter.Int32BitsToSingle( Be.S32( data, f + 0x44 ) ) : 0;
			int recovery = data[f + 0x18];

			var gun = new PdWeapon
			{
				ViewFile = view,
				Record = o,
				Projectile = launch,
				Automatic = type == ShootsOn,
				Damage = float.IsFinite( damage ) && damage > 0 ? damage : 1,
				Spread = Float( data, f + 0x20 ),
				SlideTravel = Sane( Float( data, f + 0x30 ) ),
				TopRpm = perMinute >= 30 && perMinute <= 6000 ? perMinute : 0,
				InitialRpm = type == ShootsOn && Float( data, f + 0x40 ) is var initial and >= 30 and <= 6000 ? initial : perMinute >= 30 && perMinute <= 6000 ? perMinute : 0,
				SpinUp = type == ShootsOn ? Math.Max( 0, (int)(sbyte)data[f + 0x50] ) : 0,
				SpinDown = type == ShootsOn ? Math.Max( 0, (int)(sbyte)data[f + 0x51] ) : 0,
				Burst = PdWeapon.BurstOf( Be.U32( data, f + 0x10 ) ),
				Sound = Be.U16( data, f + 0x3a ),
				ViewX = Float( data, o + 0x2c ), ViewY = Float( data, o + 0x30 ), ViewZ = Float( data, o + 0x34 ),
				Delay = perMinute >= 30 && perMinute <= 6000 ? 60 / perMinute : PdWeapon.ShotTimes( (sbyte)data[f + 0x24], (sbyte)data[f + 0x25], (sbyte)data[f + 0x26], (sbyte)data[f + 0x27], (sbyte)data[f + 0x18] ).Held,
				TapDelay = PdWeapon.ShotTimes( (sbyte)data[f + 0x24], (sbyte)data[f + 0x25], (sbyte)data[f + 0x26], (sbyte)data[f + 0x27], (sbyte)data[f + 0x18] ).Tapped,
				RecoilDistance = Float( data, f + 0x28 ), RecoilAngle = Float( data, f + 0x2c ),
				RecoilOutTicks = (sbyte)data[f + 0x24], RecoilBackTicks = (sbyte)data[f + 0x25],
				Flashes = (Be.U32( data, f + 0x10 ) & NoMuzzleFlash) == 0,
				MuzzleZ = Float( data, o + 0x28 ),
				OneHanded = (Be.U32( data, o + 0x4c ) & 8) != 0,
				SpecialLight = (Be.U32( data, o + 0x4c ) & 0x8000) != 0,
			};
			if ( melee )
			{
				// A swing stores damage and range where a firearm would have
				// pointers and recoil. Its ammunition is the weapon itself.
				gun.MeleeRange = Float( data, f + 0x18 );
				gun.Damage = Float( data, f + 0x14 );
				gun.Delay = gun.TapDelay = 0.5f;
				gun.Flashes = false;
				gun.Sound = 0;
				gun.Spread = gun.SlideTravel = gun.RecoilDistance = gun.RecoilAngle = 0;
				gun.RecoilOutTicks = gun.RecoilBackTicks = 0;
			}
			else if ( Offset( data, Be.U32( data, f + 0x14 ), 0x0c ) is int shake and >= 0 )
				(gun.ShakeX, gun.ShakeY, gun.ShakeZ) = (Sane( Float( data, shake ) ), Sane( Float( data, shake + 4 ) ), Sane( Float( data, shake + 8 ) ));
			if ( Offset( data, Be.U32( data, f + 0x08 ), 0x14 ) is int noise and >= 0 )
				gun.Noise = new PdNoise( Float( data, noise ), Float( data, noise + 4 ), Float( data, noise + 8 ), Float( data, noise + 0x0c ), Float( data, noise + 0x10 ) );
			gun.EquipAnimation = Script( data, Be.U32( data, o + 0x04 ), gun.EquipSounds, gun.EquipParts, out _, out gun.EquipRate, 0 );
			gun.FireAnimation = Script( data, Be.U32( data, f + 0x0c ), gun.FireSounds, gun.FireParts, out _, out gun.FireRate, 0 );
			gun.CasingFrames = CasingFrames( data, Be.U32( data, f + 0x0c ) );
			gun.ShotWait = gun.FireAnimation >= 0 ? ShotWaitFrame( data, Be.U32( data, f + 0x0c ) ) / gun.FireRate : 0;

			if ( Offset( data, Be.U32( data, o + 0x1c ), 0x14 ) is int ammo and >= 0 )
			{
				gun.AmmoKind = Be.S32( data, ammo );
				gun.ClipSize = Math.Clamp( (int)Be.S16( data, ammo + 8 ), 0, 999 );
				gun.Casing = Be.S32( data, ammo + 4 ) is int eject and >= 0 and < 4 ? eject : -1;
				gun.ReloadCasingFrames = CasingFrames( data, Be.U32( data, ammo + 0x0c ) );
				gun.ReloadAnimation = Script( data, Be.U32( data, ammo + 0x0c ), gun.ReloadSounds, gun.ReloadParts, out gun.ReloadsOneAtATime, out gun.ReloadRate, 0 );
			}

			if ( melee ) { gun.ClipSize = 0; gun.Casing = -1; }
			ReadSecond( data, o, gun );
			gun.HiddenParts.AddRange( Visibility( data, Be.U32( data, o + 0x3c ) ) );

			guns.Add( gun );
		}
		Number( data, guns );
		return guns;
	}

	/// <summary>The length of the game's weapon list found by the last read, for checking.</summary>
	public static int ListLength { get; private set; }

	/// <summary>
	/// Numbers the guns as the game does: by their place in g_Weapons, a run of pointers into the
	/// data that leads to their records. The run that leads to the most of them is the list.
	/// </summary>
	static void Number( byte[] data, List<PdWeapon> guns )
	{
		ListLength = 0;
		if ( guns.Count < 2 ) return;
		var byRecord = new Dictionary<uint, PdWeapon>();
		foreach ( var gun in guns ) byRecord[PdRomLayout.DataAddress + (uint)gun.Record] = gun;
		uint low = PdRomLayout.DataAddress, high = PdRomLayout.DataAddress + (uint)data.Length;

		int bestStart = -1, bestLength = 0, bestHits = 1;
		for ( int start = 0; start + 4 <= data.Length; )
		{
			int length = 0, hits = 0;
			while ( start + length * 4 + 4 <= data.Length )
			{
				uint pointer = Be.U32( data, start + length * 4 );
				if ( pointer < low || pointer >= high || (pointer & 3) != 0 ) break;
				if ( byRecord.ContainsKey( pointer ) ) hits++;
				length++;
			}
			if ( hits > bestHits ) (bestStart, bestLength, bestHits) = (start, length, hits);
			start += length > 0 ? length * 4 : 4;
		}
		if ( bestStart < 0 ) return;

		ListLength = bestLength;
		for ( int i = 0; i < bestLength; i++ )
			if ( byRecord.TryGetValue( Be.U32( data, bestStart + i * 4 ), out var gun ) && gun.Number < 0 ) gun.Number = i;
	}

	/// <summary>
	/// Which parts the first-person model hides, as the game decides each frame
	/// (bgunExecuteGunVisCommands, then bgun0f098030 always hiding part 0x42). A command is ten
	/// bytes: a condition (0 ends the list, 1 always, 4 an upgrade is fitted, 5 in the left hand,
	/// 6 in the right), its value, an operation (0 show if true, 1 hide if true, 3 show if true and
	/// hide if not) and the part. Judged for one gun in the right hand with no upgrades.
	/// </summary>
	static List<int> Visibility( byte[] data, uint pointer )
	{
		const int Always = 1, Upgrade = 4, LeftHand = 5, RightHand = 6, Unused = 0x42;
		var hidden = new HashSet<int>();
		int at = Offset( data, pointer, 10 );
		for ( int i = 0; at >= 0 && i < 64 && at + 10 <= data.Length; i++, at += 10 )
		{
			int condition = data[at];
			if ( condition == 0 ) break;
			bool holds = condition is Always or RightHand || condition is not (Upgrade or LeftHand);
			int op = data[at + 4], part = Be.U16( data, at + 6 );
			if ( holds && op is 0 or 3 ) hidden.Remove( part );
			if ( (holds && op == 1) || (!holds && op == 3) ) hidden.Add( part );
		}
		hidden.Add( Unused );

		// The muzzle flashes (MODELPART_GUN_MUZZLEFLASH1 to 3) are shown by the game's firing code
		// only as a shot goes off; between shots they are hidden.
		for ( int flash = 0x5a; flash <= 0x5c; flash++ ) hidden.Add( flash );
		return new List<int>( hidden );
	}

	/// <summary>
	/// The gun's second function: shooting (weaponfunc_shoot's damage at +0x1c, recovery at +0x18,
	/// sound at +0x3a, rounds a minute at +0x44 if automatic) or a swing (weaponfunc_melee's damage
	/// and range at +0x14 and +0x18).
	/// </summary>
	static void ReadSecond( byte[] data, int record, PdWeapon gun )
	{
		int f = Offset( data, Be.U32( data, record + 0x18 ), FunctionBytes );
		if ( f < 0 ) return;
		uint type = Be.U32( data, f );
		var launch = Projectile( data, f );
		if ( type is ShootsOnce or ShootsOn || launch is not null )
		{
			float damage = BitConverter.Int32BitsToSingle( Be.S32( data, f + 0x1c ) );
			float perMinute = type == ShootsOn ? BitConverter.Int32BitsToSingle( Be.S32( data, f + 0x44 ) ) : 0;
			int recovery = data[f + 0x18];
			gun.Second = launch is null ? PdWeapon.SecondShoots : PdWeapon.SecondProjectile;
			gun.SecondProjectileInfo = launch;
			gun.ExplosiveShells = (Be.U32( data, f + 0x10 ) & 0x4000) != 0;
			int ammo = Offset( data, Be.U32( data, record + 0x20 ), 4 );
			if ( ammo >= 0 && Be.S32( data, ammo ) is int kind and >= 1 and <= 32 ) gun.SecondAmmo = kind;
			gun.SecondAutomatic = type == ShootsOn;
			gun.SecondBurst = PdWeapon.BurstOf( Be.U32( data, f + 0x10 ) );
			gun.SecondDamage = float.IsFinite( damage ) && damage > 0 ? damage : 1;
			gun.SecondSound = Be.U16( data, f + 0x3a );
			gun.SecondDelay = perMinute >= 30 && perMinute <= 6000 ? 60 / perMinute : PdWeapon.ShotTimes( (sbyte)data[f + 0x24], (sbyte)data[f + 0x25], (sbyte)data[f + 0x26], (sbyte)data[f + 0x27], (sbyte)data[f + 0x18] ).Held;
		}
		else if ( type == 2 && (gun.MeleeRange > 0 || (Be.U32( data, f + 0x10 ) & 0x40000) != 0) &&
			Be.S32( data, f + 0x14 ) is int model and >= 0 and < 1024 )
		{
			gun.Second = PdWeapon.SecondDeploy;
			gun.DeployModel = model;
			gun.ArmTicks = Math.Max( 1, (int)Be.S16( data, f + 0x18 ) );
			gun.SecondDelay = Math.Clamp( Be.S32( data, f + 0x1c ), 1, 600 ) / 60f;
		}
		else if ( type == Swings )
		{
			float damage = Float( data, f + 0x14 ), range = Float( data, f + 0x18 );
			gun.Second = PdWeapon.SecondSwings;
			gun.SecondDamage = float.IsFinite( damage ) && damage > 0 ? damage : 1;
			gun.SecondRange = float.IsFinite( range ) && range > 0 && range < 2000 ? range : 60;
			gun.SecondDelay = 0.5f;
		}
	}

	static float Sane( float v ) => float.IsFinite( v ) && v >= 0 && v < 100 ? v : 0;

	const uint Swings = 0x003;     // INVENTORYFUNCTYPE_MELEE

	/// <summary>Where a pointer leads in the data, or -1 if it leads nowhere.</summary>
	static int Offset( byte[] data, uint pointer, int need )
	{
		long at = (long)pointer - PdRomLayout.DataAddress;
		return pointer != 0 && at >= 0 && at + need <= data.Length ? (int)at : -1;
	}

	/// <summary>
	/// Reads a gun script: the first animation it plays (or -1), and every sound it plays with the
	/// frame it comes on. A script is a run of eight-byte commands: a kind, a flag, a word and a
	/// value. "Play animation" has the animation in its word; "play sound" has the frame in its
	/// word and the sound in its value; "show part" and "hide part" have the frame and the part
	/// the same way; "repeat until full" marks a reload that goes a round at a time; "include" and
	/// "sometimes" lead to another script. An include flagged for a gun in each hand is passed over.
	///
	/// Not acted on: waiting for the trigger to be let go, waits, the speed of a sound, and one
	/// gun's novelty of pills popping out.
	/// </summary>
	/// <summary>
	/// The frame of a fire animation the shot waits for: the wait its script marks for the shot
	/// (bgun0f098a44 with 2), or 0 for a shot at once.
	/// </summary>
	/// <summary>The frames of an animation at which its script pops a casing out of the gun (its command 9).</summary>
	public static List<int> CasingFrames( byte[] data, uint script )
	{
		var frames = new List<int>();
		CasingFrames( data, script, frames, 0 );
		return frames;
	}

	static void CasingFrames( byte[] data, uint script, List<int> frames, int depth )
	{
		const int End = 0, Include = 6, Sometimes = 7, PopCasing = 9;
		int at = Offset( data, script, 8 );
		if ( at < 0 || depth > 4 ) return;
		for ( int i = 0; i < 64 && at + 8 <= data.Length && frames.Count < 16; i++, at += 8 )
		{
			int kind = data[at];
			if ( kind == End ) break;
			if ( kind == PopCasing ) frames.Add( Be.U16( data, at + 2 ) );
			if ( kind == Sometimes || kind == Include && data[at + 1] == 0 ) CasingFrames( data, Be.U32( data, at + 4 ), frames, depth + 1 );
		}
	}

	public static int ShotWaitFrame( byte[] data, uint script ) => Math.Max( 0, WaitFrame( data, script, 0 ) );

	static int WaitFrame( byte[] data, uint script, int depth )
	{
		const int End = 0, WaitTime = 4, Include = 6, Sometimes = 7, ForTheShot = 2;
		int at = Offset( data, script, 8 );
		if ( at < 0 || depth > 4 ) return -1;
		for ( int i = 0; i < 64 && at + 8 <= data.Length; i++, at += 8 )
		{
			int kind = data[at];
			if ( kind == End ) break;
			if ( kind == WaitTime && Be.U32( data, at + 4 ) == ForTheShot ) return Be.U16( data, at + 2 );
			if ( kind == Sometimes || kind == Include && data[at + 1] == 0 )
			{
				int inner = WaitFrame( data, Be.U32( data, at + 4 ), depth + 1 );
				if ( inner >= 0 ) return inner;
			}
		}
		return -1;
	}

	static int Script( byte[] data, uint script, List<(int, int)> sounds, List<(int, int, bool)> parts, out bool repeats, out float rate, int depth )
	{
		const int End = 0, Show = 1, Hide = 2, Sound = 5, Include = 6, Sometimes = 7, Repeat = 8, Play = 10;
		repeats = false;
		rate = GunFrameRate;
		int at = Offset( data, script, 8 );
		if ( at < 0 || depth > 4 ) return -1;

		int animation = -1;
		for ( int i = 0; i < 64 && at + 8 <= data.Length; i++, at += 8 )
		{
			int kind = data[at];
			if ( kind == End ) break;
			if ( kind == Play && animation < 0 )
			{
				animation = Be.U16( data, at + 2 );

				// The value's low half is the speed in ten-thousandths; its high half says to play backwards, which is not done.
				float speed = Be.U16( data, at + 6 ) / 10000f;
				if ( speed >= 0.1f && speed <= 4 ) rate = GunFrameRate * speed;
			}
			if ( kind == Sound && sounds.Count < 32 ) sounds.Add( (Be.U16( data, at + 2 ), (int)(Be.U32( data, at + 4 ) & 0xFFFF)) );
			if ( (kind == Show || kind == Hide) && parts.Count < 64 ) parts.Add( (Be.U16( data, at + 2 ), (int)(Be.U32( data, at + 4 ) & 0xFFFF), kind == Show) );
			if ( kind == Repeat ) repeats = true;
			if ( kind == Sometimes || kind == Include && data[at + 1] == 0 )
			{
				int found = Script( data, Be.U32( data, at + 4 ), sounds, parts, out bool inner, out float innerRate, depth + 1 );
				if ( animation < 0 && found >= 0 ) (animation, rate) = (found, innerRate);
				repeats |= inner;
			}
		}
		return animation;
	}

	static float Float( byte[] data, int o )
	{
		float value = BitConverter.Int32BitsToSingle( Be.S32( data, o ) );
		return float.IsFinite( value ) && Math.Abs( value ) < 1000 ? value : 0;
	}
}

/// <summary>A row of the game's body and head table: the file, whether it is a man's, its hands, the size it is drawn at, and how much its animations' moves are scaled.</summary>
public readonly record struct PdBodyRow( int File, bool Male, int HandFile, float Scale = 1, float AnimScale = 1 );

/// <summary>
/// The game's list of bodies and heads, in its data segment. Rows are 20 bytes: a word of flags
/// (the top bit says male), the file, two sizes as floats, a pointer that is zero on the
/// cartridge, and the file of the hands that go with a body. It is found as the longest run of rows that fit that shape.
/// </summary>
public static class PdBodyTable
{
	const int RowBytes = 20;

	public static List<PdBodyRow> Read( byte[] data, Func<int, bool> isCharacterFile )
	{
		int bestAt = 0, bestCount = 0;
		for ( int o = 0; o + RowBytes <= data.Length; )
		{
			int count = 0;
			while ( IsRow( data, o + count * RowBytes, isCharacterFile ) ) count++;
			if ( count > bestCount ) (bestAt, bestCount) = (o, count);
			o += count == 0 ? 4 : count * RowBytes;
		}

		var rows = new List<PdBodyRow>( bestCount );
		for ( int i = 0; i < bestCount; i++ )
		{
			int o = bestAt + i * RowBytes;
			float scale = Be.F32( data, o + 4 ), animScale = Be.F32( data, o + 8 );
			rows.Add( new PdBodyRow( Be.U16( data, o + 2 ), (data[o] & 0x80) != 0, Be.U16( data, o + 16 ),
				scale > 0.01f && scale < 10 ? scale : 1, animScale > 0.01f && animScale < 10 ? animScale : 1 ) );
		}
		return rows;
	}

	static bool IsRow( byte[] data, int o, Func<int, bool> isCharacterFile )
	{
		if ( o + RowBytes > data.Length || Be.U32( data, o + 12 ) != 0 || !isCharacterFile( Be.U16( data, o + 2 ) ) ) return false;
		float size = BitConverter.Int32BitsToSingle( Be.S32( data, o + 4 ) );
		return size > 0.01f && size < 100;
	}
}

/// <summary>What an animation's root does, measured from its frames.</summary>
public struct PdGait
{
	public int Index, Frames;
	public bool Loops;

	/// <summary>Average travel forward a frame, how much that varies, and average drift sideways.</summary>
	public float Forward, Wobble, Side;

	/// <summary>The root's height on the first and last frames, and its lowest.</summary>
	public float First, Last, Low;
}

public struct PdRoles
{
	/// <summary>Animation numbers, or -1 where none fits.</summary>
	public int Idle, Walk, Run, Death;

	/// <summary>How far the walk and the run travel in one frame, in the game's units.</summary>
	public float WalkPerFrame, RunPerFrame;

	/// <summary>Several ways of falling over, so that not everyone falls the same way. May be empty.</summary>
	public int[] Deaths;
}

/// <summary>
/// Picks animations for standing, walking, running and falling over from what the root does in
/// each. The cartridge has no names for its animations, so this goes by the motion alone: a walk
/// is a loop that travels steadily forward at about walking pace, and so on. The paces aimed for
/// are this mount's own choice.
/// </summary>
public static class PdGaits
{
	const float WalkPace = 45, RunPace = 115;

	public static List<PdGait> Measure( PdAnimations animations, int parts, int longest )
	{
		var gaits = new List<PdGait>();
		if ( parts <= 0 ) return gaits;
		foreach ( var info in animations.All )
		{
			if ( info.Parts != parts || info.HasCamera || info.Frames < 8 || info.Frames > longest ) continue;
			try
			{
				double sum = 0, squares = 0, side = 0;
				float first = 0, last = 0, low = float.MaxValue;
				for ( int f = 0; f < info.Frames; f++ )
				{
					var root = animations.Sample( info.Index, f, parts )[0];
					sum += root.Z;
					squares += (double)root.Z * root.Z;
					side += root.X;
					if ( f == 0 ) first = root.Y;
					last = root.Y;
					low = Math.Min( low, root.Y );
				}
				double mean = sum / info.Frames;
				gaits.Add( new PdGait
				{
					Index = info.Index, Frames = info.Frames, Loops = info.Loops,
					Forward = (float)mean, Wobble = (float)Math.Sqrt( Math.Max( squares / info.Frames - mean * mean, 0 ) ), Side = (float)(side / info.Frames),
					First = first, Last = last, Low = low,
				} );
			}
			catch ( InvalidDataException )
			{
				// An animation that cannot be read is simply not a candidate.
			}
		}
		return gaits;
	}

	/// <summary>
	/// The animations the game's own code uses for a person: standing with a gun held, walking,
	/// running and the ways of falling when shot in the body. These are choices made in the game's
	/// code, not data on the cartridge, so they are taken from the reference (chrStandChooseAnimation,
	/// chrGoPosChooseAnimation and g_DeathAnimsHumanTorso in src/game/chraction.c, fgsfdsfgs/perfect_dark).
	/// The game varies them with the weapon carried and where the person was hit; here one of each is used.
	/// </summary>
	const int PersonStands = 0x6A, PersonWalks = 0x16, PersonRuns = 0x5A;

	/// <summary>
	/// The standing animation plays at a quarter of the game's sixty frames a second
	/// (chrStandChooseAnimation), half the thirty the clips are made at.
	/// </summary>
	public const float PersonIdleRate = 0.5f;
	static readonly int[] PersonFalls = { 0x1A, 0x1C, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x24E, 0x24F, 0x253, 0x254 };

	/// <summary>
	/// Picks the roles. For a person the game's own choices are used wherever the ROM has those
	/// animations, with how far each travels measured from the data; anything missing, and every
	/// other kind of body, is picked from the motion.
	/// </summary>
	public static PdRoles Choose( List<PdGait> gaits, bool person )
	{
		var roles = Choose( gaits );
		if ( !person ) return roles;

		var byIndex = new Dictionary<int, PdGait>();
		foreach ( var g in gaits ) byIndex.TryAdd( g.Index, g );

		if ( byIndex.ContainsKey( PersonStands ) ) roles.Idle = PersonStands;
		if ( byIndex.TryGetValue( PersonWalks, out var walk ) ) (roles.Walk, roles.WalkPerFrame) = (walk.Index, walk.Forward);
		if ( byIndex.TryGetValue( PersonRuns, out var run ) ) (roles.Run, roles.RunPerFrame) = (run.Index, run.Forward);

		var falls = new List<int>();
		foreach ( int fall in PersonFalls ) if ( byIndex.ContainsKey( fall ) ) falls.Add( fall );
		if ( falls.Count > 0 ) (roles.Deaths, roles.Death) = (falls.ToArray(), falls[0]);
		return roles;
	}

	public static PdRoles Choose( List<PdGait> gaits )
	{
		var roles = new PdRoles { Idle = -1, Walk = -1, Run = -1, Death = -1, Deaths = Array.Empty<int>() };
		if ( gaits.Count == 0 ) return roles;
		var falls = new List<PdGait>();

		var heights = new List<float>();
		foreach ( var g in gaits ) heights.Add( g.First );
		heights.Sort();
		float usual = heights[heights.Count / 2];

		int idleFrames = 0;
		float walkOff = float.MaxValue, runOff = float.MaxValue, deathTravel = float.MaxValue;

		foreach ( var g in gaits )
		{
			bool upright = g.Low > usual * 0.8f && Math.Abs( g.Last - g.First ) < usual * 0.1f;

			if ( upright && Math.Abs( g.Forward ) < 0.05f && Math.Abs( g.Side ) < 0.05f && g.Wobble < 0.05f && g.Frames > idleFrames )
				(roles.Idle, idleFrames) = (g.Index, g.Frames);

			if ( upright && g.Loops && g.Forward > 2 && g.Wobble < g.Forward * 0.6f && Math.Abs( g.Side ) < g.Forward * 0.15f )
			{
				if ( Math.Abs( g.Forward - WalkPace ) < walkOff ) (roles.Walk, roles.WalkPerFrame, walkOff) = (g.Index, g.Forward, Math.Abs( g.Forward - WalkPace ));
				if ( Math.Abs( g.Forward - RunPace ) < runOff ) (roles.Run, roles.RunPerFrame, runOff) = (g.Index, g.Forward, Math.Abs( g.Forward - RunPace ));
			}

			if ( !g.Loops && g.First > usual * 0.8f && g.Last < usual * 0.35f )
			{
				falls.Add( g );
				if ( Math.Abs( g.Forward ) < deathTravel ) (roles.Death, deathTravel) = (g.Index, Math.Abs( g.Forward ));
			}
		}

		// The falls that stay nearest where they began: they suit a body that drops where it was shot.
		falls.Sort( ( a, b ) => Math.Abs( a.Forward ).CompareTo( Math.Abs( b.Forward ) ) );
		roles.Deaths = new int[Math.Min( falls.Count, 6 )];
		for ( int i = 0; i < roles.Deaths.Length; i++ ) roles.Deaths[i] = falls[i].Index;
		return roles;
	}
}

/// <summary>
/// The game names a sound either by its number in the sample bank, or (top bit set) by a row of a
/// table in its data segment that gives the number along with how to play it. Rows are four
/// bytes: the sound, then which playing settings to use. Sound numbers count from one.
///
/// Format reference: g_AudioRussMappings in src/lib/snd.c, fgsfdsfgs/perfect_dark.
/// </summary>
public static class PdSoundMap
{
	/// <summary>
	/// Whether a sound is a spoken line. Those carry two bits above their number saying how
	/// readily they interrupt one another, and the number is then the ROM file the line is in.
	/// </summary>
	public static bool IsSpeech( byte[] data, int name, out int file )
	{
		int value = name;
		if ( (name & 0x8000) != 0 )
		{
			int row = PdRomLayout.SoundMapOffset + (name & 0x7FFF) * 4;
			value = row + 4 <= data.Length ? Be.U16( data, row ) : 0;
		}
		file = value & 0x7FF;
		return (value & 0x1800) != 0;
	}

	public static int Resolve( byte[] data, int name )
	{
		if ( (name & 0x8000) == 0 ) return name & 0x7FF;
		int row = PdRomLayout.SoundMapOffset + (name & 0x7FFF) * 4;
		return row + 4 <= data.Length ? Be.U16( data, row ) & 0x7FF : 0;
	}
}

/// <summary>
/// Putting together what you see in first person. A gun's model has a full arm-and-fingers
/// skeleton but only the gun's own mesh; the hands are a separate model on the same numbered
/// parts. A gun's short animations (firing, taking it out) only describe the first few parts,
/// and the rest stay as its longest animation left them.
/// </summary>
public static class PdGunView
{
	/// <summary>The numbered part a gun's slide rides on (MODELPART_GUN_SLIDE).</summary>
	public const int SlidePart = 0x33;

	/// <summary>Adds the hand model's meshes to the gun, tying each vertex to the gun's joint with the same part number.</summary>
	public static void Attach( PdModel gun, PdModel hand )
	{
		var jointOfPart = new Dictionary<int, int>();
		for ( int i = 0; i < gun.Joints.Count; i++ ) jointOfPart.TryAdd( gun.Joints[i].Part, i );

		int firstEmbedded = gun.Embedded.Count;
		gun.Embedded.AddRange( hand.Embedded );

		foreach ( var mesh in hand.Meshes )
		{
			var copy = new PdMesh
			{
				Texture = mesh.Texture, Embedded = mesh.Embedded >= 0 ? mesh.Embedded + firstEmbedded : -1,
				Translucent = mesh.Translucent, ModeS = mesh.ModeS, ModeT = mesh.ModeT, Toggles = mesh.Toggles,
			};

			var known = new bool[mesh.Vertices.Count];
			for ( int i = 0; i < mesh.Vertices.Count; i++ )
			{
				var v = mesh.Vertices[i];
				known[i] = v.Joint >= 0 && v.Joint < hand.Joints.Count && jointOfPart.TryGetValue( hand.Joints[v.Joint].Part, out int joint );
				if ( known[i] ) v.Joint = jointOfPart[hand.Joints[v.Joint].Part];
				copy.Vertices.Add( v );
			}

			for ( int i = 0; i + 2 < mesh.Indices.Count; i += 3 )
			{
				int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
				if ( a < 0 || b < 0 || c < 0 || a >= known.Length || b >= known.Length || c >= known.Length ) continue;
				if ( known[a] && known[b] && known[c] ) copy.Indices.AddRange( new[] { a, b, c } );
			}

			if ( copy.Indices.Count > 0 ) gun.Meshes.Add( copy );
		}
	}

	/// <summary>MODELPART_GUN_MUZZLEFLASH1 to 3.</summary>
	public static readonly int[] MuzzleFlashes = { 0x5a, 0x5b, 0x5c };

	/// <summary>
	/// Stretches the muzzle flashes along their joint's Z by the gun's muzzlez, as the game does to
	/// the flash node's matrix each time it shows one (bgun0f0a4e44). With a pose, the joint's Z
	/// and position are the pose's; without, the model's own Z through the joint's rest position.
	/// </summary>
	public static void StretchFlashes( PdModel model, float[][] pose, float muzzleZ )
	{
		if ( muzzleZ <= 0 || muzzleZ == 1 ) return;
		foreach ( var mesh in model.Meshes )
		{
			bool flash = false;
			foreach ( int part in mesh.Toggles ) flash |= Array.IndexOf( MuzzleFlashes, part ) >= 0;
			if ( !flash ) continue;

			for ( int i = 0; i < mesh.Vertices.Count; i++ )
			{
				var v = mesh.Vertices[i];
				if ( v.Joint < 0 || v.Joint >= model.Joints.Count ) continue;
				var j = model.Joints[v.Joint];
				float[] m = pose is not null && v.Joint < pose.Length ? pose[v.Joint] : null;
				float ax = m?[6] ?? 0, ay = m?[7] ?? 0, az = m?[8] ?? 1;
				float ox = m?[9] ?? j.WorldX, oy = m?[10] ?? j.WorldY, oz = m?[11] ?? j.WorldZ;
				float along = (v.X - ox) * ax + (v.Y - oy) * ay + (v.Z - oz) * az;
				float more = along * (muzzleZ - 1);
				(v.X, v.Y, v.Z) = (v.X + ax * more, v.Y + ay * more, v.Z + az * more);
				mesh.Vertices[i] = v;
			}
		}
	}

	/// <summary>
	/// Lights the gun's lit parts as the console does: ambient 0x96 plus one white light by how
	/// squarely each point faces it, from (0x4d, 0x4d, 0x2e), or (0xb2, 0x4d, 0x2e) for a gun
	/// marked special (lightsSetDefault in dlights.c, var80070090 in bondgun.c). The gun is drawn
	/// in the view's frame, so the light is fixed to the view; at rest the model's axes are the view's.
	/// </summary>
	public static void Light( PdModel model, bool special )
	{
		const float Ambient = 0x96, Diffuse = 0xff;
		float lx = special ? 0xb2 - 0x100 : 0x4d, ly = 0x4d, lz = 0x2e;     // 0xb2 is a signed byte: -78
		float ll = MathF.Sqrt( lx * lx + ly * ly + lz * lz );
		(lx, ly, lz) = (lx / ll, ly / ll, lz / ll);

		foreach ( var mesh in model.Meshes )
			for ( int i = 0; i < mesh.Vertices.Count; i++ )
			{
				var v = mesh.Vertices[i];
				if ( !v.Lit ) continue;
				float nl = MathF.Sqrt( v.NX * v.NX + v.NY * v.NY + v.NZ * v.NZ );
				float facing = nl > 0 ? MathF.Max( 0, (v.NX * lx + v.NY * ly + v.NZ * lz) / nl ) : 0;
				byte c = (byte)Math.Clamp( (int)(Ambient + Diffuse * facing), 0, 255 );
				(v.R, v.G, v.B) = (c, c, c);
				mesh.Vertices[i] = v;
			}
	}

	/// <summary>
	/// The flash a shot lights, from the bullets fired so far (counted after this shot) over the
	/// flashes the model has, in order (bgun0f0a4e44 in bondgun.c); -1 if it has none.
	/// </summary>
	public static int FlashFor( int bulletsFired, IReadOnlyList<int> flashes )
		=> flashes.Count == 0 ? -1 : flashes[(int)((uint)bulletsFired % (uint)flashes.Count)];

	/// <summary>
	/// Sorts a gun's switchable parts. Those the weapon table hides and no script touches are never
	/// shown. The rest of what scripts touch must be switchable while they play; of those, a part
	/// starts hidden if the table hides it, or if the first thing any script does to it is show it
	/// (the second hand of a one-handed gun, which only appears to reload).
	/// </summary>
	public static void Parts( PdWeapon weapon, out HashSet<int> neverShown, out HashSet<int> startHidden, out HashSet<int> scripted )
	{
		scripted = new HashSet<int>();
		startHidden = new HashSet<int>();

		// The muzzle flashes are hidden but for the moment a shot fires, so they are switchable.
		foreach ( int flash in MuzzleFlashes )
			if ( weapon.HiddenParts.Contains( flash ) ) { scripted.Add( flash ); startHidden.Add( flash ); }

		var firstIsShow = new Dictionary<int, bool>();

		foreach ( var script in new[] { weapon.EquipParts, weapon.FireParts, weapon.ReloadParts } )
		{
			var seen = new HashSet<int>();
			foreach ( var (_, part, show) in script )
			{
				scripted.Add( part );
				if ( !seen.Add( part ) ) continue;
				firstIsShow[part] = firstIsShow.TryGetValue( part, out bool before ) ? before && show : show;
			}
		}

		neverShown = new HashSet<int>();
		foreach ( int part in weapon.HiddenParts )
		{
			if ( scripted.Contains( part ) ) startHidden.Add( part );
			else neverShown.Add( part );
		}
		foreach ( var (part, show) in firstIsShow )
			if ( show ) startHidden.Add( part );
	}

	/// <summary>The held pose with its first <paramref name="count"/> parts replaced by the animation's.</summary>
	public static PdPartPose[] Overlay( PdPartPose[] held, PdPartPose[] partial, int count )
	{
		var mixed = new PdPartPose[held.Length];
		for ( int i = 0; i < mixed.Length; i++ ) mixed[i] = i < count && i < partial.Length ? partial[i] : held[i];
		return mixed;
	}

	/// <summary>
	/// How the gun is held when nothing is happening. The game leaves the hands as its last
	/// animation finished (bondgun.c): once the gun has been drawn, that is the equip animation's
	/// last frame. A gun without one is held as its firing, then its reloading, ends. Null if it has
	/// none that can be read.
	/// </summary>
	public static PdPartPose[] Held( PdAnimations animations, PdWeapon weapon, int parts )
	{
		int best = -1;
		foreach ( int a in new[] { weapon.EquipAnimation, weapon.FireAnimation, weapon.ReloadAnimation } )
		{
			if ( best < 0 && a >= 0 && a < animations.All.Count && animations.All[a].Frames > 0 ) best = a;
		}
		if ( best < 0 ) return null;

		try
		{
			return animations.Sample( best, animations.All[best].Frames - 1, parts );
		}
		catch ( InvalidDataException )
		{
			return null;
		}
	}
}

/// <summary>
/// What guards say. The game keeps a table in its data segment: for each of four voices, 41
/// kinds of remark, each with three recordings to choose between. A row is four two-byte
/// numbers: the kind, then the three sounds.
///
/// Format reference: g_GuardQuipBank and aiSayQuip in src/game/chraicommands.c, fgsfdsfgs/perfect_dark.
/// </summary>
public static class PdVoices
{
	public const int Voices = 4, Kinds = 41;

	// US final data segment. Main lines have six speakers, other banks ten.
	public static int Staff( byte[] data, int speaker, int kind, int choice )
	{
		int start = kind switch { 0 => 0xf7d4, 1 => 0xf7b0, 2 => 0xf810, 3 => 0xf84c, _ => -1 };
		if ( start < 0 || speaker < 0 || speaker >= (kind == 1 ? 6 : 10) || choice < 0 || choice >= 3 ) return 0;
		int offset = start + (kind == 3 ? speaker : speaker * 3 + choice) * 2;
		return offset + 2 <= data.Length ? Be.U16( data, offset ) : 0;
	}

	public static int Gesture( byte[] data, int kind, int choice, bool oneHanded = false )
	{
		if ( kind == 254 ) return oneHanded ? 0x299 : 0x29a;
		int i = kind switch { 255 => 7 + choice % 8, 3 => 3 + choice % 2, _ => kind };
		int offset = 0xf860 + i * 2;
		return i is >= 0 and < 15 && offset + 2 <= data.Length ? Be.U16( data, offset ) : 0;
	}

	/// <summary>The sound for a remark, as the game names sounds, or 0 if there is none.</summary>
	public static int Line( byte[] data, int voice, int kind, int choice )
	{
		if ( voice < 0 || voice >= Voices || kind < 0 || kind >= Kinds ) return 0;
		int row = PdRomLayout.GuardLinesOffset + (voice * Kinds + kind) * 8;
		if ( row + 8 > data.Length ) return 0;
		return Be.U16( data, row + 2 + (choice % 3 + 3) % 3 * 2 );
	}
}

/// <summary>
/// A level's number and its music. The stage table in the data segment has a row for each level
/// with its number and its files; another table gives each numbered level three songs: its
/// theme, a track of background sound, and the theme for when things go wrong.
///
/// Format reference: struct stagetableentry and struct stagemusic in src/include/types.h, fgsfdsfgs/perfect_dark.
/// </summary>
public static class PdStages
{
	/// <summary>The number of the level whose geometry, pads and setup files these are, or -1.</summary>
	public static int NumberOf( byte[] data, int geometryFile, int padsFile, int setupFile )
	{
		int row = StageRow( data, geometryFile, padsFile, setupFile );
		return row < 0 ? -1 : Be.S16( data, row );
	}

	public static float Translation( byte[] data, int geometryFile, int padsFile, int setupFile )
	{
		int row = StageRow( data, geometryFile, padsFile, setupFile );
		if ( row < 0 || row + 0x20 > data.Length ) return 1;
		float ratio = BitConverter.Int32BitsToSingle( Be.S32( data, row + 0x1c ) ) /
			BitConverter.Int32BitsToSingle( Be.S32( data, row + 0x14 ) );
		return float.IsFinite( ratio ) && ratio > 0 ? ratio : 1;
	}

	/// <summary>The stage table can refer to a different level's pads even when
	/// a file matching the setup name exists. Prefer the authored pairing.</summary>
	public static int PadsFor( byte[] data, int geometryFile, int setupFile, int fallback )
	{
		if ( geometryFile <= 0 || setupFile <= 0 ) return fallback;
		int row = StageRow( data, geometryFile, null, setupFile );
		return row >= 0 && Be.U16( data, row + 0xc ) is > 0 and < 0xffff ? Be.U16( data, row + 0xc ) : fallback;
	}

	public static PdScanner ScannerRange( byte[] data, int geometryFile, int padsFile, int setupFile )
	{
		if ( data is null || geometryFile < 1 || setupFile < 1 ) return PdScanner.Default;
		int row = StageRow( data, geometryFile, padsFile, setupFile );
		if ( row < 0 || row + 0x32 > data.Length ) return PdScanner.Default;
		int objects = Be.S16( data, row + 0x2e ), extension = Be.S16( data, row + 0x30 );
		return objects > 0 && extension >= 0 ? new PdScanner( objects, objects + extension ) : PdScanner.Default;
	}

	static int StageRow( byte[] data, int geometryFile, int? padsFile, int setupFile )
	{
		for ( int o = 0; o + 0x12 <= data.Length; o += 4 )
		{
			if ( Be.U16( data, o + 8 ) != geometryFile || (padsFile.HasValue && Be.U16( data, o + 0xc ) != padsFile.Value) ) continue;
			if ( Be.U16( data, o + 0xe ) == setupFile || Be.U16( data, o + 0x10 ) == setupFile ) return o;
		}
		return -1;
	}

	/// <summary>A level's theme, background track and "things have gone wrong" theme, each a song number or -1.</summary>
	public static (int Theme, int Background, int Danger) Music( byte[] data, int stage )
	{
		for ( int row = PdRomLayout.StageMusicOffset, i = 0; i < 80 && row + 8 <= data.Length; i++, row += 8 )
			if ( stage >= 0 && Be.S16( data, row ) == stage ) return (Be.S16( data, row + 2 ), Be.S16( data, row + 4 ), Be.S16( data, row + 6 ));
		return (-1, -1, -1);
	}
}

/// <summary>
/// How far into its kick a gun is, from 0 at rest to 1 at the full kick, a given time after a
/// shot: rising on a quarter sine over the "out" ticks, settling on a half cosine over the "back"
/// ticks. Reference: the recoil code in bgun0f09aba4, src/game/bondgun.c, fgsfdsfgs/perfect_dark.
/// </summary>
/// <summary>A spent case thrown out of a gun, as the game throws it (casingCreateForHand, casingTick).</summary>
public static class PdCasing
{
	static readonly string[] Files = { "GcartridgeZ", "GcartrifleZ", "GcartblueZ", "GcartshellZ" };

	/// <summary>The cartridge model an ammo's casing is drawn with, or null for ammo that leaves none.</summary>
	public static string ModelFile( int eject ) => eject >= 0 && eject < Files.Length ? Files[eject] : null;

	/// <summary>
	/// How fast a casing leaves, in game units a tick, in the frame of the place it leaves from: out
	/// to the side and up, by a little more at random. Pistols flick them; the magnum drops them straight out.
	/// </summary>
	public static (float X, float Y, float Z) Launch( int weapon, float random )
	{
		const int Falcon2 = 0x02, MagSec4 = 0x05, Dy357 = 0x08, Dy357Lx = 0x09, Reaper = 0x14, Pp9i = 0x24, Cc13 = 0x25;
		if ( weapon is Dy357 or Dy357Lx ) return (0, 0, -1);
		if ( weapon is Pp9i or Cc13 or Falcon2 or MagSec4 )
			return (-(0.5333333f * (1 + random * 0.0625f)), 2.5f * (1 + random * 0.0625f), 0);
		if ( weapon == Reaper ) return (-(0.41666666f * (1 + random * 0.125f)), 3.3333333f * (1 + random * 0.125f), 0);
		return (-(1.4166666f * (1 + random * 0.125f)), 1.6666666f * (1 + random * 0.125f), 0);
	}

	/// <summary>A casing's height and upward speed after some ticks: gravity takes 1/3.6 a tick from its speed.</summary>
	public static (float Y, float Speed) Fall( float y, float speed, float ticks )
	{
		float next = speed - ticks / 3.6f;
		return (y + ticks * 0.5f * (speed + next), next);
	}
}

public static class PdRecoil
{
	/// <summary>
	/// How far through its kick the gun is. A single shot kicks from the shot. An automatic does not
	/// kick while it fires (the hand stays in its shooting state and only shakes), and kicks once
	/// when it stops (bondgun.c, the shooting states).
	/// </summary>
	public static float Kick( bool automatic, bool firing, float sinceShot, float sinceStopped, int outTicks, int backTicks )
	{
		if ( !automatic ) return Amount( outTicks, backTicks, sinceShot );
		return firing ? 0 : Amount( outTicks, backTicks, sinceStopped );
	}

	public static float Amount( int outTicks, int backTicks, float seconds )
	{
		float f = seconds * 60;
		if ( f < 0 || f >= outTicks + backTicks ) return 0;
		if ( f < outTicks ) return MathF.Sin( f * MathF.PI / 2 / outTicks );
		return MathF.Cos( (f - outTicks) * MathF.PI / backTicks ) * 0.5f + 0.5f;
	}
}

/// <summary>Projectile data stored alongside either firing function, in cartridge units.</summary>
public sealed record PdProjectile( int Model, uint Flags, float Scale, int Speed, float Deceleration,
	int Travel, int Ticks, float Retention, int Sound )
{
	public bool Bolt => Model == 0x121;
	public bool Rocket => (Flags & 0x08000000) != 0;
	public bool Sticky => (Flags & 0x100) != 0;
	public bool Sedative => (Flags & 0x200) != 0;
}
