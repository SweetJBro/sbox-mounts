using System;

namespace PerfectDark.Formats;

/// <summary>
/// A level's sky and fog, from the game's two tables in the data segment: levels with fog, then
/// levels without, each a row per stage number. A level with neither row takes the first of the
/// no-fog rows (envChooseAndApply in src/game/env.c).
///
/// Layouts: struct fogenvironment (0x2c bytes, ending at stage 0) and struct nofogenvironment
/// (0x38 bytes) in src/include/types.h, fgsfdsfgs/perfect_dark.
/// </summary>
public sealed class PdEnvironment
{
	const int FogRow = 0x2C, NoFogRow = 0x38, MostRows = 200;

	public int Stage;
	public bool Fog;
	public int SkyR, SkyG, SkyB;

	/// <summary>Distance fog takes linear light. The clear colour and sky texture take display values.</summary>
	public (float R, float G, float B) LinearSky => (Linear( SkyR ), Linear( SkyG ), Linear( SkyB ));

	static float Linear( int value )
	{
		float channel = value / 255f;
		return channel <= 0.04045f ? channel / 12.92f : MathF.Pow( (channel + 0.055f) / 1.055f, 2.4f );
	}

	/// <summary>The depth range the level is drawn over, and where fog lies within it (fog levels only).</summary>
	public int Near, Far, FogMin, FogMax;

	/// <summary>
	/// Whether the level's surfaces take their see-through amount from the display list's env
	/// colour rather than their vertices: always with fog, and without fog unless the level is
	/// marked for vertex transparency (bg.c's command rewrite on room load).
	/// </summary>
	public bool EnvAlpha;

	/// <summary>
	/// The cloud plane overhead and the water plane below: on or off, the world height each lies
	/// at (the game's clouds_scale and water_scale), which of the three sky textures it uses
	/// (g_TcSkyWaterConfigs), and the colour it fades to.
	/// </summary>
	public bool Clouds, Water;
	public float CloudsHeight, WaterHeight;
	public int CloudsType, WaterType;
	public int CloudsR, CloudsG, CloudsB, WaterR, WaterG, WaterB;

	/// <summary>Distances from the eye, in the game's units, where fog begins and where it is complete.</summary>
	public float FogStartDistance => Distance( FogMin );
	public float FogEndDistance => Distance( FogMax );

	/// <summary>gSPFogPosition's screen depth, (position - 500) / 500, turned back into distance over near..far.</summary>
	float Distance( int position )
	{
		float z = Math.Clamp( (position - 500) / 500f, -1, 1 ), n = Math.Max( Near, 1 ), f = Math.Max( Far, n + 1 );
		return 2 * f * n / ((f + n) - z * (f - n));
	}

	/// <summary>
	/// The colour of the cloud or water plane at a point: the sky lightened by the plane's colour,
	/// less so the further away (fade 0 near, 1 far), as skyChooseCloudVtxColour and
	/// skyChooseWaterVtxColour do (src/game/sky.c).
	/// </summary>
	public (float R, float G, float B) CloudColour( float fade ) => Lighten( CloudsR, CloudsG, CloudsB, fade );
	public (float R, float G, float B) WaterColour( float fade ) => Lighten( WaterR, WaterG, WaterB, fade );

	(float, float, float) Lighten( int r, int g, int b, float fade )
	{
		float keep = 1 - fade;
		return (SkyR + r * (1 - SkyR / 255f) * keep, SkyG + g * (1 - SkyG / 255f) * keep, SkyB + b * (1 - SkyB / 255f) * keep);
	}

	public static PdEnvironment For( byte[] data, int stage )
	{
		for ( int i = 0, at = PdRomLayout.FogEnvironmentsOffset; i < MostRows && at + FogRow <= data.Length; i++, at += FogRow )
		{
			int s = Be.S16( data, at );
			if ( s == 0 ) break;
			if ( s != stage ) continue;
			return new PdEnvironment
			{
				Stage = s, Fog = true, EnvAlpha = true,
				Near = Be.S16( data, at + 2 ), Far = Be.S16( data, at + 4 ), FogMin = Be.S16( data, at + 0x0c ), FogMax = Be.S16( data, at + 0x0e ),
				SkyR = data[at + 0x10], SkyG = data[at + 0x11], SkyB = data[at + 0x12],
				Clouds = data[at + 0x18] != 0, CloudsHeight = Be.S16( data, at + 0x1a ), CloudsType = data[at + 0x1c],
				CloudsR = data[at + 0x1d], CloudsG = data[at + 0x1e], CloudsB = data[at + 0x1f],
				Water = data[at + 0x20] != 0, WaterHeight = Be.S16( data, at + 0x22 ), WaterType = data[at + 0x24],
				WaterR = data[at + 0x25], WaterG = data[at + 0x26], WaterB = data[at + 0x27],
			};
		}

		int chosen = -1;
		for ( int i = 0, at = PdRomLayout.NoFogEnvironmentsOffset; i < MostRows && at + NoFogRow <= data.Length; i++, at += NoFogRow )
		{
			int s = Be.S32( data, at );
			if ( s == 0 ) break;
			if ( chosen < 0 && i == 0 ) chosen = at;
			if ( s == stage ) chosen = at;
		}
		if ( chosen < 0 ) return new PdEnvironment { Stage = stage, EnvAlpha = true };

		return new PdEnvironment
		{
			Stage = stage, Fog = false,
			Near = Be.S16( data, chosen + 4 ), Far = Be.S16( data, chosen + 6 ),
			SkyR = data[chosen + 0x0e], SkyG = data[chosen + 0x0f], SkyB = data[chosen + 0x10],
			EnvAlpha = Be.S32( data, chosen + 0x34 ) == 0,     // the game's bool is four bytes
			Clouds = data[chosen + 0x18] != 0, CloudsR = data[chosen + 0x19], CloudsG = data[chosen + 0x1a], CloudsB = data[chosen + 0x1b],
			CloudsHeight = BitConverter.Int32BitsToSingle( Be.S32( data, chosen + 0x1c ) ), CloudsType = Be.S16( data, chosen + 0x20 ),
			Water = data[chosen + 0x22] != 0, WaterR = data[chosen + 0x23], WaterG = data[chosen + 0x24], WaterB = data[chosen + 0x25],
			WaterHeight = BitConverter.Int32BitsToSingle( Be.S32( data, chosen + 0x28 ) ), WaterType = Be.S16( data, chosen + 0x2c ),
		};
	}
}
