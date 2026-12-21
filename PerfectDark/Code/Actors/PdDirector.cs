using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>
/// Runs a level's scripts. One of these sits on each level the mount builds. When the level
/// starts it reads the level's scripts from the ROM, gives every placed character and every
/// self-starting script a runner in a <see cref="PdMachine"/>, and from then on steps the
/// machine sixty times a second. It is the machine's world: whatever a script asks of
/// characters, objects, doors, sound or the player is carried out here, in s&box's terms.
///
/// The machine does the scripts' own bookkeeping exactly. What is done here falls into three
/// kinds, and the log says how much of each a level used:
///   done      - carried out: sounds and speech, messages, doors, objects appearing, vanishing
///               and being flagged, characters appearing, vanishing, moving, dying, being told
///               to fight, distances, rooms, line of sight.
///   accepted  - the script continues without applying the requested effect.
///   unknown   - not acted on at all. Counted by the machine and listed in the log.
///
/// Characters are s&box NPCs. The game's own guard behaviour (taking cover, dodging, working in
/// squads) is native code in the game, not script, and is not rebuilt: a character told to
/// attack fights with s&box's stock combat.
/// </summary>
public sealed partial class PdDirector : Component, IPdWorld, Component.IDamageable.IEvents
{
	[Property] public string Stage { get; set; }
	[Property] public int SetupFile { get; set; } = -1;
	[Property] public int PadsFile { get; set; } = -1;
	[Property] public int GeometryFile { get; set; } = -1;

	/// <summary>The game counts a script's distances in tens of its own units.</summary>
	const float Tens = 10;

	/// <summary>The most machine ticks to catch up in one frame after a hitch.</summary>
	const int MostTicksAFrame = 4;

	PdMachine _machine;
	readonly List<PdLiftMover> _lifts = new();
	internal bool RunsLifts => _machine is not null && !IsProxy && Enabled && GameObject.Active;
	GameMount _mount;
	List<PdPad> _pads = new();
	PdLevel _rooms;
	Dictionary<int, int> _tags = new();
	Dictionary<int, int[]> _routes = new();
	SoundHandle _music, _background;
	PdMusicState _songs;
	int _stage = -1;
	int _subdued;
	PdIntro _intro;
	BaseInventoryComponent _inventory;
	readonly HashSet<(int Player, int Kind)> _equipped = new();
	int _playingMain = -1, _playingUnder = -1;

	/// <summary>Starts and stops songs so that what plays is what the music state says should.</summary>
	void FollowMusic( float seconds )
	{
		if ( _songs is null ) return;
		_songs.Tick( seconds );
		if ( _songs.Main != _playingMain ) (_music, _playingMain) = (Song( _music, _songs.Main, "main" ), _songs.Main);
		if ( _songs.Under != _playingUnder ) (_background, _playingUnder) = (Song( _background, _songs.Under, "under" ), _songs.Under);
	}

	SoundHandle Song( SoundHandle old, int track, string layer )
	{
		if ( old.IsValid() ) old.Stop( 0.5f );
		if ( track < 0 || _mount is null ) return null;
		Log.Info( $"Perfect Dark: {Stage} music: song {track} on the {layer} layer" );
		return SoundFile.Load( $"mount://{_mount.Ident}/music/{track:000}.vsnd" ) is { } song ? Sound.PlayFile( song ) : null;
	}
	readonly Dictionary<int, PdThing> _things = new();
	readonly Dictionary<int, PdGuard> _guards = new();
	readonly Dictionary<int, List<string>> _text = new();
	readonly Dictionary<int, long> _accepted = new();
	readonly Dictionary<int, long> _done = new();
	readonly Dictionary<int, SoundHandle> _channels = new();
	readonly Dictionary<int, int> _channelSound = new();

	/// <summary>The most characters scripts may have brought in and still have alive at once.</summary>
	const int MostSpawned = 40;
	PdActor _player;
	float _owed;
	TimeSince _reported;
	int _spawned;

	protected override void OnStart()
	{
		if ( IsProxy ) return;

		try
		{
			if ( !PdGun.Scripts )
			{
				Log.Info( $"Perfect Dark: {Stage}: scripts are switched off (perfectdark.scripts 0)" );
				return;
			}

			_mount = GameMount.Current ?? Sandbox.Mounting.Directory.Get( "perfectdark" ) as GameMount;
			if ( _mount?.Rom is not { } rom || SetupFile < 0 )
			{
				Log.Warning( $"Perfect Dark: {Stage}: no ROM or no setup file, so its scripts are not run" );
				return;
			}

			var setup = rom.ReadFile( SetupFile );
			if ( PadsFile >= 0 )
			{
				var padsFile = rom.ReadFile( PadsFile );
				_pads = PdPads.Read( padsFile );
				_waypoints = PdWaypoints.Read( padsFile );
				_coverPoints = PdCover.Read( padsFile );
			}
			if ( GeometryFile >= 0 ) _rooms = PdLevelReader.Read( rom.RawFile( GeometryFile ).ToArray(), _ => (0, 0) );
			if ( _rooms is not null && GetComponent<PdRoomView>() is { TilesFile: >= 0 } view )
			{
				var tiles = view.Floors ?? PdFloor.FromTiles( rom.ReadFile( view.TilesFile ) );
				foreach ( var pad in _pads ) pad.Room = _rooms.PadRoom( pad, tiles );
			}
			_intro = PdSetup.ReadIntro( setup );
			_view = GetComponent<PdRoomView>();
			if ( _view.IsValid() )
			{
				_view.Scanner = PdStages.ScannerRange( rom.DataSegment, GeometryFile, PadsFile, SetupFile );
				_view.ScanMaterial = _mount.Materials.Numbered( -1, false, false, MaterialCache.Draw.Blend );
			}
			_tags = PdSetup.ReadTags( setup );
			_routes = PdSetup.ReadPaths( setup );

			var lengths = PdScripts.ReadLengths( rom.DataSegment );
			var level = PdScripts.ReadLevel( setup, lengths );
			_machine = new PdMachine( level, PdScripts.ReadShared( rom.DataSegment, lengths ), lengths, this );

			// A moving platform can be disabled by the first few instructions.
			// Keep its 60 Hz steps interleaved with the script, including when
			// several steps fit in one physics update.
			foreach ( var lift in Scene.GetAllComponents<PdLiftMover>() )
			{
				lift.Director = this;
				_lifts.Add( lift );
			}

			// Hidden ones too: what characters carry is there from the start, out of sight.
			foreach ( var go in Scene.GetAllObjects( false ) )
				if ( go.Components.Get<PdThing>( FindMode.EverythingInSelf ) is { } thing ) _things[thing.Index] = thing;

			foreach ( var thing in _things.Values )
				if ( thing.Kind == PdPlacedObject.Mine && thing.WeaponNumber == 33 ) _proxies.Add( thing );

			foreach ( var (trigger, intact, broken) in PdSetup.ReadScenery( setup ) )
			{
				if ( !_things.TryGetValue( trigger, out var source ) ) continue;
				if ( intact >= 0 && !_things.ContainsKey( intact ) || broken >= 0 && !_things.ContainsKey( broken ) ) continue;
				_scenery[source] = (_things.GetValueOrDefault( intact ), _things.GetValueOrDefault( broken ));
				if ( broken >= 0 ) _things[broken].GameObject.Enabled = false;
			}

			// The isotope sits inside a second, pressable piece of laboratory
			// equipment. Both parts must inspect the same objective.
			if ( Stage == "investigation" && Thing( 57 ) is { Pad: 344 } isotope )
			{
				foreach ( var part in _things.Values )
					if ( part.Pad == 343 && part.WorldPosition.Distance( isotope.WorldPosition ) < 90 )
						part.InspectionTarget = isotope;
			}

			_player = _machine.AddPlayer( 5000 );
			SyncPlayers();

			int people = 0;
			foreach ( var guard in Scene.GetAllComponents<PdGuard>() )
			{
				if ( guard.Number < 0 || !guard.Placed ) continue;
				Enrol( guard, guard.Number, guard.Script );
				people++;
			}

			EnrolHovercars( setup );

			foreach ( var script in level )
			{
				var commands = PdScripts.Walk( script, lengths ).ToArray();
				foreach ( var (tag, tool) in PdEquipment.Terminals( commands ) ) _terminals[tag] = tool;
				foreach ( var cmd in commands )
					if ( cmd.Number == 0x005F ) _attachments.Add( (cmd.Args[0], cmd.Args[1]) );
			}

			_machine.Objectives.AddRange( PdSetup.ReadObjectives( setup ) );
			_machine.ObjectState = ObjectiveNeed;
			foreach ( var objective in _machine.Objectives )
				foreach ( var (kind, tag) in objective.Needs )
					if ( kind == PdObjective.CollectObject && Thing( tag ) is { Kind: PdPickup.Weapon } item )
						item.MissionPickup = true;
			_standing = new int[_machine.Objectives.Count];
			_machine.Difficulty = System.Math.Clamp( PdGun.Difficulty, 0, 3 );

			// Only the objectives asked of this difficulty are listed, numbered as the player sees them.
			_numbered = new int[_machine.Objectives.Count];
			int line = 0;
			for ( int i = 0; i < _numbered.Length; i++ )
			{
				var objective = _machine.Objectives[i];
				if ( !objective.Applies( _machine.Difficulty ) ) continue;
				_numbered[i] = ++line;
				if ( Text( objective.Text ) is { } words ) _briefing.Add( $"Objective {line}: {words}" );
			}

			// The level's own songs: its theme, and its track of background sound under it.
			int number = PdStages.NumberOf( rom.DataSegment, GeometryFile, PadsFile, SetupFile );
			_stage = number;
			_translation = PdStages.Translation( rom.DataSegment, GeometryFile, PadsFile, SetupFile );
			var (theme, background, danger) = PdStages.Music( rom.DataSegment, number );
			_songs = new PdMusicState( theme, background, danger );     // started by the level's scripts, as in the game
			Log.Info( $"Perfect Dark: {Stage}: stage {number:x}, theme {theme}, background {background}, danger {danger}" );

			_machine.StartLevelScripts();
			Log.Info( $"Perfect Dark: {Stage}: running {level.Count} scripts; {people} characters and {_machine.Actors.Count - people - 1} level runners; {_things.Count} objects, {_tags.Count} tags, {_pads.Count} pads" );
		}
		catch ( System.Exception e )
		{
			_machine = null;
			Log.Warning( $"Perfect Dark: {Stage}: scripts could not be started: {e.GetType().Name}: {e.Message}" );
		}
	}

