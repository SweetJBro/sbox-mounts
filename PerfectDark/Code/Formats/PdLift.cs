using System;

namespace PerfectDark.Formats;

/// <summary>
/// A lift as the level's setup has it (struct liftobj, type 0x30): up to four stops, each a pad,
/// the door at each stop, and how fast it gets going and the fastest it goes, in game units
/// per sixtieth of a second.
/// </summary>
public sealed class PdLift
{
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
