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

	/// <summary>Muzzle flashes lighting rooms for a moment (lightsTick and roomFlashLighting).</summary>
	PdRoomFlash _flash => _environment.Flash;
	readonly System.Collections.Generic.HashSet<int> _flashShown = new();
	const int GunFlash = 64, GunFlashLimit = 80, QuarterTicks = 4;

	/// <summary>Each tick: the player's gun flash lights their room and those its light reaches; every flash fades.</summary>
	void TickFlash()
	{
		_flash.Tick( QuarterTicks );
		if ( _rooms is null || _spill is null ) return;
		bool firing = false;
		foreach ( var gun in Scene.GetAllComponents<PdGunModel>() ) if ( gun.FlashShowing ) { firing = true; break; }
		if ( firing && _drawnRooms is not null && Scene.GetAllComponents<PlayerController>() is var players )
		{
			foreach ( var player in players )
			{
				var p = (player.WorldPosition + Vector3.Up * 40) / ModelBuilding.Inches;
				var at = _rooms.RoomsAt( p.y, p.z, p.x, _rooms.Portals, PdShaded.Floor );
				if ( at.Count > 0 ) _flash.Flash( at[0], GunFlash, GunFlashLimit, _drawnRooms.Keys, _spill.Weight );
				break;
			}
		}

		// Show what changed: rooms lit now, and rooms whose flash has just gone.
		var now = new System.Collections.Generic.HashSet<int>( _flash.Rooms );
		foreach ( int room in now ) SetFlash( room, _flash.At( room ) );
		foreach ( int room in _flashShown ) if ( !now.Contains( room ) ) SetFlash( room, 0 );
		_flashShown.Clear();
		_flashShown.UnionWith( now );
	}

	void SetFlash( int room, int value )
	{
		if ( _drawnRooms is not null && _drawnRooms.TryGetValue( room, out var drawn ) && drawn.IsValid() && drawn.GetComponent<ModelRenderer>() is { } r )
			r.Attributes.Set( "PdFlash", value / 255f );
	}

	/// <summary>A room's own light level: dark with its lights off, otherwise as far up as its scripts set it.</summary>
	static float Brightness( PdRoomLight light ) => light.Off ? 0.08f : light.Fraction;

	/// <summary>How much of each room's light reaches its neighbours, worked out from the portals as the level starts.</summary>
	PdRoomSpill _spill;
	readonly System.Collections.Generic.HashSet<int> _litRooms = new();

	/// <summary>A room's own settled brightness, 0 to 255.</summary>
	int Local( int room ) => _lights.TryGetValue( room, out var light )
		? (int)System.Math.Clamp( Brightness( light ) * LevelLoader.FullBrightness, 0, LevelLoader.FullBrightness )
		: LevelLoader.FullBrightness;

	/// <summary>What a room is drawn at: its own light and its neighbours', through the portals between them.</summary>
	int Regional( int room ) => _spill is null ? Local( room ) : _spill.Regional( room, Local );

	/// <summary>The settled brightness, 0 to 255, that shades whatever stands at a place: full unless a script has changed its room's lights.</summary>
	internal int BrightnessAt( Vector3 place )
	{
		if ( _lights.Count == 0 || _rooms is null ) return LevelLoader.FullBrightness;
		int room = RoomOf( place );
		return room < 0 ? LevelLoader.FullBrightness : Regional( room );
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
		if ( _spill is null && _rooms is not null && _rooms.Portals.Count > 0 )
		{
			_spill = PdRoomSpill.Build( _rooms.RoomCount + 1, _rooms.RoomBoxes, _rooms.RoomLights, _rooms.Portals );
			// Every room a scripted light can reach, its own and its neighbours'.
			foreach ( int lit in _lights.Keys ) _litRooms.Add( lit );
			for ( int r = 1; r <= _rooms.RoomCount; r++ )
				foreach ( int lit in _lights.Keys ) if ( _spill.Weight( r, lit ) > 0 ) _litRooms.Add( r );
		}
		if ( _spill is null ) foreach ( int lit in _lights.Keys ) _litRooms.Add( lit );

		foreach ( int number in _litRooms )
		{
			// As in roomsTickLighting, settle the visible and standby rooms.
			// Script queries still read the current light anywhere on the map.
			if ( _view.IsValid() && !_view.PrepareLighting( number ) ) continue;
			int settled = Regional( number );
			if ( _shownBrightness.TryGetValue( number, out int shown ) && shown == settled ) continue;
			_shownBrightness[number] = settled;
			float brightness = settled / (float)LevelLoader.FullBrightness;
			if ( _drawnRooms.TryGetValue( number, out var room ) && room.IsValid() ) room.SetBrightness( brightness );
			if ( _placedByRoom.TryGetValue( number, out var placed ) )
				foreach ( var look in placed ) if ( look.IsValid() ) look.Relight( settled );
		}
	}

	const int CrashSite = 0x1c;     // STAGE_CRASHSITE, where the game never sends anyone to a dark-room script

	PdRoomLight Lights( int room )
	{
		if ( !_lights.TryGetValue( room, out var light ) )
		{
			_lights[room] = light = new PdRoomLight();
			_litRooms.Add( room );
			// Scripts can introduce new lights after the transfer table is ready.
			if ( _spill is not null && _rooms is not null )
				for ( int r = 1; r <= _rooms.RoomCount; r++ )
					if ( _spill.Weight( r, room ) > 0 ) _litRooms.Add( r );
		}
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
		if ( _drawnRooms is null || _spill is null ) DrawLights();
		TickFlash();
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
