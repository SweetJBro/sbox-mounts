using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>
/// Brief light in a room, as from a gun's muzzle flash, which the game adds over the room's own
/// light and lets fade. A flash in one room reaches each room that room's light reaches
/// (PdRoomSpill), by as much as that light does, up to a limit, and then drains by two for each
/// 240th of a second.
/// </summary>
public sealed class PdRoomFlash
{
	readonly Dictionary<int, int> _flash = new();
	readonly HashSet<int> _outdoors = new();

	public void SetOutdoors( int room, bool outdoors )
	{
		if ( outdoors ) _outdoors.Add( room );
		else _outdoors.Remove( room );
	}

	public int At( int room ) => _flash.TryGetValue( room, out int f ) ? f : 0;

	/// <summary>Lightning affects each unsheltered room directly.</summary>
	public void Strike( int room, int brightness ) => _flash[room] = Math.Max( At( room ), brightness );

	public bool Any => _flash.Count > 0;

	public IEnumerable<int> Rooms => _flash.Keys;

	/// <param name="start">How much a room fully reached gains at once.</param>
	/// <param name="limit">The most this flash takes a room to.</param>
	/// <param name="rooms">The rooms to consider.</param>
	/// <param name="reach">How much of the second room's light reaches the first, 0-255.</param>
	public void Flash( int room, int start, int limit, IEnumerable<int> rooms, Func<int, int, int> reach )
	{
		if ( _outdoors.Contains( room ) ) return;
		foreach ( int other in rooms )
		{
			int value = reach( other, room );
			if ( value <= 0 ) continue;
			float increment = Math.Min( value / 255f * start * 5, start );
			int now = At( other );
			if ( now >= limit ) continue;
			_flash[other] = Math.Min( (int)(now + increment), limit );
		}
	}

	/// <summary>Fades every flash for this many 240ths of a second.</summary>
	public void Tick( int quarterTicks )
	{
		if ( _flash.Count == 0 ) return;
		foreach ( int room in new List<int>( _flash.Keys ) )
		{
			int left = _flash[room] - quarterTicks * 2;
			if ( left <= 0 ) _flash.Remove( room ); else _flash[room] = left;
		}
	}

	/// <summary>
	/// A vertex colour as the game lights it: capped at the room's brightness with its hue kept,
	/// then the flash added to each channel, the brightest going no further than 285, each at most 255.
	/// </summary>
	public static (int R, int G, int B) Lit( (int R, int G, int B) colour, int brightness, int flash )
	{
		int most = Math.Max( colour.R, Math.Max( colour.G, colour.B ) );
		float mult = most > brightness ? brightness / (float)most : 1;
		int r = (int)(colour.R * mult), g = (int)(colour.G * mult), b = (int)(colour.B * mult);
		most = (int)(most * mult);
		if ( flash + most > 285 ) flash = 285 - most;
		return (Math.Min( r + flash, 255 ), Math.Min( g + flash, 255 ), Math.Min( b + flash, 255 ));
	}
}
