using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	PdRoomView _view;
	readonly HashSet<int> _issued = new();
	readonly HashSet<(int Weapon, int Tag)> _attachments = new();
	int _device => _player?.ActiveDevice ?? -1;

	void Issue( int weapon, PdActor who = null )
	{
		if ( weapon < 2 || weapon == 255 ) return;
		Kit( who ).Add( weapon );
		if ( PdEquipment.Attachment( weapon ) is { Ammo: > 0 } charge ) EnsureReserve( who, charge.Ammo, 1 );
		var inventory = Inventory( who );
		if ( !inventory.IsValid() || !_mount.Loadout.TryGetValue( weapon, out var path ) ) return;
		if ( !inventory.Items.OfType<PdGun>().Any( g => g.GameNumber == weapon ) )
			if ( inventory.Pickup( path, -1 ) is { } equipped && inventory.ActiveItem is null ) inventory.Switch( equipped, true );
	}

	void Withdraw( int weapon )
	{
		_issued.Remove( weapon );
		if ( _working.TryGetValue( _player.Number, out var job ) && job.Tool == weapon ) _working.Remove( _player.Number );
		if ( _device == weapon ) SelectDevice( -1 );
		if ( !_inventory.IsValid() ) return;
		foreach ( var gun in _inventory.Items.OfType<PdGun>().Where( g => g.GameNumber == weapon ).ToArray() )
		{
			_inventory.Remove( gun );
			if ( gun.IsValid() ) gun.GameObject.Destroy();
		}
	}

	PdOutcome? MissionCommand( PdActor self, int op, int[] a )
	{
		var m = _machine;
		var me = Guard( self );
		switch ( op )
		{
			case 0x0185: _botsRequested = Stage.StartsWith( "mp_" ); break;
			case 0x005E: return If( Landed( a[0] ) );
			case 0x005F: return If( _tags.TryGetValue( a[1], out var id ) && Landed( a[0], id ) );
			case 0x01DC: Withdraw( a[0] ); break;
			case 0x01AE:
				// Air Base clears the inventory of both agents, irrespective of cmd[2].
				ClearKit( _player );
				ClearKit( _partner );
				break;
			case 0x00EC: case 0x00ED:
				DrawGun( m.Resolve( self, a[0] ), (sbyte)a[1] );
				break;
			case 0x01D0:
				if ( _view?.Portals is { } portals && a[0] >= 0 && a[0] < portals.Count ) portals[a[0]].ScriptFlags |= a[1];
				break;
			case 0x01D4:
				if ( _view.IsValid() ) _view.RoomFlags[a[0]] = _view.RoomFlags.GetValueOrDefault( a[0] ) | a[1];
				break;
			case 0x01A1:
				if ( Place( m.Resolve( self, PdMachine.TargetPerson ), out var at ) ) self.SearchRoom = RoomOf( at );
				break;
			case 0x0145: case 0x0146:
				foreach ( var actor in m.Actors.Values )
					if ( Guard( actor ) is { } member )
					{
						if ( op == 0x0145 ) member.Team = actor.Team;
						else member.Squadron = actor.Squadron;
					}
				break;
			case 0x0068:
				if ( m.Resolve( self, a[0] ) is { } owner ) DropItems( owner );
				break;
			case 0x01B7:
				if ( m.Resolve( self, a[0] ) is { } who && !Dead( who ) )
				{
					int sound = who.SetCloak( a[1] != 0, a[2] != 0 );
					if ( sound > 0 && Place( who, out var atCloak ) ) PdSfx.Play( sound, atCloak );
					if ( Guard( who )?.Body is { } body && body.IsValid() )
					{
						// Keep the whole silhouette together. The head and the
						// carried weapon are separate cartridge models.
						Opacity( body.Renderer, who.Cloaked ? 0.15f : 1 );
						Opacity( body.Head, who.Cloaked ? 0.15f : 1 );
						Opacity( body.Gun, who.Cloaked ? 0.15f : 1 );
					}
				}
				break;
			case 0x01C5: Sidestep( self, 80, false ); break;
			case 0x0136:
				Retreat( self, a[0], a[1] );
				break;
			case 0x01DD: return If( _songs is null || (_songs.Main == _playingMain && _songs.Under == _playingUnder) );
			default: return null;
		}
		return PdOutcome.Done;
	}
}
