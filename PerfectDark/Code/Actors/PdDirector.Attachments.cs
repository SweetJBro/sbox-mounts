using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	// Keep the actual struck object, since the tag table can be shuffled
	// while a device is in flight. Only landed, active props answer 005e/005f.
	readonly List<(int Weapon, GameObject Model, PdThing Parent, GameObject Owner, float Start)> _landed = new();
	static readonly int[] Throwable = { 32, 33, 34, 53, 61, 62, 63 };
	internal bool Throwing => PdEquipment.Attachment( _device ).Ammo > 0;

	bool Landed( int weapon, int? index = null ) => _landed.Any( item =>
		item.Weapon == weapon && item.Model.IsValid() && item.Model.Active &&
		(index is null || item.Parent.IsValid() && item.Parent.Index == index && !item.Parent.Destroyed) );

	int Remaining( PdActor who, int weapon )
	{
		var pool = AmmoPool( PdEquipment.Attachment( weapon ).Ammo );
		var inventory = Inventory( who );
		return pool is not null && inventory.IsValid() ? inventory.GetAmmo( pool ) : 0;
	}

	bool Available( PdActor who, int weapon )
	{
		if ( weapon == 34 && who == _player && (Landed( 34 ) || _shots.Any( shot => shot.Attachment == 34 )) ) return true;
		if ( !Throwable.Contains( weapon ) || Remaining( who, weapon ) < 1 ) return false;
		return Kit( who ).Contains( weapon ) || _attachments.Any( entry => entry.Weapon == weapon );
	}

	int NextTool()
	{
		int next = PdEquipment.NextDevice( _issued, _device );
		foreach ( int number in Throwable )
			if ( number > _device && (next < 0 || number < next) && Available( _player, number ) ) next = number;
		return next;
	}

	GameObject Charge( int weapon, PdActor who, Vector3 position )
	{
		if ( !Available( who, weapon ) || Remaining( who, weapon ) < 1 ) return null;
		var (ammo, index) = PdEquipment.Attachment( weapon );
		Inventory( who ).TakeAmmo( AmmoPool( ammo ), 1 );
		_equipped.Add( (who.Number, ammo) );
		var go = new GameObject( true, DeviceName( weapon ) ) { WorldPosition = position };
		if ( index < _mount.ModelTable.Count && _mount.ModelPath( _mount.ModelTable[index].File ) is { } path
			&& Model.Load( path ) is { IsError: false } model )
			go.AddComponent<ModelRenderer>().Model = model;
		return go;
	}

	void Land( int weapon, GameObject model, PdThing parent, Vector3 point, Vector3 normal, GameObject owner, float start )
	{
		if ( parent.IsValid() && parent.GameObject.Active ) model.Parent = parent.GameObject;
		model.WorldPosition = point + normal * 0.5f;
		model.WorldRotation = Rotation.LookAt( normal, System.Math.Abs( normal.z ) > 0.95f ? Vector3.Forward : Vector3.Up );
		_landed.Add( (weapon, model, parent, owner, start) );
		Say( parent.IsValid() ? "Device attached" : "Device landed" );
	}

	internal void AttachDevice( PdThing target, PdActor who )
	{
		if ( _machine is null || !target.GameObject.Active || target.Destroyed || who.Tag is not PlayerController pc ) return;
		foreach ( var (weapon, tag) in _attachments )
		{
			if ( Thing( tag ) != target || Landed( weapon, target.Index ) ) continue;
			var eye = pc.EyePosition;
			var aim = target.GetComponent<ModelRenderer>()?.Bounds.Center ?? target.WorldPosition;
			var trace = Scene.Trace.Ray( eye, aim ).IgnoreGameObjectHierarchy( pc.GameObject ).WithoutTags( "trigger" ).Run();
			bool onTarget = trace.GameObject?.Components.GetInAncestorsOrSelf<PdThing>() == target;
			var point = onTarget ? trace.EndPosition : aim;
			if ( Charge( weapon, who, point ) is not { } charge ) continue;
			Land( weapon, charge, target, point, onTarget ? trace.Normal : (eye - aim).Normal, pc.GameObject, _machine.StageSeconds );
			return;
		}
	}

	/// <summary>Primary throws the selected device. Secondary triggers the active remote mines.</summary>
	public bool UseDevice( bool secondary )
	{
		if ( !Throwing || _controlLocked || MissionEnded || IsProxy || _player?.Tag is not PlayerController pc || !pc.IsValid() ) return false;
		if ( secondary )
		{
			if ( _device != 34 ) return false;
			TickCharges( pc.GameObject );
			if ( Remaining( _player, _device ) == 0 ) SelectDevice( -1 );
			return true;
		}
		var start = pc.EyePosition;
		var aim = pc.EyeAngles.ToRotation().Forward;
		if ( Charge( _device, _player, start ) is not { } charge ) return false;
		_shots.Add( new Projectile { Owner = pc.GameObject, Model = charge, Attachment = _device,
			Velocity = aim * 640 + Vector3.Up * 45, Remaining = 300, Released = _machine.StageSeconds } );
		if ( _device != 34 && Remaining( _player, _device ) == 0 ) SelectDevice( -1 );
		return true;
	}

	bool Fuse( int weapon, float start, Vector3 point, bool remote )
	{
		int ticks = (int)System.MathF.Round( (_machine.StageSeconds - start) * 60 );
		return PdEquipment.Detonate( weapon, ticks, weapon == 33 && ticks >= 240 && Proximity( point ), remote );
	}

	void TickCharges( GameObject trigger = null )
	{
		for ( int i = _landed.Count - 1; i >= 0; i-- )
		{
			var item = _landed[i];
			if ( !item.Model.IsValid() ) { _landed.RemoveAt( i ); continue; }
			var pos = item.Model.WorldPosition;
			if ( !Fuse( item.Weapon, item.Start, pos, trigger is not null && trigger == item.Owner ) ) continue;
			_landed.RemoveAt( i );
			item.Model.Destroy();
			Blast( pos, item.Owner, 220 );
		}
		if ( trigger is null ) return;
		for ( int i = _shots.Count - 1; i >= 0; i-- )
		{
			var shot = _shots[i];
			if ( shot.Owner != trigger || shot.Attachment != 34 || !shot.Model.IsValid() ) continue;
			_shots.RemoveAt( i );
			var pos = shot.Model.WorldPosition;
			shot.Model.Destroy();
			Blast( pos, trigger, 220 );
		}
	}
}
