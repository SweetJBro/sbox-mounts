using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	float _translation = 1;
	int _returnFrames, _lastShot = -1;
	float _savedFov;
	bool _cinematic;

	static Rotation ShotRotation( PdPartPose pose, bool camera )
	{
		var axes = new float[9];
		PdPosing.Turn( axes, pose.RotX, pose.RotY, pose.RotZ );
		// Game cameras look down the negative local Z axis. The object's
		// positive Z axis is forward in s&box. Both use positive Y for up.
		var forward = ModelBuilding.Point( axes[6], axes[7], axes[8], camera ? -1 : 1 );
		var up = ModelBuilding.Point( axes[3], axes[4], axes[5], 1 );
		return Rotation.LookAt( forward, up );
	}

	Vector3 ShotPosition( PdPartPose pose ) => ModelBuilding.Point( pose.X, pose.Y, pose.Z, ModelBuilding.Inches * _translation );

	void ReturnToPlayer( int frames )
	{
		_returnFrames = frames;
		// The script can skip playback immediately after requesting the return.
		// Set the player's heading before that branch, even on a skipped shot.
		if ( _lastShot < 0 || _mount.Animations is not { } clips || _lastShot >= clips.All.Count ||
			_player?.Tag is not PlayerController player || !player.IsValid() ) return;
		var info = clips.All[_lastShot];
		if ( !info.HasCamera || info.Frames <= 0 ) return;
		var final = clips.Sample( _lastShot, info.Frames - 1, 1 )[0];
		var angles = player.EyeAngles;
		player.EyeAngles = new Angles( angles.pitch, PdAnimations.ExitYaw( final, angles.yaw ), angles.roll );
	}

	void EndCamera()
	{
		_lastShot = -1;
		if ( _savedFov > 0 && Scene.Camera.IsValid() ) Scene.Camera.FieldOfView = _savedFov;
		_savedFov = 0;
		_returnFrames = 0;
		_cameraTrack = -1;
		_fixedCamera = null;
		_cinematic = false;
		ClearCast();
	}

	bool OnCameraTrack => Cutscenes && _cameraTrack >= 0 &&
		(_machine.StageSeconds - _cameraStart) * 60 < _mount.Animations.All[_cameraTrack].Frames;

	void RenderShot( CameraComponent camera )
	{
		if ( !Cutscenes ) return;
		if ( _fixedCamera is { } at )
		{
			RenderCast( 0 );
			camera.WorldPosition = at;
			camera.WorldRotation = _fixedRotation;
			_view?.Apply( camera );
		}
		if ( _cameraTrack < 0 ) return;
		if ( !OnCameraTrack ) { EndCamera(); return; }
		var clips = _mount.Animations;
		var info = clips.All[_cameraTrack];
		int frame = System.Math.Clamp( (int)((_machine.StageSeconds - _cameraStart) * 60), 0, info.Frames - 1 );
		var parts = clips.Sample( _cameraTrack, frame, 3 );
		var pose = parts[0];
		var origin = ShotPosition( pose );
		var facing = ShotRotation( pose, true );
		float blend = PdAnimations.ReturnWeight( info.Frames, frame, _returnFrames );
		float linear = _returnFrames > 0 ? 1 - System.Math.Clamp( (info.Frames - 1f - frame) / _returnFrames, 0, 1 ) : 0;
		if ( blend > 0 && _player?.Tag is PlayerController pc && pc.IsValid() )
		{
			origin = Vector3.Lerp( origin, pc.EyePosition, blend );
			facing = Rotation.Slerp( facing, pc.EyeAngles.ToRotation(), blend );
		}
		RenderCast( blend );
		camera.WorldPosition = origin;
		camera.WorldRotation = facing;
		if ( parts[1].Camera is > 1 and < 170 )
		{
			if ( _savedFov == 0 ) _savedFov = camera.FieldOfView;
			float vertical = parts[1].Camera + linear * (60 - parts[1].Camera);
			float aspect = Screen.Width / System.Math.Max( 1f, Screen.Height );
			camera.FieldOfView = System.MathF.Atan( System.MathF.Tan( vertical * System.MathF.PI / 360 ) * aspect ) * 360 / System.MathF.PI;
		}
		if ( parts[2].Camera * (1 - linear) > 0.01f )
		{
			if ( !_blur.IsValid() && camera.GetComponent<MotionBlur>() is null ) _blur = camera.GameObject.AddComponent<MotionBlur>();
			_blurEnd = System.Math.Max( _blurEnd, _machine.StageSeconds + 0.05f );
		}
		_view?.Apply( camera );
	}

	Rotation _fixedRotation;

	// Hold a character's end mark for scripted interactions that immediately
	// follow a shot. The same information is present when playback is skipped.
	readonly Dictionary<PdActor, (Vector3 Position, Rotation Rotation)> _marks = new();

	void CharacterClip( PdActor actor, int[] a )
	{
		if ( actor is null || _mount.Animations is not { } clips || a[0] < 0 || a[0] >= clips.All.Count ) return;
		var info = clips.All[a[0]];
		if ( info.Frames < 1 || info.Parts < 1 ) return;
		int start = a[1] == 0xffff ? 0 : a[1] == 0xfffe ? info.Frames - 1 : System.Math.Min( a[1], info.Frames - 1 );
		int end = a[2] == 0xffff ? info.Frames : System.Math.Min( a[2], info.Frames );
		int divisor = System.Math.Max( 1, a[6] );
		float duration = System.Math.Max( 1, end - start ) * divisor / 60f;
		if ( Direct( actor, a[3] ) is { } cast )
		{
			cast.Animation = a[0];
			cast.Start = start;
			cast.End = end;
			cast.Divisor = divisor;
			cast.Since = _machine.StageSeconds;
			if ( actor.IsPlayer && cast.Weapon < 0 ) CastWeapon( cast, HeldWeapon( actor ) );
		}
		if ( Guard( actor ) is { } guard ) guard.Play( a[0], duration, 2f / divisor );
		if ( a[1] != 0xfffe ) return;
		var pose = clips.Sample( a[0], start, 1 )[0];
		if ( pose.Root || (pose.X == 0 && pose.Z == 0) ) return;
		var mark = ShotPosition( pose );
		if ( _view?.Floors?.Below( pose.X * _translation, pose.Y * _translation + 4, pose.Z * _translation ) is not { } ground ) return;
		float floor = ground.Y * ModelBuilding.Inches;
		if ( !pose.SceneMark( a[1], _translation, ground.Y ) ) return;
		var feet = mark.WithZ( floor + 0.2f );
		var facing = ShotRotation( pose, false );
		if ( actor.IsPlayer ) _marks[actor] = (feet, facing);
		else if ( Guard( actor ) is { IsDead: false } performer )
		{
			// The last frame places the cast for the next script, also
			// when the player skipped the preceding camera track.
			performer.Halt();
			performer.MoveToMark( feet );
			performer.WorldRotation = Rotation.FromYaw( facing.Yaw() );
		}
	}

	void GrabAfterScene( PdActor actor, PdThing item )
	{
		if ( actor?.Tag is not PlayerController player || !player.IsValid() ||
			!item.IsValid() || item.GetComponent<PdMovable>() is not { } grip ) return;
		if ( _marks.TryGetValue( actor, out var mark ) && (mark.Position - item.WorldPosition).Length < 125 )
		{
			player.WorldPosition = mark.Position;
			var forward = (item.WorldPosition - mark.Position).WithZ( 0 );
			if ( forward.Length > 1 ) player.EyeAngles = Rotation.LookAt( forward.Normal ).Angles();
			_marks.Remove( actor );
		}
		grip.Grab( player, true );
	}

	void ObjectFrame( PdThing thing, int clip, int frame )
	{
		var pose = _mount.Animations.Sample( clip, frame, 1 )[0];
		if ( pose.Root ) return;
		thing.WorldRotation = ShotRotation( pose, false );
		if ( !pose.PlacesObject ) return;
		thing.WorldPosition = ShotPosition( pose );
		if ( thing.AwaitingPlacement && thing.HeldBy < 0 ) thing.Placed();
	}
}
