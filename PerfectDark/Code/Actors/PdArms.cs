namespace PerfectDark;

/// <summary>
/// Puts a pair of arms from outside the cartridge (s&box's own first-person arms, or any model
/// with the same bone names) on a Perfect Dark gun. The gun's skeleton already animates a wrist
/// and an elbow for each hand; each frame the outside arms' hands and forearms are placed from
/// those, and the rest of each arm follows.
///
/// The two skeletons were made by different people with different axes, so nothing about the
/// outside arms' bone directions is assumed. Both hands are measured the same way (which way
/// the knuckles lie from the wrist, and which side the thumb is on) and one is turned onto the
/// other. Hands are lined up at the palm, since they differ in size.
///
/// Fingers are fitted the same way, a bone at a time. The gun skeleton has a thumb of two joints
/// and four fingers of three; the outside hand's fingers are matched to them in order across the
/// palm from the thumb, and each bone is turned to lie along the gun skeleton's joint as the gun
/// is held, then follows that joint as it moves. Bone lengths stay the outside hand's own, so a
/// bigger or smaller hand closes round the grip a little differently.
/// </summary>
public sealed class PdArms : Component
{
	[Property] public SkinnedModelRenderer Source { get; set; }

	/// <summary>The gun skeleton's bones for each hand: elbow, wrist, the thumb's first bone and the fingers' first bones.</summary>
	[Property] public string RightElbow { get; set; }
	[Property] public string RightWrist { get; set; }
	[Property] public string RightThumb { get; set; }
	[Property] public List<string> RightFingers { get; set; } = new();
	[Property] public string LeftElbow { get; set; }
	[Property] public string LeftWrist { get; set; }
	[Property] public string LeftThumb { get; set; }
	[Property] public List<string> LeftFingers { get; set; } = new();

	/// <summary>Whether the left arm is drawn. A one-handed gun only brings it out to reload.</summary>
	public bool LeftShown { get; set; } = true;

	/// <summary>True while a pair of outside arms is fitted and being drawn.</summary>
	public bool Fitted => _arms.IsValid() && _right is not null;

	sealed class Side
	{
		public BoneCollection.Bone Hand, Lower;
		public string Elbow, Wrist;
		public Rotation Turn;                 // from the gun wrist's rotation to the outside hand's
		public Vector3 PalmOnGun, PalmOnArm;  // the palm's middle, in each hand's own space
		public Rotation LowerFromHand;        // the forearm's rotation relative to the hand, as made
		public Vector3 HandFromLower;         // where the hand sits in the forearm's space
		public HashSet<int> Bones = new();    // everything that belongs to this arm
		public Dictionary<int, (string Gun, Rotation Turn)> Fingers = new();   // outside finger bone -> the gun joint it follows

		/// <summary>
		/// The gun's own pieces worn on this forearm (the laser's emitter), each as made relative to
		/// the game's elbow. They keep that place but move with the outside wrist, which sits further
		/// back than the game's own small hand's: left at the game's wrist they would land on the
		/// back of the outside hand.
		/// </summary>
		public List<(int Index, Transform FromElbow)> Worn = new();
	}

	SkinnedModelRenderer _arms;
	Side _right, _left;
	BoneCollection.Bone[] _bones;
	Transform[] _bind, _world;
	bool[] _placed;

