using System;

namespace PerfectDark.Formats;

/// <summary>
/// The three logo tracks called from the US setup scripts. Time advances at
/// script rate even when several simulation ticks fall in one rendered frame.
/// A button advances the sequence and remains latched across the logo changes.
/// </summary>
public sealed class PdTitle
{
	public const int Rare = 2, Nintendo = 3, Main = 5;
	public int Mode { get; private set; } = -1;
	public int Frame { get; private set; }
	public bool Changing;
	bool _pressed, _fast, _shortIntro;

	public void Start( int mode )
	{
		Mode = mode;
		Changing = false;
		_fast = false;
		if ( mode == Rare ) _pressed = false;
		_shortIntro = mode == Main && _pressed;
		Frame = mode switch
		{
			Rare => -3,
			Nintendo when _pressed => 180,
			Main when _pressed => 549,
			_ => 0
		};
	}

	public bool TryExit()
	{
		if ( Mode < 0 || !Changing ) return false;
		Mode = -1;
		Changing = false;
		return true;
	}

	public void Press()
	{
		if ( Changing || Mode < 0 ) return;
		switch ( Mode )
		{
			case Rare when Frame >= 0 && !_pressed:
				_pressed = true;
				if ( Frame < 60 ) Frame = 100;
				else Changing = true;
				break;
			case Nintendo when !_pressed:
				_fast = true;
				break;
			case Main:
				_pressed = true;
				// The script sees the requested restart of this mode as
				// a pending transition, just as it does for the next logo.
				if ( Frame < 549 ) Changing = true;
				break;
		}
	}

	public void Tick()
	{
		if ( Mode < 0 || Changing ) return;
		Frame += _fast ? 2 : 1;
		switch ( Mode )
		{
			case Rare: Changing = Frame > (_pressed ? 140 : 240); break;
			case Nintendo:
				if ( _fast && Frame > 140 ) _pressed = Changing = true;
				else Changing = Frame > 240;
				break;
			case Main:
				Changing = Frame > (_pressed ? 666 : WordStart + 11 + 8 * 10 + 59);
				break;
			default: Changing = true; break;
		}
	}

	// The first three frames are black. Timer phases begin on the tick
	// that ends the preceding phase. The darkening starts 100 ticks after
	// the morph reaches 80%, lasts 134 ticks and leads into a 20-tick pause.
	public const int MorphStart = 3 + 80 - 1;
	public const int DarkenStart = MorphStart + 199 + 99;
	public const int WordStart = DarkenStart + 133 + 19;
	public bool Combined => Frame >= MorphStart;
	public float Morph => Math.Clamp( Combined ? (Frame - MorphStart + 1) / 250f : (Frame - 1) / 80f, 0, 1 );
	public float Ambient => Math.Clamp( 1 - (Frame - DarkenStart + 1) * 0.0075f, 0, 1 );
	public int WordFrame => _shortIntro ? Frame - 549 + 6 : Frame - WordStart;
	public float Light => Math.Clamp( _shortIntro ? 0.19975f + (Frame - 549) * 0.017f : (WordFrame + 1) * 0.017f, 0, 1 );
	public int Step => WordFrame < 0 ? -1 : WordFrame < 11 ? 1 : Math.Min( 10, 2 + (WordFrame - 11) / 10 );
	public float Progress => Step switch
	{
		1 => (_shortIntro ? 0.63f + (Frame - 549) * 0.09f : (WordFrame + 1) * 0.09f),
		2 or 3 => (WordFrame - 11) % 10 * 0.1f,
		_ => 1
	};
}
