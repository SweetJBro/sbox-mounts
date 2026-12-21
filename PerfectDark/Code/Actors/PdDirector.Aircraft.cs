using PerfectDark.Formats;
using V = System.Numerics.Vector3;

namespace PerfectDark;

sealed partial class PdDirector
{
	static V FlightPoint( Vector3 world ) => new( world.x / ModelBuilding.Inches, world.y / ModelBuilding.Inches, world.z / ModelBuilding.Inches );
	static Vector3 AircraftAim( PdActor actor, GameObject target ) => actor?.Tag is PlayerController pc
		? pc.EyePosition - Vector3.Up * Units( 20 ) : target.WorldPosition + Vector3.Up * 40;

	PdActor AircraftTarget( PdActor pilot ) => _machine.Resolve( pilot, PdMachine.TargetPerson ) ?? _player;

	bool AircraftSight( PdActor pilot, PdHovercar car )
	{
		if ( !car.GameObject.Active || car.Object.Destroyed || (car.Object.ObjectFlags & 0x80000000u) != 0 ) return false;
		var actor = AircraftTarget( pilot );
		if ( Dead( actor ) || actor.Cloaked || Body( actor ) is not { Active: true } body ) return false;
		var target = AircraftAim( actor, body );
		if ( !car.Flight.InFront( FlightPoint( car.WorldPosition ), FlightPoint( target ) ) ) return false;
		return !Scene.Trace.Ray( car.WorldPosition, target ).IgnoreGameObjectHierarchy( car.GameObject )
			.IgnoreGameObjectHierarchy( body ).WithoutTags( "trigger" ).Run().Hit;
	}

	void FireAircraftRocket( PdActor pilot, PdHovercar car, bool side )
	{
		if ( !car.Flight.Armed || !car.Flight.OnTarget || car.Object.Destroyed || !car.GameObject.Active ) return;
		var actor = AircraftTarget( pilot );
		if ( Dead( actor ) || Body( actor ) is not { Active: true } target ) return;
		var finish = AircraftAim( actor, target ) + Vector3.Up * Units( 20 + Game.Random.Int( 0, 99 ) );
		var mount = PdChopper.Launcher( side, car.ModelScale );
		var start = car.WorldTransform.PointToWorld( new Vector3( mount.X, mount.Y, mount.Z ) * ModelBuilding.Inches );
		Launch( car.GameObject, start, finish, true );
		FlashAt( start, 145 );
	}

	void TickAircraft( PdActor pilot, PdHovercar car )
	{
		var thing = car.Object;
		if ( (thing.ObjectFlags & 0x80000000u) != 0 || !car.Flight.HasPath ) return;
		var actor = AircraftTarget( pilot );
		var target = Body( actor );
		var flight = car.Flight;
		bool engaging = flight.Fighting && target.IsValid() && target.Active && !Dead( actor );
		var aim = engaging ? AircraftAim( actor, target ) : default;
		bool visible = engaging && AircraftSight( pilot, car );
		var at = flight.Tick( FlightPoint( car.WorldPosition ), engaging ? FlightPoint( aim ) : null, visible );
		car.WorldPosition = new Vector3( at.X, at.Y, at.Z ) * ModelBuilding.Inches;
		car.WorldRotation = Rotation.From( -flight.Elevation, flight.Yaw, flight.Bank );
		if ( !flight.Firing || (thing.ObjectFlags2 & 0x80000u) != 0 ) return;

		// Keep the barrel clear of the cockpit. A burst may continue while
		// the aircraft turns, but the sight must still line up to do damage.
		var start = car.WorldTransform.PointToWorld( car.Barrel );
		var ray = aim - start;
		var tr = Scene.Trace.Ray( start, aim ).IgnoreGameObjectHierarchy( car.GameObject )
			.IgnoreGameObjectHierarchy( target ).WithoutTags( "trigger" ).Run();
		bool hit = !tr.Hit && flight.Hit( ray.Length / ModelBuilding.Inches );
		if ( hit ) Strike( car.GameObject, actor, 2, aim );
		float now = _machine.StageSeconds;
		if ( car.NextSound <= now )
		{
			car.NextSound = now + 5f / 60;
			PdSfx.Play( 0x810e, start );
		}
		if ( ++car.Shots % 3 != 1 ) return;
		var end = tr.Hit ? tr.HitPosition : aim + Vector3.Up * (hit ? 0 : Game.Random.Int( -28, 28 ));
		var length = Units( PdChopper.TracerLength( end.Distance( start ) / ModelBuilding.Inches ) );
		if ( length < 1 ) return;
		end = start + (end - start).Normal * length;
		var shot = new GameObject( GameObject, true, "Aircraft tracer" ) { WorldPosition = start };
		var beam = shot.AddComponent<LineRenderer>();
		beam.UseVectorPoints = true;
		beam.Width = 0.55f;
		beam.VectorPoints = new List<Vector3> { start, end };
		beam.Color = new Gradient( new Gradient.ColorFrame( 0, Color.White ), new Gradient.ColorFrame( 1, new Color( 0.15f, 0.6f, 1 ) ) );
		beam.Additive = true;
		beam.Lighting = beam.CastShadows = false;
		_expire.Add( (shot, now + 2f / 60) );
	}
}