	/// <summary>Fit this arms model to the gun now shown. False, with the reason logged, if it cannot be.</summary>
	public bool Fit( Model arms, string path )
	{
		Release();
		if ( !Source.IsValid() || Source.Model is not { IsError: false } gun || arms is not { IsError: false } ) return false;

		var right = Measure( gun, arms, "R", RightElbow, RightWrist, RightThumb, RightFingers, path );
		var left = Measure( gun, arms, "L", LeftElbow, LeftWrist, LeftThumb, LeftFingers, path );
		if ( right is null || left is null ) return false;

		_bones = arms.Bones.AllBones.OrderBy( b => b.Index ).ToArray();
		_bind = _bones.Select( b => b.LocalTransform ).ToArray();
		_world = new Transform[_bones.Length];
		_placed = new bool[_bones.Length];

		// Each arm owns its forearm, everything below it, and whatever above it the other arm does not share.
		var shared = new HashSet<int>( Ancestors( right.Lower ) );
		shared.IntersectWith( Ancestors( left.Lower ) );
		foreach ( var side in new[] { right, left } )
		{
			foreach ( int up in Ancestors( side.Lower ) ) if ( !shared.Contains( up ) ) side.Bones.Add( up );
			Below( side.Lower, side.Bones );
		}

		var go = new GameObject( GameObject, true, "Outside arms" ) { NetworkMode = NetworkMode.Never };
		_arms = go.AddComponent<SkinnedModelRenderer>();
		_arms.Model = arms;
		_arms.UseAnimGraph = false;
		_arms.CreateBoneObjects = false;
		_arms.RenderOptions.Game = Source.RenderOptions.Game;
		_arms.RenderOptions.Overlay = Source.RenderOptions.Overlay;
		_arms.RenderType = ModelRenderer.ShadowRenderType.Off;

		(_right, _left) = (right, left);
		Log.Info( $"Perfect Dark: fitted {path} to {Source.Model.Name}: palms {right.PalmOnGun.Length:0.0} and {right.PalmOnArm.Length:0.0} from their wrists, forearm {right.HandFromLower.Length:0.0} long, {_bones.Length} bones, {right.Fingers.Count} right and {left.Fingers.Count} left finger bones following the gun's" );
		return true;
	}

	public void Release()
	{
		if ( _arms.IsValid() ) _arms.GameObject.Destroy();
		if ( Source.IsValid() && Source.SceneModel is { } gunDrawn && (_right?.Worn.Count > 0 || _left?.Worn.Count > 0) ) gunDrawn.ClearBoneOverrides();
		(_arms, _right, _left) = (null, null, null);
	}

	protected override void OnDisabled() => Release();

	static IEnumerable<int> Ancestors( BoneCollection.Bone bone )
	{
		for ( var up = bone.Parent; up is not null; up = up.Parent ) yield return up.Index;
	}

	static void Below( BoneCollection.Bone bone, HashSet<int> into )
	{
		into.Add( bone.Index );
		foreach ( var child in bone.Children ) Below( child, into );
	}

	/// <summary>A hand's own directions: along from wrist to knuckles, with "up" out of its back, thumb side known.</summary>
	static bool Frame( Vector3 wrist, Vector3 thumb, List<Vector3> knuckles, out Rotation frame, out Vector3 palm )
	{
		frame = Rotation.Identity;
		palm = wrist;
		if ( knuckles.Count == 0 ) return false;

		palm = Vector3.Zero;
		foreach ( var k in knuckles ) palm += k;
		palm /= knuckles.Count;

		var along = palm - wrist;
		if ( along.Length < 0.001f ) return false;
		along = along.Normal;

		var across = thumb - wrist;
		across -= along * Vector3.Dot( across, along );
		if ( across.Length < 0.001f ) return false;

		frame = Rotation.LookAt( along, Vector3.Cross( along, across.Normal ) );
		return true;
	}

