using PerfectDark.Formats;

namespace PerfectDark;

/// <summary>
/// Mounts content from a Perfect Dark N64 ROM (US final).
///
/// The game isn't on Steam, so there is no app to ask for files. Instead the ROM is expected as
/// <c>perfectdark/pd.ntsc-final.z64</c> in a folder s&box lets a mount read: the mount's Assets folder
/// and s&box's core folder (or links there to wherever the ROM really lives). None of those folders is readable when mounts
/// initialize, so the mount always reports itself installed and looks for the ROM in <see cref="Mount"/>.
/// </summary>
public sealed class GameMount : BaseGameMount
{
	public const string RomPath = "perfectdark/pd.ntsc-final.z64";

	public override string Ident => "perfectdark";

	/// <summary>The mount while it is mounted, for the components in a level that need the ROM.</summary>
	internal static GameMount Current { get; private set; }
	public override string Title => "Perfect Dark";

	internal PdRom Rom { get; private set; }
	internal PdTextures Textures { get; private set; }
	internal MaterialCache Materials { get; private set; }
	internal PdAnimations Animations { get; private set; }
	internal PdSoundBank Effects { get; private set; }
	internal PdSoundBank Instruments { get; private set; }
	internal PdSequences Songs { get; private set; }
	internal List<PdModelEntry> ModelTable { get; private set; }

	/// <summary>The pistol NPCs are born with: the first gun in the game's table.</summary>
	internal readonly Dictionary<int, string> CarriedModels = new();
	internal readonly Dictionary<int, string> Loadout = new();
	internal readonly Dictionary<int, PdWeapon> Weapons = new();
	internal readonly Dictionary<int, int> WeaponFiles = new();
	internal PdWeapon Sidearm { get; private set; }

	/// <summary>The hands shown holding a gun: the ones the game's table gives its main character's usual outfit.</summary>
	internal int HandFile { get; private set; }

	readonly Dictionary<string, int> _hands = new();

	/// <summary>The file of a hand model by its plain name, or 0.</summary>
	internal int HandNamed( string name ) => _hands.TryGetValue( name, out int file ) ? file : 0;

	List<PdBodyRow> _bodies = new();

	/// <summary>The game's table of bodies and heads; a level's placed characters name rows of it.</summary>
	internal IReadOnlyList<PdBodyRow> Bodies => _bodies;
	readonly Dictionary<int, PdRoles> _roles = new();

	/// <summary>Which animations stand, walk, run and fall for a skeleton with this many parts. Worked out once.</summary>
	internal PdRoles Roles( int parts )
	{
		lock ( _roles )
		{
			if ( _roles.TryGetValue( parts, out var roles ) ) return roles;
			return _roles[parts] = Animations is null
				? new PdRoles { Idle = -1, Walk = -1, Run = -1, Death = -1 }
				: PdGaits.Choose( PdGaits.Measure( Animations, parts, ModelLoader.LongestClip ), person: parts == 15 );
		}
	}

	/// <summary>A head for a body: one the game's table marks the same sex, the same one every time for that body.</summary>
	internal string HeadFor( int bodyFile )
	{
		bool male = true;
		foreach ( var row in _bodies ) if ( row.File == bodyFile ) male = row.Male;

		var heads = new List<int>();
		foreach ( var row in _bodies )
			if ( row.Male == male && Rom.FileName( row.File ).StartsWith( "Chead" ) && !heads.Contains( row.File ) ) heads.Add( row.File );
		return heads.Count == 0 ? null : ModelPath( heads[bodyFile % heads.Count] );
	}

	/// <summary>Characters and guns are modelled at ten times the size they are drawn.</summary>
	internal const float BodyScale = 0.1f;

	readonly Dictionary<int, string> _modelPaths = new();
	readonly Dictionary<int, (float[] Bounds, float[] Deck)> _modelBounds = new();

	/// <summary>A file's name without its type letter in front or its "packed" letter behind, in lower case.</summary>
	internal static string PlainName( string name ) => (name.EndsWith( 'Z' ) ? name[1..^1] : name[1..]).ToLowerInvariant();

	/// <summary>The mounted path of the model made from a file, or null if the file is not a model.</summary>
	/// <summary>A prop's model as the game draws a flipped door: its other faces showing.</summary>
	internal string FlippedModelPath( int file ) => ModelPath( file ) is { } path && path.Contains( "/models/props/" ) ? path.Replace( ".vmdl", "_flipped.vmdl" ) : null;

	readonly Dictionary<int, string> _gunPrefabs = new();