	// Hidden actors still belong to their lift, but never obstruct its doors.
	readonly HashSet<PdGuard> _hiddenRiders = new();
	internal IEnumerable<PdGuard> HiddenRiders => _hiddenRiders;

	PdActor Enrol( PdGuard guard, int number, int script )
	{
		var actor = _machine.Add( number, script );
		actor.Tag = guard;
		actor.Team = guard.Team;
		actor.Squadron = guard.Squadron;
		actor.NaturalAnim = guard.NaturalAnim;
		actor.VerticalAngle = guard.VerticalAngle;
		actor.TeamScanDistance = guard.TeamScanDistance;
		actor.Settings[0x0092] = guard.HearScale;
		actor.Settings[0x0093] = guard.ViewDistance;
		guard.Scripted = true;
		guard.Actor = actor;
		if ( guard.Chair >= 0 && _tags.ContainsKey( guard.Chair ) ) Thing( guard.Chair )?.Sit( guard );
		actor.Renumbered = (before, after) =>
		{
			// A script can turn a randomly selected crewman into a named character.
			// Keep the same body, carried objects and active sound across that change.
			if ( _guards.TryGetValue( before, out var old ) && old == guard ) _guards.Remove( before );
			_guards[after] = guard;
			guard.Number = after;
			if ( _voices.Remove( before, out var voice ) ) _voices[after] = voice;
			if ( _cover.Remove( before, out var cover ) ) _cover[after] = cover;
			if ( _lastSpoke.Remove( before, out var time ) ) _lastSpoke[after] = time;
			if ( _hearing.Remove( before ) ) _hearing.Add( after );
			if ( _nearMiss.Remove( before ) ) _nearMiss.Add( after );
			foreach ( var thing in _things.Values )
				if ( thing.IsValid() && thing.HeldBy == before ) thing.HeldBy = after;
		};
		actor.VisibilityChanged = visible =>
		{
			if ( !guard.IsValid() || guard.IsDead || actor.Subdued ) return;
			guard.GameObject.Enabled = visible;
			if ( visible ) _hiddenRiders.Remove( guard );
			else _hiddenRiders.Add( guard );
		};
		actor.ShotState = () => guard.IsValid()
			? (guard.MaxHealth, guard.Health, guard.Disarmed || guard.LooseGun.IsValid(), guard.CurrentAnimation)
			: default;
		guard.Hurt = () => { _machine?.Shot( actor ); Witnessed( actor, false ); };
		guard.Died = () => Killed( actor );
		guard.KnockedOut = () =>
		{
			_subdued++;
			actor.Subdued = true;
			DropItems( actor );
		};
		_guards[number] = guard;
		if ( guard.IsCamSpy ) _camSpy = actor;
		return actor;
	}

	[ConVar( "perfectdark.tracechr", Help = "Report the named character number's active script, position and behaviour. Use -1 to stop." )]
	public static int TraceCharacter { get; set; } = -1;
	float _traceAfter;

	protected override void OnFixedUpdate()
	{
		if ( _machine is null || IsProxy ) return;

		_owed += Time.Delta * 60;
		int ticks = System.Math.Min( (int)_owed, MostTicksAFrame );
		_owed = System.Math.Min( _owed - ticks, MostTicksAFrame );

		try
		{
			if ( ticks > 0 )
			{
				SyncPlayers();
				// A mount may be initialized before the host spawns its pawn.
				// Run the opening scene, timers and equipment against a real player.
				if ( _machine.StageSeconds == 0 && !Stage.StartsWith( "mp_" ) && Body( _player ) is null ) return;
				SampleTargets( ticks );
			}
			PrepareLoadout( _player, ref _inventory );
			if ( _partner is not null ) PrepareLoadout( _partner, ref _partnerInventory );
			for ( int i = 0; i < ticks; i++ )
			{
				Listen();
				TickLights();
				_machine.Tick();
				foreach ( var lift in _lifts )
					if ( lift.IsValid() && lift.Enabled && lift.GameObject.Active ) lift.Step();
				TickHovercars();
				TickOrdnance();
			}
			UpdateSimulants();
			if ( TraceCharacter >= 0 && _machine.StageSeconds >= _traceAfter && _machine.Actors.TryGetValue( TraceCharacter, out var traced ) )
			{
				_traceAfter = _machine.StageSeconds + 1;
				var watching = Guard( traced );
				Log.Info( $"Perfect Dark: trace {Stage} #{traced.Number} list {traced.Script:X}/{traced.Offset} shot {traced.ShotScript:X} pos {Body( traced )?.WorldPosition} move {watching?.IsMoving} attack {watching?.Attacking} anim {watching?.IsPlaying} disarmed {watching?.Disarmed} target {traced.Target} timer {traced.Timer}{watching?.WalkStatus}" );
			}
			FollowMusic( ticks / 60f );
		}
		catch ( System.Exception e )
		{
			Log.Warning( $"Perfect Dark: {Stage}: scripts stopped: {e.GetType().Name}: {e.Message}" );
			_machine = null;
			return;
		}

		if ( _checked > 0.5f ) CheckObjectives();
		if ( _reported > 20 ) Report();
	}

	/// <summary>The level script requested an ending. Keep the mounted scene open for exploration.</summary>
	public bool MissionEnded { get; private set; }
	public bool MissionSucceeded { get; private set; }

	int[] _standing = System.Array.Empty<int>(), _numbered = System.Array.Empty<int>();
	TimeSince _checked;

	/// <summary>What an objective needs of an object or a place, as far as this can tell.</summary>
	bool ObjectiveNeed( int kind, int about )
	{
		switch ( kind )
		{
			case PdObjective.DestroyObject: return Thing( about ) is { Destroyed: true };
			case PdObjective.CollectObject: return Thing( about ) is { Collected: true };
			case PdObjective.Holograph: return Thing( about ) is { Inspected: true };
			case PdObjective.EnterRoom: return Place( _player, out var at ) && InRoom( _player, at, 10000 + about );
		}
		return false;
	}

	/// <summary>Says so when an objective is completed or failed.</summary>
	void CheckObjectives()
	{
		_checked = 0;
		for ( int i = 0; i < _standing.Length && i < _machine.Objectives.Count; i++ )
		{
			if ( i >= _numbered.Length || _numbered[i] == 0 ) continue;
			int now = _machine.Objectives[i].Status( _machine.StageFlags, _machine.Difficulty, ObjectiveNeed );
			if ( now == _standing[i] ) continue;
			_standing[i] = now;
			if ( now == PdObjective.Complete ) Say( $"Objective {_numbered[i]} completed" );
			else if ( now == PdObjective.Failed ) Say( $"Objective {_numbered[i]} failed" );
		}
	}