	Side Measure( Model gun, Model arms, string letter, string elbow, string wrist, string thumb, List<string> fingers, string path )
	{
		Side Fail( string why )
		{
			Log.Warning( $"Perfect Dark: cannot put {path} on {gun.Name}: {why}. Using the game's own hands." );
			return null;
		}

		var hand = arms.Bones.GetBone( $"hand_{letter}" );
		var lower = arms.Bones.GetBone( $"arm_lower_{letter}" );
		if ( hand is null || lower is null ) return Fail( $"it has no hand_{letter} and arm_lower_{letter} bones" );

		var gunWrist = gun.Bones.GetBone( wrist );
		var gunThumb = gun.Bones.GetBone( thumb );
		if ( gunWrist is null || gunThumb is null || gun.Bones.GetBone( elbow ) is null ) return Fail( $"the gun has no {letter} hand in its skeleton" );

		var gunChains = new List<List<BoneCollection.Bone>>();
		foreach ( string name in fingers ) if ( gun.Bones.GetBone( name ) is { } bone ) gunChains.Add( Chain( bone ) );
		var gunKnuckles = gunChains.Select( c => c[0].LocalTransform.Position ).ToList();

		// On the outside hand: the thumb is the finger named for it, or failing that the one that
		// leaves the wrist most to one side; the rest that carry joints of their own are fingers.
		var roots = hand.Children.Where( c => c.Parent == hand && c.HasChildren ).ToList();
		var armThumb = roots.FirstOrDefault( c => c.Name.Contains( "thumb", System.StringComparison.OrdinalIgnoreCase ) );
		if ( armThumb is null && roots.Count >= 3 )
		{
			var middle = Vector3.Zero;
			foreach ( var r in roots ) middle += r.LocalTransform.Position;
			var usual = (middle / roots.Count - hand.LocalTransform.Position).Normal;
			armThumb = roots.OrderBy( r => Vector3.Dot( (r.LocalTransform.Position - hand.LocalTransform.Position).Normal, usual ) ).First();
		}
		if ( armThumb is null ) return Fail( $"its {letter} hand has no fingers to line up by" );

		// An outside finger may start with a bone inside the palm. The gun's fingers have three
		// joints from the knuckle, so the last three of a longer chain are the ones that match.
		var armChains = roots.Where( r => r != armThumb ).Select( r => Chain( r ) ).Select( c => c.Count > 3 ? c.GetRange( c.Count - 3, 3 ) : c ).ToList();
		var armKnuckles = armChains.Select( c => c[0].LocalTransform.Position ).ToList();

		if ( !Frame( gunWrist.LocalTransform.Position, gunThumb.LocalTransform.Position, gunKnuckles, out var onGun, out var gunPalm ) )
			return Fail( $"the gun's {letter} hand has no shape to measure" );
		if ( !Frame( hand.LocalTransform.Position, armThumb.LocalTransform.Position, armKnuckles, out var onArm, out var armPalm ) )
			return Fail( $"its {letter} hand has no shape to measure" );

		// Turning the outside hand's directions onto the gun hand's, then carrying that with the wrist.
		var align = onGun * onArm.Inverse;

		// Fingers pair off in order across the palm, counted from the thumb's side on each hand.
		var gunAcross = onGun.Left;
		var armAcross = onArm.Left;
		var gunOrdered = gunChains.OrderBy( c => Vector3.Dot( c[0].LocalTransform.Position - gunWrist.LocalTransform.Position, gunAcross ) ).ToList();
		var armOrdered = armChains.OrderBy( c => Vector3.Dot( c[0].LocalTransform.Position - hand.LocalTransform.Position, armAcross ) ).ToList();

		var followed = new Dictionary<int, (string, Rotation)>();
		for ( int f = 0; f < gunOrdered.Count && f < armOrdered.Count; f++ ) Pair( gunOrdered[f], armOrdered[f], align, followed );
		Pair( Chain( gunThumb ), Chain( armThumb ), align, followed );

		var worn = new List<(int, Transform)>();
		if ( gun.Bones.GetBone( elbow ) is { } gunElbow )
			foreach ( var bone in gun.Bones.AllBones )
				if ( bone.Parent == gunElbow && bone.Name != wrist )
					worn.Add( (bone.Index, gunElbow.LocalTransform.ToLocal( bone.LocalTransform )) );

		return new Side
		{
			Worn = worn,
			Fingers = followed,
			Hand = hand, Lower = lower, Elbow = elbow, Wrist = wrist,
			Turn = gunWrist.LocalTransform.Rotation.Inverse * align * hand.LocalTransform.Rotation,
			PalmOnGun = gunWrist.LocalTransform.PointToLocal( gunPalm ),
			PalmOnArm = hand.LocalTransform.PointToLocal( armPalm ),
			LowerFromHand = hand.LocalTransform.Rotation.Inverse * lower.LocalTransform.Rotation,
			HandFromLower = lower.LocalTransform.PointToLocal( hand.LocalTransform.Position ),
		};
	}

