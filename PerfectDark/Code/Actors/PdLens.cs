using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>Tint the composed scene, including fog, precipitation and non-ROM view models.
/// The mission text and sights are drawn after the lens.</summary>
public sealed class PdLens : BasePostProcess<PdLens>
{
	internal int Mode;
	float _start;
	int _lastMode;
	Material _material;

	public override void Render()
	{
		if ( Mode is not (PdScanner.Night or PdScanner.Infrared) ) return;
		if ( _lastMode != Mode ) { _lastMode = Mode; _start = Time.Now; }
		_material ??= Material.FromShader( "shaders/perfectdark_lens.shader" );
		Attributes.Set( "PdGoggles", new Vector2( Mode, (Time.Now - _start) * 60 ) );
		Blit( BlitMode.WithBackbuffer( _material, Sandbox.Rendering.Stage.AfterPostProcess, 190, false ), "Perfect Dark goggles" );
	}
}
