using System.Collections.Generic;
using Sandbox.Movement;

namespace PerfectDark;

/// <summary>Allow the player to walk up the steep snow banks at the Crash Site.</summary>
public sealed class PdSnowSlopes : Component
{
	readonly Dictionary<MoveModeWalk, (float Original, float Applied)> _changed = new();

	protected override void OnFixedUpdate()
	{
		if ( GetComponent<PdRoomView>()?.Floors is not { } floors ) return;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			if ( player.IsProxy || player.GetComponent<MoveModeWalk>() is not { } walk ) continue;
			var p = player.WorldPosition / ModelBuilding.Inches;
			float slope = floors.SlopeAt( p.y, p.z, p.x, (player.BodyRadius + 4) / ModelBuilding.Inches );
			float original = walk.GroundAngle;
			if ( _changed.TryGetValue( walk, out var last ) && original == last.Applied ) original = last.Original;
			if ( slope > original )
			{
				_changed[walk] = (original, slope);
				walk.GroundAngle = slope;
			}
			else if ( _changed.Remove( walk ) ) walk.GroundAngle = original;
		}
	}

	protected override void OnDisabled()
	{
		foreach ( var (walk, angles) in _changed )
			if ( walk.IsValid() && walk.GroundAngle == angles.Applied ) walk.GroundAngle = angles.Original;
		_changed.Clear();
	}
}