	/// <summary>A finger from its first bone to its tip.</summary>
	static List<BoneCollection.Bone> Chain( BoneCollection.Bone first )
	{
		var chain = new List<BoneCollection.Bone> { first };
		for ( int guard = 0; guard < 8; guard++ )
		{
			var last = chain[^1];
			var next = last.Children.FirstOrDefault( c => c.Parent == last );
			if ( next is null ) break;
			chain.Add( next );
		}
		return chain;
	}

	/// <summary>
	/// Ties each outside finger bone to the gun joint at the same place along the finger. The
	/// outside bone, turned with the whole hand, is swung the rest of the way so that it lies
	/// along the gun's joint as the gun is held; from then on it turns as that joint turns.
	/// </summary>
	static void Pair( List<BoneCollection.Bone> gun, List<BoneCollection.Bone> arm, Rotation align, Dictionary<int, (string, Rotation)> into )
	{
		var swing = Rotation.Identity;
		for ( int i = 0; i < gun.Count && i < arm.Count; i++ )
		{
			// The last joint of a finger has nothing after it to point at, so it keeps the swing of the one before.
			if ( i + 1 < gun.Count && i + 1 < arm.Count )
			{
				var along = (gun[i + 1].LocalTransform.Position - gun[i].LocalTransform.Position).Normal;
				var made = (align * (arm[i + 1].LocalTransform.Position - arm[i].LocalTransform.Position)).Normal;
				if ( along.Length > 0.5f && made.Length > 0.5f ) swing = Rotation.FromToRotation( in made, in along );
			}

			var held = swing * align * arm[i].LocalTransform.Rotation;
			into[arm[i].Index] = (gun[i].Name, gun[i].LocalTransform.Rotation.Inverse * held);
		}
	}

	protected override void OnPreRender() => Pose();

	/// <summary>
	/// Places every bone of the outside arms from the gun's skeleton as it is now. Called again by
	/// the weapon once it has put the gun where it will be drawn this frame, so that the arms are
	/// not left a frame behind when the view turns.
	/// </summary>
	public void Pose()
	{
		if ( !Fitted || !Source.IsValid() ) return;

		if ( _arms.SceneModel is not { } drawn ) return;
		drawn.Transform = Source.WorldTransform;

		// Everything here is worked out in the gun model's own space and handed over that way, so it
		// does not matter where in the world the gun is put for drawing, or when in the frame.
		_arms.GameObject.LocalTransform = global::Transform.Zero;
		System.Array.Clear( _placed );

		bool ok = Place( _right ) & Place( _left );
		if ( !ok ) return;

		// Everything else follows its parent as the model was made; what both arms share stays with the gun.
		var root = global::Transform.Zero;
		for ( int pass = 0; pass < 3; pass++ )
		{
			for ( int i = 0; i < _bones.Length; i++ )
			{
				if ( _placed[i] ) continue;
				var parent = _bones[i].Parent;
				if ( parent is null || !(_right.Bones.Contains( i ) || _left.Bones.Contains( i )) )
				{
					(_world[i], _placed[i]) = (root.ToWorld( _bind[i] ), true);
				}
				else if ( _placed[parent.Index] )
				{
					var at = _world[parent.Index].ToWorld( _bind[parent.Index].ToLocal( _bind[i] ) );

					// A finger bone sits where its own hand puts it, turned as the gun's joint is turned.
					var side = _right.Fingers.ContainsKey( i ) ? _right : _left.Fingers.ContainsKey( i ) ? _left : null;
					if ( side is not null && InGun( side.Fingers[i].Gun, out var joint ) )
						at = at.WithRotation( joint.Rotation * side.Fingers[i].Turn );

					(_world[i], _placed[i]) = (at, true);
				}
			}
		}

		for ( int i = 0; i < _bones.Length; i++ )
		{
			if ( !_placed[i] ) continue;
			var at = !LeftShown && _left.Bones.Contains( i ) ? _world[i].WithScale( 0 ) : _world[i];
			drawn.SetBoneOverride( _bones[i].Index, in at );
		}
	}