	/// <summary>The gun the player can pick up whose world model is this file, or null.</summary>
	internal string GunPrefabPath( int worldFile ) => _gunPrefabs.TryGetValue( worldFile, out string path ) ? $"mount://{Ident}/{path}" : null;

	internal string ModelPath( int file ) => _modelPaths.TryGetValue( file, out string path ) ? $"mount://{Ident}/{path}" : null;

	/// <summary>A model file's own box, which placing it in a level needs. Null if it has none.</summary>
	internal float[] ModelBounds( int file ) => ReadBounds( file ).Bounds;

	internal (float[] Bounds, float[] Deck) ReadBounds( int file )
	{
		lock ( _modelBounds )
		{
			if ( _modelBounds.TryGetValue( file, out var bounds ) ) return bounds;
			try
			{
				var model = PdModelReader.Read( Rom.ReadFile( file ), _ => (0, 0) );
				bounds = (model.Bounds, model.PartZeroBox);
			}
			catch ( InvalidDataException )
			{
				bounds = default;
			}
			return _modelBounds[file] = bounds;
		}
	}

	protected override void Initialize( InitializeContext context )
	{
		IsInstalled = true;
	}

	/// <summary>
	/// The ROM's bytes, from whichever readable folder has it.
	///
	/// What <see cref="FileSystem.Mounted"/> covers depends on where the mount is switched on. From the
	/// main menu it includes this mount's Assets folder. Inside a running game it is a different set of
	/// folders that leaves mounts' Assets out but does include s&box's core folder, so the ROM (or a
	/// link to it) belongs in both. The data folders are a last resort for a link someone made by hand.
	/// </summary>
	static byte[] FindRom( out string looked )
	{
		var places = new (string Name, BaseFileSystem Files)[]
		{
			("mounted", FileSystem.Mounted),
			("data", FileSystem.Data),
			("organization data", FileSystem.OrganizationData),
		};

		looked = string.Join( ", ", places.Select( p => p.Files is null ? $"{p.Name} (unavailable)" : p.Name ) );

		foreach ( var (_, files) in places )
		{
			if ( files is null || !files.FileExists( RomPath ) ) continue;
			return files.ReadAllBytes( RomPath ).ToArray();
		}

		return null;
	}

