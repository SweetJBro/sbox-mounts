using PerfectDark.Formats;

namespace PerfectDark;

using V = System.Numerics.Vector3;

sealed partial class PdDirector
{
	PdWeather _weather;
	SceneDynamicObject _drops;
	Vertex[] _particles;
	SoundHandle _rainLoop, _thunder;
	int _rainSound;
	float _rainGain;

	void Weather( bool snow, int level )
	{
		_weather ??= new PdWeather( Stage );
		if ( _weather.Snow != snow && _drops.IsValid() ) _drops.Delete();
		_weather.Set( snow, level );
	}

	void BuildWeather()
	{
		// Keep all the drops in a single translucent draw. The world depth
		// buffer hides them behind the walls, scenery and other characters.
		_drops = new SceneDynamicObject( Scene.SceneWorld )
		{
			Material = _mount.Materials.Numbered( _weather.Texture, false, false, MaterialCache.Draw.Blend ),
			Transform = global::Transform.Zero
		};
		_drops.Flags.IsOpaque = false;
		_drops.Flags.IsTranslucent = true;
		_drops.Flags.CastShadows = false;
	}

	void StopWeather()
	{
		if ( _drops.IsValid() ) _drops.Delete();
		if ( _rainLoop.IsValid() ) _rainLoop.Stop( 0.15f );
		if ( _thunder.IsValid() ) _thunder.Stop( 0.15f );
	}

	void WeatherAudio( int room )
	{
		if ( _rainSound != _weather.Sound )
		{
			if ( _rainLoop.IsValid() ) _rainLoop.Stop( 1.6f );
			_rainLoop = null;
			_rainSound = _weather.Sound;
			_rainGain = 0;
		}
		if ( _rainSound <= 0 ) return;
		bool inside = PdWeather.Sheltered( Stage, room );
		float volume = inside ? 0.65f : 1;
		if ( !_rainLoop.IsValid() || _rainLoop.IsStopped )
		{
			_rainLoop = Play( _rainSound, null );
			if ( _rainLoop.IsValid() ) _rainLoop.SpacialBlend = 0;
		}
		_rainGain = System.Math.Min( 1, _rainGain + Time.Delta * 0.6f );
		if ( _rainLoop.IsValid() ) _rainLoop.Volume = 0.75f * _rainGain * volume;

		if ( _weather.Lightning > 0 && _rooms is not null )
			foreach ( int number in _rooms.RoomBoxes.Keys )
				if ( !PdWeather.Sheltered( Stage, number ) ) _flash.Strike( number, _weather.Lightning );
		if ( _weather.Thunder > 0 && (!_thunder.IsValid() || _thunder.IsStopped) )
		{
			_thunder = Play( _weather.Thunder, null );
			if ( _thunder.IsValid() )
			{
				_thunder.SpacialBlend = 0;
				_thunder.Volume = volume;
			}
		}
	}

	void UpdateWeather( CameraComponent camera, int room )
	{
		if ( _weather is null || _mount is null ) return;
		var eye = camera.WorldPosition / ModelBuilding.Inches;
		var origin = new V( eye.y, eye.z, eye.x );
		_weather.Step( Time.Delta, origin );
		WeatherAudio( room );
		if ( _weather.Count == 0 )
		{
			if ( _drops.IsValid() ) _drops.Clear();
			return;
		}
		_particles ??= new Vertex[PdWeather.Capacity * 12];
		var right = camera.WorldRotation.Right;
		var up = camera.WorldRotation.Up;
		var wind = _weather.Wind;
		var tail = ModelBuilding.Point( -wind.X * 5, _weather.Length, -wind.Z * 5, ModelBuilding.Inches );
		int used = 0;
		for ( int i = 0; i < _weather.Count; i++ )
		{
			var at = _weather.Particles[i].At;
			var d = at - origin;
			var p = ModelBuilding.Point( d.X, d.Y, d.Z, ModelBuilding.Inches );
			if ( Vector3.Dot( p, camera.WorldRotation.Forward ) < (_weather.Snow ? 8 : 20) ) continue;
			int here = _rooms?.RoomAt( at.X, at.Y, at.Z ) ?? -1;
			if ( PdWeather.Sheltered( Stage, here < 0 ? room : here ) ) continue;
			if ( _weather.Snow )
			{
				float phase = _machine.StageSeconds * ((i & 1) == 0 ? 1.8f : -2.1f) + i * 0.7f;
				var (s, c) = System.MathF.SinCos( phase );
				float edge = System.Math.Min( 800 - System.MathF.Max( System.MathF.Abs( d.X ), System.MathF.Abs( d.Z ) ),
					(Stage == "crashsite" ? 500 : 800) - System.MathF.Abs( d.Y ) );
				var tint = new Color32( 136, 136, 170, (byte)(255 * System.Math.Clamp( edge / 150f, 0, 1 )) );
				float half = 3.54f * ModelBuilding.Inches;
				var x = (right * c + up * s) * half;
				var y = (up * c - right * s) * half;
				used += Particle( used, camera.WorldPosition + p - y, camera.WorldPosition + p + y, x, tint, tint, (i & 1) * 0.5f, ((i >> 1) & 1) * 0.5f, 0.5f );
			}
			else
			{
				var side = PdWeather.RainWidth( d );
				var width = ModelBuilding.Point( side.X, side.Y, side.Z, ModelBuilding.Inches );
				used += Particle( used, camera.WorldPosition + p, camera.WorldPosition + p + tail, width, new Color32( 170, 170, 170, 31 ), new Color32( 17, 17, 24, 68 ), 0, 0, 1, rain: true );
			}
		}
		if ( !_drops.IsValid() ) BuildWeather();
		_drops.Bounds = BBox.FromPositionAndSize( camera.WorldPosition, 1100 );
		_drops.Init( Graphics.PrimitiveType.Triangles );
		if ( used > 0 ) _drops.AddVertex( new System.Span<Vertex>( _particles, 0, used ) );
	}

	int Particle( int start, Vector3 a, Vector3 b, Vector3 width, Color32 front, Color32 back, float u, float v, float size, bool rain = false )
	{
		var p0 = new Vertex( a - width, new Vector4( u, v + size, 0, 0 ), front );
		var p1 = new Vertex( a + width, new Vector4( u + size, v + size, 0, 0 ), front );
		var p2 = new Vertex( b + width, new Vector4( u + size, v, 0, 0 ), back );
		var p3 = new Vertex( b - width, new Vector4( u, v, 0, 0 ), back );
		// Rain narrows to a point. Snow uses the entire atlas square.
		_particles[start] = _particles[start + 5] = p0;
		_particles[start + 1] = _particles[start + 4] = p1;
		_particles[start + 2] = _particles[start + 3] = p2;
		if ( rain ) return 6;
		_particles[start + 6] = _particles[start + 11] = p0;
		_particles[start + 7] = _particles[start + 10] = p2;
		_particles[start + 8] = _particles[start + 9] = p3;
		return 12;
	}
}
