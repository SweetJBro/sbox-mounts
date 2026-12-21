using System.Collections.Generic;
using PerfectDark.Formats;

namespace PerfectDark;

sealed partial class PdDirector
{
	readonly Dictionary<int, SoundHandle> _voices = new();
	readonly HashSet<PdActor> _hiddenForScene = new();
	readonly PdRoomEnvironment _environment = new();
	internal int SkyWind { get; private set; } = 10;
	float _whiteUntil, _fadeStart, _fadeEnd;
	Color _from, _to;
	// There can be two player actors. Keep each pawn's original input mode
	// until both the cutscene lock and its automatic movement have ended.
	sealed class Direction
	{
		public PlayerController Controller;
		public bool Input, Locked;
		public int Flags, Pace, Turn, Look;
		public Vector3? Mark;
		public float Stop, Deadline;
	}

	readonly Direction _lead = new(), _second = new();
	bool _controlLocked => _lead.Locked || _lead.Mark.HasValue;
	internal bool HideSight => MissionEnded || _controlLocked || Piloting || Cinematic || _machine?.TitleMode >= 0;
	internal bool Passive;
	internal bool UnderDirection( PlayerController pawn )
		=> _lead.Controller == pawn || _second.Controller == pawn;
	int _cameraTrack = -1;
	float _cameraStart;
	Vector3? _fixedCamera;

	[ConVar( "perfectdark.cutscenes" )]
	public static bool Cutscenes { get; set; }

	Color Fade => _machine.StageSeconds >= _fadeEnd ? _to :
		Color.Lerp( _from, _to, System.Math.Clamp( (_machine.StageSeconds - _fadeStart) / (_fadeEnd - _fadeStart), 0f, 1f ) );

	Direction Order( PdActor actor )
	{
		if ( actor?.Tag is not PlayerController pc || !pc.IsValid() ) return null;
		var dir = actor == _player ? _lead : _second;
		if ( dir.Controller == pc ) return dir;
		if ( actor == _player && Piloting ) EndFlight();
		Release( dir );
		dir.Controller = pc;
		dir.Input = pc.UseInputControls;
		pc.UseInputControls = false;
		pc.WishVelocity = Vector3.Zero;
		return dir;
	}

	static void Release( Direction dir )
	{
		if ( dir.Controller.IsValid() )
		{
			dir.Controller.WishVelocity = Vector3.Zero;
			dir.Controller.UseInputControls = dir.Input;
		}
		dir.Controller = null;
		dir.Mark = null;
		dir.Locked = false;
		dir.Flags = 0;
	}

	void Control( PdActor actor, bool locked, int flags )
	{
		if ( actor is not { IsPlayer: true } ) return;
		var dir = locked ? Order( actor ) : actor == _player ? _lead : _second;
		if ( dir is null ) return;
		dir.Locked = locked;
		dir.Flags = locked ? flags : 0;
		if ( !locked && !dir.Mark.HasValue ) Release( dir );
	}

	void DirectWalk( Direction dir, PdActor actor )
	{
		var pc = dir.Controller;
		if ( pc is null ) return;
		if ( MissionEnded || !pc.IsValid() || pc != actor?.Tag || actor.Subdued )
		{
			Release( dir );
			return;
		}
		if ( dir.Mark is not { } to ) return;
		var delta = (to - pc.WorldPosition).WithZ( 0 );
		var facing = pc.EyeAngles;
		float heading = delta.Length < 0.01f ? facing.yaw : Rotation.LookAt( delta.Normal ).Yaw();
		var walk = PdCast.Walk( delta.Length, dir.Stop, dir.Pace, dir.Turn, dir.Look, facing.yaw, facing.pitch, heading, Time.Delta );
		pc.EyeAngles = new Angles( walk.Pitch, walk.Yaw, 0 );
		if ( !walk.Done && _machine.StageSeconds < dir.Deadline )
		{
			pc.WishVelocity = delta.Normal * walk.Speed;
			return;
		}
		dir.Mark = null;
		pc.WishVelocity = Vector3.Zero;
		if ( !dir.Locked ) Release( dir );
	}

