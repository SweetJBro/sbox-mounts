using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	// Player controllers have no third-person cartridge model. Use a visual
	// double while a camera track is running so its keys can place the actor
	// anywhere in the shot without moving the controller or swapping inventory.
	sealed class Double
	{
		public int Outfit, HeadFile, Neck, Hand, Weapon = -1;
		public float Scale, AnimScale;
		public PdModel Source;
		public SkinnedModelRenderer Body;
		public ModelRenderer Head, Gun;
		public int[] Bones;
		public int Animation = -1, Start, End, Divisor;
		public float Since;
		public bool Shooting;
		public PdBody Performer;
		public Transform Previous;
		public ModelRenderer OriginalGun;
		public bool Armed;
	}

	readonly Dictionary<PdActor, Double> _doubles = new();

	internal bool Cinematic => Cutscenes && (_cameraTrack >= 0 || _fixedCamera.HasValue);

	// A level character already has the right model, variant and animation
	// groups. Pose its visual child independently of the navigation body.
	Double Direct( PdActor actor, int flags )
	{
		if ( !Cinematic || (flags & 4) == 0 ) return null;
		if ( actor.IsPlayer ) return StandIn( actor );
		if ( Guard( actor ) is not { } guard ||
			!guard.Body.IsValid() || !guard.Body.Renderer.IsValid() ) return null;
		if ( _doubles.TryGetValue( actor, out var previous ) ) return previous;
		int file = guard.BodyFile;
		if ( file <= 0 || guard.Body.Renderer.Model is not { IsError: false } model ) return null;
		var source = PdModelReader.Read( _mount.Rom.ReadFile( file ), _mount.Materials.Size );
		var row = _mount.Bodies.FirstOrDefault( b => b.File == file );
		var body = guard.Body;
		var cast = new Double
		{
			Performer = body, Previous = body.LocalTransform, Body = body.Renderer,
			Head = body.Head, HeadFile = guard.HeadFile, Source = source,
			OriginalGun = body.Gun, Armed = body.Gun.IsValid() && body.Gun.Enabled,
			Weapon = guard.HeldNumber,
			Scale = GameMount.BodyScale * (row.Scale > 0 ? row.Scale : 1) * ModelBuilding.Inches,
			AnimScale = row.AnimScale > 0 ? row.AnimScale : 1,
			Neck = source.Joints.FindIndex( j => j.Part == 2 ),
			Hand = source.Joints.FindIndex( j => j.Number == 3 ),
			Bones = new int[source.Joints.Count]
		};
		for ( int i = 0; i < cast.Bones.Length; i++ )
			cast.Bones[i] = model.Bones.GetBone( ModelBuilding.JointName( i ) )?.Index ?? -1;
		_doubles[actor] = cast;
		body.Directed = true;
		return cast;
	}

	Double CastMember( PdActor actor )
	{
		if ( actor is not null && _doubles.TryGetValue( actor, out var existing ) ) return existing;
		return StandIn( actor );
	}

	Double StandIn( PdActor actor )
	{
		if ( !Cinematic || actor?.IsPlayer != true ) return null;
		int outfit = _intro?.Outfit ?? -1;
		if ( (actor.HiddenFlags & 0x80000) != 0 )
			outfit = Stage switch { "rescue" => 10, "airbase" => 11, _ => outfit };
		if ( _doubles.TryGetValue( actor, out var previous ) )
		{
			if ( previous.Outfit == outfit && previous.Body.IsValid() ) return previous;
			if ( previous.Body.IsValid() ) previous.Body.GameObject.Destroy();
			_doubles.Remove( actor );
		}

		var costume = PdCast.Costume( outfit );
		int file = _mount.Rom.FindFile( costume.Body );
		int head = _mount.Rom.FindFile( costume.Head );
		if ( file <= 0 || _mount.ModelPath( file ) is not { } path || Model.Load( path ) is not { IsError: false } model ) return null;
		var source = PdModelReader.Read( _mount.Rom.ReadFile( file ), _mount.Materials.Size );
		var row = _mount.Bodies.FirstOrDefault( b => b.File == file );
		var visual = new GameObject( GameObject, true, "Cutscene actor" );
		var cast = new Double
		{
			Outfit = outfit, HeadFile = head, Source = source,
			Body = visual.AddComponent<SkinnedModelRenderer>(),
			Scale = GameMount.BodyScale * (row.Scale > 0 ? row.Scale : 1) * ModelBuilding.Inches,
			AnimScale = row.AnimScale > 0 ? row.AnimScale : 1,
			Neck = source.Joints.FindIndex( j => j.Part == 2 ),
			Hand = source.Joints.FindIndex( j => j.Number == 3 ),
			Bones = new int[source.Joints.Count]
		};
		cast.Body.Model = model;
		cast.Body.UseAnimGraph = false;
		for ( int i = 0; i < cast.Bones.Length; i++ )
			cast.Bones[i] = model.Bones.GetBone( ModelBuilding.JointName( i ) )?.Index ?? -1;
		if ( cast.Neck >= 0 && head > 0 && _mount.ModelPath( head ) is { } headPath && Model.Load( headPath ) is { IsError: false } face )
		{
			cast.Head = new GameObject( visual, true, "Head" ).AddComponent<ModelRenderer>();
			cast.Head.Model = face;
		}
		visual.Enabled = false;
		_doubles[actor] = cast;
		return cast;
	}

	void CastWeapon( Double cast, int number )
	{
		if ( cast is null || cast.Weapon == number && cast.Gun.IsValid() ) return;
		if ( cast.OriginalGun.IsValid() ) cast.OriginalGun.Enabled = false;
		if ( cast.Gun.IsValid() ) cast.Gun.GameObject.Destroy();
		cast.Weapon = number;
		if ( cast.Hand < 0 || number <= 1 || !_mount.CarriedModels.TryGetValue( number, out var path ) ||
			Model.Load( path ) is not { IsError: false } gun ) return;
		cast.Gun = new GameObject( cast.Body.GameObject, true, "Prop weapon" ).AddComponent<ModelRenderer>();
		cast.Gun.Model = gun;
		if ( !_mount.WeaponFiles.TryGetValue( number, out int file ) ) return;
		var source = PdModelReader.Read( _mount.Rom.ReadFile( file ), _mount.Materials.Size );
		float scale = PdModelTable.ScaleOfFile( _mount.ModelTable, file, GameMount.BodyScale );
		PdGunfireFlash.Add( cast.Gun.GameObject, source, scale * ModelBuilding.Inches );
	}

	void RenderCast( float blend )
	{
		foreach ( var (actor, cast) in _doubles )
		{
			if ( !cast.Body.IsValid() || cast.Animation < 0 || Body( actor ) is not { } anchor ) continue;
			var visual = cast.Body.GameObject;
			if ( actor.IsPlayer ) visual.Enabled = blend < 0.9f;
			if ( !visual.Enabled || cast.Body.SceneModel is not { } drawn ) continue;
			int ticks = (int)((_machine.StageSeconds - cast.Since) * 60);
			int frame = PdCast.Frame( cast.Start, cast.End, cast.Divisor, ticks );
			var info = _mount.Animations.All[cast.Animation];
			var parts = _mount.Animations.Sample( cast.Animation, frame, info.Parts );
			var pose = PdPosing.Pose( cast.Source, parts, cast.AnimScale );
			if ( pose.Length == 0 ) continue;
			bool absolute = parts[0].PlacesObject;
			visual.WorldPosition = absolute ? ShotPosition( parts[0] ) : anchor.WorldPosition;
			visual.WorldRotation = absolute ? Rotation.Identity :
				actor.Tag is PlayerController pc ? Rotation.FromYaw( pc.EyeAngles.yaw ) : anchor.WorldRotation;
			var root = absolute ? ModelLoader.JointTransform( pose[0], cast.Scale ).Position : Vector3.Zero;
			for ( int i = 0; i < pose.Length; i++ )
			{
				var local = ModelLoader.JointTransform( pose[i], cast.Scale );
				local.Position -= root;
				if ( cast.Bones[i] >= 0 ) drawn.SetBoneOverride( cast.Bones[i], in local );
				if ( i == cast.Neck && cast.Head.IsValid() ) cast.Head.LocalTransform = local;
				if ( i == cast.Hand )
				{
					if ( cast.Performer.IsValid() && cast.Performer.SkedarGrip ) local.Rotation *= PdBody.SkedarHand;
					if ( cast.Gun.IsValid() ) cast.Gun.LocalTransform = local;
					if ( cast.OriginalGun.IsValid() && cast.OriginalGun.Enabled )
						cast.OriginalGun.WorldTransform = visual.WorldTransform.ToWorld( local ).WithScale( cast.OriginalGun.WorldScale );
				}
			}
		}
	}

	void ClearCast()
	{
		foreach ( var cast in _doubles.Values )
		{
			if ( !cast.Body.IsValid() ) continue;
			if ( !cast.Performer.IsValid() ) { cast.Body.GameObject.Destroy(); continue; }
			cast.Performer.Directed = false;
			cast.Performer.LocalTransform = cast.Previous;
			cast.Body.SceneModel?.ClearBoneOverrides();
			if ( cast.Gun.IsValid() ) cast.Gun.GameObject.Destroy();
			if ( cast.OriginalGun.IsValid() ) cast.OriginalGun.Enabled = cast.Armed && cast.Performer.GameObject.Components.GetInAncestorsOrSelf<PdGuard>() is { Disarmed: false };
		}
		_doubles.Clear();
	}
}
