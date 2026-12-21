using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	[ConVar( "perfectdark.simulants", Help = "Number of computer opponents on Perfect Dark multiplayer maps (0 to 8)." )]
	public static int Simulants { get; set; }

	sealed class BotSlot
	{
		public PdActor Actor;
		public float RespawnAt;
	}

	readonly List<BotSlot> _slots = new();
	bool _botsRequested;
	float _botUpdate;

	void RemoveSimulant( BotSlot slot )
	{
		if ( slot.Actor is not { } bot ) return;
		if ( Guard( bot ) is { } guard ) guard.GameObject.Destroy();
		_guards.Remove( bot.Number );
		_machine.Remove( bot );
		slot.Actor = null;
	}

	void UpdateSimulants()
	{
		if ( !_botsRequested || _machine.StageSeconds < _botUpdate ) return;
		float now = _machine.StageSeconds;
		_botUpdate = now + 0.25f;
		int count = System.Math.Clamp( Simulants, 0, 8 );
		while ( _slots.Count > count )
		{
			RemoveSimulant( _slots[^1] );
			_slots.RemoveAt( _slots.Count - 1 );
		}
		if ( count == 0 ) return;
		while ( _slots.Count < count ) _slots.Add( new BotSlot() );

		var players = Scene.GetAllComponents<PlayerController>().Where( p => p.GameObject.Active ).ToArray();
		if ( players.Length == 0 ) return;
		foreach ( var slot in _slots )
		{
			if ( slot.Actor is not null && Dead( slot.Actor ) )
			{
				if ( slot.RespawnAt <= 0 ) slot.RespawnAt = now + 3;
				if ( slot.RespawnAt > now ) continue;
				RemoveSimulant( slot );
			}
			if ( slot.Actor is null && !SpawnSimulant( slot, players ) ) continue;
			if ( Guard( slot.Actor ) is not { } guard ) continue;
			var nearest = players.MinBy( p => p.WorldPosition.Distance( guard.WorldPosition ) );
			slot.Actor.Target = _player.Number;
			guard.Fight( nearest.GameObject );
		}
	}

	bool SpawnSimulant( BotSlot slot, PlayerController[] players )
	{
		// Prefer the intro start farthest from everyone currently playing.
		SpawnPoint start = null;
		float best = 40;
		foreach ( var candidate in Scene.GetAllComponents<SpawnPoint>() )
		{
			var at = candidate.WorldPosition;
			float score = players.Min( p => p.WorldPosition.Distance( at ) );
			foreach ( var bot in _slots )
				if ( Guard( bot.Actor ) is { IsDead: false } active )
					score = System.Math.Min( score, active.WorldPosition.Distance( at ) );
			if ( score <= best ) continue;
			start = candidate;
			best = score;
		}
		if ( !start.IsValid() ) return false;

		int body = _mount.Rom.FindFile( "CddshockZ" );
		if ( body < 1 ) return false;
		int previous = _player.PersonPreset;
		if ( !SpawnFiles( _player, body, 0, start.WorldPosition, 0x28 ) ) return false;
		var actor = _machine.Actors[_player.PersonPreset];
		_player.PersonPreset = previous;
		slot.Actor = actor;
		slot.RespawnAt = 0;
		actor.Respawning = true;
		var guard = Guard( actor );
		actor.Team = guard.Team = 2;
		guard.WorldRotation = start.WorldRotation;
		SetGunModel( guard, 2 );
		return true;
	}

	void SetGunModel( PdGuard guard, int number )
	{
		if ( !guard.IsValid() || !guard.Body.IsValid() ) return;
		var held = guard.Body.Gun;
		if ( number <= 1 || number == 255 )
		{
			if ( held.IsValid() ) held.Enabled = false;
			return;
		}
		if ( !_mount.CarriedModels.TryGetValue( number, out var path ) || Model.Load( path ) is not { IsError: false } model ) return;
		if ( !held.IsValid() )
		{
			held = new GameObject( guard.GameObject, true, "Gun" ).AddComponent<ModelRenderer>();
			guard.Body.Gun = held;
		}
		held.Model = model;
		held.Enabled = true;
	}
}
