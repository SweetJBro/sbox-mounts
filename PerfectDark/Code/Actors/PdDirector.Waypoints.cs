using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>The level's waypoint network, for scripts that pick a pad around a character or its target.</summary>
sealed partial class PdDirector
{
	PdWaypoints _waypoints = new();
	readonly PdLiftMover[] _liftSlots = new PdLiftMover[PdLift.LastSlot + 1];

	internal bool HoldAtLift( GameObject rider, PdPad current, PdPad next )
	{
		var phase = PdLift.Travel( current, next );
		if ( phase == PdLiftAction.None || !_liftSlots[current.Lift].IsValid() ) return false;
		return _liftSlots[current.Lift].WaitForCar( rider, phase == PdLiftAction.Exit ? current : next, phase == PdLiftAction.Board );
	}

	const int TowardsTarget = 0x10, AwayFromTarget = 0x20;

	(float x, float y, float z) GamePad( int pad )
	{
		if ( pad < 0 || pad >= _pads.Count ) return (float.MaxValue, float.MaxValue, float.MaxValue);
		var p = _pads[pad];
		return (p.X, p.Y, p.Z);
	}

	/// <summary>Give a long scripted walk the corners and landings that connect its floors.</summary>
	internal List<(Vector3 At, PdPad Pad)> WalkRoute( Vector3 start, Vector3 end )
	{
		if ( _waypoints.Count < 2 || start.Distance( end ) < 165 ) return null;
		int Near( Vector3 pos )
		{
			var game = pos / ModelBuilding.Inches;
			int nearest = _waypoints.Closest( game.y, game.z, game.x, GamePad );
			// In a stacked corridor the closest pad can be behind the side
			// wall. Repeated follow orders must stay on the current passage.
			var eye = pos + Vector3.Up * 30;
			bool Clear( Vector3 point )
			{
				var hit = Scene.Trace.Ray( eye, point ).WithoutTags( "trigger", "passaudio", "pd_loose_gun", "player" ).Run();
				return !hit.Hit || hit.Distance >= eye.Distance( point ) - 5;
			}
			if ( nearest < 0 || Clear( Point( _waypoints.Pad( nearest ) ) ) ) return nearest;
			int best = nearest;
			float limit = 600;
			for ( int i = 0; i < _waypoints.Count; i++ )
			{
				if ( i == nearest ) continue;
				var point = Point( _waypoints.Pad( i ) );
				float distance = pos.Distance( point );
				if ( distance >= limit || !Clear( point ) ) continue;
				best = i;
				limit = distance;
			}
			return best;
		}
		PdPad Marker( int id ) => id >= 0 && id < _pads.Count ? _pads[id] : null;
		bool Served( int from, int to )
		{
			var a = Marker( from );
			var b = Marker( to );
			var phase = PdLift.Travel( a, b );
			if ( phase == PdLiftAction.None || !_liftSlots[a.Lift].IsValid() ) return true;
			var car = _liftSlots[a.Lift];
			return (phase == PdLiftAction.Board || car.StopFor( a ) >= 0) && (phase == PdLiftAction.Exit || car.StopFor( b ) >= 0);
		}
		var route = _waypoints.Route( Near( start ), Near( end ), GamePad, Served );
		if ( route.Length < 2 || route.Length == 2 && PdLift.Travel( Marker( route[0] ), Marker( route[1] ) ) == PdLiftAction.None ) return null;
		var points = new List<(Vector3 At, PdPad Pad)>();
		Vector3 Point( int id )
		{
			var pad = GamePad( id );
			return ModelBuilding.Point( pad.x, pad.y, pad.z, ModelBuilding.Inches );
		}
		for ( int i = 0; i < route.Length; i++ )
		{
			var at = Point( route[i] );
			var marker = Marker( route[i] );
			if ( i == 0 && PdLift.Travel( marker, Marker( route[1] ) ) == PdLiftAction.None )
			{
				var travel = start - at;
				var link = Point( route[1] ) - at;
				if ( travel.Length < 42 || travel.WithZ( 0 ).Length < 42 && System.MathF.Abs( travel.z ) < 36 ||
					PdWaypoints.OnLink( travel.x, travel.y, travel.z, link.x, link.y, link.z ) ) continue;
			}
			if ( at.Distance( end ) > 30 || i < route.Length - 1 && marker is { Lift: > 0 } ) points.Add( (at, marker) );
		}
		points.Add( (end, Marker( route[^1] )) );
		return points;
	}

	/// <summary>Where a runner stands and the way it faces, in the game's axes (0 is +z, turning toward +x).</summary>
	bool GameStance( PdActor actor, out (float x, float y, float z) at, out float facing )
	{
		(at, facing) = (default, 0);
		var body = Body( actor );
		if ( !body.IsValid() ) return false;
		var p = body.WorldPosition / ModelBuilding.Inches;
		at = (p.y, p.z, p.x);
		var f = body.WorldRotation.Forward;
		facing = System.MathF.Atan2( f.y, f.x );
		if ( facing < 0 ) facing += 6.282185f;
		return true;
	}

	/// <summary>
	/// try_set_target_pad_to_something (around the character itself) and
	/// try_set_padpreset_to_target_quadrant (around its target): a pad on the way to the target,
	/// away from it, or in a quadrant around whoever is asked about. Sets the pad preset if found.
	/// </summary>
	PdOutcome PickPad( PdMachine m, PdActor self, int quadrant, bool aroundTarget )
	{
		var target = m.Resolve( self, PdMachine.TargetPerson );
		int pad = -1;
		if ( quadrant is TowardsTarget or AwayFromTarget )
		{
			if ( target is null || !GameStance( self, out var me, out _ ) || !GameStance( target, out var them, out _ ) ) return PdOutcome.False;
			int from = _waypoints.Closest( me.x, me.y, me.z, GamePad ), to = _waypoints.Closest( them.x, them.y, them.z, GamePad );
			pad = quadrant == TowardsTarget ? _waypoints.Towards( from, to ) : _waypoints.Away( from, to );
		}
		else
		{
			var who = aroundTarget ? target : self;
			if ( who is null || !GameStance( who, out var at, out float facing ) ) return PdOutcome.False;
			pad = _waypoints.InQuadrant( at.x, at.y, at.z, facing, quadrant, GamePad );
		}
		if ( pad < 0 ) return PdOutcome.False;
		self.PadPreset = pad;
		return PdOutcome.True;
	}
}
