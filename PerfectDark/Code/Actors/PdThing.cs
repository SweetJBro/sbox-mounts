using PerfectDark.Formats;
namespace PerfectDark;

/// <summary>
/// What a level's scripts need to know about one of its placed objects: its place in the level's
/// list (scripts name objects through tags that lead there), its three sets of flags, whether it
/// has been destroyed, and whether someone has just used it.
/// </summary>
public sealed class PdThing : Component, Component.IPressable, Component.IDamageable
{
	[Property] public int Index { get; set; }
	[Property] public int WeaponNumber { get; set; } = -1;
	[Property] public int PickupText { get; set; }
	[Property] public int Kind { get; set; }
	[Property] public float Shield { get; set; }
	[Property] public Dictionary<int, int> Ammo { get; set; }
	public int OwnerNumber { get; set; } = -1;
	[Property] public int Pad { get; set; } = -1;
	[Property] public uint ObjectFlags { get; set; }
	[Property] public uint ObjectFlags2 { get; set; }
	PdGuard _occupant;
	internal void Sit( PdGuard guard )
	{
		var offset = guard.WorldPosition - WorldPosition;
		if ( !PdPlacedObject.OccupiesSeat( offset.x, offset.y, offset.z ) ) return;
		_occupant = guard;
		UpdateCollider();
	}

	void UpdateCollider()
	{
		if ( Kind == 3 && Components.Get<ModelCollider>( FindMode.EverythingInSelf ) is { } solid )
			solid.Enabled = !_occupant.IsValid() && PdPlacedObject.SolidProp( Kind, ObjectFlags, ObjectFlags2 );
	}

	internal void SetFlags( uint flags )
	{
		bool changed = ((ObjectFlags ^ flags) & 0x100) != 0;
		ObjectFlags = flags;
		if ( changed ) UpdateCollider();
	}

	internal void SetFlags2( uint flags )
	{
		const uint invisible = 0x80000;
		bool changed = ((ObjectFlags2 ^ flags) & invisible) != 0;
		ObjectFlags2 = flags;
		if ( !changed ) return;
		UpdateCollider();
		if ( Components.Get<ModelRenderer>( FindMode.EverythingInSelf ) is { } model )
			model.Enabled = (flags & invisible) == 0;
	}

	[Property] public uint ObjectFlags3 { get; set; }
	[Property] public float Health { get; set; } = 100;

	[Property] public bool AwaitingPlacement { get; set; }
	public bool EnableWhenPlaced { get; set; }

	internal void Placed()
	{
		AwaitingPlacement = false;
		if ( EnableWhenPlaced && !Collected && !Destroyed ) GameObject.Enabled = true;
	}
	internal PdThing InspectionTarget { get; set; }
	public bool Inspected { get; internal set; }
	public bool MissionPickup { get; set; }

	public bool Destroyed { get; set; }
	[Property] public int ModelFile { get; set; } = -1;

	void Component.IDamageable.OnDamage( in DamageInfo damage )
	{
		if ( IsProxy || damage.Damage <= 0 || (ObjectFlags & 0x20000u) != 0 || (ObjectFlags2 & (damage.IsExplosion ? 0x200000u : 0x4000u)) != 0 || Destroyed || Collected ||
			Kind == PdPlacedObject.Door || GetComponent<PdLiftMover>() is not null ) return;
		Health = System.Math.Max( 0, Health - damage.Damage );
		if ( Health > 0 ) return;
		if ( PdDirector.Of( Scene ) is { } director ) director.BreakObject( this );
		else { Destroyed = true; GameObject.Enabled = false; }
	}

	/// <summary>Set when someone presses "use" on it; cleared when a script asks.</summary>
	int _activated;
	internal void Activate( GameObject user ) => _activated |= PdDirector.Of( Scene )?.PlayerBit( user ) ?? 1;
	internal bool TakeActivation( int mask )
	{
		if ( (_activated & mask) == 0 ) return false;
		_activated &= ~mask;
		return true;
	}

