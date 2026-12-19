using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>
/// Room lights as the level's scripts set them, and the guards who notice when theirs go down.
/// What is drawn does not change yet: the level is one model, without its rooms apart.
/// </summary>
sealed partial class PdDirector
{
	readonly System.Collections.Generic.Dictionary<int, PdRoomLight> _lights = new();

	const int CrashSite = 0x1c;     // STAGE_CRASHSITE, where the game never sends anyone to a dark-room script

	PdRoomLight Lights( int room )
	{
		if ( !_lights.TryGetValue( room, out var light ) ) _lights[room] = light = new PdRoomLight();
		return light;
	}

	int RoomOf( Vector3 place )
	{
		var p = place / ModelBuilding.Inches;
		return _rooms.RoomAt( p.y, p.z, p.x, 20 );     // back from s&box's axes to the game's
	}

	/// <summary>roomsTickLighting's light operations, then chraction's dark-room check for each living guard.</summary>
	void TickLights()
	{
		if ( _lights.Count == 0 ) return;
		foreach ( var light in _lights.Values ) light.Tick();
		if ( _rooms is null || _stage == CrashSite ) return;

		foreach ( var (number, guard) in _guards )
		{
			if ( !guard.IsValid() || guard.IsDead || !_machine.Actors.TryGetValue( number, out var actor ) || actor.DarkScript < 0 ) continue;
			if ( _lights.TryGetValue( RoomOf( guard.WorldPosition ), out var light ) && light.Dark ) _machine.Darkened( actor );
		}
	}
}
