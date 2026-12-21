using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	readonly Dictionary<int, int> _terminals = new();
	readonly Dictionary<int, (int Tool, PdThing Target)> _working = new();
	readonly HashSet<int> _partnerGear = new();

	HashSet<int> Kit( PdActor who ) => who is not null && who == _partner ? _partnerGear : _issued;
	BaseInventoryComponent _partnerInventory;
	BaseInventoryComponent Inventory( PdActor who ) => who is not null && who == _partner ? _partnerInventory : _inventory;
	static BaseAmmoResource AmmoPool( int kind ) => kind is >= 1 and <= 32 ?
		GameResource.Load<BaseAmmoResource>( $"mount://perfectdark/ammo/{kind}.ammo" ) : null;

	void PrepareLoadout( PdActor who, ref BaseInventoryComponent inventory )
	{
		if ( inventory.IsValid() || _intro is null ) return;
		inventory = Body( who )?.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants );
		if ( !inventory.IsValid() ) return;
		_equipped.RemoveWhere( entry => entry.Player == who.Number );
		foreach ( var weapon in _intro.Weapons.Concat( Kit( who ) ).Distinct().ToArray() ) Issue( weapon, who );
		foreach ( var (type, amount) in _intro.Reserves )
			if ( amount > 0 ) EnsureReserve( who, type, amount );
	}

	void EnsureReserve( PdActor who, int type, int minimum )
	{
		var inventory = Inventory( who );
		if ( !inventory.IsValid() || AmmoPool( type ) is not { } pool ) return;
		if ( inventory.GetAmmo( pool ) < minimum ) inventory.SetAmmo( pool, minimum );
		_equipped.Add( ((who ?? _player).Number, type) );
	}

	void ClearKit( PdActor who )
	{
		if ( who is null ) return;
		if ( who.ActiveDevice != -1 ) SwitchDevice( who, -1 );
		_working.Remove( who.Number );
		Kit( who ).Clear();
		foreach ( var item in _things.Values )
		{
			if ( !item.IsValid() || item.OwnerNumber != who.Number ) continue;
			item.Collected = false;
			item.OwnerNumber = -1;
		}
		var inventory = Inventory( who );
		if ( !inventory.IsValid() ) return;
		inventory.ForceHolster();
		// Include picked-up guns which did not come from the intro list.
		foreach ( var gun in inventory.Items.OfType<PdGun>().ToArray() )
		{
			inventory.Remove( gun );
			if ( gun.IsValid() ) gun.GameObject.Destroy();
		}
	}

	void DrawGun( PdActor who, int weapon )
	{
		if ( who is not { IsPlayer: true } || !Inventory( who ).IsValid() ) return;
		var inventory = Inventory( who );
		_working.Remove( who.Number );
		if ( who.ActiveDevice != -1 ) SwitchDevice( who, -1 );
		if ( weapon <= 1 ) { inventory.ForceHolster(); return; }
		// Cutscenes can select a pistol before the script grants it.
		if ( !inventory.Items.OfType<PdGun>().Any( gun => gun.GameNumber == weapon ) ) Issue( weapon, who );
		if ( inventory.Items.OfType<PdGun>().FirstOrDefault( gun => gun.GameNumber == weapon ) is { } drawn )
			inventory.Switch( drawn, true );
	}

	internal void UseEquipment( PdThing target, GameObject source )
	{
		if ( _machine is null || !target.GameObject.Active || target.Destroyed ) return;
		var who = PlayerBit( source ) == 2 ? _partner : _player;
		foreach ( var (tag, tool) in _terminals )
		{
			if ( Thing( tag ) != target || !Kit( who ).Contains( tool ) ) continue;
			_working[who.Number] = (tool, target);
			Say( tool switch { 54 => "Data uplink", 57 => "Door decoder", 58 => "Autosurgeon", 59 => "Explosives", 77 => "Suitcase", _ => "" } );
			break;
		}
		AttachDevice( target, who );
	}

	int UsingTool( PdActor who )
	{
		if ( !_working.TryGetValue( who.Number, out var use ) ) return -1;
		if ( Kit( who ).Contains( use.Tool ) && use.Target.IsValid() && use.Target.GameObject.Active && !use.Target.Destroyed
			&& Place( who, out var pos ) )
		{
			// The Defense shuttle is several times larger than the interaction
			// range. Stay connected near the hull where the player used it.
			var surface = use.Target.GetComponent<ModelRenderer>()?.Bounds.ClosestPoint( pos ) ?? use.Target.WorldPosition;
			if ( pos.Distance( surface ) < 110 ) return use.Tool;
		}
		_working.Remove( who.Number );
		return -1;
	}

	bool AddAmmo( BaseInventoryComponent inventory, int kind, int amount )
	{
		if ( !inventory.IsValid() || kind is < 1 or > 32 || amount <= 0 ) return false;
		var pool = GameResource.Load<BaseAmmoResource>( $"mount://perfectdark/ammo/{kind}.ammo" );
		if ( pool is null ) return false;
		int before = inventory.GetAmmo( pool );
		int after = System.Math.Min( before + amount, pool.MaxReserve );
		if ( before >= after ) return false;
		inventory.SetAmmo( pool, after );
		_equipped.Add( (inventory == _inventory ? _player.Number : _partner.Number, kind) );
		return true;
	}

	bool GrantShield( PdActor who, float amount )
	{
		// Sandbox exposes armour on the player. Other modes may have no armour
		// system, in which case leave the shield available.
		if ( !_health.TryGetValue( who.Number, out var state ) || !state.Pawn.IsValid() ) return false;
		var type = Game.TypeLibrary.GetType( state.Pawn.GetType() );
		var armour = type?.GetProperty( "Armour" );
		if ( armour?.GetValue( state.Pawn ) is not float before || !armour.CanWrite ) return false;
		float maximum = type.GetProperty( "MaxArmour" )?.GetValue( state.Pawn ) is float cap ? cap : 100;
		float after = System.Math.Clamp( amount, 0, 1 ) * maximum;
		if ( after <= before ) return false;
		armour.SetValue( state.Pawn, after );
		return true;
	}

	internal bool Disarm( PdGuard guard, PlayerController controller )
	{
		if ( _machine is null || guard.Actor is not { } actor ) return false;
		var who = controller == _partner?.Tag ? _partner : _player;
		var inventory = Inventory( who );
		if ( !inventory.IsValid() ) return false;
		int number = _mount.Loadout.FirstOrDefault( pair => pair.Value == guard.DropsGun ).Key;
		if ( number < 2 ) return false;
		Issue( number, who );
		if ( !inventory.Items.OfType<PdGun>().Any( g => g.GameNumber == number ) ) return false;
		// Disarming is a hit for the NPC's shot list, with no health loss.
		_machine.Shot( actor );
		Say( "Disarmed" );
		return true;
	}

	bool GiveWeapon( PdGuard guard, int modelNumber, int number, uint flags )
	{
		if ( !guard.IsValid() || guard.IsDead || !guard.Body.IsValid() || modelNumber < 0 || modelNumber >= _mount.ModelTable.Count ) return false;
		if ( !_mount.Weapons.TryGetValue( number, out var weapon ) || guard.Weapon is not PdGun gun ) return false;
		int file = _mount.ModelTable[modelNumber].File;
		if ( _mount.ModelPath( file ) is not { } path || Model.Load( path ) is not { IsError: false } model ) return false;
		SetGunModel( guard, number );
		guard.DropsGun = _mount.Loadout[number];
		guard.GunNumber = number;
		int sample = PdSoundMap.Resolve( _mount.Rom.DataSegment, weapon.Sound );
		GunPrefab.Configure( gun, _mount, weapon, model, sample >= 1
			? GameResource.Load<SoundEvent>( $"mount://{_mount.Ident}/sounds/sfx/{sample:0000}.vsnd/play.sound" ) : null );
		gun.PrimaryDelay = System.Math.Max( gun.PrimaryDelay, weapon.Automatic ? 0.12f : 0.45f );
		guard.Rearm();
		return true;
	}

	internal bool Collect( PdThing item, PlayerController controller )
	{
		if ( _machine is null ) return false;
		var who = _partner?.Tag == controller ? _partner : _player;
		var inventory = Inventory( who );
		if ( item.Kind == PdPickup.Shield ) return GrantShield( who, item.Shield );
		if ( item.Kind is PdPickup.AmmoCrate or PdPickup.MultiAmmoCrate )
		{
			bool gained = false;
			if ( item.Ammo is not null )
				foreach ( var (kind, amount) in item.Ammo ) gained |= AddAmmo( inventory, kind, amount );
			return gained;
		}
		if ( item.Kind != PdPickup.Weapon )
		{
			if ( item.WeaponNumber > 1 ) Issue( item.WeaponNumber, who );
			return true;
		}
		int number = item.WeaponNumber;
		uint disguise = PdEquipment.Disguise( number, Stage == "rescue" );
		if ( disguise != 0 )
		{
			// These single-use items equip on pickup. Their tagged pickups
			// remain collected after the disguise leaves the inventory.
			who.HiddenFlags |= disguise;
			Play( 0x42e, null );
			Say( number == 64 ? "Lab coat equipped" : "Disguise equipped" );
			return true;
		}
		if ( number is < 2 or >= 240 ) return item.MissionPickup;
		if ( _mount.Loadout.ContainsKey( number ) )
		{
			if ( !inventory.IsValid() ) return false;
			if ( inventory.Items.OfType<PdGun>().Any( g => g.GameNumber == number ) )
				return item.MissionPickup || _mount.Weapons.TryGetValue( number, out var gun ) && AddAmmo( inventory, gun.AmmoKind, gun.ClipSize );
		}
		Issue( number, who );
		return true;
	}
}
