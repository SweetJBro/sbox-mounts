namespace PerfectDark;

/// <summary>
/// The first-person gun. Plays its own animations by name as the weapon is taken out, fired and
/// reloaded, with the sounds the cartridge's scripts play at their moments, and goes back to
/// holding still when each ends. The hands are whichever the "perfectdark.hands" setting names.
/// </summary>
public sealed class PdGunModel : BaseWeaponModel
{
	[Property] public string IdleClip { get; set; }
	[Property] public string EquipClip { get; set; }
	[Property] public string FireClip { get; set; }
	[Property] public string ReloadClip { get; set; }

	/// <summary>Sounds for each of those, and how many seconds in each comes.</summary>
	[Property] public List<SoundEvent> EquipSounds { get; set; } = new();
	[Property] public List<float> EquipTimes { get; set; } = new();
	[Property] public List<SoundEvent> FireSounds { get; set; } = new();
	[Property] public List<float> FireTimes { get; set; } = new();
	[Property] public List<SoundEvent> ReloadSounds { get; set; } = new();
	[Property] public List<float> ReloadTimes { get; set; } = new();

	/// <summary>
	/// Numbered parts each animation switches on or off, and when: for each, the seconds in, the
	/// part, and whether it is shown. And the parts that are off when nothing is playing.
	/// </summary>
	[Property] public List<float> EquipPartTimes { get; set; } = new();
	[Property] public List<int> EquipParts { get; set; } = new();
	[Property] public List<bool> EquipPartShown { get; set; } = new();
	[Property] public List<float> FirePartTimes { get; set; } = new();
	[Property] public List<int> FireParts { get; set; } = new();
	[Property] public List<bool> FirePartShown { get; set; } = new();
	[Property] public List<float> ReloadPartTimes { get; set; } = new();
	[Property] public List<int> ReloadParts { get; set; } = new();
	[Property] public List<bool> ReloadPartShown { get; set; } = new();
	[Property] public List<int> HiddenAtRest { get; set; } = new();

	/// <summary>Whether a shot lights one of the model's muzzle flashes; and for how long, one of the console's frames.</summary>
	[Property] public bool Flashes { get; set; } = true;
	const float FlashSeconds = 1 / 30f;

	/// <summary>A material that draws nothing. Made here, as one made in code cannot be saved in a prefab.</summary>
	static Material HiddenMaterial
	{
		get
		{
			if ( _hidden is not null ) return _hidden;
			_hidden = Material.Create( "perfectdark/materials/hidden_part.vmat", "shaders/perfectdark.shader" );
			_hidden.SetFeature( "F_USE_ALPHA_TEST", 1 );
			if ( !_hidden.Set( "Color", Texture.Transparent ) ) _hidden.Set( "g_tColor", Texture.Transparent );
			return _hidden;
		}
	}

	static Material _hidden;

	/// <summary>The gun's prefab, under which its view model with each set of hands is found.</summary>
	[Property] public string ModelBase { get; set; }

	/// <summary>The cartridge's number for the left hand as a switchable part.</summary>
	const int LeftHandPart = 0x35;

	readonly HashSet<string> _said = new();
	List<SoundEvent> _sounds;
	List<float> _times;
	int _next;
	List<float> _partTimes;
	List<int> _parts;
	List<bool> _partShown;
	int _nextPart;
	Model _slotsFor;
	readonly Dictionary<int, List<int>> _slots = new();
	TimeSince _started;
	string _hands = "";
	int _bullets, _flash = -1;

	/// <summary>Whether one of its muzzle flashes is showing (the hand's flashon), which lights the room around the player.</summary>
	public bool FlashShowing => _flash >= 0;
	TimeSince _flashed, _sinceShot;

	/// <summary>A pause this long ends a burst, and the flashes start again from the first (the game counts bullets per trigger pull).</summary>
	const float BurstEnds = 0.25f;

	/// <summary>Whether the gun is an automatic, whose fire animation plays once a burst.</summary>
	[Property] public bool Automatic { get; set; }

	/// <summary>The material slots of a numbered part; none if the model has no such part.</summary>
	List<int> Slots( int part )
	{
		if ( !Renderer.IsValid() || Renderer.Model is not { } model ) return null;
		if ( _slotsFor != model )
		{
			_slotsFor = model;
			_slots.Clear();
		}

		if ( !_slots.TryGetValue( part, out var slots ) )
		{
			slots = _slots[part] = new List<int>();
			string marker = "/" + ModelBuilding.PartMaterial( part );
			int slot = 0;
			foreach ( var material in model.Materials )
			{
				if ( material?.Name?.Contains( marker ) == true ) slots.Add( slot );
				slot++;
			}
		}
		return slots;
	}