	void UpdateScene()
	{
		var m = _machine;
		UpdateSources();
		if ( _engines.Count > 0 ) UpdateEngines();
		if ( m.TitleMode >= 0 )
		{
			if ( Input.Pressed( "jump" ) || Input.Pressed( "attack1" ) || Input.Pressed( "use" ) ) m.Title.Press();
			if ( Scene.Camera is { } titleCamera && titleCamera.IsValid() ) DrawTitle( titleCamera, m.Title );
			return;
		}
		if ( _titleScreen is not null ) ClearTitle();
		DirectWalk( _lead, _player );
		DirectWalk( _second, _partner );
		if ( MissionEnded ) Passive = false;
		if ( PlayerObject()?.Components.Get<PlayerController>() is not { } pc ) return;
		if ( MissionEnded && Piloting ) EndFlight();
		if ( !MissionEnded && Input.Pressed( "flashlight" ) && !_controlLocked )
		{
			if ( LocalPlayer == _player ) SelectDevice( NextTool() );
			else SwitchDevice( _partner, PdEquipment.NextDevice( _partnerGear.Where( id => id != Spy ), _partner.ActiveDevice ) );
		}
		if ( Piloting ) Fly( pc );
		else if ( Throwing && !_controlLocked && !MissionEnded )
		{
			if ( Input.Pressed( "attack2" ) ) UseDevice( true );
			else if ( Input.Pressed( "attack1" ) ) UseDevice( false );
		}
		if ( Scene.Camera is not { } camera || !camera.IsValid() ) return;
		if ( LocalPlayer is { ActiveDevice: 55, Tag: PlayerController tracker } && !HideSight ) DrawTracker( camera, tracker );
		int room = _view?.LastRoom ?? -1;
		if ( _songs is not null ) _songs.AmbientRoom = _environment.Ambient( room );
		UpdateWeather( camera, room );
		float white = System.Math.Max( _player?.TeleportAlpha( m.StageSeconds ) ?? 0, System.Math.Clamp( (_whiteUntil - m.StageSeconds) * 4, 0, 1 ) );
		var overlay = white > 0 ? Color.White.WithAlpha( white ) : Fade;
		if ( overlay.a > 0 && !MissionEnded ) camera.Hud.DrawRect( new Rect( 0, 0, Screen.Width, Screen.Height ), overlay );
	}

	PdTitleScreen _titleScreen;
	Texture _titleImage;
	int _drawnMode = -1, _drawnFrame;

	void DrawTitle( CameraComponent camera, PdTitle title )
	{
		if ( _mount?.Rom is not { } rom ) return;
		_titleScreen ??= new PdTitleScreen( name =>
		{
			try { return PdTitleModel.Load( rom, name ); }
			catch ( System.Exception e )
			{
				Log.Warning( $"Perfect Dark: title model {name} failed to load. {e.Message}" );
				return null;
			}
		} );
		if ( _drawnMode != title.Mode || _drawnFrame != title.Frame )
		{
			var pixels = _titleScreen.Draw( title );
			const int w = PdTitleScreen.Width, h = PdTitleScreen.Height;
			if ( _titleImage is null )
				_titleImage = Texture.Create( w, h ).WithDynamicUsage().WithData( pixels ).Finish();
			else _titleImage.Update( pixels, 0, 0, w, h );
			_drawnMode = title.Mode;
			_drawnFrame = title.Frame;
		}
		float scale = System.Math.Min( Screen.Width / PdTitleScreen.Width, Screen.Height / PdTitleScreen.Height );
		float width = scale * PdTitleScreen.Width, height = scale * PdTitleScreen.Height;
		camera.Hud.DrawRect( new Rect( 0, 0, Screen.Width, Screen.Height ), Color.Black );
		camera.Hud.DrawTexture( _titleImage, new Rect( (Screen.Width - width) / 2, (Screen.Height - height) / 2, width, height ) );
	}

	void ClearTitle()
	{
		_titleImage?.Dispose();
		_titleImage = null;
		_titleScreen = null;
		_drawnMode = -1;
	}

	protected override void OnPreRender()
	{
		if ( _machine is null || MissionEnded || Scene.Camera is not { } camera ) return;
		if ( Piloting && Guard( _camSpy ) is { IsDead: false } drone )
		{
			camera.WorldPosition = drone.WorldPosition + Vector3.Up * 3;
			camera.WorldRotation = _spyRotation.ToRotation();
			_view?.Apply( camera );
			return;
		}
		RenderShot( camera );
	}

