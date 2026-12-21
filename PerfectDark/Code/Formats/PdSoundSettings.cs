using System;

namespace PerfectDark.Formats;

/// <summary>Distances are in centimetres, fade lengths in sixtieths of a second.</summary>
public readonly record struct PdSoundSettings(
	float Full, float Taper, float Cutoff, int FadeTicks, bool Repeat, bool Character, int Type,
	float MaxGain = 1, float Pitch = 1, int Speed = 0, bool IgnoreRooms = false, bool Ambient = false )
{
	public static PdSoundSettings Read( int command, int[] a )
	{
		int ticks = command switch
		{
			0x016b => a[2],
			0x0179 or 0x00cf => (a[2] << 8) | a[3],
			_ => 0
		};
		bool ranges = command is 0x016b or 0x0179;
		int start = command == 0x016b ? 3 : 4;
		bool direct = command == 0x01d9;
		int volume = direct ? (a[3] << 8) | a[4] : 0xffff;
		return new PdSoundSettings( 400, ranges && a[start] > 0 ? a[start] : 2500,
			ranges && a[start + 1] > 0 ? a[start + 1] : 3000, ticks >= 6 ? ticks : 0,
			command == 0x016b || direct && (a[6] & 2) != 0, command == 0x0179 && a[6] == 1, direct ? a[5] : 0,
			Math.Min( 1, volume / 32767f ) );
	}

	/// <summary>The second half of the name-to-effect record selects a 32-byte audio preset.</summary>
	public PdSoundSettings Configure( byte[] data, int name )
	{
		if ( data is null || name < 0x8000 || name >= 0xffff ) return this;
		int row = PdRomLayout.SoundMapOffset + (name & 0x7fff) * 4;
		if ( row + 4 > data.Length || row >= PdRomLayout.AudioConfigOffset ) return this;
		int preset = Be.U16( data, row + 2 );
		int at = PdRomLayout.AudioConfigOffset + preset * 32;
		if ( preset >= PdRomLayout.AudioConfigCount || at + 32 > data.Length ) return this;
		float full = Be.F32( data, at ), taper = Be.F32( data, at + 4 ), end = Be.F32( data, at + 8 );
		if ( !(full >= 0 && taper > 0 && end >= taper) ) return this;
		int flags = Be.S32( data, at + 28 );
		float pitch = Be.F32( data, at + 12 );
		return this with
		{
			Full = full, Taper = taper, Cutoff = end,
			Pitch = pitch > 0 ? pitch : 1,
			MaxGain = MaxGain * Math.Clamp( Be.S32( data, at + 16 ) / 100f, 0, 2 ),
			Speed = Math.Max( 0, Be.S32( data, at + 24 ) ),
			IgnoreRooms = (flags & 8) != 0, Ambient = (flags & 0x20) != 0
		};
	}

	/// <summary>Full volume, a square-root falloff to the quiet band, then a linear tail.</summary>
	public float Gain( float distance )
	{
		if ( Ambient ) return MaxGain;
		float full = Math.Min( Full, 5501 ), taper = Math.Min( Taper, 5801 ), cutoff = Math.Min( Cutoff, 6000 );
		if ( distance >= cutoff ) return 0;
		const float quiet = 1000f / 32767;
		float gain = distance < full ? MaxGain :
			distance < taper ? MaxGain - MathF.Sqrt( (distance - full) / (taper - full) ) * (MaxGain - quiet) :
			quiet * (cutoff - distance) / (cutoff - taper);
		return gain < 40f / 32767 ? 0 : Math.Min( 1, gain );
	}
}

/// <summary>Pitch sweep, entry ramp and release of the two scripted engine sounds.</summary>
public static class PdEngineSound
{
	public static (float Pitch, float Gain) Sample( bool ufo, float age, float duration, float release )
	{
		float t = duration > 0 ? Math.Clamp( age / duration, 0, 1 ) : 1;
		float pitch = !ufo ? t + 0.44f : t < 0.65f ? 0.7f + t / 0.65f * 0.3f : 1 + (t - 0.65f) / 0.35f * 0.8f;
		float volume = Math.Min( ufo ? 32767 : 20000, age * 240 * 40 );
		return (pitch, Math.Max( 0, volume - release * 240 * (ufo ? 120 : 80) ) / 32767);
	}
}
