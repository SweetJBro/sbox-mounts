using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>One of the game's levels and the files it is built from.</summary>
internal readonly record struct Stage( string Name, string Title, string Geometry, string Setup, int Backdrop = -1 )
{
	/// <summary>
	/// The game's own list pairs each level with a geometry file and a setup file; several missions
	/// reuse one building. Test levels the game never shows are left out.
	/// </summary>
	public static readonly Stage[] All =
	{
		new( "defection", "dataDyne Central: Defection", "ame", "ame", 0x01 ),
		new( "investigation", "dataDyne Research: Investigation", "ear", "ear" ),
		new( "extraction", "dataDyne Central: Extraction", "ame", "ark", 0x01 ),
		new( "villa", "Carrington Villa: Hostage One", "eld", "eld" ),
		new( "chicago", "Chicago: Stealth", "pete", "pete" ),
		new( "g5building", "G5 Building: Reconnaissance", "depo", "depo" ),
		new( "infiltration", "Area 51: Infiltration", "lue", "lue", 0x0f ),
		new( "rescue", "Area 51: Rescue", "lue", "lip", 0x0f ),
		new( "escape", "Area 51: Escape", "lue", "tra", 0x0f ),
		new( "airbase", "Air Base: Espionage", "cave", "cave" ),
		new( "airforceone", "Air Force One: Antiterrorism", "rit", "rit" ),
		new( "crashsite", "Crash Site: Confrontation", "azt", "azt" ),
		new( "pelagic", "Pelagic II: Exploration", "dam", "dam" ),
		new( "deepsea", "Deep Sea: Nullify Threat", "pam", "pam" ),
		new( "defense", "Carrington Institute: Defense", "dish", "imp" ),
		new( "attackship", "Attack Ship: Covert Assault", "lee", "lee", 0x71 ),
		new( "skedarruins", "Skedar Ruins: Battle Shrine", "sho", "sho", 0x02 ),
		new( "mbr", "Mr. Blonde's Revenge", "ame", "wax", 0x01 ),
		new( "maiansos", "Maian SOS", "lue", "sev", 0x0f ),
		new( "war", "WAR!", "sho", "stat", 0x02 ),
		new( "duel", "The Duel", "dish", "ate" ),
		new( "citraining", "Carrington Institute", "dish", "dish" ),
		new( "mp_skedar", "Multiplayer: Skedar", "oat", "oat" ),
		new( "mp_pipes", "Multiplayer: Pipes", "crad", "crad" ),
		new( "mp_ravine", "Multiplayer: Ravine", "arec", "arec" ),
		new( "mp_g5building", "Multiplayer: G5 Building", "cryp", "cryp" ),
		new( "mp_sewers", "Multiplayer: Sewers", "mp10", "mp10" ),
		new( "mp_warehouse", "Multiplayer: Warehouse", "mp4", "mp4" ),
		new( "mp_grid", "Multiplayer: Grid", "mp15", "mp15" ),
		new( "mp_ruins", "Multiplayer: Ruins", "mp9", "mp9" ),
		new( "mp_area52", "Multiplayer: Area 52", "mp3", "mp3" ),
		new( "mp_base", "Multiplayer: Base", "mp1", "mp1" ),
		new( "mp_fortress", "Multiplayer: Fortress", "mp12", "mp12" ),
		new( "mp_villa", "Multiplayer: Villa", "mp13", "mp13" ),
		new( "mp_carpark", "Multiplayer: Car Park", "mp5", "mp5" ),
		new( "mp_temple", "Multiplayer: Temple", "jun", "jun" ),
		new( "mp_complex", "Multiplayer: Complex", "ref", "ref" ),
		new( "mp_felicity", "Multiplayer: Felicity", "mp11", "mp11" ),
	};
}

/// <summary>
/// A level as a scene: its rooms as one model you can walk on, lit evenly so the game's baked
/// vertex lighting shows as it is, and the props its setup file places. Nothing is scripted: doors
/// do not open and nobody is home.
/// </summary>
internal sealed class LevelLoader( Stage stage, int geometryFile, int padsFile, int setupFile ) : SceneLoader<GameMount>, Sandbox.Mounting.ITitleProvider, Sandbox.Mounting.IThumbnailProvider
{
	/// <summary>The level's name as the game gives it, shown in the map list beside the file name.</summary>
	public string Title => stage.Title;

