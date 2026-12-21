using System;

namespace PerfectDark.Formats;

using V = System.Numerics.Vector3;

/// <summary>Weather moves in room coordinates, in centimetres per 60 Hz tick.
/// The volume wraps around the camera without following its movement or rotation.</summary>
public sealed class PdWeather
{
	public struct Particle
	{
		public V At;
		public float Drift, Speed;
	}

	public const int Capacity = 500;
	public readonly Particle[] Particles = new Particle[Capacity];
	public int Count { get; private set; }
	public bool Snow { get; private set; }
	public int Texture => Snow ? 0x1b : 1;
	public int Sound { get; private set; }
	public float Length { get; private set; }
	public V Wind { get; private set; }
	public int Lightning { get; private set; }
	public int Thunder { get; private set; }

	readonly Random _random = new( 516 );
	readonly string _stage;
	readonly float _height;
	int _target, _storm = -1, _first, _second, _third, _delay;
	float _angle, _turn, _speed, _chance, _length, _remaining, _fraction;
	bool _started;

	public PdWeather( string stage )
	{
		_stage = stage;
		_height = stage == "crashsite" ? 500 : 800;
	}

	/// <summary>The shelter list is separate from the stage's outdoor lighting flags.</summary>
	public static bool Sheltered( string stage, int room ) => stage switch
	{
		"chicago" => room is >= 3 and <= 15 or 17 or 19 or 22 or 25 or 29 or 31 or 36 or 39 or 44
			or 47 or 48 or >= 51 and <= 55 or 60 or 61 or 63 or >= 67 and <= 71 or 73 or 75
			or 79 or 80 or 82 or 85 or 86 or 91 or >= 93 and <= 99 or 105,
		"airbase" => room is not (111 or >= 123 and <= 136 or >= 142 and <= 145),
		"crashsite" => room is >= 31 and <= 36 or 45 or >= 64 and <= 100,
		_ => false
	};

	/// <summary>Horizontal half-width of a rain triangle, perpendicular to
	/// the sightline. The vertical distance does not change its width.</summary>
	public static V RainWidth( V delta )
	{
		float radius = MathF.Sqrt( delta.X * delta.X + delta.Z * delta.Z );
		return radius > 0.001f ? new V( -delta.Z, 0, delta.X ) * ((1 + radius / 250) / radius) : V.Zero;
	}

	public void Set( bool snow, int level )
	{
		Snow = snow;
		(_target, _speed, _length, _chance, Sound) = (snow, level) switch
		{
			(true, > 0) => (500, 1.5f, 0f, 0f, 0),
			(false, 1) => (200, 15f, 100f, 0.001f, 0x80b7),
			(false, 2) => (400, 18f, 150f, 0.01f, 0x80b6),
			(false, 3) => (500, 30f, 300f, 0.03f, 0x80b8),
			_ => (0, _speed, 100f, 0f, 0)
		};
		_remaining = 100;
		if ( snow || level == 0 ) _storm = -1;
	}

	static float Wrap( float x, float size ) => x - (size * 2) * MathF.Floor( (x + size) / (size * 2) );

	void Tick()
	{
		int step = Snow ? 20 : 2;
		Count += Math.Clamp( _target - Count, -step, step );
		if ( _remaining > 0 ) Length += (_length - Length) / _remaining--;
		if ( _stage == "airbase" ) Wind = new V( 0, 0, -5 );
		else
		{
			if ( _random.Next( 100 ) == 0 ) _turn = _random.NextSingle() * 2 * MathF.PI;
			_angle += Math.Clamp( _turn - _angle, -0.01f, 0.01f );
			Wind = new V( MathF.Cos( _angle ), 0, MathF.Sin( _angle ) ) * (_stage == "crashsite" ? 10 : 20);
		}
		if ( _chance == 0 ) return;
		if ( _storm < 0 )
		{
			if ( _random.NextSingle() >= _chance ) return;
			_first = _random.Next( 1, 9 );
			_second = _random.Next( 1, 9 );
			_third = _random.Next( 1, 9 );
			_delay = _random.Next( 10, 26 );
			_storm = 0;
		}
		if ( _storm == _second ) Lightning = 200;
		if ( _storm == _first || _storm == _third ) Lightning = Math.Max( 150, Lightning );
		if ( _storm == _delay ) Thunder = _random.Next( 0x80ba, 0x80c4 );
		if ( ++_storm > 150 ) _storm = -1;
	}

	public void Step( float seconds, V eye )
	{
		Lightning = Thunder = 0;
		float ticks = Math.Clamp( seconds, 0, 1 ) * 60;
		_fraction += ticks;
		while ( _fraction >= 1 ) { Tick(); _fraction--; }
		for ( int i = 0; i < Capacity; i++ )
		{
			ref var p = ref Particles[i];
			if ( !_started )
			{
				p.At = eye + new V( 1600 * _random.NextSingle() - 800, _height * (2 * _random.NextSingle() - 1), 1600 * _random.NextSingle() - 800 );
				p.Drift = 0.7f + _random.NextSingle();
				p.Speed = _random.NextSingle();
			}
			var velocity = Wind * p.Drift;
			velocity.Y = -_speed - p.Speed * (Snow ? 1 : 20);
			var d = (p.At - eye) + velocity * ticks;
			if ( d.Y < -_height ) p.Speed = _random.NextSingle();
			p.At = eye + new V( Wrap( d.X, 800 ), Wrap( d.Y, _height ), Wrap( d.Z, 800 ) );
		}
		_started = true;
	}
}
