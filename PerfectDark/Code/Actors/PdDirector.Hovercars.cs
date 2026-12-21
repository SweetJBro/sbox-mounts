using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>Hovercars and hoverbots: their own scripts run, and they fly their paths (hovercarTick).</summary>
sealed partial class PdDirector
{
	readonly System.Collections.Generic.Dictionary<int, PdHovercar> _hovercars = new();
	System.Collections.Generic.List<PdPath> _paths = new();

	/// <summary>Runner numbers for objects, kept clear of characters' numbers.</summary>
	const int FirstHovercar = 20000;

	void EnrolHovercars( byte[] setup )
	{
		_paths = PdSetup.ReadPathList( setup );
		int n = 0;
		foreach ( var car in Scene.GetAllComponents<PdHovercar>() )
		{
			if ( car.Script < 0 ) continue;
			int number = FirstHovercar + n++;
			car.Object = car.GetComponent<PdThing>();
			if ( car.Object?.Kind == PdPlacedObject.Chopper ) car.Flight = new PdChopper();
			_machine.Add( number, car.Script );
			_hovercars[number] = car;
		}
		if ( n > 0 ) Log.Info( $"Perfect Dark: {Stage}: {n} hovercars, {_paths.Count} paths" );
	}

	PdHovercar Hovercar( PdActor self ) => self is not null && _hovercars.TryGetValue( self.Number, out var car ) && car.IsValid() ? car : null;

	/// <summary>begin_hovercar_path and set_vehicle_speed, for a hovercar's own script.</summary>
	PdOutcome? CarryHovercar( PdActor self, int number, int[] a )
	{
		if ( Hovercar( self ) is not { } car ) return number is 0x00D5 or 0x00D6 ? PdOutcome.Done : number == 0x0140 ? PdOutcome.False : null;
		if ( car.Flight is { } flight )
		{
			switch ( number )
			{
				case 0x0009: flight.Stop(); return PdOutcome.Done;
				case 0x0017: flight.Attack(); return PdOutcome.True;
				case 0x003F: case 0x017A:
					return If( Seen( self, AircraftSight( self, car ) ) );
				case 0x0096:
					if ( !car.Object.Destroyed ) car.Object.Health = PdChopper.Health( a[1] & 0xffff );
					return PdOutcome.Done;
				case 0x013F: return If( flight.Armed );
				case 0x0143: case 0x0144: flight.Armed = number == 0x0143; return PdOutcome.Done;
				case 0x0167:
					FireAircraftRocket( self, car, a[0] != 0 );
					return PdOutcome.Done;
				case 0x00D5:
					if ( _paths.FirstOrDefault( route => route.Id == a[0] ) is { } patrol )
					{
						var route = new List<System.Numerics.Vector3>();
						foreach ( int pad in patrol.Pads )
							if ( PadPlace( pad, out var at ) ) route.Add( new( at.x, at.y, at.z ) );
						flight.Begin( route.ToArray() );
						patrol.InUse = true;
						self.Timer = 0;
						self.TimerRunning = true;
					}
					return PdOutcome.Done;
			}
		}
		switch ( number )
		{
			case 0x00D7: car.Motion.Rotor( a[0], a[1] ); return PdOutcome.Done;
			case 0x0143: case 0x0144: car.Motion.Armed = number == 0x0143; return PdOutcome.Done;
			case 0x013F: return If( car.Motion.Armed );
			case 0x00D5:
				int index = _paths.FindIndex( p => p.Id == a[0] );
				car.Motion.BeginPath( _paths, index );
				return PdOutcome.Done;
			case 0x00D6:
				car.Motion.SetSpeed( a[0] & 0xFFFF, a[1] & 0xFFFF );
				return PdOutcome.Done;
			case 0x0140:
				return car.Motion.StepIs( a[0], a[1] ) ? PdOutcome.True : PdOutcome.False;
		}
		return null;
	}

	/// <summary>One tick: each hovercar eases its speed and moves toward its next pad, stepping on as it arrives.</summary>
	void TickHovercars()
	{
		foreach ( var (number, car) in _hovercars )
		{
			if ( !car.IsValid() || !car.GameObject.Active || car.Object?.Destroyed == true ) continue;
			if ( car.Flight is not null )
			{
				if ( _machine.Actors.TryGetValue( number, out var pilot ) ) TickAircraft( pilot, car );
				continue;
			}
			var motion = car.Motion;
			motion.TickSpeed();
			motion.TickRotor();
			if ( motion.RotorSpeed != 0 )
				foreach ( var part in car.GameObject.Children )
					if ( part.Name.Contains( "rotor", System.StringComparison.OrdinalIgnoreCase ) )
						part.LocalRotation = Rotation.FromYaw( motion.RotorDegrees );
			int pad = motion.Target( _paths );
			if ( pad < 0 || !PadPlace( pad, out var target ) ) continue;

			// In the game's axes and units.
			var at = car.WorldPosition / ModelBuilding.Inches;
			float x = at.y, y = at.z, z = at.x;
			float tx = target.y, ty = target.z, tz = target.x;
			if ( car.Hoverbot ) ty = y;     // hoverbots keep to the ground they are on

			var way = new Vector3( tx - x, ty - y, tz - z );
			float distance = way.Length;
			if ( distance < 0.001f ) { motion.Step( _paths ); continue; }
			var step = way / distance * System.Math.Min( motion.Speed, distance );
			float nx = x + step.x, ny = y + step.y, nz = z + step.z;

			float range = motion.Speed * (car.Hoverbot ? 5 : 10);
			if ( PdHovercarMotion.Arriving( x, z, nx, nz, tx, tz, range ) ) motion.Step( _paths );

			car.WorldPosition = ModelBuilding.Point( nx, ny, nz, ModelBuilding.Inches );
			if ( step.x * step.x + step.z * step.z > 0.0001f )
				car.WorldRotation = Rotation.LookAt( ModelBuilding.Point( step.x, 0, step.z, 1 ).Normal, Vector3.Up );
		}
	}

	/// <summary>A pad's place, in the game's axes and units.</summary>
	bool PadPlace( int pad, out Vector3 place )
	{
		place = default;
		if ( _pads is null || pad < 0 || pad >= _pads.Count ) return false;
		var p = _pads[pad];
		place = new Vector3( p.Z, p.X, p.Y );     // laid out as s&box's axes, so .y is the game's x
		return true;
	}
}
