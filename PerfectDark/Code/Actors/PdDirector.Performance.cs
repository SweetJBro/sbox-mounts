using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	readonly HashSet<PdGuard> _shooting = new();
	readonly HashSet<PdGuard> _partHidden = new();
	readonly Dictionary<PdThing, int> _turrets = new();
	readonly Dictionary<PdThing, (int Animation, float Start, float Rate, int Frame)> _performing = new();
	float _volley, _blurEnd;
	MotionBlur _blur;

	readonly Dictionary<Material, Material> _blends = new();

	// The regular character material uses alpha testing, so changing its
	// tint alone makes it disappear. Reuse a copy with blending enabled.
	void Opacity( ModelRenderer renderer, float alpha )
	{
		if ( !renderer.IsValid() || renderer.Model is not { IsError: false } model ) return;
		int index = 0;
		foreach ( var original in model.Materials )
		{
			if ( alpha >= 1 ) renderer.Materials.SetOverride( index, null );
			else if ( original.IsValid() )
			{
				if ( !_blends.TryGetValue( original, out var blend ) )
				{
					blend = original.CreateCopy( $"perfectdark/materials/transparent/{_blends.Count}.vmat" );
					blend.SetFeature( "F_USE_ALPHA_TEST", 0 );
					blend.SetFeature( "F_USE_TRANSLUCENT", 1 );
					_blends[original] = blend;
				}
				renderer.Materials.SetOverride( index, blend );
			}
			index++;
		}
		renderer.Tint = renderer.Tint.WithAlpha( alpha );
	}

	void Variant( ModelRenderer renderer, int file, string suffix, ModelCollider solid = null )
	{
		if ( !renderer.IsValid() || _mount.ModelPath( file ) is not { } path ) return;
		if ( Model.Load( path.Replace( ".vmdl", suffix + ".vmdl" ) ) is not { IsError: false } model ) return;
		renderer.Model = model;
		// The shuttle's optional assembly extends down through the stairs.
		// Its triangles must leave the physics world when the script hides it.
		if ( solid.IsValid() ) solid.Model = model;
	}

	readonly List<(PdGuard Guard, float Since)> _fading = new();
	readonly List<(LineRenderer Line, Vector3 Origin, Vector3 Velocity, float Since, float Life)> _sparks = new();

	void FadeOut( PdGuard guard )
	{
		if ( !guard.IsValid() || guard.Actor is not { } actor || actor.Subdued ) return;
		guard.Halt();
		guard.DropGun();
		_cover.Remove( actor.Number );
		actor.Subdued = true;
		_fading.Add( (guard, _machine.StageSeconds) );
	}

	void Sparks( PdActor actor )
	{
		if ( !Place( actor, out var at ) ) return;
		if ( Guard( actor )?.Body?.Renderer is { } model && model.IsValid() ) at = model.Bounds.Center;
		PdSfx.Play( 0x64, at );
		FlashAt( at, 90 );
		for ( int i = 0; i < 10; i++ )
		{
			var velocity = Rotation.FromYaw( Game.Random.Int( 0, 359 ) ).Forward * Game.Random.Int( 30, 115 )
				+ Vector3.Up * Game.Random.Int( -25, 125 );
			var streak = new GameObject( GameObject, true, "Electrical spark" ) { WorldPosition = at };
			var line = streak.AddComponent<LineRenderer>();
			line.UseVectorPoints = true;
			line.VectorPoints = new List<Vector3> { at, at + velocity * 0.001f };
			line.Color = new Gradient( new Gradient.ColorFrame( 0, new Color( 0.1f, 0.45f, 1 ) ), new Gradient.ColorFrame( 1, Color.White ) );
			line.Additive = true;
			line.Lighting = false;
			line.CastShadows = false;
			_sparks.Add( (line, at, velocity, _machine.StageSeconds, Game.Random.Int( 18, 33 ) / 60f) );
		}
	}

	void UpdateEffects( float now )
	{
		for ( int i = _fading.Count - 1; i >= 0; i-- )
		{
			var (guard, since) = _fading[i];
			float fade = PdCast.Fade( now - since );
			if ( !guard.IsValid() || fade <= 0 )
			{
				if ( guard.IsValid() ) guard.GameObject.Enabled = false;
				_fading.RemoveAt( i );
				continue;
			}
			if ( !guard.Body.IsValid() ) continue;
			Opacity( guard.Body.Renderer, fade );
			Opacity( guard.Body.Head, fade );
			Opacity( guard.Body.Gun, fade );
		}
		for ( int i = _sparks.Count - 1; i >= 0; i-- )
		{
			var (line, origin, velocity, since, life) = _sparks[i];
			float age = now - since;
			var sample = PdCast.Spark( age, life );
			if ( !line.IsValid() || sample.Alpha <= 0 )
			{
				if ( line.IsValid() ) line.GameObject.Destroy();
				_sparks.RemoveAt( i );
				continue;
			}
			line.VectorPoints[0] = origin + velocity * sample.Tail - Vector3.Up * PdCast.Spark( sample.Tail, life ).Drop;
			line.VectorPoints[1] = origin + velocity * age - Vector3.Up * sample.Drop;
			line.Width = 0.85f * sample.Alpha;
		}
	}

	void UpdatePerformance()
	{
		var now = _machine.StageSeconds;
		if ( _sparks.Count > 0 || _fading.Count > 0 ) UpdateEffects( now );
		if ( _blur.IsValid() && now >= _blurEnd ) { _blur.Destroy(); _blur = null; }
		if ( _performing.Count > 0 )
			foreach ( var (thing, entry) in _performing.ToArray() )
			{
				if ( !thing.IsValid() || thing.Destroyed || thing.Collected ) { _performing.Remove( thing ); continue; }
				var info = _mount.Animations.All[entry.Animation];
				int frame = entry.Frame + (int)((now - entry.Start) * entry.Rate);
				if ( frame >= info.Frames - 1 ) { frame = info.Frames - 1; _performing.Remove( thing ); }
				ObjectFrame( thing, entry.Animation, frame );
			}
		if ( now < _volley ) return;
		_volley = now + 0.25f;
		foreach ( var cast in _doubles.Values )
			if ( cast.Shooting )
			{
				var prop = cast.Gun.IsValid() ? cast.Gun : cast.OriginalGun;
				if ( prop.IsValid() && prop.Enabled && prop.GameObject.Active ) prop.GetComponent<PdGunfireFlash>()?.Flash();
			}
		foreach ( var guard in _shooting )
			if ( guard.IsValid() && !guard.IsDead && guard.Body?.Gun is { } gun && gun.IsValid() )
				gun.GetComponent<PdGunfireFlash>()?.Flash();
		foreach ( var (gun, team) in _turrets )
		{
			if ( !gun.IsValid() || !gun.GameObject.Active || gun.Destroyed || team == 0 ) continue;
			float range = 800;
			PdActor target = null;
			foreach ( var actor in _machine.Actors.Values )
			{
				if ( (actor.Team & team) == 0 || Dead( actor ) || Body( actor ) is not { Active: true } body ) continue;
				float d = body.WorldPosition.Distance( gun.WorldPosition );
				if ( d >= range || !CanSee( gun.GameObject, body ) ) continue;
				target = actor;
				range = d;
			}
			if ( target is null ) continue;
			FlashAt( gun.WorldPosition, 60 );
			Strike( gun.GameObject, target, 5 );
		}
	}

	PdOutcome? Performance( PdActor self, int op, int[] a )
	{
		var m = _machine;
		switch ( op )
		{
			case 0x000A:
				if ( Guard( self ) is { Person: true, IsDead: false } kneeling )
				{
					kneeling.Halt();
					kneeling.Fight( null );
					bool rifle = kneeling.Body?.Gun is { } weapon && weapon.IsValid() && weapon.Model is { } mesh && mesh.Bounds.Size.Length > 22;
					kneeling.Play( rifle ? 8 : 75, (rifle ? 27 : 28) / 30f );
				}
				break;
			case 0x01A2:
				if ( Guard( self ) is { } staff )
				{
					int line = PdVoices.Staff( _mount.Rom.DataSegment, self.Morale, a[0], Game.Random.Int( 0, 2 ) );
					if ( line <= 0 ) break;
					_voices[self.Number] = Channel( a[1], line, staff.WorldPosition );
					_lastSpoke[self.Number] = m.StageSeconds;
				}
				break;
			case 0x01A3:
				var speaker = Guard( self );
				bool oneHanded = speaker is not null && _mount.Weapons.TryGetValue( speaker.HeldNumber, out var held ) && held.OneHanded;
				int gesture = PdVoices.Gesture( _mount.Rom.DataSegment, a[0], Game.Random.Int( 0, 7 ), oneHanded );
				if ( gesture > 0 && _mount.Animations is { } anim && gesture < anim.All.Count )
					speaker?.Play( gesture, anim.All[gesture].Frames / 30f );
				break;
			case 0x00DA:
				Thing( a[0] )?.Components.Get<PdMonitor>( FindMode.EverythingInSelf )?.SetImage( a[1], a[2] );
				break;
			case 0x01D3:
				if ( Guard( m.Resolve( self, a[0] ) ) is { } robot && robot.Body.IsValid() && robot.Body.Renderer is { } face && face.IsValid() )
				{
					int frame = (int)(m.StageSeconds * 60);
					int Pick() => Game.Random.Int( 0, 5 );
					face.SetBodyGroup( "left", PdDisplay.Face( a[2], face.GetBodyGroup( "left" ), frame, Pick ) );
					face.SetBodyGroup( "right", PdDisplay.Face( a[1], face.GetBodyGroup( "right" ), frame, Pick ) );
				}
				break;
			case 0x01D1:
				if ( a[1] == 0xb7 && Thing( a[0] ) is { } prop )
					Variant( prop.Components.Get<ModelRenderer>( FindMode.EverythingInSelf ), prop.ModelFile,
						a[2] != 0 ? "" : "_nob7", prop.Components.Get<ModelCollider>( FindMode.EverythingInSelf ) );
				break;
			case 0x018C:
				if ( a[1] == 7 && Guard( m.Resolve( self, a[0] ) ) is { } guard && guard.Body.IsValid() )
				{
					bool hide = _partHidden.Add( guard );
					if ( !hide ) _partHidden.Remove( guard );
					Variant( guard.Body.Renderer, guard.BodyFile, hide ? "_no7" : "" );
				}
				break;
			case 0x01CD:
				if ( StandIn( m.Resolve( self, a[0] ) ) is { } player )
					Variant( player.Head, player.HeadFile, a[1] != 0 ? "_eyepiece" : "" );
				else if ( Guard( m.Resolve( self, a[0] ) ) is { } actor && actor.Body.IsValid() )
					Variant( actor.Body.Head, actor.HeadFile, a[1] != 0 ? "_eyepiece" : "" );
				break;
			case 0x01CA:
				if ( !Cutscenes ) break;
				var subject = m.Resolve( self, a[0] );
				if ( CastMember( subject ) is { } cast )
					CastWeapon( cast, PdCast.Weapon( a[1], a[2], cast.Weapon < 0 ? HeldWeapon( subject ) : cast.Weapon ) );
				else if ( Guard( subject ) is { } carrying )
					SetGunModel( carrying, PdCast.Weapon( a[1], a[2], carrying.HeldNumber ) );
				break;
			case 0x01CF:
				if ( CastMember( m.Resolve( self, a[0] ) ) is { } shooter ) shooter.Shooting = a[1] != 0;
				else if ( Cutscenes && Guard( m.Resolve( self, a[0] ) ) is { } firing )
				{
					if ( a[1] == 0 ) _shooting.Remove( firing );
					else _shooting.Add( firing );
				}
				break;
			case 0x01B8: if ( Thing( a[0] ) is { Kind: 13 } turret ) _turrets[turret] = a[1]; break;
			case 0x0157:
				foreach ( var glass in _things.Values )
					if ( glass.IsValid() && glass.Kind == 0x2f && glass.GetComponent<ModelRenderer>() is { } pane )
						Opacity( pane, a[0] == 0 ? 0.18f : 1 );
				break;
			case 0x016D:
				if ( m.Resolve( self, a[0] ) is { IsPlayer: true } && Scene.Camera.IsValid() )
				{
					if ( !_blur.IsValid() && Scene.Camera.GetComponent<MotionBlur>() is null )
						_blur = Scene.Camera.GameObject.AddComponent<MotionBlur>();
					_blurEnd = m.StageSeconds + a[1] / 10f;
				}
				break;
			case 0x0112:
			{
				if ( _mount.Animations is not { } clips || a[0] < 0 || a[0] >= clips.All.Count ) break;
				var info = clips.All[a[0]];
				int tag = a[1] == 255 ? Guard( self )?.Chair ?? -1 : a[1];
				if ( info.Frames < 1 || info.Parts < 1 || tag < 0 || Thing( tag ) is not { } obj ) break;
				int first = a[3] == 0xffff ? 0 : a[3] == 0xfffe ? info.Frames - 2 : a[3];
				first = System.Math.Clamp( first, 0, info.Frames - 1 );
				_performing.Remove( obj );
				if ( !Cutscenes && _cinematic && a[3] != 0xfffe ) break;
				ObjectFrame( obj, a[0], first );
				if ( a[3] != 0xfffe ) _performing[obj] = (a[0], m.StageSeconds, 60f / System.Math.Max( a[2], 1 ), first);
				break;
			}
			default: return null;
		}
		return PdOutcome.Done;
	}
}
