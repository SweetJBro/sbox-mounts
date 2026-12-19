using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>The level's waypoint network, for scripts that pick a pad around a character or its target.</summary>
sealed partial class PdDirector
{
	PdWaypoints _waypoints = new();

	const int TowardsTarget = 0x10, AwayFromTarget = 0x20;

	(float x, float y, float z) GamePad( int pad )
	{
		if ( pad < 0 || pad >= _pads.Count ) return (float.MaxValue, float.MaxValue, float.MaxValue);
		var p = _pads[pad];
		return (p.X, p.Y, p.Z);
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
