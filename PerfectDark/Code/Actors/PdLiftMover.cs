using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>
/// A lift, moved as liftTick moves it: at a stop it waits for its door there to shut, then sets
/// off for its next stop, speeding up and easing off on the way, and opens the door where it
/// arrives. Anyone standing on it is carried along (platformDisplaceProps). A lift the level's
/// scripts have switched off (OBJFLAG_DEACTIVATED on its object) stays where it is.
/// </summary>
public sealed class PdLiftMover : Component
{
	const uint Deactivated = 0x10000000, TriggerDisable = 0x40000000;

	/// <summary>Where each of its stops puts it, from where it starts (stop 0); an empty stop is not used.</summary>
	[Property] public List<Vector3> Stops { get; set; } = new();
	[Property] public List<bool> Used { get; set; } = new();

	/// <summary>The door at each stop, if any.</summary>
	[Property] public List<PdDoorMover> Doors { get; set; } = new();

	/// <summary>Game units per sixtieth of a second, and per sixtieth squared.</summary>
	[Property] public float Accel { get; set; }
	[Property] public float MostSpeed { get; set; }

	[Property] public List<SoundEvent> SetOffSounds { get; set; } = new();
	[Property] public SoundEvent ArriveSound { get; set; }

	readonly PdLiftMotion _motion = new();
	PdLift _lift;
	PdThing _thing;
	Vector3 _start;
	float _owed;
	internal PdDirector Director;

	/// <summary>Not moving: switched off, or standing still at a stop (if_lift_stationary).</summary>
	public bool Stationary => (_thing is { } t && (t.ObjectFlags & Deactivated) != 0) || _motion.Distance == 0;

	public int At => _motion.At;
	internal bool CalledAway => _motion.CalledAway;
	internal void Summon( int stop ) { if ( _lift is not null ) _motion.Summon( _lift, stop ); }

	/// <summary>Sends it to a stop if it is standing at one (lift_go_to_stop).</summary>
	public void GoTo( int stop ) { if ( _lift is not null ) _motion.GoTo( _lift, stop ); }

	// Pads inside the car are authored at roughly knee height. Match the
	// complete stop position since an inclined tram travels sideways too.
	internal int StopFor( PdPad pad )
	{
		var mark = ModelBuilding.Point( pad.X, pad.Y, pad.Z, ModelBuilding.Inches );
		int stop = -1;
		float distance = 195;
		for ( int i = 0; i < Stops.Count; i++ )
		{
			if ( i >= Used.Count || !Used[i] ) continue;
			var d = (_start + Stops[i]).Distance( mark );
			if ( d < distance ) (stop, distance) = (i, d);
		}
		return stop;
	}

	internal bool WaitForCar( GameObject rider, PdPad deck, bool boarding )
	{
		int stop = StopFor( deck );
		if ( stop < 0 || _lift is null ) return false;
		var offset = WorldPosition - (_start + Stops[stop]);
		var gate = Door( stop );
		if ( _motion.At != stop ) Summon( stop );
		else if ( gate.IsValid() && !gate.IsOpen && !CalledAway ) gate.Approach( rider );
		if ( offset.WithZ( 0 ).Length > 18 ) return true;
		return !PdLift.CanCross( boarding, offset.z / ModelBuilding.Inches, gate.IsValid() ? gate.Opening : 1 );
	}

	protected override void OnStart()
	{
		_start = WorldPosition;
		_thing = GetComponent<PdThing>();
		_lift = new PdLift { Accel = Accel, MostSpeed = MostSpeed };
		for ( int i = 0; i < 4; i++ )
		{
			_lift.Stops[i] = i < Used.Count && Used[i] ? i : -1;
			_lift.Doors[i] = i < Doors.Count && Doors[i].IsValid() ? i : -1;
		}
	}

	PdDoorMover Door( int stop ) => stop < Doors.Count && Doors[stop].IsValid() ? Doors[stop] : null;

	float Gap( int a, int b ) => a < Stops.Count && b < Stops.Count ? Stops[a].Distance( Stops[b] ) / ModelBuilding.Inches : 0;

