using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>A character, gun or prop model file.</summary>
internal sealed class ModelLoader( int file, float scale, bool includeOptional, bool inside = false, bool alternate = false ) : ResourceLoader<GameMount>
{
	protected override object Load() => Loading.Try( Path, Build );

	/// <summary>A head's numbered parts (MODELPART_HEAD_* in the game).</summary>
	const int HeadSunglasses = 0, HeadEyesClosed = 3, HeadEyepiece = 4;

	float _animScale = 1;

	object Build()
	{
		PdModel model;
		try
		{
			model = PdModelReader.Read( Host.Rom.ReadFile( file ), Host.Materials.Size );
		}
		catch ( InvalidDataException e )
		{
			Log.Warning( $"{Path}: {e.Message}" );
			return null;
		}

		// A body or head in the game's table is drawn at its row's size, and its animations' moves
		// scaled by the row's animation scale (body.c: scale x 0.1 and animscale).
		float drawScale = scale, animScale = 1;
		HashSet<int> hidden = null;
		foreach ( var row in Host.Bodies )
		{
			if ( row.File != file ) continue;
			(drawScale, animScale) = (GameMount.BodyScale * row.Scale, row.AnimScale);
			break;
		}
		_animScale = animScale;

		// A head shows neither sunglasses, nor the eyepiece, nor closed eyes while alive (body.c, chr.c).
		if ( Host.Rom.FileName( file ).StartsWith( "Chead" ) ) hidden = new HashSet<int> { HeadSunglasses, HeadEyesClosed, HeadEyepiece };

		if ( alternate )
		{
			if ( hidden is not null ) hidden.Remove( HeadEyepiece );
			else hidden = new HashSet<int> { Host.Rom.FileName( file ).StartsWith( 'P' ) ? 0xb7 : 7 };
		}

		float toInches = drawScale * ModelBuilding.Inches;

		// A body's own shape is splayed flat, ready to be animated. Stand it up in the first frame
		// of its first animation, so that is what it looks like before anything plays.
		var clips = Clips( model, out int parts );
		float[][] standing = null;
		if ( clips.Count > 0 )
		{
			try
			{
				standing = PdPosing.Pose( model, Host.Animations.Sample( clips[0].Index, 0, parts ), animScale );
				PdPosing.Apply( model, standing );
			}
			catch ( InvalidDataException e )
			{
				Log.Warning( $"{Path}: {e.Message}" );
				standing = null;
				clips.Clear();
			}
		}

		var points = new List<Vector3>();
		var triangles = new List<int>();
		// Dr. Caroll's two displays each show one of six expressions.
		var groups = Host.Rom.FileName( file ) == "CdrcarrollZ" ? new List<int>() : null;
		var meshes = ModelBuilding.Meshes( Host, Path, model, toInches, includeOptional, points, hidden, inside: inside, allIndices: triangles, groups: groups );
		if ( meshes.Count == 0 ) return null;

		var builder = Model.Builder.WithName( Path );

		// Joints are added parent first, which is the order the reader found them in.
		for ( int i = 0; i < model.Joints.Count; i++ )
		{
			var joint = model.Joints[i];
			var bind = standing is null
				? new Transform( ModelBuilding.Point( joint.WorldX, joint.WorldY, joint.WorldZ, toInches ), Rotation.Identity )
				: JointTransform( standing[i], toInches );
			builder.AddBone( ModelBuilding.JointName( i ), bind.Position, bind.Rotation, joint.Parent >= 0 ? ModelBuilding.JointName( joint.Parent ) : null );
		}

		AddAnimations( builder, model, clips, parts, toInches );

		for ( int i = 0; i < meshes.Count; i++ )
		{
			if ( groups is not null && groups[i] is >= 0 and < 12 )
				builder.AddMesh( meshes[i], groups[i] < 6 ? "left" : "right", groups[i] % 6 );
			else builder.AddMesh( meshes[i] );
		}

		// A prop placed in a level is as solid as its own surfaces: a door frame or an arch has a way
		// through it, which a box around the whole of it would block. Props are only ever static here;
		// characters and guns bring their own boxes when they move, so for them a box is enough.
		var bounds = BBox.FromPoints( points );
		if ( Host.Rom.FileName( file ).StartsWith( 'P' ) && triangles.Count >= 3 ) builder.AddCollisionMesh( points, triangles );
		else if ( bounds.Size.Length > 0.01f ) builder.AddCollisionBox( bounds.Size * 0.5f, bounds.Center );

		return builder.Create();
	}

	/// <summary>Longer animations are cutscene performances; leaving them out keeps a body quick to load.</summary>
	internal const int LongestClip = 320;   // the longest fall the game uses for a person is 303 frames

	/// <summary>The game plays its animations at half its sixty ticks a second.</summary>
	internal const float FrameRate = 30;

	/// <summary>
	/// The animations that fit this model. The table does not say which skeleton an animation is
	/// for, so they are matched by how many parts they describe. Only full bodies are matched: a
	/// one-part animation could be for a door or a camera just as well.
	/// </summary>
	List<PdAnimationInfo> Clips( PdModel model, out int parts )
	{
		parts = 0;
		foreach ( var joint in model.Joints ) parts = System.Math.Max( parts, joint.Part + 1 );

		var clips = new List<PdAnimationInfo>();
		if ( !model.IsCharacter || parts < 15 || Host.Animations is null ) return clips;

		foreach ( var info in Host.Animations.All )
			if ( info.Parts == parts && !info.HasCamera && info.Frames > 0 && info.Frames <= LongestClip ) clips.Add( info );
		return clips;
	}

	internal static Transform JointTransform( float[] pose, float toInches )
	{
		var forward = ModelBuilding.Point( pose[6], pose[7], pose[8], 1 );
		var up = ModelBuilding.Point( pose[3], pose[4], pose[5], 1 );
		return new Transform( ModelBuilding.Point( pose[9], pose[10], pose[11], toInches ), Rotation.LookAt( forward, up ) );
	}

	void AddAnimations( ModelBuilder builder, PdModel model, List<PdAnimationInfo> clips, int parts, float toInches )
	{
		var world = new Transform[model.Joints.Count];
		var frame = new List<Transform>( model.Joints.Count );

		foreach ( var info in clips )
		{
			try
			{
				var frames = new List<List<Transform>>( info.Frames );
				for ( int f = 0; f < info.Frames; f++ )
				{
					var pose = PdPosing.Pose( model, Host.Animations.Sample( info.Index, f, parts ), _animScale );
					frame = new List<Transform>( model.Joints.Count );
					for ( int i = 0; i < pose.Length; i++ )
					{
						world[i] = JointTransform( pose[i], toInches );
						int parent = model.Joints[i].Parent;
						frame.Add( parent >= 0 && parent < i ? world[parent].ToLocal( world[i] ) : world[i] );
					}
					frames.Add( frame );
				}

				var animation = builder.AddAnimation( $"anim_{info.Index:x4}", FrameRate ).WithLooping( info.Loops );
				foreach ( var each in frames ) animation.AddFrame( each );
				if ( frames.Count == 1 ) animation.AddFrame( frames[0] );
			}
			catch ( InvalidDataException )
			{
				// One unreadable animation is no reason to lose the model.
			}
		}
	}
}
