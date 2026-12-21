using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>One continuous ride surface underneath the moving treads. The steps
/// wrap back at the end of the flight, but the passenger stays on the landing.</summary>
public sealed class PdEscalatorMover : Component
{
	[Property] public List<GameObject> Steps { get; set; } = new();
	[Property] public int PathOffset { get; set; }
	[Property] public float Top { get; set; }
	[Property] public float Width { get; set; }
	PdEscalator _path;
	float _tick;

	static Vector3 Position( (float X, float Y, float Z) key )
		=> ModelBuilding.Point( key.X, key.Y, key.Z, ModelBuilding.Inches );

	Vector3 Point( int index )
	{
		var k = _path.Keys[index];
		return ModelBuilding.Point( k.X, k.Y, k.Z, ModelBuilding.Inches ) + Vector3.Up * Top;
	}

	internal void Build( PdEscalator path, int offset, float width, float top )
	{
		(_path, PathOffset, Width, Top) = (path, offset, width, top);
		for ( int i = 1; i < path.Keys.Count; i++ )
		{
			var a = Point( i - 1 );
			var b = Point( i );
			var panel = new GameObject( GameObject, true, "Escalator incline" ) { IsStatic = true };
			panel.WorldRotation = Rotation.LookAt( (b - a).Normal );
			panel.WorldPosition = (a + b) * 0.5f - panel.WorldRotation.Up * 4;
			var floor = panel.AddComponent<BoxCollider>();
			floor.Scale = new Vector3( a.Distance( b ) + 1, width, 8 );
			floor.Static = true;
		}
	}

	internal void Add( GameObject step )
	{
		step.WorldPosition = Position( _path.At( Steps.Count * PdEscalator.Spacing ) );
		step.WorldRotation = Rotation.LookAt( (Point( 1 ) - Point( 0 )).WithZ( 0 ).Normal );
		Steps.Add( step );
	}

	protected override void OnStart()
	{
		if ( _path is null && GameMount.Current?.Rom is { } rom ) _path = PdEscalator.Read( rom.DataSegment, PathOffset );
	}

	protected override void OnFixedUpdate()
	{
		if ( _path is null ) return;
		_tick = (_tick + Time.Delta * 60) % _path.Period;
		for ( int i = 0; i < Steps.Count; i++ )
			if ( Steps[i].IsValid() ) Steps[i].WorldPosition = Position( _path.At( _tick + i * PdEscalator.Spacing ) );
		if ( IsProxy ) return;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			if ( player.IsOnGround ) Carry( player.GameObject );
		foreach ( var guard in Scene.GetAllComponents<PdGuard>() )
			if ( !guard.IsDead && !guard.Subdued ) Carry( guard.GameObject );
	}

	void Carry( GameObject rider )
	{
		var feet = rider.WorldPosition;
		for ( int i = 1; i < _path.Keys.Count; i++ )
		{
			var a = Point( i - 1 );
			var delta = Point( i ) - a;
			float t = Vector3.Dot( feet - a, delta.WithZ( 0 ) ) / delta.WithZ( 0 ).LengthSquared;
			if ( t < 0 || t >= 1 ) continue;
			var offset = feet - (a + delta * t);
			if ( offset.WithZ( 0 ).Length > Width * 0.5f || System.Math.Abs( offset.z ) > 5 ) return;
			var move = delta * (Time.Delta * 60 / (_path.Keys[i].Time - _path.Keys[i - 1].Time));
			var from = feet + Vector3.Up * 32;
			var wall = Scene.Trace.Box( new Vector3( 18, 18, 38 ), from, from + move )
				.IgnoreGameObjectHierarchy( rider ).WithoutTags( "trigger" ).Run();
			if ( !wall.StartedSolid ) rider.WorldPosition += move * wall.Fraction;
			return;
		}
	}
}
