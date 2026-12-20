using Sandbox;

namespace PerfectDark;

/// <summary>
/// A spent case in flight: thrown from the gun, falling by the game's gravity and spinning, gone once
/// it drops below the floor the player stands on, with a clink (casingTick).
/// </summary>
public sealed class PdCasingFlight : Component
{
	/// <summary>Speed in scene units a second, how fast it turns, and the height at which it lands.</summary>
	public Vector3 Velocity { get; set; }
	public Angles Spin { get; set; }
	public float Ground { get; set; }
	public SoundEvent Clink { get; set; }

	/// <summary>Scene units a second squared: the game takes 1/3.6 of a unit a tick from a casing's speed.</summary>
	static float Gravity => 3600 / 3.6f * ModelBuilding.Inches;

	/// <summary>A clink at most every 20 ticks, however many land (casingTick).</summary>
	static RealTimeSince _lastClink = 999;

	TimeSince _born;

	protected override void OnStart() => _born = 0;

	protected override void OnUpdate()
	{
		float dt = Time.Delta;
		var v = Velocity;
		float next = v.z - Gravity * dt;
		WorldPosition += new Vector3( v.x * dt, v.y * dt, dt * 0.5f * (v.z + next) );
		Velocity = v.WithZ( next );
		WorldRotation *= Rotation.From( Spin * dt );

		if ( WorldPosition.z >= Ground && _born < 5 ) return;
		if ( Clink is not null && _lastClink > 20 / 60f && _born < 5 )
		{
			_lastClink = 0;
			var handle = Sound.Play( Clink, WorldPosition );
			if ( handle.IsValid() ) handle.Pitch = 0.98f + Game.Random.Float() * 0.25f;
		}
		GameObject.Destroy();
	}
}
