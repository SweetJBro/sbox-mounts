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

	/// <summary>For a placed object: the floor colour under it, its flags and its room, to shade it again as its room's lights change.</summary>
	[Property] public int FloorColour { get; set; } = -1;
	[Property] public uint ObjectFlags { get; set; }
	[Property] public int Room { get; set; } = -1;

	/// <summary>Shades it again for its room's settled brightness, 0 to 255 (propCalculateShadeInfo).</summary>
	public void Relight( int brightness )
	{
		if ( FloorColour < 0 ) return;
		var shade = Formats.PdShade.Of( FloorColour, ObjectFlags, brightness );
		Shade = new Vector4( shade.R, shade.G, shade.B, shade.A ) / 255f;
		Apply();
	}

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
