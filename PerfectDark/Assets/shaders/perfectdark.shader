// Perfect Dark surfaces: the texture multiplied by the colour baked into each vertex, which is
// how the game lights its levels. Fully rough and not metal, so nothing shines or mirrors: the
// console had no such thing. Cut-outs use their texture's alpha; see-through surfaces blend by
// texture alpha times vertex alpha.
import sbox.surface.v1;

public struct PerfectDarkPaint
{
	public float4 Color : COLOR0;
}

[Features( FeatureSet.Sbox ), VertexLayout( VertexLayout.Standard ), Stream( Stream.Color )]
public struct PerfectDark : ISurface
{
	typealias Varyings = PerfectDarkPaint;

	[Group( "Translucent" ), Feature, AlphaTest] bool UseAlphaTest;
	[Group( "Translucent" ), Feature, Blend( BlendMode.Alpha )] bool UseTranslucent;

	[Group( "Color" ), Opacity, TextureAttribute( "RepresentativeTexture" )] Texture2D Color;

	/// The colour a placed object is blended toward by the floor and room it stands in, and how
	/// far (the game's G_RM_FOG_PRIM_A with the object's shade colour as fog). Unset: no blend.
	[Attribute( "PdShade" )] float4 Shade = 0;
	[Attribute( "PdFlash" )] float Flash = 0;

	// Device, surface class (room, prop, character), object and room radii.
	[Attribute( "PdVision" )] float4 Vision = 0;
	[Attribute( "PdFocus" )] float3 Focus = 0;

	/// The cloud plane: where its texture is dark it shows this sky colour, where bright its own
	/// vertex colour (sky.c's combine: shade and env mixed by the texel). Unset (alpha 0): not used.
	[Attribute( "PdSkyMix" )] float4 SkyMix = 0;

	/// The part of the screen a room was seen through (bgSetRoomOnscreen and the scissor bgRenderScene
	/// sets), as four planes through the camera in world space (normal, distance): what is on the
	/// far side of any of them is not drawn. Unset: all zero, which cuts nothing.
	[Attribute( "PdClip0" )] float4 Clip0 = 0;
	[Attribute( "PdClip1" )] float4 Clip1 = 0;
	[Attribute( "PdClip2" )] float4 Clip2 = 0;
	[Attribute( "PdClip3" )] float4 Clip3 = 0;

	/// How far a cloud or water plane's texture has moved with the wind.
	[Attribute( "PdScroll" )] float2 Scroll = 0;

	/// Interpolate in linear colour space.
	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		values.Color.rgb = SrgbGammaToLinear( values.Color.rgb );
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float4 at = float4( i.Position, 1 );
		if ( dot( Clip0, at ) < 0 || dot( Clip1, at ) < 0 || dot( Clip2, at ) < 0 || dot( Clip3, at ) < 0 ) discard;

		float4 texel = i.Sample( Color, i.Uv + Scroll );
		// A room's brightness caps its vertex colours, as the game shades a room (roomGetSettled-
		// RegionalBrightness and the colour pass after it): no channel above it, hue kept. A tint's
		// own colour is carried on top, so a white tint changes nothing.
		// A flash (roomFlashLighting) is then added to every channel, the brightest going no
		// further than 285 of 255. The game works in its own colour values, so this does too.
		float3 shade = pow( max( i.Varyings.Color.rgb, 0 ), 1.0 / 2.2 );
		float most = max( shade.r, max( shade.g, shade.b ) );
		float cap = max( i.VertexTint.r, max( i.VertexTint.g, i.VertexTint.b ) );
		if ( most > cap ) { shade *= cap / most; most = cap; }
		shade = saturate( shade + min( Flash, 285.0 / 255.0 - most ) );
		shade = pow( shade, 2.2 );
		float3 hue = cap > 0.0001 ? i.VertexTint.rgb / cap : float3( 0, 0, 0 );
		o.Albedo = texel.rgb * shade * hue;
		if ( SkyMix.a > 0 ) o.Albedo = lerp( SrgbGammaToLinear( SkyMix.rgb ), i.Varyings.Color.rgb, texel.r );
		o.Albedo = lerp( o.Albedo, SrgbGammaToLinear( Shade.rgb ), Shade.a );
		o.Opacity = texel.a * i.VertexTint.a;

		// See-through surfaces also take their vertices' alpha: glass, water and light shafts are
		// often untextured, and a level may have put its env colour's alpha into the vertices.
		if ( UseTranslucent ) o.Opacity *= i.Varyings.Color.a;
		// A solid surface is wholly opaque, as the game's opaque render modes draw it: its
		// texture's alpha (an intensity texture's brightness) must not reach the picture's alpha.
		if ( !UseTranslucent && !UseAlphaTest ) o.Opacity = 1;
		if ( Vision.x == 45 || Vision.x == 48 )
		{
			// Heat and light are per-surface. PdLens handles the scan lines,
			// lens boundaries and camera-wide tint after the world is composed.
			float luma = sqrt( max( 0, dot( o.Albedo, float3( 0.213, 0.715, 0.072 ) ) ) );
			float body = Vision.y == 2 ? 1.0 : 0.0;
			if ( Vision.x == 45 )
			{
				float green = saturate( 0.035 + luma * 1.75 + body * 0.35 );
				o.Emission = float3( 0, green, 0 );
			}
			else
			{
				float heat = saturate( luma * 0.8 + body * 0.75 + 0.02 );
				o.Emission = float3( heat, 0, 0 );
				if ( body > 0 ) o.Opacity = 1;
			}
			o.Albedo = 0;
		}
		else if ( Vision.x == 47 || Vision.x == 22 )
		{
			// The scanner and rifle share a spherical view volume. Background
			// triangles form a translucent shell around the foreground objects.
			float dist = distance( Focus, i.Position );
			bool room = Vision.y == 0;
			float radius = room ? Vision.w : Vision.z;
			if ( dist >= radius ) discard;
			float f = dist / max( radius, 0.01 );
			float3 colour;
			if ( room )
			{
				float split = min( 0.7, Vision.z / max( Vision.w, 0.01 ) );
				float inside = cos( saturate( f / split ) * 1.5707963 );
				float outside = sin( (0.35 + 0.65 * saturate( (f - split) / (1 - split) )) * 1.5707963 );
				colour = f < split ? float3( inside, 0, 1 - inside ) : float3( outside, 0, 1 );
				if ( Vision.x == 22 ) colour = f < split ? float3( 1 - inside, inside, 0 ) : float3( 1, 0, outside );
				o.Opacity = 0.5 * saturate( (1 - f) / 0.75 );
			}
			else
			{
				colour = Vision.x == 47 ? float3( 1 - f, 0, f ) : float3( f, 1 - f, 0 );
				float fade = saturate( (radius - dist) / 59.0551 );
				colour *= (0.58 + abs( dot( i.View, i.Normal ) ) * 0.42) * fade;
				o.Opacity = fade;
			}
			o.Albedo = 0;
			o.Emission = SrgbGammaToLinear( colour );
		}
		o.Roughness = 1;
		o.Metalness = 0;
		o.AmbientOcclusion = 1;
	}
}
