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
	System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<PdLook>> _placedByRoom;
	readonly System.Collections.Generic.Dictionary<int, int> _shownBrightness = new();

	/// <summary>
	/// How bright a room is drawn against how it was built. The game's drawn brightness also takes
	/// in light from neighbouring rooms, which the mount does not read, so this goes by the room's
	/// own light level alone: dark with its lights off, otherwise as far up as its scripts set it.
	/// </summary>
	static float Brightness( PdRoomLight light ) => light.Off ? 0.08f : light.Fraction;

	/// <summary>The settled brightness, 0 to 255, that shades whatever stands at a place: full unless a script has changed its room's lights.</summary>
	internal int BrightnessAt( Vector3 place )
	{
		if ( _lights.Count == 0 || _rooms is null ) return LevelLoader.FullBrightness;
		return _lights.TryGetValue( RoomOf( place ), out var light )
			? (int)System.Math.Clamp( Brightness( light ) * LevelLoader.FullBrightness, 0, LevelLoader.FullBrightness )
			: LevelLoader.FullBrightness;
	}

	void DrawLights()
	{
		if ( _drawnRooms is null )
		{
			_drawnRooms = new();
			foreach ( var room in Scene.GetAllComponents<PdRoom>() ) _drawnRooms[room.Number] = room;
			_placedByRoom = new();
			foreach ( var look in Scene.GetAllComponents<PdLook>() )
			{
				if ( look.Room < 0 ) continue;
				if ( !_placedByRoom.TryGetValue( look.Room, out var list ) ) _placedByRoom[look.Room] = list = new();
				list.Add( look );
			}
		}
		foreach ( var (number, light) in _lights )
		{
			float brightness = Brightness( light );
			int settled = (int)System.Math.Clamp( brightness * LevelLoader.FullBrightness, 0, LevelLoader.FullBrightness );
			if ( _shownBrightness.TryGetValue( number, out int shown ) && shown == settled ) continue;
			_shownBrightness[number] = settled;
			if ( _drawnRooms.TryGetValue( number, out var room ) && room.IsValid() ) room.SetBrightness( brightness );
			if ( _placedByRoom.TryGetValue( number, out var placed ) )
				foreach ( var look in placed ) if ( look.IsValid() ) look.Relight( settled );
		}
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
