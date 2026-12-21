using System;

namespace PerfectDark.Formats;

/// <summary>
/// What the level's scripts have done to one room's lights (roomSetLightOp, roomSetLightsOn and
/// the light operations in roomsTickLighting), followed as the game follows them, including its
/// quirks. Timers are in 240ths of a second and run down by 4 a tick.
/// </summary>
public sealed class PdRoomLight
{
	public const int None = 0, Set = 1, SetRandom = 2, Transition = 3, SineLoop = 4, Highlight = 5, TurnOn = 6, TurnOff = 7;

	public int Operation { get; private set; }
	public float Fraction { get; private set; } = 1;
	public bool Off { get; private set; }

	float _to, _from, _duration, _timer;

	/// <summary>
	/// Dark enough for a guard's dark-room script: the game's test is the room's own settled
	/// brightness under 25 of 255. The mount has no room brightness, so a room counts as dark
	/// with its lights off or turned below a tenth.
	/// </summary>
	public bool Dark => Off || Fraction * 255 < 25;

	/// <summary>Faulty rooms retain base lighting. The campaign uses 110%, disabling every lamp.</summary>
	public void Fault( int chance )
	{
		Operation = None;
		float failed = Math.Clamp( chance / 100f, 0, 1 );
		Fraction = 1 - (1 - 50f / 255f) * failed;
	}

	public void Start( int operation, int to, int from, int duration60 )
	{
		switch ( operation )
		{
			case TurnOff: Off = true; return;
			case TurnOn: Off = false; return;
		}

		Operation = operation;
		switch ( operation )
		{
			case Set: _to = to * 0.01f; break;
			case SetRandom: (_to, _from, _duration, _timer) = (to, from * 0.01f, duration60 * 4f, duration60); break;
			case Transition: (_to, _from, _duration, _timer) = (to * 0.01f, from * 0.01f, duration60 * 4f, duration60); break;
			case SineLoop: (_to, _from, _duration, _timer) = (to * 0.01f, from * 0.01f, duration60 * 4f, 0); break;
		}
	}

	public void Tick( Func<float> random = null )
	{
		_timer -= 4;
		switch ( Operation )
		{
			case Set:
				Fraction = Math.Max( 0, _to );
				Operation = None;
				break;
			case SetRandom:
				if ( _timer < 0 )
				{
					Fraction = (random ?? Random.Shared.NextSingle)() * 100 < _to ? 1 : Math.Max( 0, _from );
					_timer = _duration;
				}
				break;
			case Transition:
				if ( _timer > 0 ) Fraction = Math.Max( 0, _from + _timer / _duration * (_to - _from) );
				else Operation = None;
				break;
			case SineLoop:
				if ( _duration <= 0 ) break;
				int timer = (int)Math.Abs( _timer );
				float angle = timer % (int)_duration * (MathF.PI * 2) / _duration;
				Fraction = Math.Max( 0, _to + (MathF.Cos( angle ) + 1) * ((_to + _from) * 0.5f) );
				break;
		}
	}
}
