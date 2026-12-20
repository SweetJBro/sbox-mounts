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
///   accepted  - taken as done with nothing to show for it yet: lighting, fog and weather,
///               cutscene cameras, music cues and the like. A script waiting on one carries on.
///   unknown   - not acted on at all. Counted by the machine and listed in the log.
///
/// Characters are s&box NPCs. The game's own guard behaviour (taking cover, dodging, working in
/// squads) is native code in the game, not script, and is not rebuilt: a character told to
/// attack fights with s&box's stock combat.
/// </summary>
public sealed partial class PdDirector : Component, IPdWorld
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
	GameMount _mount;
	List<PdPad> _pads = new();
	PdLevel _rooms;
	Dictionary<int, int> _tags = new();
	Dictionary<int, int[]> _routes = new();
	SoundHandle _music, _background;
	PdMusicState _songs;
	int _stage = -1;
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
			if ( PadsFile >= 0 ) { var padsFile = rom.ReadFile( PadsFile ); _pads = PdPads.Read( padsFile ); _waypoints = PdWaypoints.Read( padsFile ); }
			if ( GeometryFile >= 0 ) _rooms = PdLevelReader.Read( rom.RawFile( GeometryFile ).ToArray(), _ => (0, 0) );
			_tags = PdSetup.ReadTags( setup );
			_routes = PdSetup.ReadPaths( setup );

			var lengths = PdScripts.ReadLengths( rom.DataSegment );
			var level = PdScripts.ReadLevel( setup, lengths );
			_machine = new PdMachine( level, PdScripts.ReadShared( rom.DataSegment, lengths ), lengths, this );

			// Hidden ones too: what characters carry is there from the start, out of sight.
			foreach ( var go in Scene.GetAllObjects( false ) )
				if ( go.Components.Get<PdThing>( FindMode.EverythingInSelf ) is { } thing ) _things[thing.Index] = thing;

			_player = _machine.Add( 5000, -1 );
			_player.IsPlayer = true;

			int people = 0;
			foreach ( var guard in Scene.GetAllComponents<PdGuard>() )
			{
				if ( guard.Number < 0 || !guard.Placed ) continue;
				Enrol( guard, guard.Number, guard.Script );
				people++;
			}

			EnrolHovercars( setup );

			_machine.Objectives.AddRange( PdSetup.ReadObjectives( setup ) );
			_machine.ObjectState = ObjectiveNeed;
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
				if ( Text( objective.Text ) is { } words ) Say( $"Objective {line}: {words}" );
			}

			// The level's own songs: its theme, and its track of background sound under it.
			int number = PdStages.NumberOf( rom.DataSegment, GeometryFile, PadsFile, SetupFile );
			_stage = number;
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

	PdActor Enrol( PdGuard guard, int number, int script )
	{
		var actor = _machine.Add( number, script );
		actor.Tag = guard;
		actor.Team = guard.Team;
		actor.Squadron = guard.Squadron;
		actor.NaturalAnim = guard.NaturalAnim;
		actor.Settings[0x0093] = guard.ViewDistance;
		guard.Scripted = true;
		guard.Hurt = () => { _machine?.Shot( actor ); Witnessed( actor, false ); };
		guard.Died = byPlayer => Killed( actor, byPlayer );
		_guards[number] = guard;
		return actor;
	}

	protected override void OnFixedUpdate()
	{
		if ( _machine is null || IsProxy ) return;

		_owed += Time.Delta * 60;
		int ticks = System.Math.Min( (int)_owed, MostTicksAFrame );
		_owed = System.Math.Min( _owed - ticks, MostTicksAFrame );

		try
		{
			for ( int i = 0; i < ticks; i++ ) { Listen(); TickLights(); _machine.Tick(); TickHovercars(); }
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

	int[] _standing = System.Array.Empty<int>(), _numbered = System.Array.Empty<int>();
	TimeSince _checked;

	/// <summary>What an objective needs of an object or a place, as far as this can tell.</summary>
	bool ObjectiveNeed( int kind, int about )
	{
		switch ( kind )
		{
			case PdObjective.DestroyObject: return Thing( about ) is { Destroyed: true };
			case PdObjective.CollectObject: case PdObjective.Holograph: return Thing( about ) is { } used && (used.Activated || used.Destroyed || !used.GameObject.Enabled);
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
		if ( _music.IsValid() ) _music.Stop( 0.2f );
		if ( _background.IsValid() ) _background.Stop( 0.2f );
	}

	/// <summary>Says in the log how much of what the scripts asked for was done, accepted, or unknown.</summary>
	void Report()
	{
		_reported = 0;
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
		foreach ( var player in Scene.GetAllComponents<PlayerController>() ) return player.GameObject;
		return null;
	}

	/// <summary>The object in the world a runner stands for: an NPC, or the player. Null for the level's unseen runners.</summary>
	GameObject Body( PdActor actor )
	{
		if ( actor is null ) return null;
		if ( actor.IsPlayer ) return PlayerObject();
		return actor.Tag is PdGuard guard && guard.IsValid() ? guard.GameObject : null;
	}

	PdGuard Guard( PdActor actor ) => actor?.Tag is PdGuard guard && guard.IsValid() ? guard : null;

	bool Place( PdActor actor, out Vector3 place )
	{
		var body = Body( actor );
		place = body.IsValid() ? body.WorldPosition : default;
		return body.IsValid();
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

		return CanSee( me, target );
	}

	bool CanSee( GameObject from, GameObject to )
	{
		if ( !from.IsValid() || !to.IsValid() ) return false;
		var a = from.WorldPosition + Vector3.Up * 60;
		var b = to.WorldPosition + Vector3.Up * 50;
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

	readonly List<(string Text, RealTimeUntil Gone)> _messages = new();

	void Say( string text )
	{
		if ( string.IsNullOrWhiteSpace( text ) ) return;
		text = text.Replace( "|", "" ).Trim();
		if ( _messages.Count > 0 && _messages[^1].Text == text ) return;     // said already and still up
		Log.Info( $"Perfect Dark: {Stage} message: {text.Replace( '\n', ' ' )}" );
		_messages.Add( (text, System.Math.Clamp( 2 + text.Length * 0.06f, 3, 9 )) );
		if ( _messages.Count > 4 ) _messages.RemoveAt( 0 );
	}

	protected override void OnUpdate()
	{
		_messages.RemoveAll( m => m.Gone );
		float y = 90;
		foreach ( var (text, _) in _messages )
		{
			DebugOverlay.ScreenText( new Vector2( Screen.Width * 0.5f, y ), text, 18, TextFlag.CenterTop, Color.White, 0 );
			y += 22 * (1 + text.Count( c => c == '\n' ));
		}
	}

	// Characters coming and going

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
		if ( actor is null || actor.IsPlayer ) return;
		if ( Body( actor ) is { } body ) body.Enabled = shown;
		if ( shown ) actor.ChrFlags &= ~0x400u; else actor.ChrFlags |= 0x400u;
	}

	bool Dead( PdActor actor ) => actor is null || (!actor.IsPlayer && !actor.Unseen && (Guard( actor ) is not { } guard || guard.IsDead));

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
			case 0x00CE:
				// A sound asked for again while it is still playing on its channel is left to finish.
				if ( _channels.TryGetValue( a[1], out var busy ) && busy.IsValid() && !busy.IsStopped && _channelSound.GetValueOrDefault( a[1] ) == a[0] ) return PdOutcome.Done;
				(_channels[a[1]], _channelSound[a[1]]) = (Play( a[0], null ), a[0]);
				return PdOutcome.Done;
			case 0x017C: return PdOutcome.Done;
			case 0x00D3: { if ( _channels.TryGetValue( a[0], out var playing ) && playing.IsValid() ) playing.Stop( 0.1f ); return PdOutcome.Done; }
			case 0x0138: return If( !_channels.TryGetValue( a[0], out var sound ) || !sound.IsValid() || sound.IsStopped );
			case 0x00D0: { if ( Pad( self, a[1], out var from ) ) Play( a[2], from ); return PdOutcome.Done; }

			// Words on screen, and spoken
			case 0x00CB: Say( Text( a[1] ) ); return PdOutcome.Done;
			case 0x00CC: Say( Text( a[1] ) ); return PdOutcome.Done;
			case 0x01A4: if ( a[0] == 0 || a[0] == 1 ) Say( Text( a[2] ) ); return PdOutcome.Done;
			case 0x00CD: Say( Text( a[1] ) ); _channels[a[3]] = Play( a[2], null ); return PdOutcome.Done;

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
			case 0x0065: { if ( Door( a[0] ) is { } door ) door.Ask( !door.IsOpen, true ); else if ( Thing( a[0] ) is { } used ) used.Activated = true; return PdOutcome.Done; }

			// Objects
			case 0x0116: { if ( Thing( a[0] ) is { } thing ) thing.GameObject.Enabled = true; return PdOutcome.Done; }
			case 0x0117: { if ( Thing( a[0] ) is { } thing ) thing.GameObject.Enabled = false; return PdOutcome.Done; }
			case 0x0066: { if ( Thing( a[0] ) is { } thing ) { thing.Destroyed = true; thing.GameObject.Enabled = false; } return PdOutcome.Done; }
			case 0x0062: return If( Thing( a[0] ) is not { Destroyed: true } );     // one that could not be placed counts as intact
			case 0x006B: { if ( Thing( a[0] ) is { } thing && Pad( self, a[1], out var to ) ) thing.WorldPosition = to; return PdOutcome.Done; }
			case 0x0063:
			{
				if ( Thing( a[1] ) is not { Activated: true } thing ) return PdOutcome.False;
				thing.Activated = false;
				return PdOutcome.True;
			}
			case 0x00AA: { if ( Thing( a[0] ) is { } thing ) thing.ObjectFlags |= (uint)a[1]; return PdOutcome.Done; }
			case 0x00AB: { if ( Thing( a[0] ) is { } thing ) thing.ObjectFlags &= ~(uint)a[1]; return PdOutcome.Done; }
			case 0x00AC: return If( Thing( a[0] ) is { } f1 && (f1.ObjectFlags & (uint)a[1]) != 0 );
			case 0x00AD: { if ( Thing( a[0] ) is { } thing ) thing.ObjectFlags2 |= (uint)a[1]; return PdOutcome.Done; }
			case 0x00AE: { if ( Thing( a[0] ) is { } thing ) thing.ObjectFlags2 &= ~(uint)a[1]; return PdOutcome.Done; }
			case 0x00AF: return If( Thing( a[0] ) is { } f2 && (f2.ObjectFlags2 & (uint)a[1]) != 0 );
			case 0x0118: { if ( Thing( a[0] ) is { } thing ) thing.ObjectFlags3 |= (uint)a[1]; return PdOutcome.Done; }
			case 0x0119: { if ( Thing( a[0] ) is { } thing ) thing.ObjectFlags3 &= ~(uint)a[1]; return PdOutcome.Done; }
			case 0x011A: return If( Thing( a[0] ) is { } f3 && (f3.ObjectFlags3 & (uint)a[1]) != 0 );
			case 0x019E: return If( Thing( a[0] ) is { } weak && weak.Health < a[1] );
			case 0x019F: { if ( Thing( a[0] ) is { } thing ) thing.Health = a[1]; return PdOutcome.Done; }
			case 0x00EF: return If( Thing( a[0] ) is { } placed && InRoom( self, placed.WorldPosition, a[1] ) );
			case 0x018F: return If( Thing( a[0] ) is { } near && Pad( self, a[2], out var padAt ) && near.WorldPosition.Distance( padAt ) < Units( a[1] * Tens ) );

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
			case 0x0033: { var who = m.Resolve( self, a[0] ); return If( who is not { IsPlayer: true } && (Guard( who ) is not { } g || g.IsDead) ); }
			case 0x0034: { var who = m.Resolve( self, a[0] ); return If( who is null || who.IsPlayer ? who is null || Body( who ) is null : Guard( who ) is not { } g || g.IsDead && !g.IsPlaying ); }
			case 0x017B: { var who = m.Resolve( self, a[0] ); return If( who is not { IsPlayer: true } && Guard( who ) is null ); }

			// Still holding its gun: a guard that has one (aiIfChrHasGun). Guns are not shot out of hands here.
			case 0x016F: return If( Guard( m.Resolve( self, a[0] ) ) is { IsDead: false } armed && armed.Weapon.IsValid() );

			// Which stage this is (aiIfStageLt / aiIfStageGt).
			case 0x007B: return If( a[0] > _stage );
			case 0x007C: return If( _stage > a[0] );
			case 0x01DB: { if ( Guard( m.Resolve( self, a[0] ) ) is { } victim ) victim.Health = 0; return PdOutcome.Done; }
			// Scripts give health in tenths of the damage a pistol shot does; a pistol shot here does ten.
			case 0x0096: { if ( Guard( m.Resolve( self, a[0] ) ) is { } tough ) tough.Health = tough.MaxHealth = System.Math.Clamp( a[1], 10, 5000 ); return PdOutcome.Done; }
			case 0x0097: { if ( me is not null ) me.Health = System.Math.Min( me.Health + a[0], me.MaxHealth * 2 ); return PdOutcome.Done; }
			case 0x0081: return If( Guard( m.Resolve( self, a[0] ) ) is { } hale && hale.Health > a[1] );
			case 0x0082: return If( Guard( m.Resolve( self, a[0] ) ) is { } hurt && hurt.Health < a[1] );

			// A guard says something: one of three recordings of a kind of remark, in its own voice,
			// if chance allows and it has not just spoken.
			case 0x0130:
			{
				if ( me is null || me.IsDead || _mount?.Rom is not { } rom ) return PdOutcome.Done;
				if ( a[2] <= Game.Random.Int( 0, 255 ) || me.LastSpoke < System.Math.Max( a[3], 2 ) ) return PdOutcome.Done;
				int line = PdVoices.Line( rom.DataSegment, me.Voice, a[1], Game.Random.Int( 0, 2 ) );
				if ( line > 0 && Play( line, me.WorldPosition + Vector3.Up * 60 ) is not null ) me.LastSpoke = 0;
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
				moved.WorldPosition = there;
				return PdOutcome.True;
			}

			// One made after another: the same body and head, beside it
			case 0x00CA:
			{
				if ( Guard( m.Resolve( self, a[0] ) ) is not { } model || model.BodyFile <= 0 ) return PdOutcome.False;
				return If( SpawnFiles( self, model.BodyFile, model.HeadFile, model.WorldPosition + model.WorldRotation.Backward * 40, a[1] ) );
			}
			case 0x00C8: case 0x00C9: return PdOutcome.True;     // armed already: every character is given a sidearm when made
			case 0x0046: return PdOutcome.False;                 // "never been on screen": taken as seen, or scripts go on making copies

			// Patrols
			case 0x0022:
			{
				if ( me is null || !_routes.TryGetValue( self.Route, out var pads ) ) return PdOutcome.Done;
				var route = new List<Vector3>();
				foreach ( int pad in pads ) if ( Pad( self, pad, out var stop ) ) route.Add( stop );
				me.Patrol( route );
				return PdOutcome.Done;
			}
			case 0x0021: return PdOutcome.Done;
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
			case 0x001F: { if ( me is not null && Pad( self, a[0], out var to ) ) me.GoTo( to, me.WalkPace ); return PdOutcome.Done; }
			case 0x001D: { if ( me is not null && Pad( self, a[0], out var to ) ) me.GoTo( to, (me.WalkPace + me.RunPace) * 0.5f ); return PdOutcome.Done; }
			case 0x0020: { if ( me is not null && Pad( self, a[0], out var to ) ) me.GoTo( to, me.RunPace ); return PdOutcome.Done; }
			case 0x001E: { if ( me is not null && Pad( self, PdMachine.PadPreset, out var to ) ) me.GoTo( to, a[0] == 0 ? me.WalkPace : a[0] == 1 ? (me.WalkPace + me.RunPace) * 0.5f : me.RunPace ); return PdOutcome.Done; }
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
				if ( Guard( m.Resolve( self, a[5] ) ) is { } actor )
				{
					int frames = a[2] > a[1] && a[2] != 0xFFFF ? a[2] - a[1] : 60;
					actor.Play( a[0], frames / 30f );
				}
				return PdOutcome.Done;
			}

			// Characters fighting
			case 0x0012: case 0x0013: case 0x0014: case 0x0015: case 0x0016: case 0x01BA: case 0x0182: case 0x0184:
			{
				if ( me is null || Body( m.Resolve( self, PdMachine.TargetPerson ) ) is not { } enemy ) return PdOutcome.False;
				me.Fight( enemy );
				return PdOutcome.True;
			}
			case 0x0017: case 0x0018: return PdOutcome.True;
			case 0x00F1: return If( me is not null && me.Enemy.IsValid() );
			case 0x0024: me?.Fight( null ); me?.Halt(); return PdOutcome.Done;

			// What a character can see and how far things are
			case 0x0035: return If( Seen( self, Notices( self ) ) );
			case 0x003F: case 0x017A: return If( Seen( self, CanSee( Body( self ), Body( m.Resolve( self, PdMachine.TargetPerson ) ) ) ) );
			case 0x0045: return If( CanSee( Body( self ), Body( m.Resolve( self, a[0] ) ) ) );
			case 0x0052: case 0x01D7: return If( Place( self, out var d1 ) && Place( m.Resolve( self, PdMachine.TargetPerson ), out var t1 ) && d1.Distance( t1 ) < Units( a[0] * Tens ) );
			case 0x0053: case 0x01D8: return If( Place( self, out var d2 ) && Place( m.Resolve( self, PdMachine.TargetPerson ), out var t2 ) && d2.Distance( t2 ) > Units( a[0] * Tens ) );
			case 0x0054: return If( Place( m.Resolve( self, a[0] ), out var d3 ) && Pad( self, a[2], out var p3 ) && d3.Distance( p3 ) < Units( a[1] * Tens ) );
			case 0x0055: return If( Place( m.Resolve( self, a[0] ), out var d4 ) && Pad( self, a[2], out var p4 ) && d4.Distance( p4 ) > Units( a[1] * Tens ) );
			case 0x01DF: return If( Place( m.Resolve( self, a[0] ), out var d7 ) && Pad( self, a[2], out var p7 ) && d7.Distance( p7 ) < Units( a[1] * Tens ) && System.Math.Abs( d7.z - p7.z ) < 80 );
			case 0x0056: return If( Place( self, out var d5 ) && Place( m.Resolve( self, a[1] ), out var t5 ) && d5.Distance( t5 ) < Units( a[0] * Tens ) );
			case 0x0057: return If( Place( self, out var d6 ) && Place( m.Resolve( self, a[1] ), out var t6 ) && d6.Distance( t6 ) > Units( a[0] * Tens ) );
			case 0x0059: return If( Place( m.Resolve( self, PdMachine.TargetPerson ), out var d8 ) && Pad( self, a[1], out var p8 ) && d8.Distance( p8 ) < Units( a[0] * Tens ) );
			case 0x005A: return If( Place( m.Resolve( self, PdMachine.TargetPerson ), out var d9 ) && Pad( self, a[1], out var p9 ) && d9.Distance( p9 ) > Units( a[0] * Tens ) );
			case 0x01A6: return If( Place( self, out var h1 ) && Place( m.Resolve( self, PdMachine.TargetPerson ), out var h2 ) && System.Math.Abs( h1.z - h2.z ) < Units( a[0] * Tens ) );
			case 0x016A: return If( Place( m.Resolve( self, a[0] ), out var high ) && (a[2] == 0 ? high.z < Units( (short)a[1] ) : high.z > Units( (short)a[1] )) );
			case 0x005B: return If( a[1] == 0 && Place( m.Resolve( self, a[0] ), out var inside ) && InRoom( self, inside, a[2] ) );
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
			case 0x004E: return If( a[2] == 0 && (a[1] != 0 ? InTargetsView( self, a[0] ) : LevelWithTarget( self, a[0] )) );
			case 0x00FC: return If( _kills > a[0] );
			case 0x01BF: { if ( Body( m.Resolve( self, a[1] ) ) is { } moved && Pad( self, a[0], out var to ) ) moved.WorldPosition = to; return PdOutcome.Done; }
			case 0x01DE: return PdOutcome.False;     // one player

			// Carrying things: what the player has picked up, or been given by a script
			case 0x005D: return If( m.Resolve( self, a[0] ) is { IsPlayer: true } && Thing( a[1] ) is { Collected: true } );
			case 0x006A:
			{
				if ( m.Resolve( self, a[1] ) is { IsPlayer: true } && Thing( a[0] ) is { } given ) { given.Collected = true; given.GameObject.Enabled = false; }
				return PdOutcome.Done;
			}

			// Lifts. Activating one only tells the game's route-finding which lift serves which pads.
			case 0x018D: return PdOutcome.Done;
			case 0x0188: return If( Thing( a[0] )?.GetComponent<PdLiftMover>() is { } still && still.Stationary );
			case 0x0189: Thing( a[0] )?.GetComponent<PdLiftMover>()?.GoTo( a[1] ); return PdOutcome.Done;
			case 0x018A: return If( Thing( a[0] )?.GetComponent<PdLiftMover>() is { } lift && lift.At == a[1] && lift.Stationary );

			// Squadrons
			case 0x0131: RaiseSquadAlert( self, a[0] ); return PdOutcome.Done;
			case 0x0152: return If( SquadCount( a[1] ) > a[0] );
			// No one has a shield here, so any amount is more than theirs (chrGetShield gives 0).
			case 0x010F: return If( m.Resolve( self, a[0] ) is not null && a[1] > 0 );
			case 0x01BE: return PdOutcome.False;     // no gadgets in hand here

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
				int found = NearestEnemy( self, 1500, 200, false );
				if ( found < 0 ) return PdOutcome.False;
				self.Target = found;
				return PdOutcome.True;
			}
		}

		effect = false;
		switch ( c.Number )
		{
			// The lighting, weather and look of the place
			// The mount teleports at once, so a teleport is always as far as its full white (aiIfChrTeleportFullWhite).
			case 0x01C0: return PdOutcome.True;
			// Pads around a character or its target, from the waypoint network.
			case 0x0075: return PickPad( m, self, a[0], false );
			case 0x0076: return PickPad( m, self, a[0], true );
			// if_weapon_thrown, if_weapon_thrown_on_object: the mount does not throw weapons yet.
			case 0x005E: case 0x005F: return PdOutcome.False;
			// if_chr_shield_damaged: the mount's characters have no shields.
			case 0x0168: return PdOutcome.False;
			// Turning the player round after a cut scene: the mount's cut scenes leave the player as they were.
			case 0x0175: return PdOutcome.Done;
			// if_dangerous_object_nearby: thrown grenades and set mines, which the mount does not have yet.
			case 0x013D: return PdOutcome.False;
			// if_chr_weapon_equipped: the weapon in a player's right hand, by the game's number
			// (aiIfChrHasWeaponEquipped). Empty hands are the game's "unarmed", number 1; a gun that
			// is not one of the game's has no number and matches nothing.
			case 0x0060:
			{
				if ( _machine.Resolve( self, a[0] ) is not { IsPlayer: true } ) return PdOutcome.False;
				var hands = Scene.GetAllComponents<PlayerController>().FirstOrDefault()?.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants );
				var held = hands?.ActiveItem;
				int number = held is null ? Unarmed : held is PdGun gun ? gun.GameNumber : -1;
				return If( number >= 0 && number == a[1] );
			}
			// if_ammo_quantity_lt: how much of one kind of ammo a player carries, not counting what is loaded (bgunGetAmmoCount).
			case 0x00EB:
			{
				if ( _machine.Resolve( self, a[0] ) is not { IsPlayer: true } ) return PdOutcome.False;
				var kind = GameResource.Load<BaseAmmoResource>( $"mount://perfectdark/ammo/{a[1]}.ammo" );
				var player = Scene.GetAllComponents<PlayerController>().FirstOrDefault();
				var carried = player?.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants );
				return If( kind is not null && carried is not null && carried.GetAmmo( kind ) < (sbyte)a[2] );
			}
			// set_lights_state: a room, or 10000 plus a pad whose room is meant (aiSetLights, chrGetPadRoom).
			case 0x0102:
			{
				int room = a[0];
				if ( room >= 10000 ) room = Pad( self, room - 10000, out var at ) && _rooms is not null ? RoomOf( at ) : -1;
				if ( room >= 0 ) Lights( room ).Start( a[1], a[2], a[3], a[4] );
				return PdOutcome.Done;
			}
			case 0x01D6: case 0x01D0: case 0x01D4: case 0x00F2: case 0x018B: case 0x01B2: case 0x01B6: case 0x0157:
			case 0x00DA: case 0x01D3: case 0x01CD: case 0x016D: case 0x01D1: case 0x01D2: case 0x0112: case 0x018C:
			// Cutscenes: the camera, fades, who is in control
			case 0x0111: case 0x01CB: case 0x00DD: case 0x00DE: case 0x00E0: case 0x00E1: case 0x01CA: case 0x01CF: case 0x01D5:
			case 0x00DF: case 0x0177: case 0x00EC: case 0x00ED: case 0x01CE: case 0x00F3: case 0x01B7:
			// Music
			case 0x7FFF:
			// Sounds tied to objects, and their loudness
			case 0x00CF: case 0x00D1: case 0x00D2: case 0x016B: case 0x0179: case 0x01D9: case 0x01A2:
			// Housekeeping the game needs and this does not
			case 0x01B3: case 0x01B5: case 0x0145: case 0x0146: case 0x01E0: case 0x0148: case 0x0185: case 0x01A1: case 0x01A0:
			case 0x000A: case 0x0132: case 0x0136: case 0x0124: case 0x013C: case 0x013E: case 0x01C5:
			case 0x0028: case 0x0029: case 0x0068: case 0x0069: case 0x0025: case 0x01AD: case 0x01AE: case 0x01AF:
			case 0x01A3: case 0x00FB: case 0x00FE: case 0x00DC: case 0x01B8: case 0x01DC: case 0x0019: case 0x001A: case 0x016E:
				return PdOutcome.Done;

			// Questions whose answer, with none of that built, is "it is over" or "no"
			case 0x0113: return PdOutcome.False;

			// "Has the fade finished", "has the player's walk finished": there are none, so yes, or scripts wait for ever.
			case 0x00E5: case 0x0178: return PdOutcome.True;

			// "Has a button been pressed to skip this cutscene?" Yes: there are no cutscenes to watch,
			// so a script goes straight to where its cutscene ends, without playing its lines over the level.
			case 0x0174: return PdOutcome.True;
			case 0x01CC: case 0x01DD: case 0x01A7: case 0x014B: return PdOutcome.True;
		}

		return PdOutcome.NotHandled;
	}
}
