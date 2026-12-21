using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>
/// Persistent room settings for configure_environment (01d6). Audio transitions
/// and faulty lights (operations 10–15) are immediate actions of the director.
/// </summary>
public sealed class PdRoomEnvironment
{
	readonly Dictionary<int, bool> _ambient = new();
	readonly sbyte[] _stage = new sbyte[5];
	readonly Dictionary<(int Room, int Field), byte> _room = new();
	bool _ambientDefault;

	public PdRoomFlash Flash { get; } = new();
	public bool Ambient( int room ) => room > 0 && _ambient.GetValueOrDefault( room, _ambientDefault );
	public int StageValue( int field ) => _stage[field];
	public int RoomValue( int room, int field ) => _room.GetValueOrDefault( (room, field) );

	public bool Set( int room, int field, int value )
	{
		switch ( field )
		{
			case >= 0 and < 5:
				// Five global sound parameters use signed eight-bit storage.
				_stage[field] = unchecked( (sbyte)value );
				break;
			case 5:
				_ambient[room] = value != 0;
				break;
			case 6:
				Flash.SetOutdoors( room, value != 0 );
				break;
			case 7: case 8:
				// Room fields 4e_04 and 4d. No retail mission reads them back.
				_room[(room, field)] = unchecked( (byte)value );
				break;
			case 9:
				_ambient.Clear();
				_ambientDefault = value != 0;
				break;
			default: return false;
		}
		return true;
	}
}
