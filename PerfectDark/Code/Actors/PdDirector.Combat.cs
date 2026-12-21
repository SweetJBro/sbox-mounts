using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	bool AttackOrder( PdMachine m, PdActor self, PdGuard guard, int op, int[] a )
	{
		if ( guard is null || guard.IsDead ) return false;
		var order = PdAttackOrder.Read( op, a[0], a[1] );
		Vector3 point;
		GameObject target = null;
		switch ( order.Aim )
		{
			case PdAim.Pad:
				if ( !Pad( self, order.Id, out point ) ) return false;
				break;
			case PdAim.Direction:
				point = guard.WorldPosition + Rotation.FromYaw( order.Id * (360f / 65536) ).Forward * 200;
				break;
			case PdAim.Forward:
				point = guard.WorldPosition + guard.WorldRotation.Forward * 200;
				break;
			default:
				int entity = order.Aim == PdAim.Player ? PdMachine.Player :
					order.Aim == PdAim.Character ? order.Id : PdMachine.TargetPerson;
				target = Body( m.Resolve( self, entity ) );
				if ( !target.IsValid() || !target.Active ) return false;
				point = target.WorldPosition;
				break;
		}
		if ( order.Turn && (point - guard.WorldPosition).WithZ( 0 ) is { Length: > 0.01f } direction )
			guard.WorldRotation = Rotation.LookAt( direction.Normal );
		if ( op == 0x0018 ) return true;

		// A threat keeps the attack action active without handing the target to
		// s&box combat. try_modify_attack releases the shot later in the script.
		guard.Halt();
		guard.Attack( target, a[0] );
		if ( order.Fires && target is null && !guard.Disarmed && guard.Weapon is PdGun gun && gun.CanPrimaryAttack() )
			gun.PrimaryAttack();
		return true;
	}

	sealed class Projectile
	{
		public GameObject Owner, Model;
		public Vector3 Velocity;
		public int Remaining, Attachment, Deploy;
		public float Released;
		public PdThing LandedGun;
		public bool Rocket, Stuck;
		public PdProjectile Function;
		public float Damage;
		public Vector3 Acceleration;
		public GameObject Seeking;
	}

	readonly List<Projectile> _shots = new();
	readonly List<(Vector3 At, float Until)> _blasts = new();
	readonly Dictionary<PdActor, Vector3> _flightFrom = new();

	internal void ShellImpact( Vector3 at, GameObject owner ) => Blast( at, owner, 100 );

	internal bool LaunchRound( int number, bool alternate, GameObject source, Ray aim )
	{
		if ( IsProxy || !source.IsValid() || !_mount.Weapons.TryGetValue( number, out var gun ) ) return false;
		var f = alternate ? gun.SecondProjectileInfo : gun.Projectile;
		if ( f is null ) return false;
		var go = new GameObject( true, f.Bolt ? "Bolt" : f.Rocket ? "Rocket" : "Grenade round" )
		{
			WorldPosition = aim.Position,
			WorldRotation = Rotation.LookAt( aim.Forward )
		};
		if ( f.Model < _mount.ModelTable.Count && _mount.ModelPath( _mount.ModelTable[f.Model].File ) is { } path && Model.Load( path ) is { IsError: false } model )
		{
			go.AddComponent<ModelRenderer>().Model = model;
			if ( f.Scale is > 0 and < 10 ) go.WorldScale = Vector3.One * f.Scale;
		}
		var owner = source.Components.GetInAncestorsOrSelf<PlayerController>()?.GameObject ?? source;
		var shot = new Projectile
		{
			Owner = owner, Model = go, Function = f, Rocket = f.Rocket,
			Damage = (alternate ? gun.SecondDamage : gun.Damage) * 10,
			Remaining = f.Ticks > 0 ? f.Ticks : 600,
			Velocity = aim.Forward * Units( f.Travel * 100 ) + Vector3.Up * (f.Bolt || f.Rocket ? 0 : 35),
			Acceleration = aim.Forward * Units( f.Speed * 100 )
		};
		if ( (f.Flags & 0x40000000) != 0 )
		{
			var target = Scene.Trace.Ray( aim, 8192 ).IgnoreGameObjectHierarchy( owner ).WithoutTags( "trigger" ).Run().GameObject;
			if ( target.IsValid() && target.Components.GetInAncestorsOrSelf<PdGuard>() is { } guard ) shot.Seeking = guard.GameObject;
		}
		_shots.Add( shot );
		return true;
	}

	// Laptop Gun and Dragon are the two thrown second functions that
	// consume the gun itself. Keep its world model and the actual owner.
	internal void DeployGun( PdGun held, PlayerController pc, Ray aim )
	{
		if ( IsProxy || _machine is null || !held.IsValid() || !pc.IsValid() ) return;
		var who = _partner?.Tag == pc ? _partner : _player;
		var inventory = Inventory( who );
		int number = held.GameNumber;
		if ( !inventory.IsValid() || !inventory.Items.Contains( held ) || !_mount.Weapons.TryGetValue( number, out var gun ) ) return;
		if ( gun.Second != PdWeapon.SecondDeploy || gun.DeployModel < 0 || gun.DeployModel >= _mount.ModelTable.Count ||
			_mount.ModelPath( _mount.ModelTable[gun.DeployModel].File ) is not { } path || Model.Load( path ) is not { IsError: false } model ) return;

		var go = new GameObject( true, number switch { 14 => "Laptop sentry", 26 => "Thrown knife", _ => "Dragon proximity mine" } ) { WorldPosition = aim.Position };
		go.AddComponent<ModelRenderer>().Model = model;
		_shots.Add( new Projectile { Owner = pc.GameObject, Model = go, Deploy = number, Remaining = gun.ArmTicks,
			Damage = gun.Damage * 10, Velocity = aim.Forward * (number == 26 ? 1000 : 625) + Vector3.Up * 60 } );
		Kit( who ).Remove( number );
		inventory.Remove( held );
		if ( held.IsValid() ) held.GameObject.Destroy();
		if ( inventory.Items.OfType<PdGun>().FirstOrDefault( g => g.IsValid() && g != held ) is { } next ) inventory.Switch( next, true );
	}

	void LandGun( Projectile shot, Vector3 point, Vector3 normal, GameObject parent )
	{
		shot.Stuck = true;
		if ( parent.IsValid() && parent.Components.GetInAncestorsOrSelf<PdThing>() is not null ) shot.Model.Parent = parent;
		shot.Model.WorldPosition = point + normal * 1.5f;
		shot.Model.WorldRotation = Rotation.LookAt( normal, System.Math.Abs( normal.z ) > 0.95f ? Vector3.Forward : Vector3.Up );
		var thing = shot.LandedGun = shot.Model.AddComponent<PdThing>();
		thing.Index = -1;
		thing.Kind = shot.Deploy == 14 ? 13 : PdPickup.Weapon;
		thing.WeaponNumber = shot.Deploy;
		thing.Health = shot.Deploy == 14 ? 50 : 1;
		thing.ObjectFlags = shot.Deploy == 26 ? 0u : 0x100000u;
		var collider = shot.Model.AddComponent<ModelCollider>();
		collider.Model = shot.Model.GetComponent<ModelRenderer>().Model;
		collider.Static = false;
	}

	bool Proximity( Vector3 point )
	{
		foreach ( var target in _machine.Actors.Values )
			if ( !target.Unseen && !Dead( target ) && Body( target ) is { Active: true } body &&
				(body.WorldPosition + Vector3.Up * 35).Distance( point ) < Units( 250 ) ) return true;
		return false;
	}

	void Launch( GameObject owner, Vector3 start, Vector3 end, bool rocket )
	{
		var delta = end - start;
		float seconds = rocket ? System.Math.Max( 0.1f, delta.Length / 1000f ) : System.Math.Clamp( delta.Length / 450, 0.5f, 1.5f );
		var go = new GameObject( true, rocket ? "Rocket" : "Grenade" ) { WorldPosition = start };
		int index = rocket ? 0x11f : 0x112;
		if ( index < _mount.ModelTable.Count && _mount.ModelPath( _mount.ModelTable[index].File ) is { } path && Model.Load( path ) is { IsError: false } model )
			go.AddComponent<ModelRenderer>().Model = model;
		_shots.Add( new Projectile { Owner = owner, Model = go, Rocket = rocket, Remaining = rocket ? 300 : 150,
			Velocity = delta / seconds + Vector3.Up * (rocket ? 0 : 300 * seconds) } );
	}

	readonly List<(GameObject Object, float Until)> _expire = new();
	readonly Dictionary<PdActor, float> _exploding = new();

	readonly List<PdThing> _proxies = new();

	bool TripsMine( PdActor player, PdThing mine )
	{
		if ( Body( player ) is not { Active: true } body || body.Components.GetInAncestorsOrSelf<IDamageable>() is { Health: <= 0 } ) return false;
		float distance = (body.WorldPosition + Vector3.Up * 35).Distance( mine.WorldPosition );
		return PdEquipment.TriggersMine( mine.WeaponNumber, distance / ModelBuilding.Inches );
	}

	void TickOrdnance()
	{
		TickCharges();
		// The minefield script hides the models. Keep the fuses active
		// while the objects are enabled, even outside the rooms on screen.
		foreach ( var mine in _proxies )
			if ( mine.IsValid() && mine.GameObject.Active && !mine.Destroyed && !mine.Collected &&
				(TripsMine( _player, mine ) || TripsMine( _partner, mine )) ) BreakObject( mine );
		if ( _blasts.Count > 0 ) _blasts.RemoveAll( b => b.Until <= _machine.StageSeconds );
		if ( !_invincible && _exploding.Count > 0 )
			foreach ( var (player, next) in _exploding.ToArray() )
			{
				if ( !Place( player, out var at ) || Dead( player ) ) { _exploding.Remove( player ); continue; }
				if ( _machine.StageSeconds < next ) continue;
				var side = Rotation.FromYaw( ((int)(_machine.StageSeconds * 60) % 4) * 90 ).Forward;
				var offset = side * Units( Game.Random.Int( 250, 400 ) ) + Vector3.Up * Units( Game.Random.Int( -100, 100 ) );
				_exploding[player] = _machine.StageSeconds + Game.Random.Int( 15, 29 ) / 60f;
				Blast( at + Vector3.Up * 35 + offset, Body( player ), 175 );
			}
		for ( int i = _expire.Count - 1; i >= 0; i-- )
		{
			if ( _machine.StageSeconds < _expire[i].Until ) continue;
			if ( _expire[i].Object.IsValid() ) _expire[i].Object.Destroy();
			_expire.RemoveAt( i );
		}
		for ( int i = _shots.Count - 1; i >= 0; i-- )
		{
			var shot = _shots[i];
			if ( !shot.Model.IsValid() ) { _shots.RemoveAt( i ); continue; }
			var pos = shot.Model.WorldPosition;
			if ( shot.Attachment == 32 && Fuse( shot.Attachment, shot.Released, pos, false ) )
			{
				_shots.RemoveAt( i );
				shot.Model.Destroy();
				Blast( pos, shot.Owner, 220 );
				continue;
			}
			if ( shot.Stuck )
			{
				if ( shot.Deploy > 0 )
				{
					if ( !shot.LandedGun.IsValid() ) { _shots.RemoveAt( i ); continue; }
					if ( !shot.LandedGun.Destroyed )
					{
						if ( shot.Remaining > 0 && --shot.Remaining > 0 ) continue;
						if ( shot.Deploy == 14 )
						{
							_turrets[shot.LandedGun] = 2;
							_shots.RemoveAt( i );
							continue;
						}
						if ( !Proximity( pos ) ) continue;
					}
				}
				else if ( --shot.Remaining > 0 ) continue;
				_shots.RemoveAt( i );
				shot.Model.Destroy();
				Blast( pos, shot.Owner, shot.Deploy == 15 ? Units( 500 ) : 155 );
				continue;
			}
			if ( shot.Function is { } f )
			{
				if ( shot.Seeking.IsValid() && shot.Seeking.Active )
				{
					var toward = (shot.Seeking.WorldPosition + Vector3.Up * 35 - pos).Normal;
					shot.Acceleration = toward * shot.Acceleration.Length;
					shot.Velocity = Vector3.Lerp( shot.Velocity, toward * shot.Velocity.Length, 0.1f );
				}
				if ( shot.Rocket && shot.Velocity.Length < 2400 ) shot.Velocity += shot.Acceleration / 60;
				if ( !shot.Rocket ) shot.Velocity -= Vector3.Up * (Units( 980 ) / 60);
			}
			else if ( !shot.Rocket ) shot.Velocity -= Vector3.Up * 10;
			var ray = Scene.Trace.Ray( pos, pos + shot.Velocity / 60 ).WithoutTags( "trigger" );
			if ( shot.Owner.IsValid() ) ray = ray.IgnoreGameObjectHierarchy( shot.Owner );
			var hit = ray.Run();
			if ( hit.Hit )
			{
				pos = hit.HitPosition + hit.Normal;
				if ( shot.Deploy == 26 )
				{
					_shots.RemoveAt( i );
					if ( hit.GameObject?.Components.GetInAncestorsOrSelf<IDamageable>() is { } struck )
						struck.OnDamage( new DamageInfo( shot.Damage, shot.Owner, shot.Model ) { Origin = shot.Model.WorldPosition, Position = hit.HitPosition } );
					LandGun( shot, hit.HitPosition, hit.Normal, null );
					continue;
				}
				if ( shot.Deploy > 0 && (shot.Deploy == 14 || hit.Normal.z > 0.6f) )
				{
					LandGun( shot, hit.HitPosition, hit.Normal, hit.GameObject );
					continue;
				}
				if ( shot.Attachment > 0 )
				{
					_shots.RemoveAt( i );
					Land( shot.Attachment, shot.Model, hit.GameObject?.Components.GetInAncestorsOrSelf<PdThing>(), hit.HitPosition, hit.Normal, shot.Owner, shot.Released );
					continue;
				}
				if ( shot.Function is { Bolt: true } bolt )
				{
					_shots.RemoveAt( i );
					var victim = hit.GameObject?.Components.GetInAncestorsOrSelf<PdGuard>();
					if ( !(bolt.Sedative && victim.IsValid() && victim.TrySubdue( float.MaxValue )) &&
						hit.GameObject?.Components.GetInAncestorsOrSelf<IDamageable>() is { } body )
						body.OnDamage( new DamageInfo( shot.Damage, shot.Owner, GameObject ) { Position = hit.HitPosition } );
					shot.Model.WorldPosition = hit.HitPosition;
					if ( hit.GameObject.IsValid() ) shot.Model.Parent = hit.GameObject;
					_expire.Add( (shot.Model, _machine.StageSeconds + 6) );
					continue;
				}
				if ( shot.Function is { Sticky: true } && hit.GameObject?.Components.GetInAncestorsOrSelf<PdGuard>() is null )
				{
					shot.Stuck = true;
					shot.Model.WorldPosition = pos;
					if ( hit.GameObject.IsValid() ) shot.Model.Parent = hit.GameObject;
					shot.Remaining = System.Math.Min( shot.Remaining, 120 );
					continue;
				}
				if ( shot.Rocket || shot.Function is not null ) shot.Remaining = 0;
				else shot.Velocity = (shot.Velocity - 2 * Vector3.Dot( hit.Normal, shot.Velocity ) * hit.Normal) * 0.35f;
			}
			else pos += shot.Velocity / 60;
			shot.Model.WorldPosition = pos;
			if ( shot.Velocity.Length > 1 ) shot.Model.WorldRotation = Rotation.LookAt( shot.Velocity.Normal );
			if ( --shot.Remaining > 0 ) continue;
			_shots.RemoveAt( i );
			shot.Model.Destroy();
			if ( shot.Attachment > 0 || shot.Deploy == 26 ) continue;
			if ( shot.Function is not { Bolt: true } ) Blast( pos, shot.Owner, shot.Rocket ? 220 : 155 );
		}
	}

	void FlashAt( Vector3 position, float radius )
	{
		var light = new GameObject( true, "Flash" ) { WorldPosition = position };
		var lamp = light.AddComponent<PointLight>();
		lamp.Radius = radius;
		lamp.LightColor = new Color( 1, 0.6f, 0.25f ) * 4;
		_expire.Add( (light, _machine.StageSeconds + 0.12f) );
	}

	readonly Dictionary<PdThing, (PdThing Whole, PdThing Broken)> _scenery = new();

	internal void BreakObject( PdThing thing )
	{
		if ( !thing.IsValid() || thing.Destroyed ) return;
		thing.Health = 0;
		thing.Destroyed = true;
		bool deployed = thing.GameObject.Active;
		var origin = thing.WorldPosition;
		thing.GameObject.Enabled = false;
		if ( _scenery.TryGetValue( thing, out var link ) )
		{
			if ( link.Whole.IsValid() ) link.Whole.GameObject.Enabled = false;
			if ( link.Broken.IsValid() ) link.Broken.GameObject.Enabled = true;
		}
		// The Area 51 trolley carries a power cell. Its blast breaks the
		// nearby lab glass even though bullets alone cannot penetrate it.
		if ( thing.Kind == 0x35 && (thing.ObjectFlags & 0x20000000) != 0 )
			Blast( origin, thing.GameObject, 160 );
		if ( thing.Kind == 0x35 && _mount.ModelTable.Count > 0x67 && thing.ModelFile == _mount.ModelTable[0x67].File )
			Blast( origin + Vector3.Up * 12, thing.GameObject, 92 );

		// G5's remote charges sit beside the safe. A proximity mine uses
		// the same blast as a charge deployed by the player.
		if ( deployed && thing.Kind == PdPlacedObject.Mine && thing.WeaponNumber is 33 or 34 )
			Blast( origin, thing.GameObject, thing.WeaponNumber == 33 ? 220 : 60 );
		else if ( deployed && thing.Kind == 3 && _mount.ModelTable.Count > 0x115 && thing.ModelFile == _mount.ModelTable[0x115].File )
			Blast( origin, thing.GameObject, 160 );
	}

	void Blast( Vector3 pos, GameObject owner, float range )
	{
		FlashAt( pos, range * 2 );
		_blasts.Add( (pos, _machine.StageSeconds + 0.4f) );
		// Conditional scenery responds to the shock independently of normal
		// explosion damage. A linked door can be bulletproof and still open here.
		foreach ( var part in _scenery.Keys )
		{
			if ( !part.IsValid() || part.Destroyed || !part.GameObject.Active || (part.ObjectFlags & 0x20000) != 0 ) continue;
			var bounds = part.GetComponent<ModelRenderer>()?.Bounds;
			if ( (bounds?.ClosestPoint( pos ) ?? part.WorldPosition).Distance( pos ) < range ) BreakObject( part );
		}
		// Multi-screen props also serve as destructible hull sections on Air Force One.
		foreach ( var pane in _things.Values )
		{
			if ( !pane.IsValid() || pane.Kind is not (0x0a or 0x0b or 0x2a or 0x2f) || !pane.GameObject.Active || pane.Destroyed ) continue;
			if ( (pane.ObjectFlags & 0x20000) != 0 || (pane.ObjectFlags2 & 0x200400) != 0 ) continue;
			var near = pane.GetComponent<ModelRenderer>()?.Bounds.ClosestPoint( pos ) ?? pane.WorldPosition;
			if ( near.Distance( pos ) < range ) BreakObject( pane );
		}
		foreach ( var actor in _machine.Actors.Values.ToArray() )
		{
			if ( Body( actor ) is not { Active: true } body || actor.Unseen || Dead( actor ) ) continue;
			var at = body.WorldPosition + Vector3.Up * 35;
			float d = at.Distance( pos );
			if ( d >= range || Scene.Trace.Ray( pos, at ).IgnoreGameObjectHierarchy( body ).WithoutTags( "trigger" ).Run().Hit ) continue;
			Strike( owner, actor, 90 * (1 - d / range), at, pos );
		}
	}

	void Strike( GameObject attacker, PdActor victim, float damage, Vector3? point = null, Vector3? blast = null )
	{
		if ( victim is null || Dead( victim ) || Body( victim ) is not { } body || (victim.IsPlayer && _invincible) ) return;
		if ( body.Components.GetInAncestorsOrSelf<IDamageable>() is { } receiver )
		{
			var info = new DamageInfo( damage, attacker.IsValid() ? attacker : GameObject, GameObject ) { Position = point ?? body.WorldPosition + Vector3.Up * 42 };
			if ( blast is { } origin ) { info.Tags.Add( "explosion" ); info.Origin = origin; }
			receiver.OnDamage( info );
		}
	}

	bool DetectDanger( PdActor actor, PdGuard guard, int flags )
	{
		if ( guard is null ) return false;
		Vector3 origin = guard.WorldPosition;
		bool Near( Vector3 at, int fuse )
		{
			if ( !PdCombatScale.Danger( flags, fuse, origin.Distance( at ) / ModelBuilding.Inches ) ) return false;
			_flightFrom[actor] = at;
			return true;
		}
		foreach ( var shot in _shots )
			if ( !shot.Rocket && shot.Attachment == 0 && shot.Function is null && shot.Model.IsValid() &&
				Near( shot.Model.WorldPosition, shot.Remaining ) ) return true;
		foreach ( var blast in _blasts ) if ( Near( blast.At, -1 ) ) return true;
		return false;
	}

	internal PdHitRow? DeathRow( PdGuard guard )
	{
		bool soft = false;
		if ( guard.SpecialDeath == 6 && guard.Chair >= 0 && Thing( guard.Chair ) is { } chair )
		{
			chair.ObjectFlags3 &= ~1u;
			chair.ObjectFlags |= 0x20000;
			soft = _mount.ModelTable.Count > 65 && (chair.ModelFile == _mount.ModelTable[64].File || chair.ModelFile == _mount.ModelTable[65].File);
		}
		return PdHits.SpecialFall( guard.SpecialDeath, soft, Game.Random.Int( 0, 1 ) );
	}

	// Choose a single trajectory per trigger pull. The normal weapon trace
	// still has to reach the player, and a missed round can strike cover.
	internal Ray? GuardRound( PdGuard shooter, PdGun gun, Ray aim )
	{
		if ( _machine is null || Stage.StartsWith( "mp_" ) || shooter.Actor is not { } actor ||
			!shooter.Enemy.IsValid() || shooter.Enemy.GetComponent<PlayerController>() is not { } player ) return null;

		var from = shooter.AimPoint( true );
		var to = player.WorldPosition + (player.EyePosition - player.WorldPosition) * 0.75f;
		var delta = to - from;
		if ( delta.WithZ( 0 ).Length < 0.01f ) return null;
		var cover = Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( shooter.GameObject )
			.IgnoreGameObjectHierarchy( player.GameObject ).WithoutTags( "trigger" ).Run();
		if ( cover.Hit || cover.StartedSolid ) return new Ray( from, delta.Normal );

		var direction = delta.WithZ( 0 ).Normal;
		float dot = Vector3.Dot( aim.Forward.WithZ( 0 ).Normal, direction );
		float angle = System.MathF.Acos( System.Math.Clamp( dot, -1, 1 ) ) * (180 / System.MathF.PI);
		float cm = player.WorldPosition.Distance( shooter.WorldPosition ) / ModelBuilding.Inches;
		bool hit = actor.AimAtPlayer( gun.GameNumber, gun.Automatic, cm, angle, _machine.Difficulty, _partner is not null );
		if ( shooter.Number == TraceCharacter && TraceCharacter >= 0 )
			Log.Info( $"Perfect Dark: aim #{shooter.Number} {cm:F0} cm yaw {angle:F2} hit {hit}" );
		if ( !hit )
		{
			float side = Game.Random.Int( 0, 1 ) == 0 ? -1 : 1;
			float width = player.BodyRadius + Game.Random.Float( 5, 14 ) + delta.Length * 0.025f;
			delta += Vector3.Cross( direction, Vector3.Up ) * (side * width);
		}
		return new Ray( from, delta.Normal );
	}

	bool _invincible;

	void IDamageable.IEvents.OnDamaging( IDamageable.DamageEvent hit )
	{
		if ( _machine is null || !hit.Victim.IsValid() || Stage.StartsWith( "mp_" ) ) return;
		var victim = hit.Victim.Components.GetInAncestorsOrSelf<PlayerController>();
		if ( victim.IsValid() && _invincible )
		{
			hit.AcceptedDamage = 0;
			hit.Cancelled = true;
			return;
		}

		var attacker = hit.Instigator.IsValid() ? hit.Instigator : hit.DamageInfo.Attacker;
		if ( victim.IsValid() )
		{
			float total = 1;
			if ( victim.Components.GetInAncestorsOrSelf<IDamageable>() is { MaxHealth: > 0 } life )
			{
				total = life.Health / life.MaxHealth;
				if ( life.MaxArmour > 0 ) total += life.Armour / life.MaxArmour;
			}
			var scale = PdCombatScale.Campaign( _machine.Difficulty, _partner is not null, total );
			if ( hit.DamageInfo.IsExplosion ) hit.AcceptedDamage *= scale.Explosion;
			else if ( attacker.IsValid() && attacker.Components.GetInAncestorsOrSelf<PdGuard>().IsValid() )
				hit.AcceptedDamage *= scale.Received;
			else if ( attacker.IsValid() && attacker.Components.GetInAncestorsOrSelf<PdThing>() is { Kind: 13 } )
				hit.AcceptedDamage *= scale.Turret;
		}
		else if ( !hit.DamageInfo.IsExplosion && attacker.IsValid() && attacker.Components.GetInAncestorsOrSelf<PlayerController>().IsValid()
			&& hit.Victim.Components.GetInAncestorsOrSelf<PdGuard>().IsValid() )
			hit.AcceptedDamage *= PdCombatScale.Campaign( _machine.Difficulty, _partner is not null, 1 ).Dealt;
	}

	void WeaponHit( PdActor attacker, PdActor target, int part, int number, int function )
	{
		if ( !_mount.Weapons.TryGetValue( number, out var weapon ) ) return;
		float damage = function == 1 ? weapon.SecondDamage : weapon.Damage;
		var guard = Guard( target );
		// Preserve the hit part carried by the instruction instead of inferring
		// it a second time from a synthetic point at the centre of the character.
		if ( guard.IsValid() ) guard.ScriptHit = part;
		try { Strike( Body( attacker ), target, damage * 10 ); }
		finally { if ( guard.IsValid() ) guard.ScriptHit = -1; }
	}

	void ChangeHealth( PdActor target, int quantity, int operation )
	{
		if ( target is null || Dead( target ) ) return;
		float damage = PdHits.ScriptAmount( quantity, operation );
		var guard = Guard( target );
		if ( damage < 0 )
		{
			if ( guard.IsValid() ) guard.Health = System.Math.Min( guard.MaxHealth, guard.Health - damage );
			else if ( _health.TryGetValue( target.Number, out var state ) && state.Pawn.IsValid() && state.Health.CanWrite
				&& state.Health.GetValue( state.Pawn ) is float before )
			{
				float limit = Game.TypeLibrary.GetType( state.Pawn.GetType() )?.GetProperty( "MaxHealth" )?.GetValue( state.Pawn ) is float cap ? cap : 100;
				state.Health.SetValue( state.Pawn, System.Math.Min( limit, before - damage ) );
			}
			return;
		}
		// Dizziness and poison pulses bypass shields and count as general hits.
		if ( guard.IsValid() ) guard.ScriptHit = 200;
		try { Strike( null, target, damage ); }
		finally { if ( guard.IsValid() ) guard.ScriptHit = -1; }
		if ( operation == 2 && Body( target ) is { } poisoned ) PdSfx.Play( PdHits.StruckSound, poisoned.WorldPosition );
	}
	PdOutcome? CombatCommand( PdActor self, int op, int[] a )
	{
		var m = _machine;
		var me = Guard( self );
		switch ( op )
		{
			case 0x001B:
				if ( me is not { Person: true, IsDead: false, Subdued: false } || me.IsPlaying || me.Attacking ||
					Game.Random.Int( 0, 254 ) >= self.Settings.GetValueOrDefault( 0x94 ) ||
					Body( m.Resolve( self, PdMachine.TargetPerson ) ) is not { Active: true } target ||
					me.WorldPosition.Distance( target.WorldPosition ) <= Units( 200 ) ) return PdOutcome.False;
				var start = me.WorldPosition + Vector3.Up * 50;
				if ( Scene.Trace.Ray( start, target.WorldPosition + Vector3.Up * 40 ).IgnoreGameObjectHierarchy( me.GameObject )
					.IgnoreGameObjectHierarchy( target ).WithoutTags( "trigger" ).Run().Hit ) return PdOutcome.False;
				Launch( me.GameObject, start, target.WorldPosition, false );
				return PdOutcome.True;
			case 0x013D: return If( DetectDanger( self, me, a[0] ) );
			case 0x013E:
				if ( me is not null && _flightFrom.TryGetValue( self, out var danger ) )
					me.GoTo( me.WorldPosition + (me.WorldPosition - danger).WithZ( 0 ).Normal * 300, me.RunPace );
				break;
			case 0x00FB:
				if ( m.Resolve( self, a[0] ) is { IsPlayer: true } doomed ) _exploding[doomed] = m.StageSeconds;
				break;
			case 0x0019:
				WeaponHit( null, m.Resolve( self, a[0] ), a[1], a[2], a[5] );
				break;
			case 0x001A:
				var source = m.Resolve( self, a[0] );
				WeaponHit( source, m.Resolve( self, a[1] ), a[2], source is { IsPlayer: true } ? HeldWeapon( source ) : Guard( source )?.HeldNumber ?? -1, 0 );
				break;
			case 0x016E: ChangeHealth( m.Resolve( self, a[0] ), a[1], a[2] ); break;
			case 0x00F3: if ( m.Resolve( self, a[0] ) is { IsPlayer: true } ) _invincible = true; break;
			case 0x00F8: return If( _invincible && m.Resolve( self, a[0] ) is { IsPlayer: true } );
			case 0x01A0: if ( Guard( m.Resolve( self, a[0] ) ) is { } dying ) dying.SpecialDeath = a[1]; break;
			case 0x01D2: Sparks( m.Resolve( self, a[0] ) ); break;
			case 0x0025: FadeOut( me ); break;
			default: return null;
		}
		return PdOutcome.Done;
	}
}