	protected override void OnDestroy()
	{
		if ( _machine is not null ) Report();
		foreach ( var charge in _landed ) if ( charge.Model.IsValid() ) charge.Model.Destroy();
		foreach ( var shot in _shots ) if ( shot.Model.IsValid() ) shot.Model.Destroy();
		foreach ( var flash in _expire ) if ( flash.Object.IsValid() ) flash.Object.Destroy();
		if ( Piloting ) EndFlight();
		Release( _lead );
		Release( _second );
		foreach ( var engine in _engines.Values ) if ( engine.Handle.IsValid() ) engine.Handle.Stop( 0.1f );
		foreach ( var sound in _channels.Values ) if ( sound.IsValid() ) sound.Stop( 0.1f );
		if ( _music.IsValid() ) _music.Stop( 0.2f );
		if ( _background.IsValid() ) _background.Stop( 0.2f );
		ClearTitle();
		StopWeather();
	}

	/// <summary>Execution counts for checking which paths a playthrough actually visited.</summary>
	public string ScriptCounts() => _machine is null ? "" :
		string.Join( " ", _machine.Ran.OrderBy( c => c.Key ).Select( c => $"{c.Key:x4}={c.Value}" ) );

	/// <summary>Says in the log how much of what the scripts asked for was done, accepted, or unknown.</summary>
	void Report()
	{
		_reported = 0;
		Log.Info( $"Perfect Dark: {Stage} progress {string.Join( ",", _machine.Objectives.Where( o => o.Applies( _machine.Difficulty ) ).Select( o => _machine.ObjectiveStatus( o.Index ) ) )} ended={MissionEnded} success={MissionSucceeded}" );
		long own = 0, done = 0, accepted = 0, unknown = 0;
		foreach ( var (number, count) in _machine.Ran ) own += count;
		foreach ( var count in _done.Values ) done += count;
		foreach ( var count in _accepted.Values ) accepted += count;
		foreach ( var count in _machine.NotHandled.Values ) unknown += count;
		own -= done + accepted + unknown;

		string Names( IEnumerable<KeyValuePair<int, long>> counts ) => string.Join( ", ", counts.OrderByDescending( c => c.Value ).Take( 14 )
			.Select( c => $"{(PdScriptCatalog.TryGet( c.Key, out var shape ) ? shape.Name : c.Key.ToString( "x4" ))} x{c.Value}" ) );

		Log.Info( $"Perfect Dark: {Stage} scripts after {_machine.StageSeconds:0} s: {own} commands of the scripts' own, {done} done here, {accepted} accepted without effect, {unknown} unknown; stage flags {_machine.StageFlags:x8}; {_spawned} characters spawned" );
		if ( unknown > 0 ) Log.Info( $"Perfect Dark: {Stage} unknown: {Names( _machine.NotHandled.Select( c => new KeyValuePair<int, long>( c.Key, c.Value ) ) )}" );
		if ( accepted > 0 ) Log.Info( $"Perfect Dark: {Stage} accepted: {Names( _accepted )}" );
		if ( done > 0 ) Log.Info( $"Perfect Dark: {Stage} done: {Names( _done )}" );
		Log.Info( $"Perfect Dark: {Stage} sounds asked for {_soundsAsked}, started {_soundsStarted}" );
	}

	// Where things are

	bool Pad( PdActor self, int number, out Vector3 place )
	{
		if ( number == PdMachine.PadPreset ) number = self.PadPreset;
		place = default;
		if ( number < 0 || number >= _pads.Count ) return false;
		var pad = _pads[number];
		place = ModelBuilding.Point( pad.X, pad.Y, pad.Z, ModelBuilding.Inches );
		return true;
	}