	/// <summary>"Use" on a door is the door's to answer; on anything else it is noted for the scripts.</summary>
	public bool Press( Component.IPressable.Event e )
	{
		if ( GetComponent<PdDoorMover>() is { } door ) return door.Press( e );
		if ( GetComponent<PdMovable>() is { } movable )
			movable.Grab( e.Source?.GameObject?.Components.GetInAncestorsOrSelf<PlayerController>(), false );
		Inspected = true;
		if ( InspectionTarget.IsValid() && InspectionTarget.GameObject.Active && !InspectionTarget.Destroyed )
			InspectionTarget.Inspected = true;
		PdDirector.Of( Scene )?.UseEquipment( this, e.Source?.GameObject );
		Activate( e.Source?.GameObject );
		return true;
	}

	public bool CanPress( Component.IPressable.Event e ) => !Destroyed;

	/// <summary>The number of the character carrying it, or -1. It is dropped where they die.</summary>
	[Property] public int HeldBy { get; set; } = -1;

	/// <summary>The locks it opens, for a key.</summary>
	[Property] public uint KeyFlags { get; set; }

	/// <summary>The locks opened by every key the player has picked up.</summary>
	public static uint HeldKeys( Scene scene )
	{
		uint held = 0;
		// Picked-up things are switched off, which GetAllComponents passes over: look through every object.
		foreach ( var go in scene.GetAllObjects( false ) )
			if ( go.Components.Get<PdThing>( FindMode.EverythingInSelf ) is { Collected: true, Kind: PdPickup.Key } key ) held |= key.KeyFlags;
		return held;
	}

	/// <summary>Picked up by the player: gone from the level and carried.</summary>
	public bool Collected { get; set; }

	/// <summary>
	/// The setup prop is the pickup. Do not hide it until the transfer succeeds.
	/// A solid obstruction still prevents collection through a wall.
	/// </summary>
	protected override void OnUpdate()
	{
		if ( _occupant is not null )
		{
			var d = _occupant.IsValid() ? _occupant.WorldPosition - WorldPosition : Vector3.Zero;
			if ( !_occupant.IsValid() || _occupant.IsDead || !_occupant.GameObject.Active ||
				!PdPlacedObject.OccupiesSeat( d.x, d.y, d.z ) )
			{
				_occupant = null;
				UpdateCollider();
			}
		}
		if ( Collected || Destroyed || IsProxy || HeldBy >= 0 || AwaitingPlacement ) return;
		if ( !MissionPickup && !PdPickup.Collectable( Kind, ObjectFlags ) ) return;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			// The original player prop tracks the eye, including when crouched.
			// Starting at the waist shoots through a shelf under a visible item.
			var eye = player.EyePosition;
			var d = (WorldPosition - eye) / ModelBuilding.Inches;
			if ( !PdPickup.InReach( d.y, d.z, d.x ) ) continue;
			bool Clear( Vector3 from, Vector3 to ) => !Scene.Trace.Ray( from, to )
				.IgnoreGameObjectHierarchy( player.GameObject ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger" ).Run().Hit;
			if ( (ObjectFlags2 & PickupWithoutLine) == 0 && !Clear( eye, WorldPosition ) )
			{
				// Some pivots sit inside the supporting geometry. Test the
				// exposed face too, without reaching through a wall or a door.
				if ( GetComponent<ModelRenderer>() is not { } renderer ) continue;
				var box = renderer.Bounds;
				var face = box.ClosestPoint( eye ).WithZ( box.Maxs.z );
				if ( !Clear( eye, face ) && !Clear( eye, box.Center.WithZ( box.Maxs.z ) ) ) continue;
			}

			var director = PdDirector.Of( Scene );
			if ( director is not null && !director.Collect( this, player ) ) continue;
			if ( director is null && Kind is PdPickup.Weapon or PdPickup.AmmoCrate or PdPickup.MultiAmmoCrate or PdPickup.Shield ) continue;
			OwnerNumber = director?.PlayerBit( player.GameObject ) == 2 ? 5001 : 5000;
			Collected = true;
			if ( PickupText > 0 ) director?.Tell( PickupText );
			GameObject.Enabled = false;
			return;
		}
	}

	const uint PickupWithoutLine = 0x00001000;     // OBJFLAG2_PICKUPWITHOUTLOS
}
