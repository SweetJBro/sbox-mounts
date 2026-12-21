namespace PerfectDark;

public sealed partial class PdGuard
{
	List<(Vector3 At, Formats.PdPad Pad)> _walk;
	bool _waitingForLift;
	int _walkIndex;
	Vector3 _legTarget;
	float _walkSpeed, _closest;
	TimeSince _lastProgress, _lastOrder;
	bool _stepping;
	string _blockedBy;
	internal string WalkStatus => _walk is null ? "" : $" leg {_walkIndex}/{_walk.Count} to {_legTarget} {_blockedBy}";

	void StartLeg()
	{
		_closest = float.MaxValue;
		_stepping = _waitingForLift = false;
		_blockedBy = null;
		_lastProgress = 0;
		WalkLeg();
	}

	void WalkLeg()
	{
		_lastOrder = 0;
		var destination = _walk[_walkIndex].At;
		// Pads are usually at knee height. Target the walkable surface below them,
		// especially on stairs where the next flight is directly above this one.
		var floor = Scene.Trace.Ray( destination + Vector3.Up * 5, destination - Vector3.Up * 128 )
			.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "passaudio", "pd_loose_gun" ).Run();
		_legTarget = destination.WithZ( Formats.PdWaypoints.WalkHeight( destination.z,
			floor.Hit && !floor.StartedSolid ? floor.EndPosition.z : null, floor.Normal.z ) );
		// At the top of a stairwell the nearest navigation polygon may be
		// on the far side of the railing. Keep the line from the landing
		// to the first tread when a checked step along the link is possible.
		var delta = _legTarget - WorldPosition;
		if ( System.MathF.Abs( delta.z ) > 18 && delta.WithZ( 0 ).Length < 220 && _lastProgress < 0.6f )
		{
			Movement.Stop();
			_stepping = true;
		}
		else Movement.MoveTo( _legTarget, 8, _walkSpeed, null );
	}

	void ContinueWalk()
	{
		var delta = _legTarget - WorldPosition;
		float horizontal = delta.WithZ( 0 ).Length;
		bool final = _walkIndex == _walk.Count - 1;
		if ( _waitingForLift || horizontal < (final ? 14 : 23) && System.Math.Abs( delta.z ) < 64 )
		{
			// Remain aboard while the platform carries us away from the last
			// pad. A lift ride is progress, even with no walking animation.
			if ( !final && _walk[_walkIndex].Pad is { Lift: > 0 } pad &&
				PdDirector.Of( Scene )?.HoldAtLift( GameObject, pad, _walk[_walkIndex + 1].Pad ) == true )
			{
				if ( !_waitingForLift ) Movement.Stop();
				_waitingForLift = true;
				_blockedBy = $"lift {pad.Lift}";
				return;
			}
			if ( final )
			{
				_walk = null;
				Movement.Stop();
			}
			else
			{
				_walkIndex++;
				StartLeg();
			}
			return;
		}

		if ( delta.Length < _closest - 3 )
		{
			_closest = delta.Length;
			_lastProgress = 0;
		}

		var chest = WorldPosition + Vector3.Up * 36;
		var ahead = Scene.Trace.Ray( chest, chest + delta.WithZ( 0 ).Normal * System.Math.Min( horizontal + 18, 62 ) )
			.Radius( 3 ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "pd_loose_gun" ).Run();
		var door = ahead.GameObject?.Components.GetInAncestorsOrSelf<PdDoorMover>();
		// Windowed doors can have a hole in the middle of their collision
		// mesh. A waist-high ray through the window would miss the frame.
		if ( !door.IsValid() && _lastProgress > 0.12f )
		{
			var feet = WorldPosition + Vector3.Up * 5;
			var frame = Scene.Trace.Ray( feet, feet + delta.WithZ( 0 ).Normal * System.Math.Min( horizontal + 16, 59 ) )
				.Radius( 3 ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "pd_loose_gun" ).Run();
			door = frame.GameObject?.Components.GetInAncestorsOrSelf<PdDoorMover>();
		}
		if ( door.IsValid() && !door.IsOpen && door.Approach( GameObject ) )
		{
			_lastProgress = 0;
			if ( door.IsOpening && horizontal < 72 && Movement.IsMoving ) Movement.Stop();
			return;
		}

		// A stopped agent at a moving door needs a new path. Release a genuinely
		// unreachable order so that the script can choose another action.
		if ( _lastProgress > 4 )
		{
			if ( Number == PdDirector.TraceCharacter )
				Log.Info( $"Perfect Dark: #{Number} could not reach {_legTarget} from {WorldPosition} {_blockedBy}" );
			_walk = null;
			Movement.Stop();
			return;
		}
		if ( _stepping || _lastProgress > 0.6f )
		{
			if ( !_stepping ) Movement.Stop();
			_stepping = true;
			if ( TryStep( delta ) ) return;
			if ( _lastProgress > 0.9f )
			{
				// A guard standing on a corner can block the centre of a pad.
				// Try passing on either side, retaining the same destination.
				float side = Number % 2 == 0 ? 1 : -1;
				if ( TryStep( Rotation.FromYaw( side * 54 ) * delta )
					|| TryStep( Rotation.FromYaw( -side * 54 ) * delta ) ) return;
			}
			_stepping = false;
		}
		if ( _lastOrder > 0.35f && (!Movement.IsMoving || _lastProgress > 0.6f) ) WalkLeg();
	}

	// A door that was closed while the navmesh was built may have no connection
	// across its threshold. Follow only the current pad link and test the body,
	// the next foothold and the headroom before taking a step.
	internal bool ClearThreshold( Vector3 offset )
	{
		if ( IsProxy || IsDead || Subdued || !Movement.IsValid() ) return false;
		var speed = _walkSpeed;
		_walkSpeed = System.Math.Max( WalkPace, speed );
		bool moved = TryStep( offset );
		_walkSpeed = speed;
		return moved;
	}

	internal void PushAside( GameObject player, Vector3 delta )
	{
		if ( !IsProxy && !IsDead && !Subdued && Movement.IsValid() ) TryStep( delta, player );
	}

	float _standingHeight;

	// A box, unlike a capsule, can catch a low ceiling with its leading
	// corner before its feet take the first descending step.
	void FitUnderCeiling( Vector3 travel )
	{
		if ( !Person || GetComponent<BoxCollider>() is not { } hull ) return;
		float standing = _standingHeight != 0 ? _standingHeight : hull.Scale.z;
		if ( standing < 60 ) return;
		var feet = WorldPosition;
		var size = hull.Scale.WithZ( 1 );
		var test = Scene.Trace.Box( size, feet + Vector3.Up * 45, feet + Vector3.Up * (standing + 3) )
			.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "passaudio", "pd_loose_gun" ).Run();
		float opening = test.Hit && !test.StartedSolid ? test.EndPosition.z - feet.z : standing + 3;
		if ( travel.LengthSquared > 0 )
		{
			var next = feet + travel;
			var ahead = Scene.Trace.Box( size, next + Vector3.Up * 45, next + Vector3.Up * (standing + 3) )
				.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "passaudio", "pd_loose_gun" ).Run();
			if ( ahead.Hit && !ahead.StartedSolid ) opening = System.MathF.Min( opening, ahead.EndPosition.z - feet.z );
		}
		float height = Formats.PdWaypoints.Headroom( standing, opening );
		if ( System.MathF.Abs( hull.Scale.z - height ) < 0.05f ) return;
		_standingHeight = height < standing ? standing : 0;
		hull.Center = Vector3.Up * (height * 0.5f);
		hull.Scale = hull.Scale.WithZ( height );
	}

	bool TryStep( Vector3 delta, GameObject pusher = null )
	{
		if ( GetComponent<BoxCollider>() is not { } hull || GetComponent<NavMeshAgent>() is not { } agent ) return false;
		float distance = System.Math.Min( delta.WithZ( 0 ).Length, pusher is null ? System.Math.Min( 8, _walkSpeed * Time.Delta ) : 8 );
		if ( distance <= 0 ) return false;
		var feet = WorldPosition;
		var next = feet + delta.WithZ( 0 ).Normal * distance;
		// Descending a steep flight, the trailing edge of a box can still
		// rest on a higher tread. Probe the whole supporting footprint.
		var footprint = hull.Scale.WithZ( 0.25f );
		var floor = Scene.Trace.Box( footprint, next + Vector3.Up * 18, next - Vector3.Up * 22 )
			.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "pd_loose_gun" ).Run();
		if ( floor.StartedSolid || !floor.Hit || floor.Normal.z < 0.48f )
		{
			_blockedBy = $"floor {floor.GameObject?.Name}";
			return false;
		}
		next = floor.EndPosition + Vector3.Up * 0.25f;
		FitUnderCeiling( (next - feet).WithZ( 0 ) );
		var size = hull.Scale;
		const float step = 16;
		var raise = Vector3.Up * ((size.z + step) * 0.5f);
		var sweep = Scene.Trace.Box( size.WithZ( size.z - step ), feet + raise, next + raise )
			.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "pd_loose_gun" );
		if ( pusher is not null ) sweep = sweep.IgnoreGameObjectHierarchy( pusher );
		var hit = sweep.Run();
		if ( hit.Hit || hit.StartedSolid )
		{
			if ( hit.GameObject?.Components.GetInAncestorsOrSelf<PdDoorMover>() is { IsOpen: false } gate &&
				gate.Approach( GameObject ) ) _lastProgress = 0;
			if ( PdDirector.TraceCharacter == Number ) _blockedBy = $"blocked {hit.GameObject?.Name} at {hit.EndPosition} ({size}) normal {hit.Normal}";
			return false;
		}
		_blockedBy = null;
		WorldPosition = next;
		if ( pusher is null )
		{
			WorldRotation = Rotation.LookAt( delta.WithZ( 0 ).Normal );
			// On a steep stair a dynamic body can build up downhill
			// velocity even as the scripted walk advances up the treads.
			// A supported step takes over from free motion for this frame.
			if ( GetComponent<Rigidbody>() is { MotionEnabled: true } body ) body.Velocity = Vector3.Zero;
		}
		agent.SetAgentPosition( next );
		return true;
	}
}
