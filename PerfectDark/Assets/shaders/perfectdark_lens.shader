// Perfect Dark night-vision and infrared screen filters.
import sbox.post.v1;

public struct PerfectDarkLens : IPostProcess
{
	float2 PdGoggles;

	public float4 Shade( PostInput i )
	{
		float row = floor( i.Uv.y * 240 );
		float frame = floor( PdGoggles.y );
		float noise = frac( sin( row * 13.01 + frame * 1.7 ) * 43758.54 );
		float3 rgb = SrgbLinearToGamma( saturate( i.SceneColor( i.Uv ) ) );
		float value = max( rgb.r, max( rgb.g, rgb.b ) );
		float3 result;
		if ( PdGoggles.x == 45 )
		{
			float stripe = frac( (row + frame) * 0.5 ) > 0 ? 1 - noise * (11.0 / 255) : 148.0 / 255;
			result = float3( 0, value * stripe, 0 );
		}
		else
		{
			// Two 90-line lenses and a four-line-per-tick sweep.
			float2 xy = (i.Uv - 0.5) * float2( 320, 240 );
			float2 lens = float2( abs( xy.x ) - 320.0 / 6.0, xy.y );
			float edge = 1 - smoothstep( 89.0, 90.0, length( lens ) );
			float age = frac( (frame * 4 - row + 30) / 180.0 ) * 45;
			float stripe = frac( row * 0.5 ) > 0 ? 1 : 2.0 / 3;
			float sweep = saturate( ((255 - age * 2) * stripe + noise * 7) / 255 );
			if ( dot( xy, xy ) < 900 && xy.x >= 0 ) sweep = 238.0 / 255;
			result = float3( value * sweep * edge, 0, 0 );
		}
		return float4( SrgbGammaToLinear( result ), 1 );
	}
}
