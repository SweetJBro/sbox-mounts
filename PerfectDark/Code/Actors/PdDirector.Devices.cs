using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	const int Spy = 46;
	PdActor LocalPlayer => _partner?.Tag is PlayerController { IsProxy: false }
		&& _player?.Tag is PlayerController { IsProxy: true } ? _partner : _player;

	internal int VisionMode
	{
		get
		{
			var who = LocalPlayer;
			if ( who is null ) return 0;
			var inventory = Inventory( who );
			return PdScanner.Mode( who.ActiveDevice, inventory.IsValid() && inventory.ActiveItem is PdGun { GameNumber: PdScanner.FarSight }
				&& (PdGun.Sight >= 2 || Input.Down( "Walk" )), HideSight || who.Subdued );
		}
	}
	internal bool Piloting => _device == Spy;
	bool _pilotInput;
	Angles _spyRotation;
	Vector3 _spyVelocity;
	(Vector3 Movement, Angles View, bool Fire)? _pilotCommand;

	/// <summary>Provide local movement, absolute view angles and the attack edge for one flight tick.</summary>
	public void PilotInput( Vector3 movement, Angles view, bool fire )
	{
		if ( Piloting && !IsProxy ) _pilotCommand = (movement, view, fire);
	}
	int _darts = 8;

	/// <summary>Select an issued device. Passing -1 returns control to the player.</summary>
	public bool SelectDevice( int number ) => SwitchDevice( _player, number );

	/// <summary>Select a device for a particular controller in a co-op scene.</summary>
	public bool SelectPlayerDevice( PlayerController controller, int number )
	{
		if ( !controller.IsValid() ) return false;
		return SwitchDevice( controller == _partner?.Tag ? _partner : controller == _player?.Tag ? _player : null, number );
	}

	bool SwitchDevice( PdActor who, int number )
	{
		if ( who is not { IsPlayer: true } ) return false;
		if ( number == who.ActiveDevice ) return true;
		bool gadget = number is 45 or 46 or 47 or 48 or 49 or 55 && Kit( who ).Contains( number );
		if ( number != -1 && (_controlLocked || MissionEnded || IsProxy || who.Subdued ||
			(!gadget && (who != _player || !Available( who, number )))) ) return false;
		if ( who == _player && Piloting ) EndFlight();
		if ( number == Spy && (who != _player || !Deploy()) ) return false;
		who.ActiveDevice = number;
		if ( who == LocalPlayer ) Say( DeviceName( number ) );
		return true;
	}

	string DeviceName( int number ) => number switch
	{
		32 => "Timed mine", 33 => "Proximity mine", 34 => "Remote mine", 45 => "Night vision", Spy when Stage == "airbase" => "DrugSpy", Spy => "CamSpy",
		47 => "X-ray scanner", 48 => "Infrared scanner", 49 => "Cloaking device", 53 => "ECM mine",
		55 => "Tracker", 61 => "Comms rider", 62 => "Tracer bug", 63 => "Target amplifier", _ => "Device off"
	};

	// Tag shuffling gives a different set of signals on each visit.
	// The signal belongs to the actual prop, even after a tag is reassigned.
	void DrawTracker( CameraComponent camera, PlayerController pc )
	{
		float size = System.Math.Clamp( Screen.Height / 5.5f, 66f, 180f );
		var at = new Vector2( Screen.Width - size * 0.72f, Screen.Height * 0.24f );
		var hud = camera.Hud;
		var green = new Color( 0.23f, 1f, 0.31f );
		var background = new Color( 0.005f, 0.055f, 0.025f, 0.82f );
		float unit = size / 90;
		void Disc( Vector2 p, float diameter, Color colour )
			=> camera.Hud.DrawCircle( p, new Vector2( diameter, diameter ), colour );
		Disc( at, size, green.WithAlpha( 0.62f ) );
		Disc( at, size - 2 * unit, background.WithAlpha( 0.94f ) );
		Disc( at, size / 2, green.WithAlpha( 0.16f ) );
		Disc( at, size / 2 - 2 * unit, background );
		for ( int i = 0; i < 2; i++ )
		{
			var arm = (i == 0 ? new Vector2( 1, 0 ) : new Vector2( 0, 1 )) * (size * 0.48f);
			hud.DrawLine( at - arm, at + arm, unit, green.WithAlpha( 0.33f ) );
		}
		var facing = Rotation.FromYaw( pc.EyeAngles.yaw );
		Disc( at, 4 * unit, green );
		foreach ( var target in _things.Values )
		{
			if ( !target.IsValid() || (target.ObjectFlags3 & 64) == 0 || target.Destroyed || !target.GameObject.Active ) continue;
			var offset = target.WorldPosition - pc.WorldPosition;
			var (x, y) = PdEquipment.Bearing( Vector3.Dot( offset, facing.Forward ), Vector3.Dot( offset, facing.Right ) );
			var point = at + new Vector2( x, y ) * (size * 0.45f);
			bool placed = Landed( 63, target.Index );
			var colour = placed ? green : new Color( 1, 0.26f, 0.12f );
			Disc( point, 8 * unit, colour.WithAlpha( 0.27f ) );
			Disc( point, 4 * unit, colour );
		}
	}

	bool Deploy()
	{
		if ( _player.Tag is not PlayerController pc || !pc.IsValid() ) return false;
		if ( _camSpy is null )
		{
			var origin = pc.WorldPosition + Vector3.Up * Units( PdEquipment.FlightHeight( Stage, 0 ) );
			var ahead = origin + Rotation.FromYaw( pc.EyeAngles.yaw ).Forward * Units( 100 );
			var hit = Scene.Trace.Box( SpySize, origin, ahead ).IgnoreGameObjectHierarchy( pc.GameObject ).WithoutTags( "trigger" ).Run();
			if ( hit.StartedSolid || hit.EndPosition.Distance( origin ) < 17 ) { Say( "Not enough room to deploy" ); return false; }
			int preset = _player.PersonPreset;
			bool spawned = Spawn( _player, 0x6c, 0xff, hit.EndPosition, -1 );
			_player.PersonPreset = preset;
			if ( !spawned ) return false;
			_spyRotation = new Angles( 0, pc.EyeAngles.yaw, 0 );
		}
		if ( Guard( _camSpy ) is not { IsDead: false } drone ) return false;
		_camSpy.Team = _player.Team;
		drone.Team = _player.Team;
		if ( drone.Body.IsValid() ) drone.Body.Renderer.Enabled = false;
		_pilotInput = pc.UseInputControls;
		pc.UseInputControls = false;
		pc.WishVelocity = Vector3.Zero;
		_spyVelocity = Vector3.Zero;
		return true;
	}

	void EndFlight()
	{
		_pilotCommand = null;
		if ( _player?.Tag is PlayerController pc && pc.IsValid() ) pc.UseInputControls = _pilotInput;
		if ( Guard( _camSpy ) is { IsDead: false } drone && drone.Body.IsValid() ) drone.Body.Renderer.Enabled = true;
		if ( _player is not null ) _player.ActiveDevice = -1;
	}

	static Vector3 SpySize => new Vector3( 52, 52, 30 ) * ModelBuilding.Inches;

	void Fly( PlayerController pc )
	{
		if ( Guard( _camSpy ) is not { IsDead: false } drone || !drone.GameObject.Active )
		{
			_issued.Remove( Spy );
			EndFlight();
			return;
		}

		var look = Input.AnalogLook;
		_spyRotation = new Angles( System.Math.Clamp( _spyRotation.pitch + look.pitch, -75f, 75f ), _spyRotation.yaw + look.yaw, 0 );
		var input = Input.AnalogMove.WithZ( Input.Down( "jump" ) ? 1 : Input.Down( "duck" ) ? -1 : 0 );
		bool fire = Input.Pressed( "attack1" );
		if ( _pilotCommand is { } command )
		{
			_pilotCommand = null;
			input = command.Movement;
			_spyRotation = new Angles( System.Math.Clamp( command.View.pitch, -75f, 75f ), command.View.yaw, 0 );
			fire = command.Fire;
		}
		Steer( pc, drone, input, _spyRotation );

		if ( !fire ) return;
		var start = drone.WorldPosition + Vector3.Up * 3;
		var hit = Scene.Trace.Ray( start, start + _spyRotation.ToRotation().Forward * 1400 )
			.IgnoreGameObjectHierarchy( drone.GameObject ).IgnoreGameObjectHierarchy( pc.GameObject ).WithoutTags( "trigger" ).Run();
		if ( Stage == "airbase" )
		{
			if ( _darts == 0 ) return;
			_darts--;
			hit.GameObject?.Components.GetInAncestorsOrSelf<PdGuard>()?.TrySubdue( float.MaxValue );
			Say( $"Darts remaining {_darts}" );
		}
		else
		{
			if ( hit.GameObject?.Components.GetInAncestorsOrSelf<PdThing>() is { } subject ) subject.Inspected = true;
			_whiteUntil = _machine.StageSeconds + 0.09f;
		}
	}

	// Integrate one small, collision-swept move. Keep vertical clearance
	// independent of yaw, even when the user looks steeply up or down.
	void Steer( PlayerController pc, PdGuard drone, Vector3 input, Angles view )
	{
		float dt = System.Math.Min( Time.Delta, 0.1f );
		var desired = Rotation.FromYaw( view.yaw ) * (input.Length > 1 ? input.Normal : input) * 165;
		_spyVelocity = Vector3.Lerp( _spyVelocity, desired, 1 - System.MathF.Exp( -12 * dt ) );
		var from = drone.WorldPosition;
		var delta = _spyVelocity * dt;
		var ground = Scene.Trace.Ray( from, from - Vector3.Up * 120 ).IgnoreGameObjectHierarchy( drone.GameObject )
			.IgnoreGameObjectHierarchy( pc.GameObject ).WithoutTags( "trigger" ).Run();
		if ( ground.Hit )
		{
			float height = PdEquipment.FlightHeight( Stage, (ground.Distance + delta.z) / ModelBuilding.Inches );
			delta.z = System.Math.Clamp( Units( height ) - ground.Distance, -165 * dt, 165 * dt );
		}
		drone.WorldRotation = Rotation.FromYaw( view.yaw );
		for ( int i = 0; i < 3 && delta.Length > 0.001f; i++ )
		{
			var hit = Scene.Trace.Box( SpySize, from, from + delta ).IgnoreGameObjectHierarchy( drone.GameObject )
				.IgnoreGameObjectHierarchy( pc.GameObject ).WithoutTags( "trigger" ).Run();
			if ( hit.StartedSolid ) break;
			from = hit.EndPosition;
			if ( !hit.Hit ) break;
			from += hit.Normal * 0.05f;
			delta = (delta - hit.Normal * Vector3.Dot( delta, hit.Normal )) * (1 - hit.Fraction);
		}
		drone.WorldPosition = from;
	}
}
