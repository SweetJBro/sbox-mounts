using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>
/// A gun as you see it in first person: the gun's own model with a pair of hands joined on, held
/// the way the game holds it, with its taking-out, firing and reloading animations.
///
/// The hands are a separate model on the same numbered parts as the gun's skeleton. The gun's
/// short animations only describe the first few parts; the rest stay as its fullest animation
/// leaves them, which is also how it is held when nothing is happening. Parts the game's weapon
/// table hides (spare magazines, attachments this gun does not have, the muzzle flash) are left out.
///
/// The game's scripts also show and hide parts part-way through an animation: the magazine
/// during a reload, the second hand of a one-handed gun. Those parts get materials of their own
/// so that <see cref="PdGunModel"/> can switch them at the frames the scripts give.
/// </summary>
internal sealed class GunViewLoader( PdWeapon weapon, int handFile ) : ResourceLoader<GameMount>
{
	internal const string Idle = "idle", Equip = "equip", Fire = "fire", Reload = "reload";

	/// <summary>A gun's skeleton has the arms and fingers only if it reaches this many parts.</summary>
	const int PartsWithHands = 33;

	protected override object Load() => Loading.Try( Path, () =>
	{
		var model = PdModelReader.Read( Host.Rom.ReadFile( weapon.ViewFile ), Host.Materials.Size );

		int parts = 0;
		foreach ( var joint in model.Joints ) parts = System.Math.Max( parts, joint.Part + 1 );

		if ( parts >= PartsWithHands && handFile > 0 )
			PdGunView.Attach( model, PdModelReader.Read( Host.Rom.ReadFile( handFile ), Host.Materials.Size ) );

		float toInches = GameMount.BodyScale * ModelBuilding.Inches;
		var animations = Host.Animations;
		var held = animations is null ? null : PdGunView.Held( animations, weapon, parts );

		float[][] bind = null;
		if ( held is not null )
		{
			bind = PdPosing.Pose( model, held );
			PdPosing.Apply( model, bind );
		}

		PdGunView.StretchFlashes( model, bind, weapon.MuzzleZ );
		PdGunView.Light( model, weapon.SpecialLight );

		// Parts no script ever shows are left out; parts a script switches are kept, switchable.
		PdGunView.Parts( weapon, out var never, out _, out var scripted );
		var meshes = ModelBuilding.Meshes( Host, Path, model, toInches, false, null, never, scripted );
		if ( meshes.Count == 0 ) return null;

		var builder = Model.Builder.WithName( Path );
		for ( int i = 0; i < model.Joints.Count; i++ )
		{
			var joint = model.Joints[i];
			var at = bind is null
				? new Transform( ModelBuilding.Point( joint.WorldX, joint.WorldY, joint.WorldZ, toInches ), Rotation.Identity )
				: ModelLoader.JointTransform( bind[i], toInches );
			builder.AddBone( ModelBuilding.JointName( i ), at.Position, at.Rotation, joint.Parent >= 0 ? ModelBuilding.JointName( joint.Parent ) : null );
		}

		if ( held is not null )
		{
			AddClip( builder, model, Idle, true, new List<PdPartPose[]> { held, held }, toInches, 30 );
			AddClip( builder, model, Equip, false, Frames( weapon.EquipAnimation, held, parts ), toInches, weapon.EquipRate );
			AddClip( builder, model, Fire, false, Frames( weapon.FireAnimation, held, parts ), toInches, weapon.FireRate );
			AddClip( builder, model, Reload, false, Frames( weapon.ReloadAnimation, held, parts ), toInches, weapon.ReloadRate );
		}

		foreach ( var mesh in meshes ) builder.AddMesh( mesh );
		return builder.Create();
	} );

	/// <summary>An animation's frames, each laid over the held pose. Null if the gun has no such animation.</summary>
	List<PdPartPose[]> Frames( int animation, PdPartPose[] held, int parts )
	{
		var all = Host.Animations.All;
		if ( animation < 0 || animation >= all.Count || all[animation].Frames <= 0 || all[animation].Frames > 600 ) return null;

		var info = all[animation];
		var frames = new List<PdPartPose[]>( info.Frames );
		try
		{
			for ( int f = 0; f < info.Frames; f++ )
				frames.Add( PdGunView.Overlay( held, Host.Animations.Sample( animation, f, parts ), info.Parts ) );
		}
		catch ( InvalidDataException )
		{
			return null;
		}
		return frames;
	}

	static void AddClip( ModelBuilder builder, PdModel model, string name, bool loop, List<PdPartPose[]> frames, float toInches, float rate )
	{
		if ( frames is null || frames.Count == 0 ) return;

		var world = new Transform[model.Joints.Count];
		var clip = builder.AddAnimation( name, rate ).WithLooping( loop );
		foreach ( var parts in frames )
		{
			var pose = PdPosing.Pose( model, parts );
			var frame = new List<Transform>( pose.Length );
			for ( int i = 0; i < pose.Length; i++ )
			{
				world[i] = ModelLoader.JointTransform( pose[i], toInches );
				int parent = model.Joints[i].Parent;
				frame.Add( parent >= 0 && parent < i ? world[parent].ToLocal( world[i] ) : world[i] );
			}
			clip.AddFrame( frame );
		}
		if ( frames.Count == 1 ) clip.AddFrame( new List<Transform>( world ) );
	}

	/// <summary>The joint of the gun's model that carries its slide (numbered part 0x33), or -1.</summary>
	internal static int SlideJoint( GameMount host, PdWeapon weapon ) => Joints( host, weapon, PdGunView.SlidePart ) is [var j, ..] ? j : -1;

	/// <summary>The joints of the gun's model with any of these part numbers, in the order the numbers are given.</summary>
	internal static System.Collections.Generic.List<int> Joints( GameMount host, PdWeapon weapon, params int[] numbers )
	{
		var found = new System.Collections.Generic.List<int>();
		try
		{
			var model = PdModelReader.Read( host.Rom.ReadFile( weapon.ViewFile ), host.Materials.Size );
			foreach ( int number in numbers )
				if ( model.Joints.FindIndex( j => j.Number == number ) is int i and >= 0 ) found.Add( i );
		}
		catch ( System.Exception ) { }
		return found;
	}

	/// <summary>How long one of this gun's animations lasts, or zero if it has none.</summary>
	internal static float Seconds( GameMount host, int animation, float rate )
		=> host.Animations is { } a && animation >= 0 && animation < a.All.Count && rate > 0 ? a.All[animation].Frames / rate : 0;
}

/// <summary>A kind of ammunition, so that guns taking the same rounds share one supply.</summary>
internal sealed class AmmoLoader( int kind ) : ResourceLoader<GameMount>
{
	/// <summary>The most of one kind you can carry. This mount's own figure.</summary>
	const int MostCarried = 400;

	protected override object Load() => new BaseAmmoResource { Title = $"Perfect Dark ammunition {kind}", MaxReserve = MostCarried };
}
