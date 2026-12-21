using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>A path from the setup (struct path): its number, flags and pads in order.</summary>
public sealed class PdPath
{
	public const int Circular = 1, Flying = 2;     // PATHFLAG_CIRCULAR, PATHFLAG_FLYING

	public PdPath( int id, int flags, int[] pads ) => (Id, Flags, Pads) = (id, flags, pads);

	public int Id { get; }
	public int Flags { get; }
	public int[] Pads { get; }

	/// <summary>PATHFLAG_INUSE: a hovercar is on it.</summary>
	public bool InUse { get; set; }
}

/// <summary>
/// How a hovercar moves along its path, as hovercarTick runs it: its speed eases toward what the
/// script asked over the time it gave, it steps on once it arrives across the ground near its
/// next pad, and at the end of a path goes round again or on to the next free flying path.
/// Distances are game units, times ticks of a sixtieth of a second.
/// </summary>
public sealed class PdHovercarMotion
{
	public bool Armed;
	public float RotorDegrees, RotorSpeed;
	float _rotorAim;
	int _rotorTicks;

	public void Rotor( int raw, int ticks )
	{
		_rotorAim = raw / 10f;
		_rotorTicks = ticks;
		if ( ticks <= 0 ) RotorSpeed = _rotorAim;
	}

	public void TickRotor()
	{
		if ( _rotorTicks > 0 ) RotorSpeed += (_rotorAim - RotorSpeed) / _rotorTicks--;
		RotorDegrees = (RotorDegrees + RotorSpeed) % 360;
	}

	public float Speed, SpeedAim, SpeedTime = -1;
	public int Path = -1, NextStep;

	/// <summary>aiSetVehicleSpeed: the speed in 15360ths of 100 units a tick, and ticks to reach it.</summary>
	public void SetSpeed( int raw, int ticks ) => (SpeedAim, SpeedTime) = (raw * 100f / 15360f, ticks);

	/// <summary>aiHovercarBeginPath.</summary>
	public void BeginPath( List<PdPath> paths, int index )
	{
		if ( index < 0 || index >= paths.Count ) return;
		(Path, NextStep) = (index, 0);
		paths[index].InUse = true;
	}

	/// <summary>One tick of speed. Once the time is up it holds, climbing back to its aim if it fell short.</summary>
	public void TickSpeed()
	{
		if ( SpeedTime >= 0 )
		{
			if ( 1 >= SpeedTime ) Speed = SpeedAim;
			else Speed += (SpeedAim - Speed) / SpeedTime;
			SpeedTime -= 1;
		}
		else if ( Speed < SpeedAim ) Speed = Math.Min( SpeedAim, Speed + SpeedAim / 24f );
	}

	/// <summary>aiIfHoverbotNextStep: operator 1 asks whether its next step is past a step, 0 whether it is short of it.</summary>
	public bool StepIs( int op, int step ) => (op == 1 && NextStep > step) || (op == 0 && NextStep < step);

	/// <summary>The pad it is heading for, or -1.</summary>
	public int Target( List<PdPath> paths ) => Path >= 0 && Path < paths.Count && NextStep < paths[Path].Pads.Length ? paths[Path].Pads[NextStep] : -1;

	/// <summary>Whether a step is left after the one it is heading for.</summary>
	public bool MoreAfter( List<PdPath> paths ) => Path >= 0 && Path < paths.Count && NextStep + 1 < paths[Path].Pads.Length;

	/// <summary>hovercarIncrementStep, with hovercarFindNextPath at a path's end.</summary>
	public void Step( List<PdPath> paths )
	{
		if ( Path < 0 || Path >= paths.Count ) return;
		NextStep++;
		if ( NextStep < paths[Path].Pads.Length ) return;
		if ( (paths[Path].Flags & PdPath.Circular) != 0 ) { NextStep = 0; return; }

		for ( int i = (Path + 1) % paths.Count; i != Path; i = (i + 1) % paths.Count )
		{
			if ( (paths[i].Flags & PdPath.Flying) == 0 || paths[i].InUse ) continue;
			paths[Path].InUse = false;
			Path = i;
			paths[i].InUse = true;
			break;
		}
		NextStep = 0;
	}

	/// <summary>posIsArrivingLaterallyAtPos: from (px, pz) to (cx, cz), arriving within range of (tx, tz) across the ground.</summary>
	public static bool Arriving( float px, float pz, float cx, float cz, float tx, float tz, float range )
	{
		if ( px <= tx - range && cx <= tx - range ) return false;
		if ( px >= tx + range && cx >= tx + range ) return false;
		if ( pz <= tz - range && cz <= tz - range ) return false;
		if ( pz >= tz + range && cz >= tz + range ) return false;

		float mx = cx - px, mz = cz - pz, dx = tx - px, dz = tz - pz;
		if ( mx == 0 && mz == 0 ) return dx * dx + dz * dz <= range * range;
		float along = mx * dx + mz * dz;
		if ( along <= 0 ) return false;
		return (dx * dx + dz * dz - range * range) * (mx * mx + mz * mz) <= along * along;
	}
}
