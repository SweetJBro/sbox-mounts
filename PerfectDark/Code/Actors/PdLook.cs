using Sandbox;

namespace PerfectDark;

/// <summary>
/// The mount shader's per-object settings for the renderer on this object: the floor shade a
/// placed object is blended toward, and the sky colour a cloud plane mixes with. Renderer
/// attributes are not saved with a scene, so they are kept here and applied when it starts.
/// </summary>
public sealed class PdLook : Component
{
	[Property] public Vector4 Shade { get; set; }
	[Property] public Vector4 SkyMix { get; set; }

	protected override void OnStart() => Apply();
	protected override void OnEnabled() => Apply();

	void Apply()
	{
		foreach ( var r in GameObject.Components.GetAll<Renderer>( FindMode.EverythingInSelf ) )
		{
			r.Attributes.Set( "PdShade", Shade );
			r.Attributes.Set( "PdSkyMix", SkyMix );
		}
	}
}
