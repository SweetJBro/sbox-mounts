namespace PerfectDark;

/// <summary>
/// A door that opens. How it moves comes from the level's own record of it: sliding or rising
/// its own size along its doorway, or swinging on its edge; how far, how fast, whether it opens
/// by itself when someone comes near, how long it stays open, and which door opens with it.
/// "Use" on it opens or closes it.
///
/// A locked door opens only for someone holding every key it asks for, or from the free side
/// of a one-way lock; otherwise it says so (doorIsUnlocked, propdoorInteract). Scripts lock
/// and unlock it through the same key flags. A lift's door where the lift is not calls the lift.
/// </summary>
public sealed class PdDoorMover : Component, Component.IPressable
{
	[Property] public bool Swings { get; set; }

	/// <summary>Sliding and rising doors: where it has gone to when fully across, from where it is closed.</summary>
	[Property] public Vector3 Travel { get; set; }

	/// <summary>Swinging doors: a point on the hinge, the line it turns about, and which way round.</summary>
	[Property] public Vector3 Hinge { get; set; }
	[Property] public Vector3 Axis { get; set; } = Vector3.Up;
	[Property] public float Sign { get; set; } = 1;

	/// <summary>How open is fully open: a share of its travel, or degrees if it swings.</summary>
	[Property] public float MaxFrac { get; set; } = 1;
	[Property] public float Speed { get; set; }
	[Property] public float Accel { get; set; }
	[Property] public bool Automatic { get; set; }
	[Property] public float CloseAfter { get; set; }
	/// <summary>Locked: by its setup, or by a script since (the game keeps both in the same key flags).</summary>
	public bool NeedsKey => KeyFlags != 0;

	/// <summary>The locks it asks keys for, its second set of object flags (one-way locks), and its front: a point on it and the way out of the front.</summary>
	[Property] public uint KeyFlags { get; set; }
	[Property] public uint Flags2 { get; set; }
	public Formats.PdPad Pad { get; set; }
	[Property] public bool Flip { get; set; }

	/// <summary>"This door is locked." (L_PROPOBJ_044.)</summary>
	const int LockedText = (0x29 << 9) | 44;

	/// <summary>doorIsUnlocked, for whoever pressed "use": every key asked for held, or the free side of a one-way lock.</summary>
	bool OpensFor( GameObject who )
	{
		if ( KeyFlags == 0 ) return true;
		bool inFront = false;
		if ( who.IsValid() && Pad is not null )
		{
			// Back into the game's axes and units: its x is s&box's y, its y s&box's z, its z s&box's x.
			var at = who.WorldPosition / ModelBuilding.Inches;
			inFront = Formats.PdKeys.InFront( at.y, at.z, at.x, Pad, Flip );
		}
		return Formats.PdKeys.Unlocked( KeyFlags, PdThing.HeldKeys( Scene ), inFront, Flags2 );
	}

	/// <summary>What it sounds like setting off to open, setting off to close, arriving open and arriving shut.</summary>
	[Property] public List<SoundEvent> OpeningSounds { get; set; } = new();
	[Property] public List<SoundEvent> ClosingSounds { get; set; } = new();
	[Property] public SoundEvent OpenedSound { get; set; }
	[Property] public SoundEvent ClosedSound { get; set; }

	readonly List<SoundHandle> _sounding = new();

	/// <summary>Each stage first stops what the door was still making: some of its sounds loop until stopped.</summary>
	void Sound( IEnumerable<SoundEvent> sounds )
	{
		foreach ( var playing in _sounding ) if ( playing.IsValid() ) playing.Stop( 0.05f );
		_sounding.Clear();
		foreach ( var sound in sounds )
			if ( sound is not null ) _sounding.Add( Sandbox.Sound.Play( sound, WorldPosition ) );
	}

	protected override void OnDestroy() => Sound( System.Array.Empty<SoundEvent>() );

	/// <summary>The lift this door is at a stop of, and which stop. -1 for a door that is not a lift's.</summary>
	[Property] public PdLiftMover Lift { get; set; }
	[Property] public int LiftStop { get; set; } = -1;

	/// <summary>
	/// doorCallLift: a lift's door where the lift is not standing calls it there instead of opening.
	/// True if that is what happened.
	/// </summary>
	bool CallsLift()
	{
		if ( !Lift.IsValid() || LiftStop < 0 || _wantOpen ) return false;
		if ( Lift.At == LiftStop && Lift.Stationary ) return false;
		Lift.GoTo( LiftStop );
		return true;
	}

