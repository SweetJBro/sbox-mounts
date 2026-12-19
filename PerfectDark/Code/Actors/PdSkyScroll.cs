using Sandbox;

namespace PerfectDark;

/// <summary>
/// Moves a cloud or water plane's texture along the game's z as the wind blows: one game unit
/// each 60th of a second (g_SkyCloudOffset in skytick.c, wind speed 1), and texture coordinates
/// are in 1/32 texels of the plane's texture.
/// </summary>
public sealed class PdSkyScroll : Component
{
	[Property] public int TextureSize { get; set; } = 64;

	float _offset;

	protected override void OnUpdate()
	{
		_offset = (_offset + Time.Delta * 60) % (32 * TextureSize);
		var renderer = GameObject.Components.Get<ModelRenderer>();
		if ( renderer.IsValid() ) renderer.Attributes.Set( "PdScroll", new Vector2( 0, _offset / 32 / TextureSize ) );
	}
}
