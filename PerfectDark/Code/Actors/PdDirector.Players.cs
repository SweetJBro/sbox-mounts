using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	PdActor _partner;
	readonly Dictionary<int, (Component Pawn, PropertyDescription Health)> _health = new();

	// The mount runs in other games, so the pawn may have its own damage component.
	// Bind a public health property once per spawn, when one is available.
	void BindPlayer( PdActor actor, PlayerController controller )
	{
		if ( actor.Tag != controller )
		{
			if ( actor == _player )
			{
				if ( Piloting ) EndFlight();
				_inventory = null;
			}
			else _partnerInventory = null;
			actor.ActiveDevice = -1;
			actor.Tag = controller;
			_health.Remove( actor.Number );
			if ( controller.IsValid() )
				foreach ( var component in controller.GameObject.Components.GetAll<Component>() )
				{
					if ( component is not Component.IDamageable ) continue;
					if ( Game.TypeLibrary.GetType( component.GetType() )?.GetProperty( "Health" ) is not { } health ) continue;
					_health[actor.Number] = (component, health);
					break;
				}
		}
		actor.Subdued = _health.TryGetValue( actor.Number, out var state ) && state.Pawn.IsValid()
			&& state.Health.GetValue( state.Pawn ) is float hp && hp <= 0;
		if ( !actor.Subdued && controller.IsValid() && !controller.IsProxy ) PushCompanion( controller );
	}

	void PushCompanion( PlayerController player )
	{
		var wish = player.WishVelocity.WithZ( 0 );
		if ( wish.Length < 1 ) return;
		var from = player.WorldPosition + Vector3.Up * 32;
		var touch = Scene.Trace.Ray( from, from + wish.Normal * (8 + wish.Length * Time.Delta) )
			.Radius( 12 ).IgnoreGameObjectHierarchy( player.GameObject ).WithoutTags( "trigger" ).Run();
		if ( touch.GameObject?.Components.GetInAncestorsOrSelf<PdGuard>() is not { Actor: { } ally } guard ) return;
		float step = ally.PushStep( wish.Length * Time.Delta );
		var away = (guard.WorldPosition - player.WorldPosition).WithZ( 0 );
		if ( step > 0 && Vector3.Dot( away, wish ) > 0 ) guard.PushAside( player.GameObject, away.Normal * step );
	}

	void SyncPlayers()
	{
		var primary = _player.Tag as PlayerController;
		if ( !primary.IsValid() || !primary.GameObject.Active )
			primary = Scene.GetAllComponents<PlayerController>().FirstOrDefault();
		BindPlayer( _player, primary );

		// Simulant matches and campaign co-op have different player references.
		if ( Stage.StartsWith( "mp_" ) ) return;
		var other = Scene.GetAllComponents<PlayerController>().FirstOrDefault( c => c != primary );
		if ( other.IsValid() )
		{
			_partner ??= _machine.AddPlayer( 5001 );
			BindPlayer( _partner, other );
		}
		else if ( _partner is not null )
		{
			_machine.Remove( _partner );
			_health.Remove( _partner.Number );
			_working.Remove( _partner.Number );
			_equipped.RemoveWhere( entry => entry.Player == _partner.Number );
			_partnerGear.Clear();
			_partnerInventory = null;
			_partner = null;
		}
	}

	internal int PlayerBit( GameObject user )
	{
		if ( user.IsValid() && _partner is not null && user.Components.GetInAncestorsOrSelf<PlayerController>() == _partner.Tag ) return 2;
		return 1;
	}

	int ActivationMask( PdActor self, int reference )
	{
		if ( reference == 0xf3 ) return 3;
		if ( _machine.Resolve( self, reference ) is not { IsPlayer: true } selected ) return 0;
		return selected == _partner ? 2 : 1;
	}
}