	Texture _thumbnail;
	bool _thumbnailTried;

	/// <summary>
	/// A picture for the map list: the level drawn from its own geometry, from where you would
	/// stand in it. Made the first time it is asked for and kept.
	/// </summary>
	public Texture Thumbnail
	{
		get
		{
			if ( _thumbnailTried ) return _thumbnail;
			_thumbnailTried = true;

			const int width = 256, height = 144;
			_thumbnail = Loading.Try( $"{Path} (picture)", () =>
			{
				var level = PdLevelReader.Read( Host.Rom.RawFile( geometryFile ).ToArray(), Host.Materials.Size );
				var pixels = PdThumbnail.OfLevel( level.Geometry.Meshes, Host.Materials.Colour, width, height );
				return pixels is null ? null : Texture.Create( width, height ).WithName( $"{Path}.thumbnail" ).WithData( pixels ).Finish();
			} );
			return _thumbnail;
		}
	}

	/// <summary>
	/// The rooms' model. A saved scene only knows it by name, so it is held here for as long as the
	/// scene is loaded, or it could be thrown away while still in use.
	/// </summary>
	Model _world;

	/// <summary>The cloud and water planes' models, held for the same reason.</summary>
	readonly List<Model> _planes = new();

	protected override void OnSceneUnloaded()
	{
		_world = null;
		_planes.Clear();
		PdShaded.Floor = null;
	}

	protected override void BuildScene()
	{
		try
		{
			Build();
		}
		catch ( System.Exception e )
		{
			Log.Warning( $"Perfect Dark: could not build {stage.Name}: {e.GetType().Name}: {e.Message}" );
		}
	}