	readonly Dictionary<string, List<string>> _lineage = new();
	Model _lineageOf;

	/// <summary>
	/// One of the gun's bones in the gun model's own space, which does not care where the gun is in
	/// the world or when in the frame it was put there. The engine gives a bone relative to its
	/// parent, so the bone's ancestors are multiplied through from the root down.
	/// </summary>
	bool InGun( string bone, out Transform inModel )
	{
		inModel = global::Transform.Zero;
		if ( Source.Model is not { } model ) return false;
		if ( _lineageOf != model )
		{
			_lineageOf = model;
			_lineage.Clear();
		}

		if ( !_lineage.TryGetValue( bone, out var line ) )
		{
			line = _lineage[bone] = new List<string>();
			for ( var b = model.Bones.GetBone( bone ); b is not null; b = b.Parent ) line.Insert( 0, b.Name );
		}
		if ( line.Count == 0 ) return false;

		foreach ( string name in line )
		{
			if ( !Source.TryGetBoneTransformLocal( name, out var local ) ) return false;
			inModel = inModel.ToWorld( local.WithScale( 1 ) );
		}
		return true;
	}

	bool Place( Side side )
	{
		if ( !InGun( side.Wrist, out var wrist ) || !InGun( side.Elbow, out var elbow ) ) return false;

		// The hand: turned with the gun's wrist, sitting so that the two palms coincide.
		var handRotation = wrist.Rotation * side.Turn;
		var handPosition = wrist.PointToWorld( side.PalmOnGun ) - handRotation * side.PalmOnArm;
		Set( side.Hand, new Transform( handPosition, handRotation ) );

		// What the gun wears on this forearm goes back with the outside wrist.
		if ( side.Worn.Count > 0 && Source.SceneModel is { } gunDrawn )
		{
			var back = handPosition - wrist.Position;
			foreach ( var (index, fromElbow) in side.Worn )
			{
				var at = elbow.ToWorld( fromElbow );
				gunDrawn.SetBoneOverride( index, at.WithPosition( at.Position + back ) );
			}
		}

		// The forearm: as it was made relative to the hand, then swung to come from the gun's elbow.
		var lowerRotation = handRotation * side.LowerFromHand;
		var made = lowerRotation * side.HandFromLower;
		var wanted = handPosition - elbow.Position;
		if ( made.Length > 0.001f && wanted.Length > 0.001f )
		{
			var from = made.Normal;
			var to = wanted.Normal;
			lowerRotation = Rotation.FromToRotation( in from, in to ) * lowerRotation;
		}
		Set( side.Lower, new Transform( handPosition - lowerRotation * side.HandFromLower, lowerRotation ) );

		// The upper arm and shoulder: carried rigidly by the forearm.
		for ( var bone = side.Lower; bone.Parent is { } parent && side.Bones.Contains( parent.Index ); bone = parent )
		{
			var local = _bind[parent.Index].ToLocal( _bind[bone.Index] );
			var rotation = _world[bone.Index].Rotation * local.Rotation.Inverse;
			Set( parent, new Transform( _world[bone.Index].Position - rotation * local.Position, rotation ) );
		}
		return true;
	}

	void Set( BoneCollection.Bone bone, Transform world ) => (_world[bone.Index], _placed[bone.Index]) = (world, true);
}
