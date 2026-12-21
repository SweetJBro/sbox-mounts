using Sandbox;

namespace PerfectDark;

/// <summary>
/// A level's sky colour: what the game clears the screen to before drawing a level (its
/// environment row's sky colour, src/game/env.c). The camera belongs to whoever plays the level,
/// so the colour is handed to whichever camera is drawing it.
/// </summary>
public sealed class PdSky : Component
{
	[Property] public Color Color { get; set; } = Color.Black;

	PdLens _lens;

	protected override void OnDisabled() => ReleaseLens();

	void ReleaseLens()
	{
		if ( _lens.IsValid() ) _lens.Destroy();
		_lens = null;
	}

	protected override void OnUpdate()
	{
		var camera = Scene.Camera;
		if ( _lens.IsValid() && (!camera.IsValid() || _lens.GameObject != camera.GameObject) ) ReleaseLens();
		if ( !camera.IsValid() ) return;
		int mode = PdDirector.Of( Scene )?.VisionMode ?? 0;
		if ( mode is Formats.PdScanner.Night or Formats.PdScanner.Infrared )
		{
			if ( !_lens.IsValid() ) _lens = camera.GameObject.AddComponent<PdLens>();
			_lens.Mode = mode;
		}
		else if ( _lens.IsValid() ) ReleaseLens();
		var colour = mode switch
		{
			Formats.PdScanner.Night => new Color( 0, 0.25f, 0.01f ),
			Formats.PdScanner.XRay or Formats.PdScanner.FarSight or Formats.PdScanner.Infrared => Color.Black,
			_ => Color
		};
		if ( camera.BackgroundColor != colour ) camera.BackgroundColor = colour;
	}
}