	/// <summary>Shows or hides a numbered part by swapping its materials for one that draws nothing.</summary>
	void Show( int part, bool shown )
	{
		if ( Slots( part ) is not { } slots ) return;
		foreach ( int slot in slots ) Renderer.Materials.SetOverride( slot, shown ? null : HiddenMaterial );

		// Outside arms have no such part, so the left arm is told directly.
		if ( part == LeftHandPart && Arms.IsValid() ) Arms.LeftShown = shown;
	}

	/// <summary>Everything a script may have switched goes back to how it is when nothing plays.</summary>
	void ResetParts()
	{
		foreach ( var list in new[] { EquipParts, FireParts, ReloadParts } )
			foreach ( int part in list ) Show( part, !HiddenAtRest.Contains( part ) );
		foreach ( int part in HiddenAtRest ) Show( part, false );
	}

	void Play( string clip, bool loop, List<SoundEvent> sounds, List<float> times, List<float> partTimes = null, List<int> parts = null, List<bool> partShown = null )
	{
		(_sounds, _times, _next, _started) = (sounds, times, 0, 0);
		_reloadCasing = int.MaxValue;
		(_partTimes, _parts, _partShown, _nextPart) = (partTimes, parts, partShown, 0);
		ResetParts();
		if ( !Renderer.IsValid() || string.IsNullOrEmpty( clip ) ) return;

		// Said once for each view model and each animation it starts, so the log can show whether they play.
		if ( _said.Add( clip ) ) Log.Info( $"Perfect Dark: {GameObject.Name} plays {clip}; its model has {string.Join( ", ", Renderer.Sequence.SequenceNames )}" );

		Renderer.UseAnimGraph = false;
		Renderer.Sequence.Name = clip;
		Renderer.Sequence.Looping = loop;
		Renderer.Sequence.Time = 0;
	}

	void Rest() => Play( IdleClip, true, null, null );

	public override void OnDeploy()
	{
		base.OnDeploy();
		if ( EquipClip is null ) Rest(); else Play( EquipClip, false, EquipSounds, EquipTimes, EquipPartTimes, EquipParts, EquipPartShown );
	}

	TimeSince _sinceStarted = 999;

	/// <summary>Starts the fire animation ahead of a round that waits for one of its frames.</summary>
	public void StartFire()
	{
		if ( FireClip is null ) return;
		_sinceStarted = 0;
		Play( FireClip, false, FireSounds, FireTimes, FirePartTimes, FireParts, FirePartShown );
	}

	public override void OnAttack( Vector3? hitPoint, Vector3? hitNormal )
	{
		base.OnAttack( hitPoint, hitNormal );
		// The fire animation starts once a pull of the trigger: an automatic's later rounds leave it playing (bondgun.c).
		// A gun whose round waits for its animation started it already, when the trigger was pulled.
		if ( FireClip is not null && _sinceStarted > 1 && (_sinceShot > BurstEnds || !Automatic) ) Play( FireClip, false, FireSounds, FireTimes, FirePartTimes, FireParts, FirePartShown );
		Flash();
	}

	/// <summary>
	/// Lights the muzzle flash after the last one for the moment the shot fires (bondgun.c: the
	/// flashes are hidden every frame but the one a shot goes off in).
	/// </summary>
	void Flash()
	{
		if ( _sinceShot > BurstEnds ) _bullets = 0;
		_sinceShot = 0;
		_bullets++;
		if ( !Flashes ) return;
		var present = new List<int>();
		foreach ( int part in Formats.PdGunView.MuzzleFlashes )
			if ( Slots( part ) is { Count: > 0 } ) present.Add( part );

		if ( _flash >= 0 ) Show( _flash, false );
		_flash = Formats.PdGunView.FlashFor( _bullets, present );
		if ( _flash < 0 ) return;
		Show( _flash, true );
		_flashed = 0;
	}

	public override void OnReloadStart()
	{
		base.OnReloadStart();
		if ( ReloadClip is not null ) Play( ReloadClip, false, ReloadSounds, ReloadTimes, ReloadPartTimes, ReloadParts, ReloadPartShown );
		_reloadCasing = 0;
	}

