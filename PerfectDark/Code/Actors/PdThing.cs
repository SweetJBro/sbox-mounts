using PerfectDark.Formats;
namespace PerfectDark;

/// <summary>
/// What a level's scripts need to know about one of its placed objects: its place in the level's
/// list (scripts name objects through tags that lead there), its three sets of flags, whether it
/// has been destroyed, and whether someone has just used it.
/// </summary>
public sealed class PdThing : Component, Component.IPressable
{
	[Property] public int Index { get; set; }
	[Property] public int Kind { get; set; }
	[Property] public int Pad { get; set; } = -1;
	[Property] public uint ObjectFlags { get; set; }
	[Property] public uint ObjectFlags2 { get; set; }
	[Property] public uint ObjectFlags3 { get; set; }
	[Property] public float Health { get; set; } = 100;

	public bool Destroyed { get; set; }

	/// <summary>Set when someone presses "use" on it; cleared when a script asks.</summary>
	public bool Activated { get; set; }

	/// <summary>"Use" on a door is the door's to answer; on anything else it is noted for the scripts.</summary>
	public bool Press( Component.IPressable.Event e )
	{
		if ( GetComponent<PdDoorMover>() is { } door ) return door.Press( e );
		Activated = true;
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
	/// Keys and anything else the game lets the player pick up are taken by walking to them, as
	/// objTestForPickup does. Weapons are s&box pickups of their own; ammo crates and shields are
	/// left where they are, since the mount has no ammo or shield to give from them.
	/// </summary>
	protected override void OnUpdate()
	{
		if ( Collected || Destroyed || IsProxy ) return;
		if ( Kind is PdPickup.Weapon or PdPickup.AmmoCrate or PdPickup.MultiAmmoCrate or PdPickup.Shield ) return;
		if ( !PdPickup.Collectable( Kind, ObjectFlags ) ) return;

		var player = Scene.GetAllComponents<PlayerController>().FirstOrDefault();
		if ( !player.IsValid() ) return;
		var d = (WorldPosition - player.WorldPosition) / ModelBuilding.Inches;
		if ( !PdPickup.InReach( d.y, d.z, d.x ) ) return;

		var line = Scene.Trace.Ray( player.WorldPosition + Vector3.Up * 40, WorldPosition + Vector3.Up * 4 )
			.IgnoreGameObjectHierarchy( player.GameObject ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger" ).Run();
		if ( line.Hit && (ObjectFlags2 & PickupWithoutLine) == 0 ) return;

		Collected = true;
		GameObject.Enabled = false;
	}

	const uint PickupWithoutLine = 0x00001000;     // OBJFLAG2_PICKUPWITHOUTLOS
}