	protected override void OnFixedUpdate()
	{
		// Standalone scenes and perfectdark.scripts 0 have no script clock.
		if ( Director.IsValid() && Director.RunsLifts ) return;
		_owed += Time.Delta * 60;
		int ticks = System.Math.Min( (int)_owed, 4 );
		_owed -= ticks;
		for ( int i = 0; i < ticks; i++ ) Step();
	}

	internal void Step()
	{
		if ( _lift is null || IsProxy || Accel <= 0 || MostSpeed <= 0 ) return;
		var before = WorldPosition;
		bool off = _thing is { } t && (t.ObjectFlags & Deactivated) != 0;
		var happened = _motion.Tick( _lift, stop => Door( stop ) is not { } d || (d.IsClosed && (!d.Partner.IsValid() || d.Partner.IsClosed)), Gap, off, stop => Door( stop ) is { } d && d.NeedsKey );

		switch ( happened )
		{
			case PdLiftMotion.Event.CloseDoor: Door( _motion.At )?.Ask( false, true ); break;
			case PdLiftMotion.Event.SetOff:
				foreach ( var sound in SetOffSounds ) if ( sound is not null ) Sound.Play( sound, WorldPosition );
				SwitchOffIfOnce();
				break;
			case PdLiftMotion.Event.Arrived:
				if ( ArriveSound is not null ) Sound.Play( ArriveSound, WorldPosition );
				SwitchOffIfOnce();
				if ( Door( _motion.At ) is { } door && !door.NeedsKey ) door.Ask( true, true );
				break;
		}

		var from = _motion.At < Stops.Count ? Stops[_motion.At] : Vector3.Zero;
		var to = _motion.Aim < Stops.Count ? Stops[_motion.Aim] : from;
		var position = _start + Vector3.Lerp( from, to, _motion.Fraction );
		var moved = position - before;
		if ( moved.LengthSquared == 0 ) return;
		var riders = Riders();
		WorldPosition = position;
		foreach ( var rider in riders ) rider.WorldPosition += moved;
	}

	/// <summary>OBJFLAG_LIFT_TRIGGERDISABLE: a lift that goes once, then is switched off.</summary>
	void SwitchOffIfOnce()
	{
		if ( _thing is not { } t || (t.ObjectFlags & TriggerDisable) == 0 ) return;
		t.ObjectFlags = (t.ObjectFlags & ~TriggerDisable) | Deactivated;
	}

	/// <summary>The player and characters standing on it: over its floor and no higher than a step above it.</summary>
	List<GameObject> Riders()
	{
		var riders = new List<GameObject>();
		if ( GetComponent<ModelRenderer>() is not { } shown ) return riders;
		var box = shown.Bounds;
		const float slack = 8;

		void Consider( GameObject who )
		{
			var p = who.WorldPosition;
			if ( p.x < box.Mins.x - slack || p.x > box.Maxs.x + slack || p.y < box.Mins.y - slack || p.y > box.Maxs.y + slack ) return;
			if ( p.z < box.Mins.z - slack || p.z > box.Maxs.z + 24 ) return;
			riders.Add( who );
		}

		foreach ( var player in Scene.GetAllComponents<PlayerController>() ) Consider( player.GameObject );
		// Grabbable hover props have their origin above their contact patch.
		foreach ( var prop in Scene.GetAllComponents<PdMovable>() )
			if ( prop.GameObject.Active && prop.GetComponent<ModelRenderer>() is { } held )
			{
				var basePoint = held.Bounds.Center.WithZ( prop.Surface );
				if ( basePoint.x >= box.Mins.x && basePoint.x <= box.Maxs.x && basePoint.y >= box.Mins.y && basePoint.y <= box.Maxs.y
					&& basePoint.z >= box.Mins.z - slack && basePoint.z <= box.Maxs.z + 24 ) riders.Add( prop.GameObject );
			}
		foreach ( var guard in Scene.GetAllComponents<PdGuard>() )
			if ( guard.GameObject.Active && !guard.IsDead ) Consider( guard.GameObject );
		if ( PdDirector.Of( Scene ) is { } director )
			foreach ( var guard in director.HiddenRiders )
				if ( guard.IsValid() && !guard.GameObject.Active && !guard.IsDead && !guard.Subdued ) Consider( guard.GameObject );
		return riders;
	}
}
