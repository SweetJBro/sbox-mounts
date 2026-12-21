using System;
using V = System.Numerics.Vector3;

namespace PerfectDark.Formats;

/// <summary>The Extraction hovercopter and the Area 51 interceptor. Their scripts start a closed patrol without issuing a speed command.
/// Positions are in centimetres with Z up, time is in 60 Hz ticks.</summary>
public sealed class PdChopper
{
	public bool Armed = true;
	public bool Fighting { get; private set; }
	public bool Firing { get; private set; }
	public bool OnTarget { get; private set; }
	public int Next { get; private set; }
	public V Velocity { get; private set; }
	public float Yaw, Elevation, Bank;
	public bool HasPath => _pads.Length > 0;
	V[] _pads = Array.Empty<V>();
	V _lastDirection;
	float _power, _yawSpeed, _pitchSpeed, _hitProgress;
	int _frame, _returning;
	bool _reverse;

	// Model-local coordinates, converted from PD's Y-up axes to Z-up
	// centimetres. The object's placement supplies the final scale and bank.
	public static V Launcher( bool side, float scale ) => new V( -400, side ? -754 : 754, -400 ) * scale;
	public static V Barrel( PdJoint joint, float scale ) => new V( joint.Z + 250, joint.X, joint.Y - 50 ) * scale;

	// Keep the muzzle streak clear of the viewer. Its width would
	// otherwise project across the screen when aiming down the barrel.
	public static float TracerLength( float distance ) => Math.Clamp( distance - 100, 0, 500 );

	public static float Health( int raw ) => PdHits.ObjectHealth( raw / 10, 0, PdPlacedObject.Chopper );

	/// <summary>Chopper gun hits accumulate over clear shots. Beyond two metres
	/// their frequency falls off in proportion to the target distance.</summary>
	public bool Hit( float distance )
	{
		_hitProgress += 0.16f * 0.85f * 200 / Math.Max( 200, distance );
		if ( _hitProgress < 1 ) return false;
		_hitProgress = 0;
		return true;
	}

	public void Begin( V[] pads )
	{
		_pads = pads;
		Next = _frame = _returning = 0;
		_reverse = Fighting = Firing = OnTarget = false;
		Armed = true;
		Velocity = _lastDirection = V.Zero;
		_power = _yawSpeed = _pitchSpeed = Yaw = Elevation = Bank = 0;
	}

	public void Attack()
	{
		Fighting = true;
		_returning = 240;
	}

	public void Stop()
	{
		Fighting = Firing = OnTarget = false;
		_returning = 120;
	}

	public bool InFront( V at, V target ) => V.Dot( target - at, Forward( Yaw, 0 ) ) >= 0;

	const float Radians = MathF.PI / 180;
	static V Forward( float yaw, float pitch )
	{
		var horizontal = MathF.Cos( pitch * Radians );
		return new V( MathF.Cos( yaw * Radians ) * horizontal, MathF.Sin( yaw * Radians ) * horizontal, MathF.Sin( pitch * Radians ) );
	}

	static V Unit( V v ) => v.LengthSquared() < 0.0001f ? V.Zero : V.Normalize( v );

	static void Turn( ref float angle, float desired, ref float speed )
	{
		float remaining = MathF.IEEERemainder( desired - angle, 360 );
		const float accel = 0.0125f, brake = 0.025f, cap = 0.75f;
		float goal = MathF.Sign( remaining ) * Math.Min( cap, MathF.Sqrt( 2 * brake * Math.Abs( remaining ) ) );
		float step = Math.Abs( goal ) < Math.Abs( speed ) || goal * speed < 0 ? brake : accel;
		speed += Math.Clamp( goal - speed, -step, step );
		if ( speed * remaining >= 0 && Math.Abs( speed ) >= Math.Abs( remaining ) )
		{
			angle = desired;
			speed = 0;
		}
		else angle += speed;
	}

	int Cycle( int index ) => (index + _pads.Length) % _pads.Length;

	V CombatGoal( V at, V target, bool visible )
	{
		float distance = V.DistanceSquared( at, target );
		if ( visible && distance < 2000000 || _pads.Length < 2 ) return at;

		// Fly below the patrol circuit. Find the nearest point on the player's
		// side of the building and follow adjacent segments around the corners.
		int current = _reverse ? Next : Cycle( Next - 1 );
		int closest = current;
		var lower = V.UnitZ * 250;
		V goal = at, here = at;
		float least = float.MaxValue;
		for ( int i = 0; i < _pads.Length; i++ )
		{
			var start = _pads[i] - lower;
			var axis = Unit( _pads[Cycle( i + 1 )] - _pads[i] );
			var foot = start + axis * V.Dot( target - start, axis );
			float d = V.DistanceSquared( target, foot );
			if ( i == current ) here = foot;
			if ( d >= least ) continue;
			least = d;
			closest = i;
			goal = foot;
		}
		if ( closest == current )
			return goal + Unit( _pads[_reverse ? Cycle( current + 1 ) : current] - lower - goal ) * 400;
		if ( distance <= 400000 ) return here;
		_reverse = Cycle( current - closest ) < Cycle( closest - current );
		Next = _reverse ? current : Cycle( current + 1 );
		var end = _pads[Next] - lower;
		if ( V.DistanceSquared( end, at ) < 10000 )
		{
			_power = 0;
			Next = Cycle( Next + (_reverse ? -1 : 1) );
			end = _pads[Next] - lower;
		}
		return end;
	}

	public V Tick( V at, V? target, bool visible )
	{
		Firing = false;
		if ( !HasPath ) return at;
		bool engage = Fighting && target.HasValue;
		if ( !engage && _returning > 0 ) _returning--;
		var path = _pads[Next] - at;
		if ( !engage && path.X * path.X + path.Y * path.Y < 350 * 350 )
		{
			Next = Cycle( Next + (_reverse ? -1 : 1) );
			path = _pads[Next] - at;
		}

		var face = engage ? target.Value - at : path;
		float yaw = MathF.Atan2( face.Y, face.X ) / Radians;
		float pitch = Math.Clamp( MathF.Atan2( face.Z, MathF.Sqrt( face.X * face.X + face.Y * face.Y ) ) / Radians, -28, 28 );
		if ( _frame == 0 ) { Yaw = yaw; Elevation = pitch; }
		var direction = _returning > 0 ? Unit( path ) : Forward( Yaw, Elevation );
		if ( engage )
		{
			var delta = CombatGoal( at, target.Value, visible ) - at;
			direction = delta.LengthSquared() < 2500 ? V.Zero : Unit( delta );
			if ( direction == V.Zero || V.Dot( direction, _lastDirection ) < 0 ) _power = 0;
			Firing = visible && Armed && (_frame & 1) != 0;
		}
		_lastDirection = direction;
		var bob = V.UnitZ * (0.05f * MathF.Sin( _frame * MathF.PI / 60 ));
		Velocity = (Velocity + direction * _power + bob) * 0.98f;
		float speed = engage || _returning > 0 ? 5 : 8;
		if ( Velocity.LengthSquared() > speed * speed ) Velocity = Unit( Velocity ) * speed;
		_power = Math.Min( 3.7f, _power + 3.7f / 120 );
		Turn( ref Yaw, yaw, ref _yawSpeed );
		Turn( ref Elevation, pitch, ref _pitchSpeed );
		OnTarget = engage && MathF.Abs( MathF.IEEERemainder( yaw - Yaw, 360 ) ) < 9.998114f;
		Bank += (-_yawSpeed * 40 - Bank) * 0.1f;
		_frame++;
		return at + Velocity;
	}
}
