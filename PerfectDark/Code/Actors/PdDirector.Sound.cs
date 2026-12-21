using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	sealed class Engine
	{
		public SoundHandle Handle;
		public float Start, Duration, End;
	}

	readonly Dictionary<int, Engine> _engines = new();

	void EngineSound( int name, int seconds )
	{
		float now = _machine.StageSeconds;
		if ( seconds <= 0 )
		{
			if ( _engines.TryGetValue( name, out var current ) ) current.End = System.Math.Min( current.End, now );
			return;
		}
		if ( _engines.Remove( name, out var old ) && old.Handle.IsValid() ) old.Handle.Stop( 0.05f );
		_engines[name] = new Engine { Start = now, Duration = seconds, End = now + seconds };
	}

	void UpdateEngines()
	{
		float now = _machine.StageSeconds;
		foreach ( var (name, sound) in _engines.ToArray() )
		{
			float release = System.Math.Max( 0, now - sound.End );
			var (pitch, gain) = PdEngineSound.Sample( name == 0x609, now - sound.Start - release, sound.Duration, release );
			if ( gain <= 0 && now >= sound.End )
			{
				if ( sound.Handle.IsValid() ) sound.Handle.Stop();
				_engines.Remove( name );
				continue;
			}
			if ( !sound.Handle.IsValid() || sound.Handle.IsStopped )
			{
				sound.Handle = Play( name, null );
				if ( !sound.Handle.IsValid() ) { _engines.Remove( name ); continue; }
				sound.Handle.SpacialBlend = 0;
			}
			sound.Handle.Volume = gain;
			sound.Handle.Pitch = pitch;
		}
	}

	sealed class Source
	{
		public GameObject Object;
		public PdSoundSettings Settings;
		public float LastTime, Remaining, Gain;
		public bool Sleeping;
	}

	// Channels 0–7 are addressable by scripts. Sounds on 9, 10 and -1 can overlap.
	readonly Dictionary<int, Source> _sources = new();
	readonly HashSet<int> _cutsceneChannels = new();
	int _freeChannel = -1;

	bool OnAir( int channel ) => _channels.TryGetValue( channel, out var handle ) && handle.IsValid() && !handle.IsStopped
		|| _sources.TryGetValue( channel, out var source ) && source.Sleeping;

	void StopChannel( int channel )
	{
		_sources.Remove( channel );
		_cutsceneChannels.Remove( channel );
		_channelSound.Remove( channel );
		if ( _channels.Remove( channel, out var old ) && old.IsValid() ) old.Stop( 0.05f );
	}

	void StopCutsceneSounds()
	{
		foreach ( int id in _cutsceneChannels.ToArray() ) StopChannel( id );
	}

	void Assign( int channel, int sound )
	{
		if ( channel is < 0 or > 7 ) return;
		StopChannel( channel );
		_channelSound[channel] = sound;
	}

	int Reserve( int channel, int name )
	{
		int id = channel is >= 0 and <= 7 ? channel : _freeChannel--;
		if ( id >= 0 ) StopChannel( id );
		if ( channel == 10 ) _cutsceneChannels.Add( id );
		_channelSound[id] = name;
		return id;
	}

	SoundHandle Channel( int channel, int name, Vector3? place )
	{
		if ( channel is >= 0 and <= 7 && _channelSound.GetValueOrDefault( channel ) == name && OnAir( channel ) )
			return _channels.GetValueOrDefault( channel );
		int id = Reserve( channel, name );
		var handle = _channels[id] = Play( name, place );
		if ( handle.IsValid() && place is null ) handle.SpacialBlend = 0;
		return handle;
	}

	void Bind( int channel, GameObject source, PdSoundSettings settings, int name )
	{
		int id = channel;
		if ( name >= 0 ) id = Reserve( channel, name );
		else if ( !_channelSound.TryGetValue( id, out name ) ) return;

		settings = settings.Configure( _mount.Rom.DataSegment, name );
		var handle = _channels.GetValueOrDefault( id );
		bool live = handle.IsValid() && !handle.IsStopped;
		var sound = _sources[id] = new Source
		{
			Object = source, Settings = settings, Gain = live ? handle.Volume : 0,
			Remaining = live ? settings.FadeTicks : 0, LastTime = _machine.StageSeconds
		};
		UpdateSource( id, sound, name, true );
	}

	void UpdateSources()
	{
		foreach ( var (id, link) in _sources.ToArray() )
		{
			if ( !link.Object.IsValid() || !link.Object.Active || !_channelSound.TryGetValue( id, out int name ) ) StopChannel( id );
			else UpdateSource( id, link, name, false );
		}
		foreach ( int id in _channels.Keys.Where( id => id < 0 && !OnAir( id ) ).ToArray() ) StopChannel( id );
	}

	void UpdateSource( int id, Source source, int name, bool initial )
	{
		var at = source.Object.WorldPosition;
		var listener = Scene.Camera?.WorldPosition ?? PlayerObject()?.WorldPosition ?? at;
		var s = source.Settings;
		float target = s.Gain( listener.Distance( at ) / ModelBuilding.Inches );
		float ticks = System.Math.Max( 0, _machine.StageSeconds - source.LastTime ) * 60;
		if ( source.Remaining > ticks ) source.Gain += (target - source.Gain) * ticks / source.Remaining;
		else if ( !initial && source.Remaining <= 0 && s.Speed > 0 )
			source.Gain += (target - source.Gain) * System.Math.Min( 1, ticks * s.Speed / 6000 );
		else source.Gain = target;
		source.Remaining = System.Math.Max( 0, source.Remaining - ticks );
		source.LastTime = _machine.StageSeconds;

		bool loop = s.Repeat || s.Speed > 0;
		var handle = _channels.GetValueOrDefault( id );
		if ( loop && source.Gain < 0.001f && target == 0 )
		{
			if ( handle.IsValid() ) handle.Stop( 0.05f );
			_channels.Remove( id );
			source.Sleeping = true;
			return;
		}
		if ( !handle.IsValid() || handle.IsStopped )
		{
			if ( !initial && !loop ) { StopChannel( id ); return; }
			handle = _channels[id] = Play( name, at );
			if ( !handle.IsValid() ) { StopChannel( id ); return; }
			source.Sleeping = false;
		}

		// Position and pan are handled by the engine. Apply the cartridge's volume
		// curve once, without multiplying it by the engine’s own attenuation.
		handle.Position = at;
		handle.SpacialBlend = s.Ambient ? 0 : 1;
		handle.DistanceAttenuation = false;
		handle.OcclusionEnabled = !s.IgnoreRooms && !s.Ambient;
		handle.Volume = source.Gain;
		handle.Pitch = s.Pitch;
	}
}