	protected override void OnStart()
	{
		UseHands();
		if ( EquipClip is null ) Rest(); else Play( EquipClip, false, EquipSounds, EquipTimes, EquipPartTimes, EquipParts, EquipPartShown );
	}

	/// <summary>The model its spent cases are drawn with, the bones they leave from in turn, and the gun's number, which sets how they are thrown.</summary>
	[Property] public string CasingModel { get; set; }
	[Property] public List<string> CasingBones { get; set; } = new();
	[Property] public int CasingWeapon { get; set; }
	[Property] public SoundEvent Clink { get; set; }

	/// <summary>For a gun that drops its cases while reloading, like the magnum: when, and from which bones.</summary>
	[Property] public List<float> ReloadCasingTimes { get; set; } = new();
	[Property] public List<string> ReloadCasingBones { get; set; } = new();

	int _casingTurn, _reloadCasing = int.MaxValue;
	Model _casingModel;

	/// <summary>Throws a spent case from the next of its eject points, as each round does (bgunCreateFx).</summary>
	public void EjectCasing()
	{
		if ( CasingBones.Count == 0 ) return;
		Throw( CasingBones[_casingTurn++ % CasingBones.Count] );
	}

	/// <summary>
	/// One case: from the bone's place, thrown at the game's speed for this gun in the bone's own frame,
	/// spinning, at ten times the gun model's scale as the game draws it (casingCreateForHand).
	/// </summary>
	void Throw( string bone )
	{
		if ( string.IsNullOrEmpty( CasingModel ) || !Renderer.IsValid() || !Renderer.TryGetBoneTransform( bone, out var at ) ) return;
		_casingModel ??= Model.Load( CasingModel );
		if ( _casingModel is null || _casingModel.IsError ) return;

		var (x, y, z) = Formats.PdCasing.Launch( CasingWeapon, Game.Random.Float() );
		// Game units a tick in the game's axes, to scene units a second in the scene's.
		var velocity = at.Rotation * new Vector3( z, x, y ) * (60 * ModelBuilding.Inches);
		bool pistol = CasingWeapon is 0x02 or 0x05 or 0x24 or 0x25;
		float turn = (pistol ? 0.39263657f : 0.09815914f) * 240 * 57.29578f;
		var spin = new Angles( Game.Random.Float( -turn, turn ), Game.Random.Float( -turn, turn ), Game.Random.Float( -turn, turn ) );

		// It goes once it falls below the floor beneath where it left.
		var floor = Scene.Trace.Ray( at.Position, at.Position + Vector3.Down * 400 ).WithoutTags( "player", "trigger" ).Run();
		var go = new GameObject( true, "Casing" );
		go.WorldTransform = new Transform( at.Position, at.Rotation, at.Scale * 10 );
		go.AddComponent<ModelRenderer>().Model = _casingModel;
		var flight = go.AddComponent<PdCasingFlight>();
		(flight.Velocity, flight.Spin, flight.Clink) = (velocity, spin, Clink);
		flight.Ground = floor.Hit ? floor.HitPosition.z : at.Position.z - 400;
	}

	/// <summary>The bone the gun's slide rides on, if it has one, and how far back it goes when the gun fires, in model units.</summary>
	[Property] public string SlideBone { get; set; }
	[Property] public float SlideTravel { get; set; }

	/// <summary>Whether a round is loaded: an empty gun's slide stays back.</summary>
	public bool Loaded { get; set; } = true;

	float _slideBack;
	bool _slideGoing, _slideOverridden;

	/// <summary>Sends the slide back, as each shot does (bgunStartSlide).</summary>
	public void StartSlide() => _slideGoing = SlideTravel > 0;