	void Build()
	{
		var level = PdLevelReader.Read( Host.Rom.RawFile( geometryFile ).ToArray(), Host.Materials.Size );
		if ( level.FailedRooms > 0 ) Log.Warning( $"{stage.Name}: {level.FailedRooms} of {level.RoomCount} rooms could not be read" );

		// The level's sky, fog, and where its surfaces' see-through amounts come from.
		var environment = PdEnvironment.For( Host.Rom.DataSegment, PdStages.NumberOf( Host.Rom.DataSegment, geometryFile, padsFile, setupFile ) );
		if ( environment.EnvAlpha ) UseEnvAlpha( level.Geometry );

		string worldName = $"{Host.Ident}/maps/{stage.Name}/world.vmdl";
		var points = new List<Vector3>();
		var meshes = ModelBuilding.Meshes( Host, worldName, level.Geometry, ModelBuilding.Inches, true, points, level: true );

		var world = new GameObject( true, stage.Title ) { IsStatic = true };

		if ( meshes.Count > 0 )
		{
			var builder = Model.Builder.WithName( worldName );
			builder.AddBone( ModelBuilding.JointName( 0 ), Vector3.Zero, Rotation.Identity, null );
			foreach ( var mesh in meshes ) builder.AddMesh( mesh );

			// Every triangle is its own three points, so the collision mesh is just the points in order.
			var indices = new List<int>( points.Count );
			for ( int i = 0; i < points.Count; i++ ) indices.Add( i );
			builder.AddCollisionMesh( points, indices );

			var model = builder.Create();
			_world = model;
			var collider = world.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;

			// Drawn a room at a time, so that each room's lights can go up and down on their own as
			// the level's scripts turn them (roomSetLightOp); the whole level is still one solid.
			int drawn = 0;
			foreach ( var room in level.RoomParts.Keys.OrderBy( n => n ) )
			{
				string roomName = $"{Host.Ident}/maps/{stage.Name}/room{room}.vmdl";
				var roomMeshes = ModelBuilding.Meshes( Host, roomName, level.RoomModel( room ), ModelBuilding.Inches, true, level: true );
				if ( roomMeshes.Count == 0 ) continue;
				var roomBuilder = Model.Builder.WithName( roomName );
				roomBuilder.AddBone( ModelBuilding.JointName( 0 ), Vector3.Zero, Rotation.Identity, null );
				foreach ( var mesh in roomMeshes ) roomBuilder.AddMesh( mesh );
				var roomObject = new GameObject( world, true, $"room {room}" ) { IsStatic = true };
				roomObject.AddComponent<ModelRenderer>().Model = roomBuilder.Create();
				roomObject.AddComponent<PdRoom>().Number = room;
				drawn++;
			}
			if ( drawn == 0 ) world.AddComponent<ModelRenderer>().Model = model;     // nothing apart: drawn whole, as before
			else if ( level.Portals.Count > 0 )
			{
				var view = world.AddComponent<PdRoomView>();
				view.GeometryFile = geometryFile;
				view.TilesFile = Host.Rom.FindFile( $"bgdata/bg_{stage.Geometry}_tilesZ" );
				view.Backdrop = stage.Backdrop;
			}
		}

		var ambient = new GameObject( true, "ambient" ) { Parent = world };
		ambient.AddComponent<AmbientLight>().Color = Color.White;
		AddSky( world, environment );
		AddPlanes( world, environment, points );

		// NPCs find their way over a walkable-ground map, which a scene has to ask for.
		Game.ActiveScene.NavMesh.IsEnabled = true;

		List<PdPad> pads = null;
		byte[] setup = null;
		try
		{
			if ( padsFile >= 0 ) pads = PdPads.Read( Host.Rom.ReadFile( padsFile ) );
			if ( setupFile >= 0 ) setup = Host.Rom.ReadFile( setupFile );
		}
		catch ( InvalidDataException e )
		{
			Log.Warning( $"{stage.Name}: {e.Message}" );
		}

		// The level's scripts are run by a director that reads them from the ROM when the level starts.
		var director = world.AddComponent<PdDirector>();
		director.Stage = stage.Name;
		director.SetupFile = setupFile;
		director.PadsFile = padsFile;
		director.GeometryFile = geometryFile;

		if ( !AddStart( world, pads, setup ) ) AddSpawn( world, points );
		// The game's own floors, from the level's collision tiles, for settling what it places.
		int tilesFile = Host.Rom.FindFile( $"bgdata/bg_{stage.Geometry}_tilesZ" );
		PdFloor floor = null;
		try { if ( tilesFile >= 0 ) floor = PdFloor.FromTiles( Host.Rom.ReadFile( tilesFile ) ); }
		catch ( InvalidDataException e ) { Log.Warning( $"{stage.Name}: {e.Message}" ); }
		PdShaded.Floor = floor;
		PlaceObjects( world, floor );
		if ( pads is not null && setup is not null ) PlacePeople( world, pads, setup );
	}

	/// <summary>
	/// In most levels the game rewrites each room's display lists as it loads them so that a
	/// surface's see-through amount is its env colour's alpha rather than its vertices' (bg.c,
	/// the combiner swap after room load): the vertices' alpha is then replaced by it here.
	/// </summary>
	static void UseEnvAlpha( PdModel geometry )
	{
		foreach ( var mesh in geometry.Meshes )
			for ( int i = 0; i < mesh.Vertices.Count; i++ )
			{
				var v = mesh.Vertices[i];
				v.A = (byte)mesh.EnvAlpha;
				mesh.Vertices[i] = v;
			}
	}

	/// <summary>The level's sky colour behind everything, and its fog if it has any, the colour of the sky.</summary>
	static void AddSky( GameObject world, PdEnvironment environment )
	{
		var colour = new Color32( (byte)environment.SkyR, (byte)environment.SkyG, (byte)environment.SkyB ).ToColor();
		var sky = new GameObject( true, "sky" ) { Parent = world };
		sky.AddComponent<PdSky>().Color = colour;
		if ( !environment.Fog ) return;

		var fog = sky.AddComponent<Fog>();
		fog.Mode = Sandbox.Rendering.FogMode.Distance;
		fog.DistanceRange = new Vector2( environment.FogStartDistance, environment.FogEndDistance ) * ModelBuilding.Inches;
		fog.Color = colour;
	}

	/// <summary>The game's three sky and water textures (g_TcSkyWaterConfigs): number and width.</summary>
	static readonly (int Number, int Size)[] SkyTextures = { (0x0013, 64), (0x0c90, 64), (0x0014, 32) };