	protected override Task Mount( MountContext context )
	{
		var bytes = FindRom( out string looked );
		if ( bytes is null )
		{
			Log.Warning( $"Perfect Dark ROM not found at {RomPath} (looked in: {looked}). Put it (or a link to it) at Assets/{RomPath} in the mount's folder and at core/{RomPath} in s&box's folder." );
			return Task.CompletedTask;
		}

		try
		{
			Rom = PdRom.Open( bytes );
		}
		catch ( PdRomException e )
		{
			Log.Warning( e.Message );
			return Task.CompletedTask;
		}

		Textures = new PdTextures( Rom );
		Materials = new MaterialCache( this );
		try
		{
			Animations = new PdAnimations( Rom.Bytes, PdRomLayout.AnimationsOffset, PdRomLayout.AnimationTableOffset );
		}
		catch ( InvalidDataException e )
		{
			Log.Warning( $"Perfect Dark: no animations: {e.Message}" );
		}
		ModelTable = PdModelTable.Read( Rom.DataSegment, PdRomLayout.ModelTableOffset, IsPropFile );

		int textures = 0;
		for ( int n = 0; n < Textures.Count; n++ )
		{
			if ( !Textures.HasData( n ) ) continue;
			context.Add( ResourceType.Texture, $"textures/{n:x4}.vtex", new TextureLoader( n ) );
			textures++;
		}

		int models = 0;
		for ( int i = 1; i < Rom.FileCount; i++ )
		{
			string name = Rom.FileName( i );
			if ( name.Length < 2 || Rom.RawFile( i ).Count == 0 ) continue;

			// Model files are named with a letter for what they are and usually a Z on the end.
			string plain = PlainName( name );
			string path;
			ModelLoader loader;
			switch ( name[0] )
			{
				case 'C':
					(path, loader) = ($"models/characters/{plain}.vmdl", new ModelLoader( i, BodyScale, true ));
					break;
				case 'G':
					// A gun's optional parts are its muzzle flash and the like, which only show while firing.
					(path, loader) = ($"models/guns/{plain}.vmdl", new ModelLoader( i, BodyScale, false ));
					break;
				case 'P':
					(path, loader) = ($"models/props/{plain}.vmdl", new ModelLoader( i, PdModelTable.ScaleOfFile( ModelTable, i, BodyScale ), true ));
					// The same prop drawn with front faces culled, as the game draws flipped doors.
					context.Add( ResourceType.Model, $"models/props/{plain}_flipped.vmdl", new ModelLoader( i, PdModelTable.ScaleOfFile( ModelTable, i, BodyScale ), true, inside: true ) );
					break;
				default:
					continue;
			}
			context.Add( ResourceType.Model, path, loader );
			if ( name[0] == 'C' )
			{
				string variant = name.StartsWith( "Chead" ) ? "_eyepiece" : "_no7";
				context.Add( ResourceType.Model, path.Replace( ".vmdl", variant + ".vmdl" ), new ModelLoader( i, BodyScale, true, alternate: true ) );
			}
			else if ( name[0] == 'P' )
				context.Add( ResourceType.Model, path.Replace( ".vmdl", "_nob7.vmdl" ),
					new ModelLoader( i, PdModelTable.ScaleOfFile( ModelTable, i, BodyScale ), true, alternate: true ) );
			_modelPaths[i] = path;
			models++;
		}

		int levels = 0;
		foreach ( var stage in Stage.All )
		{
			int geometry = Rom.FindFile( $"bgdata/bg_{stage.Geometry}.seg" );
			if ( geometry < 0 ) continue;
			int pads = Rom.FindFile( $"bgdata/bg_{stage.Setup}_padsZ" );
			// Multiplayer arenas keep their furniture in a second setup file.
			int setup = stage.Name.StartsWith( "mp_" ) ? Rom.FindFile( $"Ump_setup{stage.Setup}Z" ) : -1;
			if ( setup < 0 ) setup = Rom.FindFile( $"Usetup{stage.Setup}Z" );
			// Some missions share geometry but use a different setup. MBR still
			// uses the tower pads, which also identify its stage and animation scale.
			if ( stage.Geometry != stage.Setup )
			{
				int authored = PdStages.PadsFor( Rom.DataSegment, geometry, setup, pads );
				if ( authored > 0 && authored < Rom.FileCount && Rom.FileName( authored ).EndsWith( "_padsZ" ) )
					pads = authored;
			}
			context.Add( ResourceType.Scene, $"maps/{stage.Name}.scene", new LevelLoader( stage, geometry, pads, setup ) );
			levels++;
		}

		int sounds = 0;
		try
		{
			Effects = new PdSoundBank( Rom.Bytes, PdRomLayout.SfxCtlOffset, PdRomLayout.SfxCtlSize, PdRomLayout.SfxTblOffset, PdRomLayout.SfxTblSize );

			// The game numbers its sound effects from 1.
			foreach ( var info in Effects.Sounds )
			{
				context.Add( ResourceType.Sound, $"sounds/sfx/{info.Index + 1:0000}.vsnd", new EffectLoader( info ) );
				sounds++;
			}
		}
		catch ( InvalidDataException e )
		{
			Log.Warning( $"Perfect Dark: no sound effects: {e.Message}" );
		}

		for ( int i = 1; i < Rom.FileCount; i++ )
		{
			string name = Rom.FileName( i );
			if ( name is null || name.Length < 2 || name[0] != 'A' ) continue;
			context.Add( ResourceType.Sound, $"sounds/speech/{PlainName( name )}.vsnd", new SpeechLoader( i ) );
			sounds++;
		}

		for ( int i = 0; i < PdRomLayout.Fonts.Length; i++ )
		{
			var (name, offset) = PdRomLayout.Fonts[i];
			int end = i + 1 < PdRomLayout.Fonts.Length ? PdRomLayout.Fonts[i + 1].Offset : PdRomLayout.FontsEnd;
			context.Add( ResourceType.Texture, $"fonts/{name}.vtex", new FontLoader( offset, end - offset ) );
		}

		Current = this;
		int guns = 0, guards = 0;
		try
		{
			bool IsFile( int file, char letter ) => file > 0 && file < Rom.FileCount && Rom.FileName( file ).StartsWith( letter );
			_bodies = PdBodyTable.Read( Rom.DataSegment, f => IsFile( f, 'C' ) );

			var byName = new Dictionary<string, int>();
			for ( int i = 1; i < Rom.FileCount; i++ ) byName[Rom.FileName( i )] = i;

			HandFile = 0;
			_hands.Clear();
			foreach ( var row in _bodies )
			{
				if ( !IsFile( row.HandFile, 'G' ) ) continue;
				_hands[PlainName( Rom.FileName( row.HandFile ) )] = row.HandFile;
				if ( HandFile == 0 ) HandFile = row.HandFile;
				if ( Rom.FileName( row.File ) == "Cdark_combatZ" ) HandFile = row.HandFile;
			}

			if ( _hands.Count > 0 ) Log.Info( $"Perfect Dark: hands for the perfectdark.hands setting: {string.Join( ", ", _hands.Keys.OrderBy( x => x ) )}" );

			// Infiltration, Air Force One and Skedar Ruins query reserves
			// for equipment with no corresponding mounted gun prefab.
			var kinds = new HashSet<int>();
			for ( int i = 1; i <= 32; i++ ) kinds.Add( i );

			foreach ( var weapon in PdWeaponTable.Read( Rom.DataSegment, f => IsFile( f, 'G' ), variants: true ) )
			{
				kinds.Add( weapon.AmmoKind );
				// The model characters carry has nearly the same name; a few makers' initials are dropped.
				string name = PlainName( Rom.FileName( weapon.ViewFile ) );
				if ( weapon.Number == 3 ) name = "falcon2sil";
				if ( weapon.Number == 4 ) name = "falcon2scope";
				if ( weapon.Number == 6 ) name = "mauler";
				if ( weapon.Number == 39 ) name = "kalash";
				int world = -1;
				foreach ( string tried in new[] { name, name.StartsWith( "dy" ) || name.StartsWith( "k7" ) ? name[2..] : name } )
					if ( world < 0 && byName.TryGetValue( $"Pchr{tried}Z", out int found ) ) world = found;
				if ( world < 0 ) continue;

				if ( weapon.Number == 44 ) name += "_44";
				Sidearm ??= weapon;
				var loader = new GunPrefab( weapon, name, world, ModelPath( world ) );
				loader.Tags.Add( "weapon" );
				context.Add( ResourceType.PrefabFile, $"weapons/{name}.prefab", loader );
				CarriedModels.TryAdd( weapon.Number, ModelPath( world ) );
				Weapons.TryAdd( weapon.Number, weapon );
				WeaponFiles.TryAdd( weapon.Number, world );
				Loadout.TryAdd( weapon.Number, $"mount://perfectdark/weapons/{name}.prefab" );
				_gunPrefabs.TryAdd( world, $"weapons/{name}.prefab" );
				guns++;
			}

			foreach ( int kind in kinds )
				context.Add( ResourceType.GameResource, $"ammo/{kind}.ammo", new AmmoLoader( kind ) );

			for ( int i = 1; i < Rom.FileCount; i++ )
			{
				string name = Rom.FileName( i );
				if ( !name.StartsWith( 'C' ) || name.StartsWith( "Chead" ) || ModelPath( i ) is not { } path ) continue;
				var loader = new GuardPrefab( i, PlainName( name ), path );
				loader.Tags.Add( "npc" );
				context.Add( ResourceType.PrefabFile, $"npcs/{PlainName( name )}.prefab", loader );
				guards++;
			}
		}
		catch ( InvalidDataException e )
		{
			Log.Warning( $"Perfect Dark: no weapons or NPCs: {e.Message}" );
		}

		int songs = 0;
		try
		{
			Instruments = new PdSoundBank( Rom.Bytes, PdRomLayout.SeqCtlOffset, PdRomLayout.SeqCtlSize, PdRomLayout.SeqTblOffset, PdRomLayout.SeqTblSize );
			Songs = new PdSequences( Rom.Bytes, PdRomLayout.SequencesOffset );
			for ( int i = 0; i < Songs.Count; i++ )
			{
				context.Add( ResourceType.Sound, $"music/{i:000}.vsnd", new MusicLoader( i ) );
				songs++;
			}
		}
		catch ( InvalidDataException e )
		{
			Log.Warning( $"Perfect Dark: no music: {e.Message}" );
		}

		Log.Info( $"Perfect Dark: {Rom.GameId} rev {Rom.Revision}, {Rom.FileCount - 1} files, {textures} textures, {models} models, {levels} levels, {sounds} sounds, {songs} songs, {guns} weapons, {guards} NPCs" );
		IsMounted = true;
		return Task.CompletedTask;
	}

	bool IsPropFile( int file ) => file > 0 && file < Rom.FileCount && Rom.FileName( file ).StartsWith( 'P' );

	protected override void Shutdown()
	{
		Rom = null;
		Textures = null;
		Materials = null;
		Animations = null;
		Effects = null;
		Instruments = null;
		Songs = null;
		ModelTable = null;
		if ( Current == this ) Current = null;
		Sidearm = null;
		HandFile = 0;
		_hands.Clear();
		_bodies = new();
		lock ( _roles ) _roles.Clear();
		_modelPaths.Clear();
		CarriedModels.Clear();
		Loadout.Clear();
		Weapons.Clear();
		WeaponFiles.Clear();
		lock ( _modelBounds ) _modelBounds.Clear();
	}
}