	/// <summary>
	/// Puts the slide where it is in its travel: from its parent's pose and its own rest offset, then
	/// back along its own length (bgunUpdateSlide). An override replaces the bone's whole pose, so it is set every frame.
	/// </summary>
	void PlaceSlide()
	{
		if ( SlideTravel <= 0 || string.IsNullOrEmpty( SlideBone ) || !Renderer.IsValid() || Renderer.SceneModel is not { } drawn || Renderer.Model is not { } model ) return;
		(_slideBack, _slideGoing) = Formats.PdWeapon.Slide( _slideBack, _slideGoing, SlideTravel, Loaded, Time.Delta );
		if ( model.Bones.GetBone( SlideBone ) is not { } bone ) return;

		// At rest the slide is left to its animations. Overrides go all together, and the outside
		// arms set theirs again every frame before drawing.
		if ( _slideBack <= 0 && !_slideGoing )
		{
			if ( _slideOverridden ) drawn.ClearBoneOverrides();
			_slideOverridden = false;
			return;
		}
		_slideOverridden = true;

		var inModel = global::Transform.Zero;
		var line = new List<BoneCollection.Bone>();
		for ( var b = bone.Parent; b is not null; b = b.Parent ) line.Insert( 0, b );
		foreach ( var b in line )
		{
			if ( !Renderer.TryGetBoneTransformLocal( b.Name, out var local ) ) return;
			inModel = inModel.ToWorld( local.WithScale( 1 ) );
		}
		var at = inModel.ToWorld( bone.LocalTransform.WithScale( 1 ) );
		// The game's backwards is its slide's own -z, which is this model's -x.
		drawn.SetBoneOverride( bone.Index, at.WithPosition( at.Position + at.Rotation * new Vector3( -_slideBack, 0, 0 ) ) );
	}

	protected override void OnUpdate()
	{
		PlaceSlide();
		while ( _reloadCasing < ReloadCasingTimes.Count && _started >= ReloadCasingTimes[_reloadCasing] )
		{
			if ( ReloadCasingBones.Count > 0 ) Throw( ReloadCasingBones[_reloadCasing % ReloadCasingBones.Count] );
			_reloadCasing++;
		}
		if ( PdGun.Hands != _hands ) UseHands();
		if ( _flash >= 0 && _flashed >= FlashSeconds ) { Show( _flash, false ); _flash = -1; }

		while ( _sounds is not null && _times is not null && _next < _sounds.Count && _next < _times.Count && _started >= _times[_next] )
		{
			if ( _sounds[_next] is { } sound ) Sound.Play( sound, WorldPosition );
			_next++;
		}

		while ( _parts is not null && _partTimes is not null && _partShown is not null
			&& _nextPart < _parts.Count && _nextPart < _partTimes.Count && _nextPart < _partShown.Count && _started >= _partTimes[_nextPart] )
		{
			Show( _parts[_nextPart], _partShown[_nextPart] );
			_nextPart++;
		}

		if ( !Renderer.IsValid() || string.IsNullOrEmpty( IdleClip ) ) return;
		if ( Renderer.Sequence.Name != IdleClip && Renderer.Sequence.IsFinished ) Rest();
	}

	/// <summary>The outside arms on this gun, when the setting asks for them.</summary>
	[Property] public PdArms Arms { get; set; }

	/// <summary>
	/// Swap to the hands the setting names: outside arms on the bare gun, or the view model with a
	/// pair of the cartridge's hands. Whatever cannot be had falls back to the cartridge's usual hands.
	/// </summary>
	void UseHands()
	{
		_hands = PdGun.Hands ?? "";
		if ( !Renderer.IsValid() || string.IsNullOrEmpty( ModelBase ) ) return;

		Arms?.Release();
		string name = _hands.Trim().ToLowerInvariant();

		if ( PdGun.OutsideArms is { } armsPath )
		{
			// Each way this can fail is said once in the log, then the cartridge's hands are used.
			string why = null;
			if ( !Arms.IsValid() ) why = "this gun's skeleton has no hands";
			else if ( Model.Load( $"{ModelBase}/view.none.vmdl" ) is not { IsError: false } bare ) why = "the bare gun model would not load";
			else if ( Model.Load( armsPath ) is not { IsError: false } arms ) why = $"{armsPath} would not load";
			else
			{
				Use( bare );
				if ( Arms.Fit( arms, armsPath ) ) return;
			}
			if ( why is not null && _said.Add( "arms:" + why ) ) Log.Warning( $"Perfect Dark: no outside arms on {ModelBase}: {why}. Using the game's own hands." );
			name = "game";
		}

		string path = name is "" or "game" or "sandbox" || name.EndsWith( ".vmdl" ) ? $"{ModelBase}/view.vmdl" : $"{ModelBase}/view.{name}.vmdl";
		if ( Model.Load( path ) is { IsError: false } model ) Use( model );
		else if ( Model.Load( $"{ModelBase}/view.vmdl" ) is { IsError: false } usual ) Use( usual );
	}

	void Use( Model model )
	{
		if ( Renderer.Model == model ) return;
		Renderer.Model = model;
		ResetParts();
	}
}
