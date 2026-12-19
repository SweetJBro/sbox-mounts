using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>
/// Room lights as the level's scripts set them, and the guards who notice when theirs go down.
/// Each room is drawn on its own (PdRoom), and as its lights change it is drawn brighter or darker.
/// </summary>
sealed partial class PdDirector
{
	readonly System.Collections.Generic.Dictionary<int, PdRoomLight> _lights = new();
	System.Collections.Generic.Dictionary<int, PdRoom> _drawnRooms;

	/// <summary>
	/// How bright a room is drawn against how it was built. The game's drawn brightness also takes
	/// in light from neighbouring rooms, which the mount does not read, so this goes by the room's
	/// own light level alone: dark with its lights off, otherwise as far up as its scripts set it.
	/// </summary>
	static float Brightness( PdRoomLight light ) => light.Off ? 0.08f : light.Fraction;

	void DrawLights()
	{
		if ( _drawnRooms is null )
		{
			_drawnRooms = new();
			foreach ( var room in Scene.GetAllComponents<PdRoom>() ) _drawnRooms[room.Number] = room;
		}
		foreach ( var (number, light) in _lights )
			if ( _drawnRooms.TryGetValue( number, out var room ) && room.IsValid() ) room.SetBrightness( Brightness( light ) );
	}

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
		DrawLights();
		if ( _rooms is null || _stage == CrashSite ) return;

		foreach ( var (number, guard) in _guards )
		{
			if ( !guard.IsValid() || guard.IsDead || !_machine.Actors.TryGetValue( number, out var actor ) || actor.DarkScript < 0 ) continue;
			if ( _lights.TryGetValue( RoomOf( guard.WorldPosition ), out var light ) && light.Dark ) _machine.Darkened( actor );
		}
	}
}
