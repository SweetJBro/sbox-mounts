namespace PerfectDark;

/// <summary>One room of a level, drawn on its own so its lights can change.</summary>
public sealed class PdRoom : Component
{
	/// <summary>The game's number for the room.</summary>
	[Property] public int Number { get; set; }
	[Property] public bool Horizon { get; set; }

	/// <summary>How bright it is drawn, from its lights: 1 as built.</summary>
	public void SetBrightness( float brightness )
	{
		var renderer = GetComponent<ModelRenderer>();
		if ( !renderer.IsValid() ) return;
		float b = System.Math.Clamp( brightness, 0, 1 );
		renderer.Tint = new Color( b, b, b, 1 );
	}
}