	/// <summary>The door that opens and closes with this one.</summary>
	[Property] public PdDoorMover Partner { get; set; }

	/// <summary>How near someone has to be for a door that opens by itself, and for it to stay open.</summary>
	const float Near = 130;

	Vector3 _closedPosition;
	Rotation _closedRotation;
	bool _wantOpen, _started;
	float _frac, _speed;
	TimeSince _fullyOpen, _looked;
	readonly Formats.PdDoor _door = new();

	protected override void OnStart()
	{
		(_closedPosition, _closedRotation, _started) = (WorldPosition, WorldRotation, true);
		(_door.MaxFrac, _door.SpeedPerSecond, _door.AccelPerSecond) = (MaxFrac, Speed, Accel);
	}

	public bool IsOpen => _frac >= MaxFrac && _wantOpen;
	public bool IsClosed => _frac <= 0 && !_wantOpen;
	public bool IsOpening => _wantOpen && _frac < MaxFrac;
	public bool IsClosing => !_wantOpen && _frac > 0;

	public bool Press( Component.IPressable.Event e )
	{
		if ( GetComponent<PdThing>() is { } thing ) thing.Activated = true;

		// A locked door, with nothing in hand for it, says so and stays shut (propdoorInteract).
		if ( !_wantOpen && !OpensFor( e.Source?.GameObject ) )
		{
			PdDirector.Of( Scene )?.Tell( LockedText );
			return false;
		}
		return Use();
	}

	/// <summary>Opens or closes it for someone it is unlocked for, or calls its lift.</summary>
	public bool Use()
	{
		if ( CallsLift() ) return true;
		Log.Info( $"Perfect Dark: door {GameObject.Name} used; {(_wantOpen ? "closing" : "opening")}, {(Swings ? "swings" : "slides")} to {MaxFrac:0.##} at {Speed:0.##} a second" );
		Ask( !_wantOpen, true );
		return true;
	}

	int _heading;

	/// <summary>Fully open at once, with no travelling.</summary>
	public void SnapOpen()
	{
		_wantOpen = true;
		_frac = MaxFrac - 0.0001f;
		_speed = 0;
	}

	/// <summary>Open or close, taking the partner along.</summary>
	public void Ask( bool open, bool tellPartner )
	{
		_wantOpen = open;
		if ( tellPartner && Partner.IsValid() ) Partner.Ask( open, false );
	}

	bool SomeoneNear() => Nearest() is not null;

	GameObject Nearest()
	{
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			if ( player.WorldPosition.Distance( _closedPosition ) < Near ) return player.GameObject;
		return null;
	}

	protected override void OnUpdate()
	{
		if ( !_started || IsProxy ) return;

		// Look around a few times a second, not every frame.
		if ( _looked > 0.25f )
		{
			_looked = 0;
			if ( Automatic && !_wantOpen && Nearest() is { } near && OpensFor( near ) && !CallsLift() ) Ask( true, true );
			else if ( _wantOpen && CloseAfter > 0 && _frac >= MaxFrac && _fullyOpen > CloseAfter && !SomeoneNear() ) Ask( false, true );
		}

		float before = _frac;
		Formats.PdDoorMotion.Step( _door, ref _frac, ref _speed, _wantOpen ? MaxFrac : 0, Time.Delta );
		if ( _frac < MaxFrac ) _fullyOpen = 0;

		// The noise of setting off one way or the other, and of arriving.
		bool moving = _frac != before;
		int heading = !moving ? 0 : _frac > before ? 1 : -1;
		if ( heading != 0 && heading != _heading ) Sound( heading > 0 ? OpeningSounds : ClosingSounds );
		if ( heading == 0 && _heading != 0 ) Sound( new[] { _frac > 0 ? OpenedSound : ClosedSound } );
		_heading = heading;
		if ( !moving ) return;

		if ( Swings )
		{
			var turn = Rotation.FromAxis( Axis, Sign * _frac );
			WorldPosition = Hinge + turn * (_closedPosition - Hinge);
			WorldRotation = turn * _closedRotation;
		}
		else
		{
			WorldPosition = _closedPosition + Travel * _frac;
		}
	}
}