	PdOutcome? SceneCommand( PdActor self, int op, int[] a )
	{
		var m = _machine;
		switch ( op )
		{
			case 0x00CF: case 0x016B: case 0x0179: case 0x01D9:
			{
				var settings = PdSoundSettings.Read( op, a );
				var source = settings.Character ? Body( m.Resolve( self, a[1] ) ) : Thing( a[1] )?.GameObject;
				if ( source.IsValid() ) Bind( a[0], source, settings, op == 0x01D9 ? a[2] : -1 );
				break;
			}
			case 0x01A7: return If( !_voices.TryGetValue( a[0], out var speech ) || !speech.IsValid() || speech.IsStopped );
			case 0x01D6:
				if ( _environment.Set( a[0], a[1], a[2] ) ) break;
				switch ( a[1] )
				{
					case 10: EngineSound( 0x608, a[2] ); break;
					case 13: EngineSound( 0x608, 0 ); break;
					case 14: EngineSound( 0x609, a[2] ); break;
					case 15: EngineSound( 0x609, 0 ); break;
					case 11: FollowMusic( 0 ); break;
					case 12: Lights( a[0] ).Fault( a[2] ); break;
					default: return null;
				}
				break;
			case 0x018B: Weather( false, a[0] ); break;
			case 0x01B2: SkyWind = a[0]; break;
			case 0x01B6: Weather( true, a[0] ); break;
			case 0x01CB:
				uint rgba = (uint)a[0];
				_from = Fade;
				_to = new Color( (rgba >> 24) / 255f, ((rgba >> 16) & 255) / 255f, ((rgba >> 8) & 255) / 255f, (rgba & 255) / 255f );
				_fadeStart = m.StageSeconds;
				_fadeEnd = _fadeStart + a[1] / 60f;
				break;
			case 0x01CC: case 0x00E5: return If( m.StageSeconds >= _fadeEnd );
			case 0x01BF:
				if ( m.Resolve( self, a[1] ) is { IsPlayer: true } traveller )
				{
					traveller.SetTeleport( a[0], m.StageSeconds );
					if ( a[0] != 0 && traveller == _player && Play( 0x433, null ) is { } entering ) entering.Pitch = 0.4f;
				}
				break;
			case 0x01C0:
				if ( m.Resolve( self, a[1] ) is not { IsPlayer: true } passing || !passing.TeleportWhite( m.StageSeconds ) ) return PdOutcome.False;
				if ( passing == _player && Play( 0x8055, null ) is { } passingSound ) passingSound.Pitch = 0.4f;
				return PdOutcome.True;
			case 0x00E0: Control( m.Resolve( self, a[0] ), true, a[1] ); break;
			case 0x00E1: Control( m.Resolve( self, a[0] ), false, 0 ); break;
			case 0x01CE: Passive = a[0] != 0; break;
			case 0x0177:
				if ( m.Resolve( self, a[0] ) is { IsPlayer: true } walker && Pad( self, a[1], out var goal ) && Order( walker ) is { } dir )
				{
					if ( Stage == "extraction" && a[1] == 25 ) goal.y -= Units( 100 );
					dir.Mark = goal;
					dir.Pace = a[2];
					dir.Turn = a[3];
					dir.Look = a[4];
					dir.Stop = Units( a[5] );
					dir.Deadline = m.StageSeconds + 10;
				}
				break;
			case 0x0178:
				var subject = m.Resolve( self, a[0] );
				return If( subject is not { IsPlayer: true } || !(subject == _player ? _lead : _second).Mark.HasValue );
			case 0x0174: return If( !Cutscenes || Input.Pressed( "jump" ) || Input.Pressed( "attack1" ) || Input.Pressed( "use" ) );
			case 0x0111:
				_lastShot = a[0];
				_cinematic = true;
				if ( Cutscenes && _mount.Animations is { } anim && a[0] >= 0 && a[0] < anim.All.Count && anim.All[a[0]].HasCamera )
				{
					_fixedCamera = null;
					_cameraTrack = a[0];
					_cameraStart = m.StageSeconds;
					_returnFrames = 0;
				}
				break;
			case 0x0113: return If( OnCameraTrack );
			case 0x00DE:
				if ( Cutscenes && Pad( self, a[0], out var point ) )
				{
					EndCamera();
					var pad = _pads[a[0] == PdMachine.PadPreset ? self.PadPreset : a[0]];
					_fixedCamera = point;
					var forward = ModelBuilding.Point( pad.LookX, pad.LookY, pad.LookZ, 1 );
					if ( forward.Length > 0.01f ) _fixedRotation = Rotation.LookAt( forward.Normal );
				}
				break;
			case 0x0175: ReturnToPlayer( a[0] ); break;
			case 0x00DD: StopCutsceneSounds(); EndCamera(); Control( _player, false, 0 ); Control( _partner, false, 0 ); break;
			case 0x01AF: GrabAfterScene( m.Resolve( self, a[0] ), Thing( a[1] ) ); break;
			case 0x01AD:
				if ( Body( m.Resolve( self, a[0] ) )?.Components.Get<PlayerController>() is { } releasing )
					foreach ( var movable in Scene.GetAllComponents<PdMovable>() ) movable.Release( releasing );
				break;
			case 0x01D5:
				if ( a[0] != 0 )
				{
					foreach ( var actor in _hiddenForScene ) Shown( actor, true );
					_hiddenForScene.Clear();
				}
				else if ( Cutscenes )
					foreach ( var actor in m.Actors.Values )
						if ( (actor.ChrFlags & 0x800400u) == 0 && Guard( actor ) is { IsDead: false } guard && guard.GameObject.Active )
						{
							Shown( actor, false );
							_hiddenForScene.Add( actor );
						}
				break;
			default: return null;
		}
		return PdOutcome.Done;
	}
}
