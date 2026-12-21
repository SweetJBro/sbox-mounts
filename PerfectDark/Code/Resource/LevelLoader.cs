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

		// The game's own floors, from the level's collision tiles, for settling what it places.
		int tilesFile = Host.Rom.FindFile( $"bgdata/bg_{stage.Geometry}_tilesZ" );
		PdFloor floor = null;
		try { if ( tilesFile >= 0 ) floor = PdFloor.FromTiles( Host.Rom.ReadFile( tilesFile ) ); }
		catch ( InvalidDataException e ) { Log.Warning( $"{stage.Name}: {e.Message}" ); }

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

		if ( stage.Geometry == "lue" && floor is not null && setup is not null && pads is not null )
		{
			var leaves = PdSetup.ReadObjects( setup ).Where( o => o.Type == PdPlacedObject.Door && o.Pad >= 0 && o.Pad < pads.Count );
			PdLiftShaft.Complete( level, floor, leaves.Select( o => pads[o.Pad] ) );
		}

		string worldName = $"{Host.Ident}/maps/{stage.Name}/world.vmdl";
		var points = level.CollisionTriangles( stage.Geometry )
			.Select( v => ModelBuilding.Point( v.X, v.Y, v.Z, ModelBuilding.Inches ) ).ToList();
		var meshes = ModelBuilding.Meshes( Host, worldName, level.Geometry, ModelBuilding.Inches, true, level: true );

		var world = new GameObject( true, stage.Title ) { IsStatic = true };

		if ( meshes.Count > 0 )
		{
			var builder = Model.Builder.WithName( worldName );
			builder.AddBone( ModelBuilding.JointName( 0 ), Vector3.Zero, Rotation.Identity, null );
			foreach ( var mesh in meshes ) builder.AddMesh( mesh );

			// Every triangle is its own three points, so the collision mesh is just the points in order.
			var indices = new List<int>( points.Count );
			for ( int i = 0; i < points.Count; i++ ) indices.Add( i );
			if ( floor is not null )
			{
				AddSafetyWalls( stage.Geometry, floor, points, indices );
				CreateLadders( world, floor );
			}
			builder.AddCollisionMesh( points, indices );

			var model = builder.Create();
			_world = model;
			var collider = world.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;

			if ( stage.Geometry == "dam" )
			{
				// Pelagic II room 41. The docking basin has a rendered bottom
				// but no playable floor or way back up. Follow the tile edges
				// in world inches and leave the walkways and stairs open.
				void Rim( float x0, float y0, float x1, float y1 )
				{
					var edge = new GameObject( true, "Dock edge" ) { Parent = world, IsStatic = true };
					edge.WorldPosition = new Vector3( (x0 + x1) / 2, (y0 + y1) / 2, 47 );
					edge.AddComponent<BoxCollider>().Scale = new Vector3(
						System.MathF.Abs( x1 - x0 ) + 2, System.MathF.Abs( y1 - y0 ) + 2, 80 );
				}
				Rim( -224, -1919, 148, -1919 );
				Rim( 148, -1919, 148, -2373 );
				Rim( -224, -1919, -224, -2290 );
				Rim( -224, -2290, -297, -2290 );
			}

			// Drawn a room at a time, so that each room's lights can go up and down on their own as
			// the level's scripts turn them (roomSetLightOp); the whole level is still one solid.
			int drawn = 0;
			var skyline = stage.Geometry == "ame" ? new PdModel { Joints = level.Geometry.Joints } : null;
			foreach ( var room in level.RoomParts.Keys.OrderBy( n => n ) )
			{
				string roomName = $"{Host.Ident}/maps/{stage.Name}/room{room}.vmdl";
				var renderRoom = level.RoomModel( room );
				if ( skyline is not null ) PdLevel.SeparateSkyline( room, renderRoom, skyline );
				if ( stage.Geometry == "pam" && room is 80 or 86 or 87 or 88 or 89 )
					PdLevel.IlluminatePassage( renderRoom );
				var roomMeshes = ModelBuilding.Meshes( Host, roomName, renderRoom, ModelBuilding.Inches, true, level: true );
				if ( roomMeshes.Count == 0 ) continue;
				var roomBuilder = Model.Builder.WithName( roomName );
				roomBuilder.AddBone( ModelBuilding.JointName( 0 ), Vector3.Zero, Rotation.Identity, null );
				foreach ( var mesh in roomMeshes ) roomBuilder.AddMesh( mesh );
				bool horizon = renderRoom.Meshes.All( m => m.Surface == PdSurface.NoDepth );
				var roomObject = new GameObject( world, true, $"room {room}" ) { IsStatic = !horizon };
				roomObject.AddComponent<ModelRenderer>().Model = roomBuilder.Create();
				var piece = roomObject.AddComponent<PdRoom>();
				piece.Number = room;
				piece.Horizon = horizon;
				drawn++;
			}
			if ( drawn == 0 ) world.AddComponent<ModelRenderer>().Model = model;     // nothing apart: drawn whole, as before
			else if ( level.Portals.Count > 0 )
			{
				var view = world.AddComponent<PdRoomView>();
				view.GeometryFile = geometryFile;
				view.Atrium = stage.Geometry == "dish";
				view.TilesFile = tilesFile;
				view.Backdrop = stage.Backdrop;
				if ( skyline is not null && skyline.Meshes.Count > 0 )
				{
					string name = $"{Host.Ident}/maps/{stage.Name}/skyline.vmdl";
					var city = Model.Builder.WithName( name );
					city.AddBone( ModelBuilding.JointName( 0 ), Vector3.Zero, Rotation.Identity, null );
					foreach ( var mesh in ModelBuilding.Meshes( Host, name, skyline, ModelBuilding.Inches, true, level: true ) ) city.AddMesh( mesh );
					var surroundings = new GameObject( world, true, "Skyline" ) { IsStatic = true };
					view.Skyline = surroundings.AddComponent<ModelRenderer>();
					view.Skyline.Model = city.Create();
				}
				view.OpenDeck = stage.Geometry is "sho" or "cryp";
				if ( stage.Geometry == "azt" ) world.AddComponent<PdSnowSlopes>();
				bool catchVoid = stage.Geometry is "cave" or "sho" or "cryp";
				if ( catchVoid || floor?.HasPits == true )
					world.AddComponent<PdLedgeRecovery>().CatchVoid = catchVoid;
			}
		}

		var ambient = new GameObject( true, "ambient" ) { Parent = world };
		ambient.AddComponent<AmbientLight>().Color = Color.White;
		AddSky( world, environment );
		AddPlanes( world, environment, points );

		// NPCs find their way over a walkable-ground map, which a scene has to ask for.
		Game.ActiveScene.NavMesh.IsEnabled = true;

		// The level's scripts are run by a director that reads them from the ROM when the level starts.
		var director = world.AddComponent<PdDirector>();
		director.Stage = stage.Name;
		director.SetupFile = setupFile;
		director.PadsFile = padsFile;
		director.GeometryFile = geometryFile;

		PdShaded.Floor = floor;
		if ( !AddStart( world, pads, setup, floor ) ) AddSpawn( world, points );
		PlaceObjects( world, floor, level );
		if ( pads is not null && setup is not null ) PlacePeople( world, pads, setup, floor );
	}

	// The decorative rock faces in the ruins meet in a V, below the path.
	// The upper dataDyne walkway also has non-rendered side walls over
	// the shaft. Use its original faces, leaving the two lift entrances clear.
	static void AddSafetyWalls( string geometry, PdFloor floor, List<Vector3> points, List<int> indices )
	{
		foreach ( var wall in floor.Barriers )
		{
			bool shaft = geometry switch
			{
				"ame" => wall.Room == 99 && wall.Flags == 4,
				"lue" => wall.Room is >= 250 and <= 265 && wall.Flags == 4,
				"sho" => wall.Room == 66 && wall.MinX >= -3220 && wall.MaxX <= -3000 && wall.Top >= 50,
				_ => false
			};
			if ( !shaft && !wall.IsRail ) continue;
			int first = points.Count;
			for ( int i = 0; i < wall.X.Length; i++ )
				points.Add( ModelBuilding.Point( wall.X[i], wall.Y[i], wall.Z[i], ModelBuilding.Inches ) );
			for ( int i = 2; i < wall.X.Length; i++ )
			{
				indices.Add( first ); indices.Add( first + i - 1 ); indices.Add( first + i );
				indices.Add( first ); indices.Add( first + i ); indices.Add( first + i - 1 );
			}
		}
	}

	// MoveModeLadder expects an oriented box trigger tagged ladder. Fit the
	// horizontal span to the face itself, including ladders on diagonal walls.
	static void CreateLadders( GameObject world, PdFloor floor )
	{
		foreach ( var face in floor.Climbs )
		{
			Vector3 a = default, b = default;
			bool steps = face.SteepSteps;
			float length = 0;
			for ( int i = 0; i < face.X.Length; i++ )
			{
				var u = ModelBuilding.Point( face.X[i], 0, face.Z[i], ModelBuilding.Inches );
				for ( int j = 0; j < i; j++ )
				{
					if ( steps && (face.Top - face.Y[i] >= 4 || face.Top - face.Y[j] >= 4) ) continue;
					var v = ModelBuilding.Point( face.X[j], 0, face.Z[j], ModelBuilding.Inches );
					if ( u.Distance( v ) > length ) (a, b, length) = (u, v, u.Distance( v ));
				}
			}
			if ( length < 1 ) continue;
			var go = new GameObject( world, true, $"Ladder {face.Room}" ) { IsStatic = true };
			// The collision tile can end below the rim of a drain. Keep the player
			// attached until their feet have cleared the lip and they can step off.
			const float clearance = 14;
			go.WorldPosition = (a + b) * 0.5f + Vector3.Up * (((face.Top + face.Bottom) * ModelBuilding.Inches + clearance) * 0.5f);
			go.WorldRotation = Rotation.LookAt( Vector3.Cross( (b - a).Normal, Vector3.Up ) );
			go.Tags.Add( "ladder" );
			var trigger = go.AddComponent<BoxCollider>();
			trigger.IsTrigger = true;
			float depth = 18;
			if ( steps )
			{
				Vector3 centre = default;
				for ( int i = 0; i < 4; i++ )
					centre += ModelBuilding.Point( face.X[i], 0, face.Z[i], ModelBuilding.Inches / 4 );
				var offset = centre - (a + b) * 0.5f;
				go.WorldPosition += offset * 0.2f;
				go.WorldRotation = Rotation.LookAt( offset.Normal );
				// MoveModeLadder uses the narrow axis as its normal. Keep the
				// trigger centred near the lip so stepping off releases the player.
				depth = System.MathF.Min( length * 0.8f, depth + offset.Length * 2 );
			}
			trigger.Scale = new Vector3( depth, length, (face.Top - face.Bottom) * ModelBuilding.Inches + clearance );
		}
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
		// Fully fogged geometry must match the background at the horizon.
		var (r, g, b) = environment.LinearSky;
		fog.Color = new Color( r, g, b );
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

	/// <summary>Build carried items and script-controlled props hidden until
	/// their owner drops them or their script supplies a world position.</summary>
	void Deferred( GameObject world, PdPlacedObject placed, IReadOnlyList<PdModelEntry> table, bool held )
	{
		if ( placed.Model < 0 || placed.Model >= table.Count ) return;
		int file = table[placed.Model].File;
		if ( Host.ModelPath( file ) is not { } path || Model.Load( path ) is not { IsError: false } model ) return;

		float built = PdModelTable.ScaleOfFile( table, file, GameMount.BodyScale );
		var go = new GameObject( false, Host.Rom.FileName( file ) ) { Parent = world };
		go.WorldScale = table[placed.Model].Scale * placed.ExtraScale / built;
		var thing = go.AddComponent<PdThing>();
		(thing.Index, thing.Kind, thing.Pad, thing.ObjectFlags, thing.KeyFlags, thing.HeldBy) = (placed.Index, placed.Type, -1, placed.Flags, placed.KeyFlags, held ? placed.Pad : -1);
		thing.ModelFile = file;
		thing.WeaponNumber = placed.WeaponNumber;
		thing.PickupText = placed.PickupText;
		thing.Health = placed.Health;
		thing.ObjectFlags2 = placed.Flags2;
		thing.ObjectFlags3 = placed.Flags3;
		thing.AwaitingPlacement = !held;
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		renderer.Enabled = (placed.Flags2 & 0x80000) == 0;
		// A script can supply the first position through an animation.
		// Give the activated object a usable surface, as for fixed props.
		if ( !held && placed.Type == 3 )
		{
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = false;
			collider.Enabled = PdPlacedObject.SolidProp( placed.Type, placed.Flags, placed.Flags2 );
		}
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
	bool AddStart( GameObject world, List<PdPad> pads, byte[] setup, PdFloor floor )
	{
		if ( pads is null || setup is null ) return false;

		int made = 0;
		foreach ( int number in PdSetup.ReadIntro( setup ).StartPads )
		{
			if ( number < 0 || number >= pads.Count ) continue;
			var pad = pads[number];
			var (position, facing) = At( pad );
			// Intro pads can be at torso height. Land on the same room's floor before adding clearance.
			if ( floor?.Below( pad.X, pad.Y + 4, pad.Z, pad.Room ) is { } ground &&
				pad.Y - ground.Y is >= -4 and <= 180 )
				position = ModelBuilding.Point( pad.X, ground.Y, pad.Z, ModelBuilding.Inches );
			// Pipes has a tight corner at pad 5. Centre the player in room 38,
			// with space to turn towards either opening on the same tile.
			if ( stage.Name == "mp_pipes" && pad.X == -2480 && pad.Z == -2539 &&
				floor?.Below( -2440, pad.Y + 5, -2539, 38 ) is { } corner &&
				System.MathF.Abs( corner.Y - position.z / ModelBuilding.Inches ) < 5 )
				position = ModelBuilding.Point( -2440, corner.Y, -2539, ModelBuilding.Inches );
			// The Air Force One intro assigns an NPC to the player's exact pad.
			// Move along the corridor only when a nearby tile confirms the same floor.
			if ( stage.Name == "airforceone" && floor is not null )
			{
				foreach ( float distance in new[] { 120f, -120f, 90f, -90f } )
				{
					float x = pad.X + distance * pad.LookX, z = pad.Z + distance * pad.LookZ;
					if ( floor.Below( x, pad.Y + 5, z, pad.Room ) is not { } tile || System.MathF.Abs( tile.Y - position.z / ModelBuilding.Inches ) > 15 ) continue;
					position = ModelBuilding.Point( x, tile.Y, z, ModelBuilding.Inches );
					break;
				}
			}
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
	void PlacePeople( GameObject world, List<PdPad> pads, byte[] setup, PdFloor floor )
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
			var pad = pads[person.Pad];
			var (position, facing) = At( pad );
			if ( Host.Rom.FileName( body ) is not ("CeyespyZ" or "CchicrobZ" or "CdrcarrollZ") &&
				floor?.StandingY( pad.X, pad.Y, pad.Z, pad.Room ) is float ground )
				position = position.WithZ( (ground + 1) * ModelBuilding.Inches );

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
				guard.GunNumber = Host.WeaponFiles.FirstOrDefault( entry => entry.Value == table[row].File ).Key;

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
			guard.IsCamSpy = person.Body == 0x6c;
			guard.Team = person.Team;
			guard.Squadron = person.Squadron;
			guard.NaturalAnim = person.NaturalAnim;
			guard.VerticalAngle = person.VerticalAngle;
			guard.TeamScanDistance = person.TeamScanDistance;
			guard.Chair = person.Chair;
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

	void PlaceObjects( GameObject world, PdFloor floor, PdLevel level )
	{
		if ( padsFile < 0 || setupFile < 0 ) return;

		List<PdPad> pads;
		List<PdPlacedObject> objects;
		HashSet<int> tagged;
		try
		{
			pads = PdPads.Read( Host.Rom.ReadFile( padsFile ) );
			var setup = Host.Rom.ReadFile( setupFile );
			objects = PdSetup.ReadObjects( setup );
			tagged = new HashSet<int>( PdSetup.ReadTags( setup ).Values );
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
		var alternate = PdSetup.ReadScenery( Host.Rom.ReadFile( setupFile ) )
			.Where( link => link.Broken >= 0 ).Select( link => link.Broken ).ToHashSet();
		var lifts = new Dictionary<int, PdLiftMover>();
		var escalators = new Dictionary<int, PdEscalatorMover>();
		bool multiplayer = stage.Name.StartsWith( "mp_" );
		PdWeapon slotGun = null;
		var gates = PdLift.Gates( objects );
		foreach ( var placed in objects )
		{
			if ( placed.LeftOutOf( System.Math.Clamp( PdGun.Difficulty, 0, 2 ) ) ) continue;
			if ( multiplayer && placed.Type == PdPickup.Weapon && placed.WeaponNumber is >= 240 and <= 249 )
			{
				int weapon = PdEquipment.WeaponSlot( placed.WeaponNumber, true );
				if ( !Host.WeaponFiles.TryGetValue( weapon, out int gunFile ) &&
					!Host.WeaponFiles.TryGetValue( weapon = 2, out gunFile ) ) continue;
				if ( !Host.Weapons.TryGetValue( weapon, out slotGun ) ) continue;
				placed.WeaponNumber = weapon;
				placed.Model = -1;
				for ( int i = 0; i < table.Count; i++ )
					if ( table[i].File == gunFile ) { placed.Model = i; break; }
			}
			else if ( multiplayer && placed.Type == PdPickup.MultiAmmoCrate && slotGun is { AmmoKind: > 0 } )
				placed.Ammo = new() { [slotGun.AmmoKind] = System.Math.Max( slotGun.ClipSize, 1 ) };
			if ( placed.Model < 0 || placed.Model >= table.Count ) continue;
			if ( (placed.Flags & elsewhere) != 0 || placed.Pad < 0 || placed.Pad >= pads.Count )
			{
				// Scripts can still give, move or enable a tagged prop without a start pad.
				bool held = (placed.Flags & PdPlacedObject.HeldByCharacter) != 0;
				if ( tagged.Contains( placed.Index ) || (held && placed.Type != PdPickup.Weapon && PdPickup.Collectable( placed.Type, placed.Flags )) )
					Deferred( world, placed, table, held );
				continue;
			}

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
			bool step = placed.Type == PdPickup.EscalatorStep;
			if ( !step && !alternate.Contains( placed.Index ) && (placed.Flags2 & 0x80000) == 0 ) floor?.AddPlaced( m, bounds );

			var forward = ModelBuilding.Point( m[6], m[7], m[8], 1 );
			var left = ModelBuilding.Point( m[0], m[1], m[2], 1 );
			var up = ModelBuilding.Point( m[3], m[4], m[5], 1 );
			if ( forward.Length < 0.0001f || up.Length < 0.0001f || left.Length < 0.0001f ) continue;

			bool movable = (placed.Flags3 & 3) != 0 && placed.Type is 3 or 0x35;
			var go = new GameObject( true, Host.Rom.FileName( file ) ) { Parent = world, IsStatic = !step && !movable && placed.Opens is null && placed.Lift is null && !PdPlacedObject.IsVehicle( placed.Type ) };
			go.WorldPosition = ModelBuilding.Point( m[9], m[10], m[11], ModelBuilding.Inches );
			go.WorldRotation = Rotation.LookAt( forward.Normal, up.Normal );
			go.WorldScale = new Vector3( forward.Length, left.Length, up.Length ) / built;

			// What scripts need to know about it, found through the tags that number objects.
			var thing = go.AddComponent<PdThing>();
			thing.Index = placed.Index;
			if ( PdPlacedObject.IsVehicle( placed.Type ) && placed.Script >= 0 )
			{
				var car = go.AddComponent<PdHovercar>();
				if ( placed.Type == PdPlacedObject.Chopper )
				{
					car.ModelScale = built;
					var joints = PdModelReader.Read( Host.Rom.ReadFile( file ), _ => (0, 0) ).Joints;
					if ( joints.FirstOrDefault( j => j.Number == 1 ) is { } joint )
					{
						// The interceptor's gun uses a fixed 0.1 scale regardless of the body size.
						var gun = PdChopper.Barrel( joint, placed.Model == 0x128 ? 0.1f / go.WorldScale.x : built );
						car.Barrel = new Vector3( gun.X, gun.Y, gun.Z ) * ModelBuilding.Inches;
					}
				}
				(car.Script, car.Hoverbot) = (placed.Script, placed.Type == PdPlacedObject.HovercarType && (placed.Flags & PdPlacedObject.Hoverbot) != 0);
			}
			thing.Kind = placed.Type;
			thing.Pad = placed.Pad;
			thing.ObjectFlags = placed.Flags;
			thing.ModelFile = file;
			thing.WeaponNumber = placed.WeaponNumber;
			thing.PickupText = placed.PickupText;
			thing.ObjectFlags2 = placed.Flags2;
			thing.ObjectFlags3 = placed.Flags3;
			thing.KeyFlags = placed.KeyFlags;
			thing.Ammo = placed.Ammo;
			thing.Shield = placed.Shield;
			thing.Health = placed.Health;

			var shown = go.AddComponent<ModelRenderer>();
			shown.Model = model;
			if ( placed.MonitorPrograms is { } programs ) go.AddComponent<PdMonitor>().Programs = programs.ToList();
			if ( (placed.Flags2 & 0x80000) != 0 ) shown.Enabled = false;
			if ( alternate.Contains( placed.Index ) ) go.Enabled = false;
			// The game draws a flipped door with its front faces culled (objRender, DOORFLAG_FLIP).
			if ( placed.Opens is { Flip: true } && Host.FlippedModelPath( file ) is { } flippedPath && Model.Load( flippedPath ) is { IsError: false } flipped )
				shown.Model = flipped;
			var look = go.AddComponent<PdLook>();
			look.Shade = new Vector4( shade.R, shade.G, shade.B, shade.A ) / 255f;
			(look.FloorColour, look.ObjectFlags, look.Room) = (under?.Colour ?? 0x0fff, placed.Flags, level.PadRoom( pad, floor ));
			if ( step )
			{
				int offset = (placed.Flags & PdEscalator.AlignedZ) != 0 ? PdRomLayout.EscalatorZOffset : PdRomLayout.EscalatorXOffset;
				if ( !escalators.TryGetValue( offset, out var belt ) && PdEscalator.Read( Host.Rom.DataSegment, offset ) is { } flight )
				{
					belt = new GameObject( world, true, "Escalator" ).AddComponent<PdEscalatorMover>();
					belt.Build( flight, offset, model.Bounds.Size.y * go.WorldScale.y, model.Bounds.Maxs.z * go.WorldScale.z );
					escalators.Add( offset, belt );
				}
				if ( belt is not null )
				{
					belt.Add( go );
					put++;
					continue;
				}
			}

			// A thin lift deck must have a solid upper surface. The display
			// mesh can be one-sided, leaving a rider standing on its underside.
			// Preserve the original mesh for enclosed cars and irregular platforms.
			var extent = shown.Bounds.Size;
			bool glass = PdPlacedObject.IsGlass( placed.Type );
			if ( glass || placed.Model == 176 && placed.MonitorPrograms is not null ||
				(placed.Lift is not null && PdLift.SolidDeck( extent.x, extent.y, extent.z )) ||
				(placed.Opens is not null && gates.ContainsKey( placed.Index )) )
			{
				var deck = go.AddComponent<BoxCollider>();
				// Keep the volume on the breakable prop so smashing it clears
				// the opening. Some window models consist of a single plane.
				var size = model.Bounds.Size;
				if ( glass )
				{
					var scale = go.WorldScale;
					size = new Vector3( System.MathF.Max( size.x, 1 / scale.x ), System.MathF.Max( size.y, 1 / scale.y ), System.MathF.Max( size.z, 1 / scale.z ) );
				}
				deck.Scale = size;
				deck.Center = model.Bounds.Center;
				deck.Static = go.IsStatic;
			}
			else
			{
				var collider = go.AddComponent<ModelCollider>();
				collider.Model = model;
				collider.Static = !movable && placed.Lift is null && !PdPlacedObject.IsVehicle( placed.Type );
				collider.Enabled = PdPlacedObject.SolidProp( placed.Type, placed.Flags, placed.Flags2 );
			}
			if ( movable ) go.AddComponent<PdMovable>().HoverHeight = placed.HoverHeight * ModelBuilding.Inches;
			put++;

			if ( placed.Opens is { } record && record.Kind is PdDoor.Slides or PdDoor.Rises or PdDoor.Swings or PdDoor.Hull or PdDoor.Laser )
			{
				var motion = PdDoorMotion.Of( pad, record, placed.Flags );
				var door = go.AddComponent<PdDoorMover>();
				door.Swings = motion.Swings;
				door.Laser = record.Kind == PdDoor.Laser;
				door.TwoWay = (placed.Flags & PdDoorMotion.TwoWay) != 0;
				door.Travel = ModelBuilding.Point( motion.Travel[0], motion.Travel[1], motion.Travel[2], ModelBuilding.Inches );
				door.Hinge = ModelBuilding.Point( motion.Hinge[0], motion.Hinge[1], motion.Hinge[2], ModelBuilding.Inches );
				door.Axis = ModelBuilding.Point( motion.Axis[0], motion.Axis[1], motion.Axis[2], 1 ).Normal;
				door.Sign = motion.Sign;

				// A few records carry numbers no door could mean; kept within what one could.
				door.MaxFrac = door.Laser ? 1 : motion.Swings ? System.Math.Clamp( record.MaxFrac, 10, 170 ) : System.Math.Clamp( record.MaxFrac, 0.1f, 1 );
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
				// The inclined tram's passenger deck sits above its undercarriage.
				// A thin floor keeps riders on that plane while the mesh still
				// supplies the sides of the car.
				if ( Host.ReadBounds( file ).Deck is { } ride && ride[2] == ride[3] &&
					ride[2] > 0 && bounds != null && ride[2] < bounds[3] )
				{
					float scale = built * ModelBuilding.Inches;
					float thickness = 5f / go.WorldScale.z;
					var surface = go.AddComponent<BoxCollider>();
					surface.Static = false;
					surface.Scale = new Vector3( (ride[5] - ride[4]) * scale, (ride[1] - ride[0]) * scale, thickness );
					surface.Center = ModelBuilding.Point( (ride[0] + ride[1]) * 0.5f, ride[2],
						(ride[4] + ride[5]) * 0.5f, scale ) - Vector3.Up * (thickness * 0.5f);
				}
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
				lifts[placed.Index] = lift;
			}
		}

		foreach ( var (door, other) in partners )
			if ( doors.TryGetValue( other, out var partner ) ) door.Partner = partner;
		foreach ( var (index, landing) in gates )
			if ( doors.TryGetValue( index, out var gate ) && lifts.TryGetValue( landing.Car, out var lift ) )
			{
				lift.Doors[landing.Stop] ??= gate;
				(gate.Lift, gate.LiftStop) = (lift, landing.Stop);
			}

		Log.Info( $"{stage.Name}: placed {put} of {objects.Count} objects; {missing} had no model that would load; {doors.Count} doors open, {lifts.Count} lifts" );
	}
}

/// <summary>Some levels include collision on distant scenery below their playable ledges.</summary>
public sealed class PdLedgeRecovery : Component
{
	[Property] public bool CatchVoid { get; set; }
	readonly Dictionary<System.Guid, Vector3> _safe = new();
	readonly Dictionary<System.Guid, Vector3> _start = new();

	protected override void OnFixedUpdate()
	{
		if ( GetComponent<PdRoomView>()?.Floors is not { } floors ) return;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			if ( player.IsProxy || !player.Body.IsValid() ) continue;
			var p = player.WorldPosition;
			var id = player.GameObject.Id;
			var at = p / ModelBuilding.Inches;
			// Ignore the decorative ground mesh. A real lower floor, even far
			// below a ledge, is a valid destination and must stay accessible.
			var below = floors.Below( at.y, at.z + 45, at.x );
			if ( below is { Pit: false } tile )
			{
				if ( player.IsOnGround && System.MathF.Abs( at.z - tile.Y ) <= 45 &&
					player.GroundNormal.z > 0.85f )
				{
					_start.TryAdd( id, p );
					_safe[id] = p;
				}
				continue;
			}
			if ( !CatchVoid && below is null ) continue;
			bool climbing = player.GetComponent<Sandbox.Movement.MoveModeLadder>() is { } ladder && ladder.ClimbingObject.IsValid();
			if ( below is { Pit: true } pit )
			{
				// An elevator landing can span a pit. The distance the
				// lift travelled says nothing about contact with its floor.
				if ( !pit.LethalAt( at.z, climbing ) ) continue;
				if ( player.Components.GetInAncestorsOrSelf<IDamageable>() is { } pawn )
				{
					if ( pawn.Health > 0 )
						pawn.OnDamage( new DamageInfo( pawn.MaxHealth + pawn.MaxArmour + 1, GameObject, GameObject ) { Position = p } );
					if ( !player.IsValid() || pawn.Health <= 0 ) continue;
				}
			}
			if ( climbing || !_safe.TryGetValue( id, out var last ) || p.z >= last.z - 120 ) continue;
			// Modes without health still need a way out of a pit.
			if ( below is { Pit: true } ) last = _safe[id] = _start[id];
			player.Body.Velocity = Vector3.Zero;
			player.WorldPosition = last + Vector3.Up * 2;
			player.GameObject.Transform.ClearInterpolation();
			Log.Info( $"Perfect Dark: returned from below the playable level to {last}" );
		}
	}
}
