using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

public enum PdLiftAction { None, Board, Ride, Exit }

/// <summary>
/// A lift as the level's setup has it (struct liftobj, type 0x30): up to four stops, each a pad,
/// the door at each stop, and how fast it gets going and the fastest it goes, in game units
/// per sixtieth of a second.
/// </summary>
public sealed class PdLift
{
	public const int LastSlot = 10;

	/// <summary>AIWAITLIFT and AIONLIFT mark the edges of a lift journey.</summary>
	public static PdLiftAction Travel( PdPad from, PdPad to )
	{
		if ( from is null || to is null || from.Lift is < 1 or > LastSlot || from.Lift != to.Lift ) return PdLiftAction.None;
		return (from.Flags & 0xc00, to.Flags & 0xc00) switch
		{
			(0x400, 0x800) => PdLiftAction.Board,
			(0x800, 0x800) => PdLiftAction.Ride,
			(0x800, 0x400) => PdLiftAction.Exit,
			_ => PdLiftAction.None
		};
	}

	// chr_gopos_update_lift_action allows a short step up and a longer
	// drop. Height is the car's signed distance above the landing, in cm.
	public static bool CanCross( bool boarding, float height, float opening )
		=> opening >= 0.5f && (boarding ? height > -100 && height <= 40 : height >= -30 && height < 100);

	/// <summary>Only slab-like platforms at least one player wide, in engine inches.</summary>
	public static bool SolidDeck( float width, float length, float height ) =>
		height > 0 && height <= 18 && Math.Min( width, length ) >= Math.Max( 32, height * 4 );

	/// <summary>Setup records name one leaf per landing. Bind its sibling to the same stop.</summary>
	public static Dictionary<int, (int Car, int Stop)> Gates( IReadOnlyList<PdPlacedObject> objects )
	{
		var gates = new Dictionary<int, (int, int)>();
		foreach ( var car in objects )
			if ( car.Lift is { } lift )
				for ( int stop = 0; stop < lift.Doors.Length; stop++ )
					if ( lift.Doors[stop] >= 0 ) gates[lift.Doors[stop]] = (car.Index, stop);
		foreach ( var door in objects )
			if ( door.Opens is { Sibling: >= 0 } pair && gates.TryGetValue( door.Index, out var landing ) )
				gates.TryAdd( pair.Sibling, landing );
		return gates;
	}

	public int[] Stops = { -1, -1, -1, -1 };

	/// <summary>The object index of the door at each stop, or -1.</summary>
	public int[] Doors = { -1, -1, -1, -1 };

	public float Accel, MostSpeed;
	public int SoundKind;

	public const int Bytes = 0x94;

	public static PdLift Read( byte[] file, int at, int index )
	{
		if ( at + Bytes > file.Length ) return null;
		var lift = new PdLift
		{
			Accel = Be.S32( file, at + 0x7c ) / 65536f,
			MostSpeed = Be.S32( file, at + 0x80 ) / 65536f,
			SoundKind = (sbyte)file[at + 0x84],
		};
		for ( int i = 0; i < 4; i++ )
		{
			lift.Stops[i] = Be.S16( file, at + 0x5c + i * 2 );
			int door = Be.S32( file, at + 0x64 + i * 4 );
			lift.Doors[i] = door == 0 ? -1 : index + door;
		}
		return lift;
	}

	/// <summary>
	/// applySpeed (propobj.c), one sixtieth of a second: speed rises by accel toward the most, falls
	/// by decel once the end is near enough to need it, and the distance never passes the end.
	/// </summary>
	public static void ApplySpeed( ref float done, float end, ref float speed, float accel, float decel, float most )
	{
		float limit = speed * speed * 0.5f / decel;
		float left = end - done;

		if ( left > 0 )
		{
			if ( speed > 0 && left <= limit ) speed = Math.Max( speed - decel, decel );
			else if ( speed < most ) speed = Math.Min( speed < 0 ? speed + decel : speed + accel, most );
			if ( speed >= left ) { done = end; return; }
			done += speed;
		}
		else
		{
			if ( speed < 0 && -left <= limit ) speed = Math.Min( speed + decel, -decel );
			else if ( speed > -most ) speed = Math.Max( speed > 0 ? speed - decel : speed - accel, -most );
			if ( speed <= left ) { done = end; return; }
			done += speed;
		}
	}
}

/// <summary>Where a lift is between its stops, as liftTick moves it each sixtieth of a second.</summary>
public sealed class PdLiftMotion
{
	public enum Event { None, CloseDoor, SetOff, Arrived }

	/// <summary>The stop it is at or leaving, the one it is going to, and how far between them (0 to 1).</summary>
	public int At, Aim;
	public float Fraction, Distance, Speed;

	public bool Moving => At != Aim;

	int _called = -1;
	public bool CalledAway => Moving || _called >= 0 && _called != At;

	/// <summary>Someone waiting outside requests a stop. Only a script may
	/// interrupt boarding by sending the lift away before the gate closes.</summary>
	public void Summon( PdLift lift, int stop )
	{
		if ( stop < 0 || stop >= lift.Stops.Length || lift.Stops[stop] < 0 || stop == Aim ) return;
		_called = stop;
	}

	/// <summary>
	/// One tick. <paramref name="doorShut"/> says whether the door at a stop is closed (true if
	/// there is none); <paramref name="locked"/> whether it has a key lock; <paramref name="gap"/>
	/// the distance between two stops.
	/// </summary>
	public Event Tick( PdLift lift, Func<int, bool> doorShut, Func<int, int, float> gap, bool deactivated, Func<int, bool> locked = null )
	{
		if ( At != Aim )
		{
			if ( deactivated ) return Event.None;
			if ( lift.Doors[At] >= 0 && !doorShut( At ) ) return Event.CloseDoor;

			var happened = Distance == 0 && Speed == 0 ? Event.SetOff : Event.None;
			float span = gap( At, Aim );
			float before = Distance;
			PdLift.ApplySpeed( ref Distance, span, ref Speed, lift.Accel, lift.Accel, lift.MostSpeed );
			if ( Speed < 1 && Speed > -1 )
			{
				if ( before < span && Distance >= span ) Distance = span;
				else if ( before > 0 && Distance <= 0 ) Distance = 0;
			}
			Fraction = span == 0 ? 0 : Distance / span;

			if ( span == Distance )
			{
				(Distance, Speed, Fraction, At) = (0, 0, 0, Aim);
				return Event.Arrived;
			}
			return happened;
		}

		if ( _called == At ) _called = -1;
		if ( _called >= 0 && (lift.Doors[At] < 0 || doorShut( At )) )
		{
			GoTo( lift, _called );
			_called = -1;
			return Event.None;
		}

		// At the stop it was going to: once its door there is shut (and not key-locked), on to the next.
		if ( lift.Doors[At] < 0 || (doorShut( At ) && locked?.Invoke( At ) != true ) )
		{
			int stop = Aim;
			for ( int i = 0; i < 4; i++ )
			{
				stop = (stop + 1) % 4;
				if ( lift.Stops[stop] >= 0 ) break;
			}
			GoTo( lift, stop );
		}
		return Event.None;
	}

	/// <summary>liftGoToStop, for a lift standing still at a stop. One already on its way keeps going.</summary>
	public void GoTo( PdLift lift, int stop )
	{
		if ( stop < 0 || stop > 3 || lift.Stops[stop] < 0 || Aim == stop ) return;
		if ( At == Aim && Distance == 0 && Speed == 0 ) Aim = stop;
	}
}