	/// <summary>
	/// The level's cloud plane overhead and water plane below, where its environment row has them:
	/// a large square around the level at the row's height. Clouds show the sky colour where the
	/// texture is dark and the cloud colour where it is bright; water is its texture times its colour
	/// (sky.c's combine modes). Both fade to the sky toward their edges.
	/// </summary>
	void AddPlanes( GameObject world, PdEnvironment environment, List<Vector3> points )
	{
		if ( (!environment.Clouds && !environment.Water) || points.Count == 0 ) return;

		// The level's middle and size in the game's units (ModelBuilding.Point puts game x, z at s&box y, x).
		var box = BBox.FromPoints( points );
		float s = 1f / ModelBuilding.Inches;
		float centreX = box.Center.y * s, centreZ = box.Center.x * s;
		float half = System.MathF.Max( box.Size.x, box.Size.y ) * s / 2;
		float radius = half + System.MathF.Max( environment.Far, 10000 );
		var sky = new Color32( (byte)environment.SkyR, (byte)environment.SkyG, (byte)environment.SkyB ).ToColor();

		// The game draws the clouds before the level, with no depth, so nothing is ever behind them.
		// Here they are real geometry, so where the level reaches above them they go just over its top.
		float top = box.Maxs.z * s;
		float cloudsAt = System.MathF.Max( environment.CloudsHeight, top + 100 );
		if ( cloudsAt > environment.CloudsHeight + 1 ) Log.Info( $"{stage.Name}: clouds raised from {environment.CloudsHeight:0} to {cloudsAt:0}, over the level's top" );

		if ( environment.Clouds )
			AddPlane( world, "clouds", environment.CloudsType, centreX, centreZ, radius, cloudsAt, true, 0.1f,
				fade => environment.CloudColour( fade ), new Vector4( sky.r, sky.g, sky.b, 1 ) );
		if ( environment.Water )
			AddPlane( world, "water", environment.WaterType, centreX, centreZ, radius, environment.WaterHeight, false, 1,
				fade => environment.WaterColour( fade ), Vector4.Zero );
	}