	GameObject PlayerObject()
	{
		if ( _player?.Tag is PlayerController controller && controller.IsValid() ) return controller.GameObject;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() ) return player.GameObject;
		return null;
	}

	/// <summary>The object in the world a runner stands for: an NPC, or the player. Null for the level's unseen runners.</summary>
	GameObject Body( PdActor actor )
	{
		if ( actor is null ) return null;
		if ( actor.Number >= FirstHovercar && Hovercar( actor ) is { } car ) return car.GameObject;
		if ( actor.IsPlayer ) return actor.Tag is PlayerController player && player.IsValid() ? player.GameObject : null;
		return actor.Tag is PdGuard guard && guard.IsValid() ? guard.GameObject : null;
	}

	PdGuard Guard( PdActor actor ) => actor?.Tag is PdGuard guard && guard.IsValid() ? guard : null;

	bool Place( PdActor actor, out Vector3 place )
	{
		var body = Body( actor );
		place = body.IsValid() ? body.WorldPosition : default;
		return body.IsValid();
	}

	// bondwalk stores the player's prop at eye height. Script pads,
	// particularly small pressure plates, use that position for range checks.
	bool PadOrigin( PdActor actor, out Vector3 position )
	{
		if ( actor?.Tag is PlayerController pc && pc.IsValid() )
		{
			position = pc.EyePosition;
			return true;
		}
		return Place( actor, out position );
	}

	readonly HashSet<int> _missing = new();

	/// <summary>
	/// The object a script's number names. Null if the level has no such thing in s&box: it was
	/// one of the objects that could not be placed. That is said once in the log, and is not the
	/// same as destroyed.
	/// </summary>
	PdThing Thing( int tag )
	{
		if ( _tags.TryGetValue( tag, out int index ) && _things.TryGetValue( index, out var thing ) && thing.IsValid() ) return thing;
		if ( _missing.Add( tag ) ) Log.Info( $"Perfect Dark: {Stage}: scripts name object {tag}, which is not in the level here" );
		return null;
	}

	PdActor _camSpy;
	readonly System.Random _shuffle = new();

	const int Unarmed = 1;     // WEAPON_UNARMED

	PdDoorMover Door( int tag ) => Thing( tag )?.GetComponent<PdDoorMover>();

	static float Units( float gameUnits ) => gameUnits * ModelBuilding.Inches;

	/// <summary>The room a place is in, by the rooms' extents. Scripts give a room number, or 10000 plus a pad whose room is meant.</summary>
	bool InRoom( PdActor self, Vector3 place, int roomOrPad )
	{
		if ( _rooms is null ) return false;
		var p = place / ModelBuilding.Inches;
		float x = p.y, y = p.z, z = p.x;     // back from s&box's axes to the game's
		const float slack = 20;

		if ( roomOrPad >= 10000 )
		{
			if ( !Pad( self, roomOrPad - 10000, out var padPlace ) ) return false;
			var q = padPlace / ModelBuilding.Inches;
			int room = _rooms.RoomAt( q.y, q.z, q.x, slack );
			return room >= 0 && _rooms.InRoom( room, x, y, z, slack );
		}
		return _rooms.InRoom( roomOrPad, x, y, z, slack );
	}

	/// <summary>
	/// Whether a character notices its target, as chrCheckCanSeeTarget decides: within its vision
	/// range (its setting x 100 units, or 200 close up) and within 110 degrees of where it faces;
	/// the further off and the further away, the smaller the chance on any one look; then a clear line.
	/// </summary>
	bool Notices( PdActor self )
	{
		var me = Body( self );
		var target = Body( _machine.Resolve( self, PdMachine.TargetPerson ) );
		if ( !me.IsValid() || !target.IsValid() ) return false;

		var to = target.WorldPosition - me.WorldPosition;
		float distance = to.Length / ModelBuilding.Inches;
		float vision = self.Settings.TryGetValue( 0x0093, out int v ) ? v * 100f : 3000f;
		float angle = System.MathF.Acos( System.Math.Clamp( Vector3.Dot( to.WithZ( 0 ).Normal, me.WorldRotation.Forward.WithZ( 0 ).Normal ), -1, 1 ) );
		const float wide = 1.9195565f, glance = 0.7852731f;

		if ( angle >= wide || (distance >= vision && distance >= 200) ) return false;

		int odds = (int)(distance * 0.001875f);
		if ( angle > glance ) odds *= 1 + (int)((angle - glance) * 3.8203268f);
		if ( Game.Random.Int( 0, odds ) != 0 ) return false;

		bool sees = CanSee( me, target );
		return sees;
	}

	bool CanSee( GameObject from, GameObject to )
	{
		if ( !from.IsValid() || !to.IsValid() ) return false;
		if ( to.Components.Get<PdGuard>()?.Actor?.Cloaked == true ) return false;
		if ( to.Components.Get<PlayerController>() is { } target && (target == _partner?.Tag ? _partner : _player)?.Cloaked == true ) return false;
		var a = from.GetComponent<PdGuard>()?.AimPoint( true ) ?? from.WorldPosition + Vector3.Up * 60;
		var b = to.GetComponent<PdGuard>()?.AimPoint() ?? to.WorldPosition + Vector3.Up * 50;
		var trace = Scene.Trace.Ray( a, b ).IgnoreGameObjectHierarchy( from ).IgnoreGameObjectHierarchy( to ).WithoutTags( "trigger" ).Run();
		return !trace.Hit;
	}

	// Sound and words

	SoundEvent Effect( int number ) => number >= 1 ? GameResource.Load<SoundEvent>( $"mount://{_mount.Ident}/sounds/sfx/{number:0000}.vsnd/play.sound" ) : null;

	/// <summary>Plays a sound the way the game names it: an effect by number, or a spoken line by its file.</summary>
	int _soundsAsked, _soundsStarted;

	SoundHandle Play( int name, Vector3? at )
	{
		_soundsAsked++;
		var handle = Start( name, at );
		if ( handle is not null ) _soundsStarted++;
		return handle;
	}

	SoundHandle Start( int name, Vector3? at )
	{
		if ( name <= 0 || name == 0xFFFF || _mount?.Rom is not { } rom ) return null;
		var where = at ?? Scene.Camera?.WorldPosition ?? WorldPosition;

		if ( PdSoundMap.IsSpeech( rom.DataSegment, name, out int file ) )
		{
			if ( file <= 0 || file >= rom.FileCount ) return null;
			string line = GameMount.PlainName( rom.FileName( file ) );
			return SoundFile.Load( $"mount://{_mount.Ident}/sounds/speech/{line}.vsnd" ) is { } spoken ? Sound.PlayFile( spoken ) : null;
		}

		return Effect( PdSoundMap.Resolve( rom.DataSegment, name ) ) is { } effect ? Sound.Play( effect, where ) : null;
	}

	/// <summary>Puts one of the game's own lines on screen, by its text number.</summary>
	public void Tell( int number ) { if ( Text( number ) is { } words ) Say( words ); }

	string Text( int number )
	{
		if ( number <= 0 || number == 0xFFFF || _mount?.Rom is not { } rom ) return null;
		var (bank, index) = PdText.Split( number );
		if ( !_text.TryGetValue( bank, out var strings ) )
		{
			int file = PdText.FileOfBank( rom.DataSegment, bank );
			strings = _text[bank] = file > 0 && file < rom.FileCount ? PdText.Read( rom.ReadFile( file ) ) : new();
		}
		return index < strings.Count && strings[index].Length > 0 ? strings[index] : null;
	}

	readonly List<string> _briefing = new();
	sealed class Caption
	{
		public string Text, Wrapped;
		public float Width, Size;
		public RealTimeUntil Gone;

		public string Layout( float width, float size )
		{
			if ( Width == width && Size == size && Wrapped != null ) return Wrapped;
			Width = width;
			Size = size;
			Wrapped = PdCast.Wrap( Text, width, s => new TextRendering.Scope( s, Color.White, size ).Measure().x );
			return Wrapped;
		}
	}

	readonly List<Caption> _messages = new();

	void Say( string text )
	{
		if ( string.IsNullOrWhiteSpace( text ) ) return;
		text = text.Replace( "|", "" ).Trim();
		if ( _messages.Count > 0 && _messages[^1].Text == text ) return;     // said already and still up
		Log.Info( $"Perfect Dark: {Stage} message: {text.Replace( '\n', ' ' )}" );
		_messages.Add( new Caption { Text = text, Gone = System.Math.Clamp( 2 + text.Length * 0.06f, 3, 9 ) } );
		if ( _messages.Count > 4 ) _messages.RemoveAt( 0 );
	}

	// A narrow leaf or the seam between two doors is easy to miss.
	// Keep normal presses first, then sample either side of the aim ray.
	void TryDoor()
	{
		foreach ( var pc in Scene.GetAllComponents<PlayerController>() )
		{
			if ( pc.IsProxy || !pc.EnablePressing || pc.Hovered.IsValid() || pc.Pressed.IsValid() ||
				!Input.Pressed( string.IsNullOrEmpty( pc.UseButton ) ? "use" : pc.UseButton ) ) continue;
			var eye = pc.EyePosition;
			var aim = pc.EyeAngles.ToRotation();
			foreach ( float offset in new[] { 0f, -10f, 10f, -24f, 24f } )
			{
				var hit = Scene.Trace.Ray( eye, eye + aim.Forward * 110 + aim.Right * offset )
					.IgnoreGameObjectHierarchy( pc.GameObject ).WithoutTags( "trigger" ).Run();
				if ( !hit.Hit || !hit.GameObject.IsValid() || hit.GameObject.GetComponent<PdDoorMover>() is not { Laser: false } door ) continue;
				pc.StartPressing( door );
				break;
			}
		}
	}

	protected override void OnUpdate()
	{
		if ( !MissionEnded && !Cinematic && !_lead.Locked ) TryDoor();
		if ( _machine is not null && !IsProxy ) { UpdateScene(); UpdatePerformance(); }
		_messages.RemoveAll( m => m.Gone );
		if ( !MissionEnded && _machine is { } m && PdCast.TimerVisible( m.CountdownShown, _lead.Locked, _lead.Flags ) )
		{
			var origin = new Vector2( Screen.Width * 0.5f, Screen.Height * 0.075f );
			var colour = m.CountdownSeconds < 10 ? new Color( 1, 0.24f, 0.1f ) : new Color( 0.3f, 1, 0.45f );
			var digits = PdCast.Clock( m.CountdownSeconds );
			DebugOverlay.ScreenText( origin + new Vector2( 1, 1 ), digits, 22, TextFlag.CenterTop, Color.Black, 0 );
			DebugOverlay.ScreenText( origin, digits, 22, TextFlag.CenterTop, colour, 0 );
		}
		if ( _lead.Locked && (_lead.Flags & 2) == 0 ) return;
		if ( _briefing.Count > 0 && _machine is { StageSeconds: > 0.25f } && !Cinematic && PlayerObject().IsValid() )
		{
			foreach ( var line in _briefing ) Say( line );
			_briefing.Clear();
		}
		float y = System.Math.Max( 72, Screen.Height * 0.075f + 32 );
		float size = System.Math.Clamp( Screen.Height / 38f, 15, 28 );
		float width = Screen.Width * 0.8f;
		if ( Cinematic )
		{
			int lines = 0;
			foreach ( var message in _messages ) lines += 1 + message.Layout( width, size ).Count( c => c == '\n' );
			y = System.Math.Max( y, Screen.Height * 0.91f - (size + 5) * lines );
		}
		foreach ( var message in _messages )
		{
			var text = message.Layout( width, size );
			DebugOverlay.ScreenText( new Vector2( Screen.Width * 0.5f, y ), text, size, TextFlag.CenterTop, Color.White, 0 );
			y += (size + 5) * (1 + text.Count( c => c == '\n' ));
		}
	}

	// Characters coming and going

	bool Reinforce( PdActor self, PdActor original, int script, int flags )
	{
		if ( original is null || (original.ChrFlags & 2) == 0 ||
			Guard( original ) is not { IsDead: false } source || source.BodyFile <= 0 ) return false;
		if ( (flags & 0x10) == 0 && OnScreen( source, true ) ) return false;
		var point = source.WorldPosition;
		if ( source.GameObject.Active )
		{
			if ( !StepTo( source, point + source.WorldRotation.Backward * 40, out var clear ) &&
				!StepTo( source, point + source.WorldRotation.Right * 40, out clear ) ) return false;
			point = clear;
		}
		if ( !SpawnFiles( self, source.BodyFile, source.HeadFile, point, script ) ||
			!_machine.Actors.TryGetValue( self.PersonPreset, out var child ) || Guard( child ) is not { } guard ) return false;
		original.LinkClone( child, flags );
		guard.WorldRotation = source.WorldRotation;
		(guard.Team, guard.Squadron, guard.Voice) = (source.Team, source.Squadron, source.Voice);
		if ( source.HeldNumber > 1 && _mount.WeaponFiles.TryGetValue( source.HeldNumber, out int file ) )
			GiveWeapon( guard, _mount.ModelTable.FindIndex( row => row.File == file ), source.HeldNumber, 0 );
		return true;
	}

	bool Spawn( PdActor self, int bodyRow, int headRow, Vector3 place, int script )
	{
		var bodies = _mount.Bodies;
		if ( bodyRow < 0 || bodyRow >= bodies.Count ) return false;
		int head = headRow >= 0 && headRow < bodies.Count && headRow != 0xFF ? bodies[headRow].File : 0;
		return SpawnFiles( self, bodies[bodyRow].File, head, place, script );
	}



	bool SpawnFiles( PdActor self, int bodyFile, int headFile, Vector3 place, int script )
	{
		int alive = 0;
		foreach ( var (number_, each) in _guards ) if ( number_ >= 2000 && each.IsValid() && !each.IsDead ) alive++;
		if ( alive >= MostSpawned ) return false;

		// Scripts number the characters they spawn themselves afterwards; until then it needs one nobody has.
		int number = 2000 + _spawned;
		while ( _machine.Actors.ContainsKey( number ) ) number++;

		var go = new GameObject( true, $"{_mount.Rom.FileName( bodyFile )} {number}" ) { Parent = GameObject };
		go.WorldPosition = place;
		var guard = GuardBuilder.Build( _mount, go, $"mount://{_mount.Ident}/maps/{Stage}.scene/spawn{number}", bodyFile, headFile, go.Name );
		if ( guard is null )
		{
			go.Destroy();
			return false;
		}

		guard.IsCamSpy = _mount.Bodies.Count > 0x6c && _mount.Bodies[0x6c].File == bodyFile;
		guard.Number = number;
		guard.Placed = true;
		if ( Networking.IsActive ) go.NetworkSpawn();
		var actor = Enrol( guard, number, script );
		self.PersonPreset = actor.Number;     // the game leaves the newcomer as the spawner's "preset"
		_spawned++;
		return true;
	}

	/// <summary>A character brought in or taken out of play: out of play it is not seen and its script does not run.</summary>
	void Shown( PdActor actor, bool shown )
	{
		if ( actor is null || actor.IsPlayer || actor.Subdued ) return;
		if ( !shown ) _hiddenForScene.Remove( actor );
		if ( Body( actor ) is { } body ) body.Enabled = shown;
		if ( shown ) actor.ChrFlags &= ~0x400u; else actor.ChrFlags |= 0x400u;
	}

	bool Dead( PdActor actor ) => actor is null || actor.Subdued || (!actor.IsPlayer && !actor.Unseen && (Guard( actor ) is not { } guard || guard.IsDead));

	// The machine's world

	public PdOutcome Do( PdMachine machine, PdActor self, in PdCommand command )
	{
		var outcome = Carry( machine, self, command, out bool effect );
		if ( outcome != PdOutcome.NotHandled )
		{
			var counts = effect ? _done : _accepted;
			counts[command.Number] = counts.GetValueOrDefault( command.Number ) + 1;
		}
		return outcome;
	}

	static PdOutcome If( bool yes ) => yes ? PdOutcome.True : PdOutcome.False;

	/// <summary>
	/// Carries out one command. "effect" is false for commands taken as done with nothing to show
	/// for it. Argument orders are those of <see cref="PdScriptCatalog"/>.
	/// </summary>
	PdOutcome Carry( PdMachine m, PdActor self, in PdCommand c, out bool effect )
	{
		var a = c.Args;
		effect = true;
		var me = Guard( self );
		if ( CarryHovercar( self, c.Number, a ) is { } driven ) return driven;

		switch ( c.Number )
		{
			// Sound
			case 0x00CE: Channel( a[1], a[0], null ); return PdOutcome.Done;
			case 0x017C: Assign( a[1], a[0] ); return PdOutcome.Done;
			case 0x00D3: StopChannel( a[0] ); return PdOutcome.Done;
			case 0x0138: return If( !OnAir( a[0] ) );
			case 0x00D0: { if ( Pad( self, a[1], out var from ) ) Play( a[2], from ); return PdOutcome.Done; }

			// Words on screen, and spoken
			case 0x00CB: Say( Text( a[1] ) ); return PdOutcome.Done;
			case 0x00CC: Say( Text( a[1] ) ); return PdOutcome.Done;
			case 0x01A4: if ( a[0] == 0 || a[0] == 1 ) Say( Text( a[2] ) ); return PdOutcome.Done;
			case 0x00CD: _lastSpoke[self.Number] = m.StageSeconds; Say( Text( a[1] ) ); _voices[self.Number] = Channel( a[3], a[2], null ); return PdOutcome.Done;

			// Doors
			case 0x006C: Door( a[0] )?.Ask( true, true ); return PdOutcome.Done;
			case 0x006D: Door( a[0] )?.Ask( false, true ); return PdOutcome.Done;
			case 0x00E8: Door( a[0] )?.SnapOpen(); return PdOutcome.Done;
			// Locks are the door's key flags, the same ones keys answer (aiLockDoor, aiUnlockDoor, aiIfDoorLocked).
			case 0x0070: { if ( Door( a[0] ) is { } door ) door.KeyFlags |= (uint)a[1]; return PdOutcome.Done; }
			case 0x0071: { if ( Door( a[0] ) is { } door ) door.KeyFlags &= ~(uint)a[1]; return PdOutcome.Done; }
			case 0x0072: return If( Door( a[0] ) is { } locked && (locked.KeyFlags & (uint)a[1]) == (uint)a[1] );
			case 0x006E:
			{
				if ( Door( a[0] ) is not { } door ) return PdOutcome.False;
				int state = (door.IsClosed ? 1 : 0) | (door.IsOpen ? 2 : 0) | (door.IsClosing ? 4 : 0) | (door.IsOpening ? 8 : 0);
				return If( (state & a[1]) != 0 );
			}
			case 0x006F: return If( Door( a[0] ) is not null );
			case 0x0065: { if ( Door( a[0] ) is { } door ) door.Ask( !door.IsOpen, true ); else if ( Thing( a[0] ) is { } used ) used.Activate( null ); return PdOutcome.Done; }

			// Objects
			case 0x0116:
				if ( Thing( a[0] ) is { Destroyed: false, Collected: false } shown )
				{
					shown.EnableWhenPlaced = true;
					if ( !shown.AwaitingPlacement && shown.HeldBy < 0 ) shown.GameObject.Enabled = true;
				}
				return PdOutcome.Done;
			case 0x0117:
				if ( Thing( a[0] ) is { } hidden ) hidden.EnableWhenPlaced = hidden.GameObject.Enabled = false;
				return PdOutcome.Done;
			case 0x0066:
				if ( Thing( a[0] ) is { Destroyed: false } breakable ) BreakObject( breakable );
				return PdOutcome.Done;
			case 0x0062: return If( Thing( a[0] ) is not { Destroyed: true } );     // one that could not be placed counts as intact
			case 0x006B:
				if ( Thing( a[0] ) is { } movedObject && Pad( self, a[1], out var destination ) )
				{
					movedObject.WorldPosition = destination;
					movedObject.Pad = a[1] == PdMachine.PadPreset ? self.PadPreset : a[1];
					movedObject.HeldBy = -1;
					if ( movedObject.GetComponent<PdLook>() is { } look ) look.Room = _pads[movedObject.Pad].Room;
					movedObject.Placed();
				}
				return PdOutcome.Done;
			case 0x0063:
			{
				return If( Thing( a[1] ) is { } thing && thing.TakeActivation( ActivationMask( self, a[0] ) ) );
			}
			case 0x00AA: { if ( Thing( a[0] ) is { } thing ) thing.SetFlags( thing.ObjectFlags | (uint)a[1] ); return PdOutcome.Done; }
			case 0x00AB: { if ( Thing( a[0] ) is { } thing ) thing.SetFlags( thing.ObjectFlags & ~(uint)a[1] ); return PdOutcome.Done; }
			case 0x00AC: return If( Thing( a[0] ) is { } f1 && (f1.ObjectFlags & (uint)a[1]) != 0 );
			case 0x00AD: { if ( Thing( a[0] ) is { } thing ) thing.SetFlags2( thing.ObjectFlags2 | (uint)a[1] ); return PdOutcome.Done; }
			case 0x00AE: { if ( Thing( a[0] ) is { } thing ) thing.SetFlags2( thing.ObjectFlags2 & ~(uint)a[1] ); return PdOutcome.Done; }
			case 0x00AF: return If( Thing( a[0] ) is { } f2 && (f2.ObjectFlags2 & (uint)a[1]) != 0 );
			case 0x0118: { if ( Thing( a[0] ) is { } thing ) thing.ObjectFlags3 |= (uint)a[1]; return PdOutcome.Done; }
			case 0x0119: { if ( Thing( a[0] ) is { } thing ) thing.ObjectFlags3 &= ~(uint)a[1]; return PdOutcome.Done; }
			case 0x011A: return If( Thing( a[0] ) is { } f3 && (f3.ObjectFlags3 & (uint)a[1]) != 0 );
			case 0x019E: return If( Thing( a[0] ) is { } weak && weak.Health < a[1] );
			case 0x019F: { if ( Thing( a[0] ) is { } thing ) thing.Health = a[1]; return PdOutcome.Done; }
			case 0x00EF: return If( Thing( a[0] ) is { } placed && InRoom( self, placed.WorldPosition, a[1] ) );
			case 0x018F:
			{
				if ( Thing( a[0] ) is not { } near || !Pad( self, a[2], out var padAt ) ) return PdOutcome.False;
				var delta = (near.WorldPosition - padAt) / ModelBuilding.Inches;
				return If( PdPlacedObject.OnPad( delta.x, delta.y, delta.z, a[1] ) );
			}

			// Characters: there or not, alive or not
			case 0x0114: Shown( m.Resolve( self, a[0] ), true ); return PdOutcome.Done;
			case 0x0115: Shown( m.Resolve( self, a[0] ), false ); return PdOutcome.Done;
			case 0x0026:
			{
				if ( m.Resolve( self, a[0] ) is { IsPlayer: false } gone )
				{
					if ( Body( gone ) is { } body ) body.Destroy();
					_guards.Remove( gone.Number );
					m.Remove( gone );
				}
				return PdOutcome.Done;
			}
			// Three different questions in the game (aiIfChrDead, aiIfChrDeathAnimationFinished, aiIfChrKnockedOut).
			case 0x0033: {
				var who = m.Resolve( self, a[0] );
				var dead = who is not { IsPlayer: true } && (Guard( who ) is not { } g || g.IsDead);
				return If( dead );
			}
			case 0x0034: { var who = m.Resolve( self, a[0] ); return If( who is null || who.IsPlayer ? who is null || Body( who ) is null : Guard( who ) is not { } g || g.IsDead && !g.IsPlaying ); }
			case 0x017B: { var who = m.Resolve( self, a[0] ); return If( who is not { IsPlayer: true } && (who?.Subdued == true || Guard( who ) is null) ); }

			// Still holding its gun: a guard that has one (aiIfChrHasGun). Guns are not shot out of hands here.
			case 0x016F: return If( Guard( m.Resolve( self, a[0] ) ) is { IsDead: false, Disarmed: false } armed && armed.Weapon.IsValid() );

			// Which stage this is (aiIfStageLt / aiIfStageGt).
			case 0x007B: return If( a[0] > _stage );
			case 0x007C: return If( _stage > a[0] );
			case 0x01DB: { if ( Guard( m.Resolve( self, a[0] ) ) is { } victim ) victim.Health = 0; return PdOutcome.Done; }
			// Scripts give health in tenths of the damage a pistol shot does; a pistol shot here does ten.
			case 0x0096:
			case 0x0097:
			{
				bool add = c.Number == 0x0097;
				var person = add ? self : m.Resolve( self, a[0] );
				if ( Guard( person ) is { IsDead: false, Subdued: false } guard )
				{
					var health = person.ChangeHealth( guard.MaxHealth, guard.Health, add ? a[0] : a[1], add );
					guard.MaxHealth = health.Maximum;
					guard.Health = health.Health;
				}
				return PdOutcome.Done;
			}
			case 0x0081: return If( Guard( m.Resolve( self, a[0] ) ) is { } hale && hale.Health > a[1] );
			case 0x0082: return If( Guard( m.Resolve( self, a[0] ) ) is { } hurt && hurt.Health < a[1] );

			// A guard says something: one of three recordings of a kind of remark, in its own voice,
			// if chance allows and it has not just spoken.
			case 0x0130:
			{
				if ( me is null || me.IsDead || _mount?.Rom is not { } rom ) return PdOutcome.Done;
				if ( a[2] <= Game.Random.Int( 0, 255 ) || me.LastSpoke < System.Math.Max( a[3], 2 ) ) return PdOutcome.Done;
				int line = PdVoices.Line( rom.DataSegment, me.Voice, a[1], Game.Random.Int( 0, 2 ) );
				if ( line > 0 && (_voices[self.Number] = Play( line, me.WorldPosition + Vector3.Up * 60 )) is not null ) { me.LastSpoke = 0; _lastSpoke[self.Number] = m.StageSeconds; }
				return PdOutcome.Done;
			}
			case 0x011E: return If( Guard( m.Resolve( self, a[0] ) ) is not null || m.Resolve( self, a[0] ) is { IsPlayer: true } );
			case 0x011F: return PdOutcome.False;
			case 0x0183: return If( m.Resolve( self, PdMachine.TargetPerson ) is { IsPlayer: true } );
			case 0x00EA: return If( 1 < a[0] );

			// Characters brought in by a script
			case 0x00C6: return If( Pad( self, a[2], out var spawnAt ) && Spawn( self, a[0], a[1], spawnAt, a[3] ) );
			case 0x00C7: return If( Place( m.Resolve( self, a[2] ), out var beside ) && Spawn( self, a[0], a[1], beside + Vector3.Forward * 40, a[3] ) );
			case 0x00E2:
			{
				if ( Body( m.Resolve( self, a[0] ) ) is not { } moved || !Pad( self, a[1], out var there ) ) return PdOutcome.False;
				if ( moved.GetComponent<PdGuard>() is { } moving ) moving.MoveToMark( there );
				else moved.WorldPosition = there;
				return PdOutcome.True;
			}

			case 0x00CA: return If( Reinforce( self, m.Resolve( self, a[0] ), a[1], a[2] ) );
			case 0x00C8: return If( GiveWeapon( me, a[0], a[1], (uint)a[2] ) );
			case 0x00C9: return PdOutcome.False;
			case 0x0046: return If( (self.ChrFlags & PdActor.EverOnScreen) == 0 );

			// Patrols
			case 0x0022:
			{
				if ( me is null || !_routes.TryGetValue( self.Route, out var pads ) ) return PdOutcome.Done;
				var route = new List<Vector3>();
				foreach ( int pad in pads ) if ( Pad( self, pad, out var stop ) ) route.Add( stop );
				me.Patrol( route );
				return PdOutcome.Done;
			}
			case 0x0023: return If( me is not null && me.IsPatrolling );

			// Music, as music.c does it
			case 0x015B: _songs?.Isolated( a[0] ); return PdOutcome.Done;
			case 0x015C: _songs?.Defaults(); return PdOutcome.Done;
			case 0x017D: _songs?.Cutscene( a[0] ); return PdOutcome.Done;
			case 0x017E: _songs?.EndCutscene(); return PdOutcome.Done;
			case 0x017F: _songs?.TemporaryUnder( a[0] ); return PdOutcome.Done;
			case 0x0180: _songs?.EndUnder(); return PdOutcome.Done;
			case 0x01DA: _songs?.Continuous( a[0] ); return PdOutcome.Done;
			case 0x00F9: _songs?.SetDanger( (sbyte)a[0], a[1], a[2] ); return PdOutcome.Done;
			case 0x00FA: _songs?.UnsetDanger( (sbyte)a[0] ); return PdOutcome.Done;

			// Characters moving
			case 0x001F: { if ( me is not null && Pad( self, a[0], out var to ) ) me.GoToPad( to, me.WalkPace ); return PdOutcome.Done; }
			case 0x001D: { if ( me is not null && Pad( self, a[0], out var to ) ) me.GoToPad( to, (me.WalkPace + me.RunPace) * 0.5f ); return PdOutcome.Done; }
			case 0x0020: { if ( me is not null && Pad( self, a[0], out var to ) ) me.GoToPad( to, me.RunPace ); return PdOutcome.Done; }
			case 0x001E: { if ( me is not null && Pad( self, PdMachine.PadPreset, out var to ) ) me.GoToPad( to, a[0] == 0 ? me.WalkPace : a[0] == 1 ? (me.WalkPace + me.RunPace) * 0.5f : me.RunPace ); return PdOutcome.Done; }
			case 0x002B: case 0x002C: case 0x002D:
			{
				if ( me is null || !Place( m.Resolve( self, PdMachine.TargetPerson ), out var to ) ) return PdOutcome.False;
				me.GoTo( to, c.Number == 0x002C ? me.WalkPace : c.Number == 0x002B ? (me.WalkPace + me.RunPace) * 0.5f : me.RunPace );
				return PdOutcome.True;
			}
			case 0x002F: case 0x0030: case 0x0031:
			{
				if ( me is null || !Place( m.Resolve( self, a[0] ), out var to ) ) return PdOutcome.False;
				me.GoTo( to, c.Number == 0x0030 ? me.WalkPace : c.Number == 0x002F ? (me.WalkPace + me.RunPace) * 0.5f : me.RunPace );
				return PdOutcome.True;
			}
			case 0x0009: me?.Halt(); me?.Fight( null ); return PdOutcome.Done;
			case 0x0032: return If( me is null || PdSight.Stopped( me.Attacking, me.IsMoving, me.IsPatrolling, me.IsPlaying ) );
			case 0x000C: return If( me is not null && me.IsPlaying );     // "idle" is the game's name for playing a scripted animation
			case 0x000B:
			{
				CharacterClip( m.Resolve( self, a[5] ), a );
				return PdOutcome.Done;
			}

			// Characters fighting
			case 0x0015: case 0x0016: case 0x0017: case 0x0018: case 0x01BA:
				return If( AttackOrder( m, self, me, c.Number, a ) );
			case 0x0012: case 0x0013: case 0x0014: case 0x0182: case 0x0184:
			{
				if ( me is null || Body( m.Resolve( self, PdMachine.TargetPerson ) ) is not { } enemy ) return PdOutcome.False;
				me.Attack( enemy, 0 );
				return PdOutcome.True;
			}
			case 0x00F1: return If( me is { Attacking: true } );
			case 0x0024: me?.Fight( null ); me?.Halt(); return PdOutcome.Done;

			// What a character can see and how far things are
			case 0x0035: return If( Seen( self, Notices( self ) ) );
			case 0x003F: case 0x017A: return If( Seen( self, CanSee( Body( self ), Body( m.Resolve( self, PdMachine.TargetPerson ) ) ) ) );
			case 0x0045: return If( CanSee( Body( self ), Body( m.Resolve( self, a[0] ) ) ) );
			case 0x0052: case 0x01D7: return If( Place( self, out var d1 ) && Place( m.Resolve( self, PdMachine.TargetPerson ), out var t1 ) && d1.Distance( t1 ) < Units( a[0] * Tens ) );
			case 0x0053: case 0x01D8: return If( Place( self, out var d2 ) && Place( m.Resolve( self, PdMachine.TargetPerson ), out var t2 ) && d2.Distance( t2 ) > Units( a[0] * Tens ) );
			case 0x0054: return If( PadOrigin( m.Resolve( self, a[0] ), out var d3 ) && Pad( self, a[2], out var p3 ) && d3.Distance( p3 ) < Units( a[1] * Tens ) );
			case 0x0055: return If( PadOrigin( m.Resolve( self, a[0] ), out var d4 ) && Pad( self, a[2], out var p4 ) && d4.Distance( p4 ) > Units( a[1] * Tens ) );
			case 0x01DF: return If( PadOrigin( m.Resolve( self, a[0] ), out var d7 ) && Pad( self, a[2], out var p7 ) && d7.Distance( p7 ) < Units( a[1] * Tens ) && System.Math.Abs( d7.z - p7.z ) < 80 );
			case 0x0056: return If( Place( self, out var d5 ) && Place( m.Resolve( self, a[1] ), out var t5 ) && d5.Distance( t5 ) < Units( a[0] * Tens ) );
			case 0x0057: return If( Place( self, out var d6 ) && Place( m.Resolve( self, a[1] ), out var t6 ) && d6.Distance( t6 ) > Units( a[0] * Tens ) );
			case 0x0059: return If( PadOrigin( m.Resolve( self, PdMachine.TargetPerson ), out var d8 ) && Pad( self, a[1], out var p8 ) && d8.Distance( p8 ) < Units( a[0] * Tens ) );
			case 0x005A: return If( PadOrigin( m.Resolve( self, PdMachine.TargetPerson ), out var d9 ) && Pad( self, a[1], out var p9 ) && d9.Distance( p9 ) > Units( a[0] * Tens ) );
			case 0x01A6: return If( Place( self, out var h1 ) && Place( m.Resolve( self, PdMachine.TargetPerson ), out var h2 ) && System.Math.Abs( h1.z - h2.z ) < Units( a[0] * Tens ) );
			case 0x016A:
			{
				// if_y compares the prop origin. The player prop follows the eyes
				// (including crouch), whereas the controller stands at floor height.
				var who = m.Resolve( self, a[0] );
				if ( !Place( who, out var high ) ) return PdOutcome.False;
				float height = who.Tag is PlayerController pc ? pc.EyePosition.z :
					Guard( who ) is { } character ? high.z + System.Math.Min( Units( 100 ), character.EyeHeight ) : high.z;
				return If( a[2] == 0 ? height < Units( (short)a[1] ) : height > Units( (short)a[1] ) );
			}
			case 0x005B:
				if ( a[1] == 2 ) return If( Stage == "g5building" && Place( _camSpy, out var spy ) && Pad( self, a[2], out var mark ) && spy.Distance( mark ) < Units( 150 ) );
				return If( Place( m.Resolve( self, a[0] ), out var inside ) && (a[1] == 0 ? InRoom( self, inside, a[2] ) : a[1] == 1 && self.SearchRoom >= 0 && RoomOf( inside ) == self.SearchRoom) );
			case 0x005C: return If( Place( m.Resolve( self, PdMachine.TargetPerson ), out var targetAt ) && InRoom( self, targetAt, a[0] ) );
			// Hearing, seeing what happens to others, and where the target is looking
			case 0x003C: return If( _hearing.Contains( self.Number ) );
			case 0x0043: return If( SawRecently( self ) );
			case 0x0044: return If( HeardRecently( self ) );
			case 0x003D: return If( SawInjury( self, a[0] ) );
			case 0x003E: return If( SawDeath( self, a[0] ) );
			case 0x004B: return If( NearMiss( self ) );
			case 0x004A: return If( TargetAimingAtMe( self ) );
			case 0x0041: return If( NearlyInTargetsSight( self, a[0] ) );
			case 0x004D: return If( TurnToTarget( self, out var left ) && left < a[0] * PdSight.Tau / 256 );
			case 0x004F: return If( TurnToTarget( self, out var right ) && right > a[0] * PdSight.Tau / 256 );
			case 0x004E:
				if ( a[2] != 0 ) return If( self.VerticalAngle != 0 && !LevelWithTarget( self, self.VerticalAngle ) );
				return If( a[1] != 0 ? InTargetsView( self, a[0] ) : LevelWithTarget( self, a[0] ) );
			case 0x00FC: return If( _kills > a[0] );
			case 0x01DE: return If( _partner is not null );

			// Carrying things: what the player has picked up, or been given by a script
			case 0x005D:
				if ( m.Resolve( self, a[0] ) is not { } owner || Thing( a[1] ) is not { } heldItem ) return PdOutcome.False;
				return If( owner.IsPlayer ? heldItem.Collected && heldItem.OwnerNumber == owner.Number : heldItem.HeldBy == owner.Number );
			case 0x006A:
			{
				if ( m.Resolve( self, a[1] ) is { } receiver && Thing( a[0] ) is { } given )
				{
					// Some keys move to whichever guard survives a fight. Keep their tag
					// and the actual holder so a knockout or death drops the right item.
					given.Collected = receiver.IsPlayer;
					given.OwnerNumber = receiver.IsPlayer ? receiver.Number : -1;
					given.HeldBy = receiver.IsPlayer ? -1 : receiver.Number;
					given.AwaitingPlacement = false;
					given.GameObject.Enabled = false;
					if ( receiver.IsPlayer ) Issue( given.WeaponNumber, receiver );
					else if ( Dead( receiver ) || receiver.Subdued ) DropItems( receiver );
				}
				return PdOutcome.Done;
			}

			// activate_lift links the pad file's numbered slot to a setup object.
			case 0x018D:
				if ( a[0] is >= 1 and <= PdLift.LastSlot && Thing( a[1] )?.GetComponent<PdLiftMover>() is { } car )
					_liftSlots[a[0]] = car;
				return PdOutcome.Done;
			case 0x0188: return If( Thing( a[0] )?.GetComponent<PdLiftMover>() is { } still && still.Stationary );
			case 0x0189: Thing( a[0] )?.GetComponent<PdLiftMover>()?.GoTo( a[1] ); return PdOutcome.Done;
			case 0x018A: return If( Thing( a[0] )?.GetComponent<PdLiftMover>() is { } lift && lift.At == a[1] && lift.Stationary );

			// The target objects are aliases, not extra objects to spawn.
			case 0x0141: case 0x01B1: case 0x01B9:
				if ( !PdMissionTags.Shuffle( _tags, c.Number, a, _shuffle ) )
					return PdOutcome.NotHandled;
				return PdOutcome.Done;
			case 0x0142:
				if ( Thing( a[0] ) is { } console )
				{
					int dest = PdMissionTags.TerminalApproach( console.Pad );
					if ( dest >= 0 ) self.PadPreset = dest;
				}
				return PdOutcome.Done;

			case 0x000F: return If( Sidestep( self, 45, false ) );
			case 0x0010: return If( Sidestep( self, 72, true ) );
			case 0x0011: return If( Sidestep( self, 140, true ) );
			case 0x0121: return If( SeekCover( self, a[0] ) );
			case 0x0124:
				if ( me is not null && _cover.TryGetValue( self.Number, out var cover ) )
					me.GoTo( cover, a[0] == 0 ? me.WalkPace : me.RunPace );
				return PdOutcome.Done;
			case 0x0125: return If( _cover.TryGetValue( self.Number, out var hide ) &&
				Body( m.Resolve( self, PdMachine.TargetPerson ) ) is { } foe && !ClearLine( foe, hide ) );
			case 0x0139: Flank( self, a[0], a[1], a[2] != 0 ); return PdOutcome.Done;
			case 0x0181: return If( LookingAt( m.Resolve( self, a[0] ), Thing( a[1] ) ) );
			case 0x0186:
			{
				float elapsed = (m.StageSeconds - _lastSpoke.GetValueOrDefault( self.Number )) * 60;
				return If( a[1] == 0 ? elapsed > a[0] : a[1] == 1 && elapsed < a[0] );
			}
			case 0x00DC:
				if ( !MissionEnded && _numbered.Any( n => n > 0 ) )
				{
					CheckObjectives();
					MissionEnded = true;
					MissionSucceeded = m.AllObjectivesComplete();
					Say( MissionSucceeded ? "Mission completed" : "Mission failed" );
				}
				return PdOutcome.Done;
			case 0x018E:
				return If( me is not null && Body( m.Resolve( self, PdMachine.TargetPerson ) ) is { } prey && me.TryPounce( prey, a[0], a[1] ) );
			case 0x0187:
			{
				if ( _camSpy is null || Dead( _camSpy ) || Guard( _camSpy )?.GameObject.Active != true ) return PdOutcome.False;
				int saved = self.Target;
				self.Target = _camSpy.Number;
				if ( Notices( self ) ) return PdOutcome.True;
				self.Target = saved;
				return PdOutcome.False;
			}
			case 0x0047: return If( OnScreen( me ) );
			case 0x01AB: return If( a[1] == 0 ? _subdued > a[0] : a[1] == 1 && _subdued < a[0] );
			// The Institute's standalone holograph record points to tag 14.
			case 0x01BD: return If( Stage == "citraining" && Thing( 14 ) is { Inspected: true } );
			case 0x01B4:
			{
				if ( me is null ) return PdOutcome.False;
				var pos = me.WorldPosition;
				var space = Scene.Trace.Ray( pos + Vector3.Up * 16, pos + Vector3.Up * 52 ).Radius( 14 )
					.IgnoreGameObjectHierarchy( me.GameObject ).WithoutTags( "trigger" ).Run();
				return If( !space.StartedSolid && !space.Hit );
			}
			case 0x0069: Guard( m.Resolve( self, a[0] ) )?.DropGun(); return PdOutcome.Done;
			case 0x0061:
				return If( a[1] == 0 ? Thing( a[0] ) is { Collected: false, Destroyed: false, GameObject.Active: true }
					: me is { GunAvailable: true } );
			case 0x0170:
				if ( me is not { GunAvailable: true } ) return PdOutcome.False;
				if ( a[0] == 0 ) me.GoTo( me.LooseGun.WorldPosition, (me.WalkPace + me.RunPace) / 2 );
				return If( a[0] == 0 || (a[0] == 1 && me.LooseGun.WorldPosition.z <= me.WorldPosition.z + 32) );
			case 0x0171:
			{
				if ( me is not { GunAvailable: true } ) return PdOutcome.False;
				var delta = me.LooseGun.WorldPosition - me.WorldPosition;
				return If( System.MathF.Abs( delta.z ) < Units( 200 ) && System.MathF.Abs( delta.x ) < Units( a[0] * Tens )
					&& System.MathF.Abs( delta.y ) < Units( a[0] * Tens ) );
			}
			case 0x0172: return If( me?.RecoverGun() == true );
			case 0x0049:
			{
				int pad = a[0] == PdMachine.PadPreset ? self.PadPreset : a[0];
				if ( pad < 0 || pad >= _pads.Count ) return PdOutcome.False;
				var view = Scene.GetAllComponents<PdRoomView>().FirstOrDefault();
				return If( view.IsValid() && view.RoomVisible( _pads[pad].Room ) );
			}
			case 0x004C: return If( SuspiciousItem( self ) );
			case 0x0050: return If( TurnToTarget( self, out var turn ) && PdSight.Within( turn, a[0] ) );
			case 0x0120:
			{
				int nearby = SquadNear( self, 3500 ).Count( ally => ally.Alertness > 100 && ally.Squadron == self.Squadron );
				return If( PdSight.Safety( self.TimesShot > 0, HeldWeapon(), nearby ) < a[0] );
			}
			case 0x012F: _cover.Remove( self.Number ); return PdOutcome.Done;
			case 0x0133: return If( GiveOrders( self ) );
			case 0x0126: return If( HeldWeapon() is 10 or 17 );
			case 0x012A: return If( RangeChange( a[0] == 0 ? self : m.Resolve( self, a[0] ) ) is float change && System.MathF.Abs( change ) < 50 );
			case 0x012B: return If( RangeChange( self ) < -50 );
			case 0x012C: return If( RangeChange( self ) > 50 );
			case 0x0137: return If( SquadNear( self, 3500 ).Any( mate => mate.Squadron == self.Squadron && mate.Action == a[0] ) );
			case 0x013A:
			{
				if ( a[1] != 0 || !Place( self, out var here ) ) return PdOutcome.False;
				var friend = SquadNear( self, a[0] == 0 ? 31000 : a[0] * 100 ).Where( mate => mate.Alertness < 100 )
					.OrderBy( mate => Guard( mate ).WorldPosition.Distance( here ) ).FirstOrDefault();
				if ( friend is null ) return PdOutcome.False;
				self.PersonPreset = friend.Number;
				return PdOutcome.True;
			}
			case 0x0147: return If( SquadCount( a[0] ) == 0 );

			// Squadrons
			case 0x0131: RaiseSquadAlert( self, a[0] ); return PdOutcome.Done;
			case 0x0152: return If( SquadCount( a[1] ) > a[0] );

			case 0x0128:
			{
				// The nearest enemy, of whatever side, in range and in sight.
				int found = NearestEnemy( self, a[0] * Tens, null, true );
				if ( found < 0 ) return PdOutcome.False;
				self.Target = found;
				return PdOutcome.True;
			}
			case 0x0127:
			{
				// The nearest enemy within 200 up or down, in the character's scan distance (1500 when unset).
				int found = NearestEnemy( self, Stage == "maiansos" ? float.MaxValue : PdSight.ScanRange( self.TeamScanDistance ), 200, false );
				if ( found < 0 ) return PdOutcome.False;
				self.Target = found;
				return PdOutcome.True;
			}
		}

		switch ( c.Number )
		{
			// Pads around a character or its target, from the waypoint network.
			case 0x0075: return PickPad( m, self, a[0], false );
			case 0x0076: return PickPad( m, self, a[0], true );
			// if_chr_weapon_equipped: the weapon in a player's right hand, by the game's number
			// (aiIfChrHasWeaponEquipped). Empty hands are the game's "unarmed", number 1; a gun that
			// is not one of the game's has no number and matches nothing.
			case 0x0060:
			{
				if ( _machine.Resolve( self, a[0] ) is not { IsPlayer: true } holder ) return PdOutcome.False;
				int number = HeldWeapon( holder );
				return If( number >= 0 && number == a[1] );
			}
			// if_ammo_quantity_lt: how much of one kind of ammo a player carries, not counting what is loaded (bgunGetAmmoCount).
			case 0x00EB:
			{
				if ( m.Resolve( self, a[0] ) is not { IsPlayer: true } holder ) return PdOutcome.False;
				var inventory = Inventory( holder );
				if ( !inventory.IsValid() ) return PdOutcome.False;
				var kind = AmmoPool( a[1] );
				if ( kind is null ) return PdOutcome.False;
				return If( PdEquipment.Spent( _equipped, holder.Number, a[1], inventory.GetAmmo( kind ), (sbyte)a[2] ) );
			}
			// set_lights_state: a room, or 10000 plus a pad whose room is meant (aiSetLights, chrGetPadRoom).
			case 0x0102:
			{
				int room = a[0];
				if ( room >= 10000 ) room = Pad( self, room - 10000, out var at ) && _rooms is not null ? RoomOf( at ) : -1;
				if ( room >= 0 ) Lights( room ).Start( a[1], a[2], a[3], a[4] );
				return PdOutcome.Done;
			}
		}
		if ( Performance( self, c.Number, a ) is { } action ) return action;
		if ( SceneCommand( self, c.Number, a ) is { } sceneCommand ) return sceneCommand;
		if ( CombatCommand( self, c.Number, a ) is { } combat ) return combat;
		if ( MissionCommand( self, c.Number, a ) is { } handled ) return handled;
		effect = false;
		switch ( c.Number )
		{
			case 0x00F2: case 0x00DF: case 0x7FFF: case 0x00D1: case 0x00D2:
			case 0x0148: case 0x013C: case 0x0028: case 0x0029: case 0x00FE:
				return PdOutcome.Done;
			case 0x014B: return PdOutcome.True;
		}

		return PdOutcome.NotHandled;
	}
}