	void AddPlane( GameObject world, string name, int type, float centreX, float centreZ, float radius, float height, bool overhead, float coordinateScale,
		System.Func<float, (float R, float G, float B)> colour, Vector4 skyMix )
	{
		var (number, size) = SkyTextures[System.Math.Clamp( type, 0, SkyTextures.Length - 1 )];
		var plane = PdSkyPlane.Grid( centreX, centreZ, radius, height, 16, size, coordinateScale );
		var facing = overhead ? Vector3.Down : Vector3.Up;

		var vertices = new PdModelVertex[plane.Points.Length];
		var corners = new Vector3[plane.Points.Length];
		for ( int i = 0; i < vertices.Length; i++ )
		{
			var p = plane.Points[i];
			var (r, g, b) = colour( p.Fade );
			corners[i] = ModelBuilding.Point( p.X, p.Y, p.Z, ModelBuilding.Inches );
			vertices[i] = new PdModelVertex
			{
				Position = corners[i], Normal = facing, Tangent = new Vector4( 1, 0, 0, 1 ), TexCoord = new Vector2( p.U, p.V ),
				Color = new Color32( (byte)System.Math.Clamp( r, 0, 255 ), (byte)System.Math.Clamp( g, 0, 255 ), (byte)System.Math.Clamp( b, 0, 255 ), 255 ),
				BlendIndices = new Color32( 0, 0, 0, 0 ), BlendWeights = new Color32( 255, 0, 0, 0 ),
			};
		}

		// Both faces, so it shows whichever way round the axes turn it.
		var indices = new List<int>( plane.Indices );
		for ( int i = 0; i + 2 < plane.Indices.Length; i += 3 )
			indices.AddRange( new[] { plane.Indices[i], plane.Indices[i + 2], plane.Indices[i + 1] } );

		var mesh = new Mesh( Host.Materials.Numbered( number, false, false, MaterialCache.Draw.Solid ) );
		mesh.CreateVertexBuffer<PdModelVertex>( vertices.Length, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = BBox.FromPoints( corners );

		var model = Model.Builder.WithName( $"{Host.Ident}/maps/{stage.Name}/{name}.vmdl" ).AddMesh( mesh ).Create();
		_planes.Add( model );
		var go = new GameObject( true, name ) { Parent = world };
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		go.AddComponent<PdLook>().SkyMix = skyMix;
		go.AddComponent<PdSkyScroll>().TextureSize = size;
	}

	/// <summary>One of the game's sounds as an event, by the game's name for it; null for none.</summary>
	/// <summary>
	/// Something a character carries (OBJFLAG_ASSIGNEDTOCHR, its pad naming the character): built
	/// hidden, to be dropped where that character dies. Only what the player could pick up from
	/// there is built; carried guns are the guards' own sidearms.
	/// </summary>
	void Carried( GameObject world, PdPlacedObject placed, IReadOnlyList<PdModelEntry> table )
	{
		if ( placed.Type == PdPickup.Weapon || !PdPickup.Collectable( placed.Type, placed.Flags ) ) return;
		if ( placed.Model < 0 || placed.Model >= table.Count ) return;
		int file = table[placed.Model].File;
		if ( Host.ModelPath( file ) is not { } path || Model.Load( path ) is not { IsError: false } model ) return;

		float built = PdModelTable.ScaleOfFile( table, file, GameMount.BodyScale );
		var go = new GameObject( false, Host.Rom.FileName( file ) ) { Parent = world };
		go.WorldScale = table[placed.Model].Scale * placed.ExtraScale / built;
		var thing = go.AddComponent<PdThing>();
		(thing.Index, thing.Kind, thing.Pad, thing.ObjectFlags, thing.KeyFlags, thing.HeldBy) = (placed.Index, placed.Type, -1, placed.Flags, placed.KeyFlags, placed.Pad);
		go.AddComponent<ModelRenderer>().Model = model;
	}

	SoundEvent DoorSound( int name )
	{
		if ( name == 0 ) return null;
		int number = PdSoundMap.Resolve( Host.Rom.DataSegment, name );
		return number >= 1 ? GameResource.Load<SoundEvent>( $"mount://{Host.Ident}/sounds/sfx/{number:0000}.vsnd/play.sound" ) : null;
	}

	/// <summary>Where a pad is and which way it faces, level on the ground.</summary>
	static (Vector3 Position, Rotation Facing) At( PdPad pad )
	{
		var position = ModelBuilding.Point( pad.X, pad.Y, pad.Z, ModelBuilding.Inches );
		var look = ModelBuilding.Point( pad.LookX, pad.LookY, pad.LookZ, 1 ).WithZ( 0 );
		return (position, look.Length > 0.01f ? Rotation.LookAt( look.Normal, Vector3.Up ) : Rotation.Identity);
	}

	/// <summary>The player's start as the level's own intro list gives it. False if it gives none.</summary>
	bool AddStart( GameObject world, List<PdPad> pads, byte[] setup )
	{
		if ( pads is null || setup is null ) return false;

		int made = 0;
		foreach ( int number in PdSetup.ReadIntro( setup ).StartPads )
		{
			if ( number < 0 || number >= pads.Count ) continue;
			var (position, facing) = At( pads[number] );
			var spawn = new GameObject( true, "start" ) { Parent = world };
			spawn.WorldPosition = position + Vector3.Up * 4;
			spawn.WorldRotation = facing;
			spawn.AddComponent<SpawnPoint>();
			made++;
		}
		if ( made > 0 ) Log.Info( $"{stage.Name}: {made} start points from the level's intro list" );
		return made > 0;
	}

	/// <summary>
	/// The characters the level places, as NPCs: the body and head its record names, standing on
	/// its pad. Each carries its number and the id of its script, which is what runs it.
	/// </summary>
	void PlacePeople( GameObject world, List<PdPad> pads, byte[] setup )
	{
		var bodies = Host.Bodies;
		var guns = PdSetup.ReadHeldWeapons( setup );
		var table = Host.ModelTable;
		int placed = 0, failed = 0, armed = 0;
		foreach ( var person in PdSetup.ReadPeople( setup ) )
		{
			// Some are placed for certain difficulties only: a flag each for the three, easiest first.
			const uint onlySome = 0x20 | 0x40 | 0x80;
			uint thisOne = 0x20u << System.Math.Clamp( PdGun.Difficulty, 0, 2 );
			if ( (person.SpawnFlags & onlySome) != 0 && (person.SpawnFlags & thisOne) == 0 ) continue;

			if ( person.Pad < 0 || person.Pad >= pads.Count || person.Body >= bodies.Count ) { failed++; continue; }

			int body = bodies[person.Body].File;
			int head = person.Head >= 0 && person.Head < bodies.Count ? bodies[person.Head].File : 0;
			var (position, facing) = At( pads[person.Pad] );

			var go = new GameObject( true, $"{Host.Rom.FileName( body )} {person.Number}" ) { Parent = world };
			go.WorldPosition = position;
			go.WorldRotation = facing;

			var guard = GuardBuilder.Build( Host, go, $"{Path}/person{person.Number}", body, head, go.Name );
			if ( guard is null )
			{
				go.Destroy();
				failed++;
				continue;
			}

			// The gun the level gives this character, in its hand.
			if ( guns.TryGetValue( person.Number, out int row ) && row >= 0 && row < table.Count && guard.Body.IsValid() && guard.Body.HandBone is not null
				&& Host.ModelPath( table[row].File ) is { } gunPath && Model.Load( gunPath ) is { IsError: false } gunModel )
			{
				var held = new GameObject( go, true, "Gun" ).AddComponent<ModelRenderer>();
				held.Model = gunModel;
				guard.Body.Gun = held;
				// Dropped where the guard dies, as the gun the player can pick up (chrDropItems).
				guard.DropsGun = Host.GunPrefabPath( table[row].File );

				// Its flash when the guard fires it, at the points the gun's own model gives.
				try
				{
					var gunData = PdModelReader.Read( Host.Rom.ReadFile( table[row].File ), Host.Materials.Size );
					PdGunfireFlash.Add( held.GameObject, gunData, PdModelTable.ScaleOfFile( table, table[row].File, table[row].Scale ) * ModelBuilding.Inches );
				}
				catch ( System.Exception e ) when ( e is System.IO.InvalidDataException or System.IndexOutOfRangeException or System.ArgumentException )
				{
					// A gun whose file will not read simply has no flash.
				}
				armed++;
			}

			guard.Placed = true;
			guard.Number = person.Number;
			guard.Script = person.Script;
			guard.Team = person.Team;
			guard.Squadron = person.Squadron;
			guard.NaturalAnim = person.NaturalAnim;
			if ( person.ViewDistance > 0 ) guard.ViewDistance = person.ViewDistance;
			if ( person.HearScale > 0 ) guard.HearScale = person.HearScale;
			placed++;
		}
		Log.Info( $"{stage.Name}: placed {placed} characters, {armed} with a gun in hand; {failed} could not be made" );
	}

	/// <summary>
	/// Somewhere to start when the level's intro list names nowhere: a piece of floor near the
	/// middle of the level with room to stand.
	/// </summary>
	void AddSpawn( GameObject world, List<Vector3> points )
	{
		var flat = new float[points.Count * 3];
		for ( int i = 0; i < points.Count; i++ ) (flat[i * 3], flat[i * 3 + 1], flat[i * 3 + 2]) = (points[i].x, points[i].y, points[i].z);

		if ( !PdSpawn.Find( flat, 2, 80, out var at ) )
		{
			Log.Warning( $"{stage.Name}: found no floor to start on" );
			return;
		}

		var spawn = new GameObject( true, "spawn" ) { Parent = world };
		spawn.WorldPosition = new Vector3( at[0], at[1], at[2] + 4 );
		spawn.AddComponent<SpawnPoint>();
	}

	/// <summary>
	/// A room's settled brightness for shading what is in it. The game works this out from its
	/// lights through the level's portals (dlights.c); until that is read every room counts as
	/// fully lit, 255, which is also the game's value for a room it has not yet worked out.
	/// </summary>
	public const int FullBrightness = 255;

	void PlaceObjects( GameObject world, PdFloor floor )
	{
		if ( padsFile < 0 || setupFile < 0 ) return;

		List<PdPad> pads;
		List<PdPlacedObject> objects;
		try
		{
			pads = PdPads.Read( Host.Rom.ReadFile( padsFile ) );
			objects = PdSetup.ReadObjects( Host.Rom.ReadFile( setupFile ) );
		}
		catch ( InvalidDataException e )
		{
			Log.Warning( $"{stage.Name}: {e.Message}" );
			return;
		}

		const uint elsewhere = PdPlacedObject.HeldByCharacter | PdPlacedObject.InsideAnother;
		var table = Host.ModelTable;

		int put = 0, missing = 0;
		var doors = new Dictionary<int, PdDoorMover>();
		var partners = new List<(PdDoorMover Door, int Other)>();
		var lifts = new List<(PdLiftMover Lift, PdLift Record)>();
		foreach ( var placed in objects )
		{
			if ( (placed.Flags & PdPlacedObject.HeldByCharacter) != 0 ) { Carried( world, placed, table ); continue; }
			if ( (placed.Flags & elsewhere) != 0 || placed.Pad < 0 || placed.Pad >= pads.Count ) continue;
			if ( placed.Model < 0 || placed.Model >= table.Count ) continue;
			if ( placed.LeftOutOf( System.Math.Clamp( PdGun.Difficulty, 0, 2 ) ) ) continue;

			var pad = pads[placed.Pad];

			int file = table[placed.Model].File;
			if ( Host.ModelPath( file ) is not { } path || Model.Load( path ) is not { IsError: false } model )
			{
				missing++;
				continue;
			}

			// The model resource is already built at the file's usual size, so only the difference
			// between that and what this placement asks for is left to apply.
			float built = PdModelTable.ScaleOfFile( table, file, GameMount.BodyScale );
			// Objects drop to the floor below their pads, or onto what was placed there before them;
			// doors keep to their frames.
			var bounds = Host.ModelBounds( file );
			PdFloor.Ground? landed = null;
			var m = PdPlacement.PlaceObject( pad, placed, bounds, table[placed.Model].Scale, !PdPlacedObject.Drops( placed ) || floor is null ? null : ( x, y, z, h ) => landed = floor.Below( x, y, z, pad.Room, h ) );

			// What it is shaded by: the floor it stands on, or for anything not dropped the floor below it.
			var under = landed ?? floor?.Below( m[9], m[10], m[11], pad.Room );
			var shade = PdShade.Of( under?.Colour ?? 0x0fff, placed.Flags, FullBrightness );
			floor?.AddPlaced( m, bounds );

			var forward = ModelBuilding.Point( m[6], m[7], m[8], 1 );
			var left = ModelBuilding.Point( m[0], m[1], m[2], 1 );
			var up = ModelBuilding.Point( m[3], m[4], m[5], 1 );
			if ( forward.Length < 0.0001f || up.Length < 0.0001f || left.Length < 0.0001f ) continue;

			var go = new GameObject( true, Host.Rom.FileName( file ) ) { Parent = world, IsStatic = placed.Opens is null && placed.Lift is null && placed.Type != PdPlacedObject.HovercarType };
			go.WorldPosition = ModelBuilding.Point( m[9], m[10], m[11], ModelBuilding.Inches );
			go.WorldRotation = Rotation.LookAt( forward.Normal, up.Normal );
			go.WorldScale = new Vector3( forward.Length, left.Length, up.Length ) / built;

			// What scripts need to know about it, found through the tags that number objects.
			var thing = go.AddComponent<PdThing>();
			thing.Index = placed.Index;
			if ( placed.Type == PdPlacedObject.HovercarType && placed.Script >= 0 )
			{
				var car = go.AddComponent<PdHovercar>();
				(car.Script, car.Hoverbot) = (placed.Script, (placed.Flags & PdPlacedObject.Hoverbot) != 0);
			}
			thing.Kind = placed.Type;
			thing.Pad = placed.Pad;
			thing.ObjectFlags = placed.Flags;
			thing.KeyFlags = placed.KeyFlags;

			var shown = go.AddComponent<ModelRenderer>();
			shown.Model = model;
			// The game draws a flipped door with its front faces culled (objRender, DOORFLAG_FLIP).
			if ( placed.Opens is { Flip: true } && Host.FlippedModelPath( file ) is { } flippedPath && Model.Load( flippedPath ) is { IsError: false } flipped )
				shown.Model = flipped;
			var look = go.AddComponent<PdLook>();
			look.Shade = new Vector4( shade.R, shade.G, shade.B, shade.A ) / 255f;
			(look.FloorColour, look.ObjectFlags, look.Room) = (under?.Colour ?? 0x0fff, placed.Flags, pad.Room);
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;
			put++;

			if ( placed.Opens is { } record && record.Kind is PdDoor.Slides or PdDoor.Rises or PdDoor.Swings )
			{
				var motion = PdDoorMotion.Of( pad, record, placed.Flags );
				var door = go.AddComponent<PdDoorMover>();
				door.Swings = motion.Swings;
				door.Travel = ModelBuilding.Point( motion.Travel[0], motion.Travel[1], motion.Travel[2], ModelBuilding.Inches );
				door.Hinge = ModelBuilding.Point( motion.Hinge[0], motion.Hinge[1], motion.Hinge[2], ModelBuilding.Inches );
				door.Axis = ModelBuilding.Point( motion.Axis[0], motion.Axis[1], motion.Axis[2], 1 ).Normal;
				door.Sign = motion.Sign;

				// A few records carry numbers no door could mean; kept within what one could.
				door.MaxFrac = motion.Swings ? System.Math.Clamp( record.MaxFrac, 10, 170 ) : System.Math.Clamp( record.MaxFrac, 0.1f, 1 );
				door.Speed = System.Math.Clamp( record.SpeedPerSecond, 0, motion.Swings ? 720 : 8 );
				door.Accel = System.Math.Max( record.AccelPerSecond, 0 );
				door.Automatic = record.Automatic;
				door.CloseAfter = record.CloseAfterSeconds;
				door.KeyFlags = record.KeyFlags;
				door.Flags2 = placed.Flags2;
				(door.Pad, door.Flip) = (pad, record.Flip);

				foreach ( int name in PdDoorSounds.Opening( record.SoundKind ) ) door.OpeningSounds.Add( DoorSound( name ) );
				foreach ( int name in PdDoorSounds.Closing( record.SoundKind ) ) door.ClosingSounds.Add( DoorSound( name ) );
				door.OpenedSound = DoorSound( PdDoorSounds.Opened( record.SoundKind ) );
				door.ClosedSound = DoorSound( PdDoorSounds.Closed( record.SoundKind ) );

				doors[placed.Index] = door;
				if ( record.Sibling >= 0 ) partners.Add( (door, record.Sibling) );
			}

			if ( placed.Lift is { } liftRecord && liftRecord.Stops[0] >= 0 && liftRecord.Stops[0] < pads.Count )
			{
				var lift = go.AddComponent<PdLiftMover>();
				var first = pads[liftRecord.Stops[0]];
				var origin = ModelBuilding.Point( first.X, first.Y, first.Z, ModelBuilding.Inches );
				for ( int i = 0; i < 4; i++ )
				{
					int stop = liftRecord.Stops[i];
					bool used = stop >= 0 && stop < pads.Count;
					lift.Used.Add( used );
					lift.Stops.Add( used ? ModelBuilding.Point( pads[stop].X, pads[stop].Y, pads[stop].Z, ModelBuilding.Inches ) - origin : Vector3.Zero );
					lift.Doors.Add( null );
				}
				lift.Accel = liftRecord.Accel;
				lift.MostSpeed = liftRecord.MostSpeed;
				foreach ( int name in PdDoorSounds.Opening( liftRecord.SoundKind ) ) lift.SetOffSounds.Add( DoorSound( name ) );
				lift.ArriveSound = DoorSound( PdDoorSounds.Opened( liftRecord.SoundKind ) );
				lifts.Add( (lift, liftRecord) );
			}
		}

		foreach ( var (door, other) in partners )
			if ( doors.TryGetValue( other, out var partner ) ) door.Partner = partner;
		foreach ( var (lift, record) in lifts )
			for ( int i = 0; i < 4; i++ )
				if ( record.Doors[i] >= 0 && doors.TryGetValue( record.Doors[i], out var liftDoor ) )
					(lift.Doors[i], liftDoor.Lift, liftDoor.LiftStop) = (liftDoor, lift, i);

		Log.Info( $"{stage.Name}: placed {put} of {objects.Count} objects; {missing} had no model that would load; {doors.Count} doors open, {lifts.Count} lifts" );
	}
}
