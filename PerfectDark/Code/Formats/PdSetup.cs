using System;
using System.Collections.Generic;
using System.IO;

namespace PerfectDark.Formats;

/// <summary>A marked spot in a level: where something is placed and which way it faces.</summary>
public sealed class PdPad
{
	public int Flags, Room, Lift;
	public float X, Y, Z;
	public float UpX, UpY, UpZ;
	public float LookX, LookY, LookZ;

	/// <summary>xmin, xmax, ymin, ymax, zmin, zmax around the pad, or null.</summary>
	public float[] Box;
}

/// <summary>
/// Reads a level's pads file (bgdata/bg_*_padsZ): a count, four words not needed here, then a
/// 16-bit offset per pad. A pad starts with a word of flags (top 18 bits), room (next 10) and lift
/// (last 4); the flags say which of position, up, look and box follow and how they are stored.
///
/// Format reference: padUnpack in src/game/pad.c, fgsfdsfgs/perfect_dark.
/// </summary>
public static class PdPads
{
	const int IntPos = 0x1, UpX = 0x2, UpY = 0x4, UpZ = 0x8, UpInvert = 0x10;
	const int LookX = 0x20, LookY = 0x40, LookZ = 0x80, LookInvert = 0x100, HasBox = 0x200;

	public static List<PdPad> Read( byte[] file )
	{
		if ( file is null || file.Length < 20 ) throw new InvalidDataException( "pads file is too small" );

		int count = Be.S32( file, 0 );
		if ( count < 0 || 20 + (long)count * 2 > file.Length ) throw new InvalidDataException( "pads file has an impossible pad count" );

		var pads = new List<PdPad>( count );
		try
		{
			for ( int i = 0; i < count; i++ )
			{
				int o = Be.U16( file, 20 + i * 2 );
				uint header = Be.U32( file, o );
				int flags = (int)(header >> 14);
				var pad = new PdPad { Flags = flags, Room = (int)(header << 18) >> 22, Lift = (int)(header & 15) };
				o += 4;

				if ( (flags & IntPos) != 0 )
				{
					(pad.X, pad.Y, pad.Z) = (Be.S16( file, o ), Be.S16( file, o + 2 ), Be.S16( file, o + 4 ));
					o += 8;
				}
				else
				{
					(pad.X, pad.Y, pad.Z) = (Be.F32( file, o ), Be.F32( file, o + 4 ), Be.F32( file, o + 8 ));
					o += 12;
				}

				float sign = (flags & UpInvert) != 0 ? -1 : 1;
				if ( (flags & UpX) != 0 ) pad.UpX = sign;
				else if ( (flags & UpY) != 0 ) pad.UpY = sign;
				else if ( (flags & UpZ) != 0 ) pad.UpZ = sign;
				else
				{
					(pad.UpX, pad.UpY, pad.UpZ) = (Be.F32( file, o ), Be.F32( file, o + 4 ), Be.F32( file, o + 8 ));
					o += 12;
				}

				sign = (flags & LookInvert) != 0 ? -1 : 1;
				if ( (flags & LookX) != 0 ) pad.LookX = sign;
				else if ( (flags & LookY) != 0 ) pad.LookY = sign;
				else if ( (flags & LookZ) != 0 ) pad.LookZ = sign;
				else
				{
					(pad.LookX, pad.LookY, pad.LookZ) = (Be.F32( file, o ), Be.F32( file, o + 4 ), Be.F32( file, o + 8 ));
					o += 12;
				}

				if ( (flags & HasBox) != 0 )
				{
					pad.Box = new float[6];
					for ( int k = 0; k < 6; k++ ) pad.Box[k] = Be.F32( file, o + k * 4 );
				}

				pads.Add( pad );
			}
		}
		catch ( Exception e ) when ( e is IndexOutOfRangeException or ArgumentException )
		{
			throw new InvalidDataException( "pads file is cut short" );
		}

		return pads;
	}
}

/// <summary>Something a level puts down that has a model: a crate, a door, a pane of glass.</summary>
public sealed class PdPlacedObject
{
	public const uint Rotated90 = 0x2, UpsideDown = 0x4, InAir = 0x8, FillPadX = 0x20, FillPadY = 0x40, FillPadZ = 0x80;
	public const uint HeldByCharacter = 0x4000, InsideAnother = 0x8000;

	/// <summary>
	/// Whether the mount settles it onto the floor below its pad. The game drops nothing as it
	/// places objects; loose things are settled here, but never a door, a lift car or a hovercar.
	/// </summary>
	public static bool Drops( PdPlacedObject o ) => o.Type != Door && !IsGlass( o.Type ) && o.Lift is null && !IsVehicle( o.Type );

	public static bool IsGlass( int kind ) => kind is 0x2a or 0x2f;

	public const int Door = 0x01, Mine = 0x3a;

	/// <summary>Hidden scenery can be a sound anchor. Only an explicit core
	/// volume should block the player while that scenery is invisible.</summary>
	public static bool SolidProp( int kind, uint flags, uint flags2 )
		=> kind != 3 || (flags2 & 0x80000) == 0 || (flags & 0x100) != 0;

	/// <summary>Seated characters start up to a body height above their
	/// seat. Ignore the seat perimeter while their hull overlaps it.</summary>
	public static bool OccupiesSeat( float dx, float dy, float dz )
		=> dx * dx + dy * dy < 36 * 36 && Math.Abs( dz ) < 78;

	public int[] MonitorPrograms;

	public int Type;

	/// <summary>Row in the game's model table.</summary>
	public int Model;

	/// <summary>Index into the level's pads, or -1.</summary>
	public int Pad;

	public uint Flags;

	/// <summary>The object's second set of flags. Bits 0x10, 0x20 and 0x40 leave it out of the three difficulties.</summary>
	public uint Flags2, Flags3;

	/// <summary>Whether the object is left out when playing at this difficulty (0 the easiest), as setupLoadFiles does.</summary>
	public bool LeftOutOf( int difficulty ) => (Flags2 & (1u << (difficulty + 4))) != 0;

	public float ExtraScale = 1;

	/// <summary>Its place in the level's list, counting every entry, objects or not. Entries refer to each other by this.</summary>
	public int Index;

	/// <summary>How it opens, if it is a door.</summary>
	public PdDoor Opens;

	/// <summary>Its stops, doors and speeds, if it is a lift.</summary>
	public PdLift Lift;

	/// <summary>For a hovercar (or hoverbot): the script it runs, from its record's ai list number at 0x5c, or -1.</summary>
	public int Script = -1;
	public const int HovercarType = 0x37, Helicopter = 0x28, Chopper = 0x39;
	public static bool IsVehicle( int type ) => type is HovercarType or Helicopter or Chopper;
	public int WeaponNumber = -1;
	public int PickupText;
	public Dictionary<int, int> Ammo;
	public float Shield;
	public float Health = 100;
	/// <summary>Hover origin above ground in game units (g_HovTypes, propobj.c).</summary>
	public float HoverHeight;

	/// <summary>Object triggers use a square footprint and a separate
	/// two-metre height tolerance. Distances are in game units.</summary>
	public static bool OnPad( float dx, float dz, float height, int tens )
		=> Math.Abs( dx ) < tens * 10f && Math.Abs( dz ) < tens * 10f && Math.Abs( height ) < 200;

	/// <summary>Project the remaining horizontal push along a wall.
	/// A sloping contact can have a non-unit horizontal normal.</summary>
	public static (float X, float Y) Slide( float x, float y, float nx, float ny )
	{
		float dot = x * nx + y * ny, lengthSquared = nx * nx + ny * ny;
		if ( dot >= 0 || lengthSquared < 0.001f ) return (x, y);
		return (x - nx * dot / lengthSquared, y - ny * dot / lengthSquared);
	}

	/// <summary>Raise a long hover prop just enough to clear a ramp under
	/// one end. A wall or a second storey cannot become its new floor.</summary>
	public static float HoverFloor( float centre, float edge, float clearance )
		=> edge - centre > 40 ? centre : Math.Max( centre, edge - Math.Max( 0, clearance - 2 ) );
	public const uint Hoverbot = 0x80000000;     // OBJFLAG_HOVERCAR_ISHOVERBOT

	/// <summary>The locks it opens, if it is a key.</summary>
	public uint KeyFlags;

	public const int LiftType = 0x30;
}

/// <summary>
/// A character a level places. Format reference: struct packedchr in src/include/types.h,
/// fgsfdsfgs/perfect_dark.
/// </summary>
public sealed class PdPlacedPerson
{
	const uint Hidden = 0x1000;

	/// <summary>Its place in the level's list.</summary>
	public int Index;

	/// <summary>The number scripts know it by.</summary>
	public int Number;

	public int Pad;

	/// <summary>Rows of the game's table of bodies and heads. A head of -1 means any that suits.</summary>
	public int Body, Head;

	/// <summary>The id of the script it starts on.</summary>
	public int Script;

	public int PadPreset, PersonPreset, HearScale, ViewDistance, Team, Squadron, NaturalAnim, VerticalAngle, TeamScanDistance, Chair = -1;
	public uint SpawnFlags, Flags, Flags2;

	/// <summary>Placed but not there until a script brings it in.</summary>
	public bool StartsHidden => (SpawnFlags & Hidden) != 0;
}

/// <summary>
/// One objective of a level. Format reference: struct objective and objectiveCheck in
/// src/game/objectives.c, fgsfdsfgs/perfect_dark.
/// </summary>
public sealed class PdObjective
{
	public const int Incomplete = 0, Complete = 1, Failed = 2;

	/// <summary>Kinds of thing an objective can need.</summary>
	public const int DestroyObject = 0x19, FlagsSet = 0x1a, FlagsNotSet = 0x1b, CollectObject = 0x1c, ThrowObject = 0x1d, Holograph = 0x1e, EnterRoom = 0x20, ThrowInRoom = 0x21;

	public int Index, Text;

	/// <summary>A bit for each difficulty the objective is asked of, easiest in the lowest.</summary>
	public int Difficulties;

	/// <summary>What it takes: a kind, and the stage flags, object tag or pad it is about.</summary>
	public List<(int Kind, int About)> Needs = new();

	/// <summary>
	/// Where the objective stands. Stage flags are judged here; anything about an object or a
	/// place is asked of <paramref name="met"/>. An objective not asked of this difficulty counts as done.
	/// </summary>
	/// <summary>Whether the objective is asked of this difficulty (0 the easiest).</summary>
	public bool Applies( int difficulty ) => (Difficulties >> difficulty & 1) != 0;

	public int Status( uint stageFlags, int difficulty, Func<int, int, bool> met )
	{
		if ( !Applies( difficulty ) ) return Complete;

		int status = Complete;
		foreach ( var (kind, about) in Needs )
		{
			uint flags = unchecked((uint)about);
			if ( kind == FlagsNotSet )
			{
				if ( (stageFlags & flags) != 0 ) return Failed;
			}
			else if ( kind == FlagsSet )
			{
				// Any of the flags will do, as the game tests them (chrHasStageFlag).
				if ( (stageFlags & flags) == 0 ) status = Incomplete;
			}
			else if ( met is null || !met( kind, about ) ) status = Incomplete;
		}
		return status;
	}
}

/// <summary>Where the player starts in a level, and what with.</summary>
public sealed class PdIntro
{
	public List<int> StartPads = new(), Weapons = new();
	public Dictionary<int, int> Reserves = new();
	public int Outfit = -1;
}

/// <summary>
/// The part of a door's record that says how it moves. In the file the amounts are whole numbers
/// in 65536ths, per tick of the game's sixty a second; here they are per second.
///
/// Format reference: struct doorobj in src/include/types.h and setupCreateDoor in
/// src/game/setup.c, fgsfdsfgs/perfect_dark.
/// </summary>
public sealed class PdDoor
{
	public const int Slides = 0, Rises = 4, Swings = 5, Hull = 10, Laser = 11;
	public const uint KeepOpen = 0x40000000;
	const int AutomaticFlag = 0x0010, FlipFlag = 0x0008;

	/// <summary>Includes the Attack Ship hull windows and switch-controlled lasers.</summary>
	public int Kind;

	/// <summary>How far it opens: a share of its own width or height, or degrees for one that swings.</summary>
	public float MaxFrac = 1;

	public float SpeedPerSecond, AccelPerSecond, DecelPerSecond;

	/// <summary>Opens when someone comes near, without being asked.</summary>
	public bool Automatic;

	/// <summary>DOORFLAG_FLIP: its front is the other side from its pad's normal.</summary>
	public bool Flip;

	/// <summary>Which keys it needs. Zero is unlocked.</summary>
	public uint KeyFlags;

	/// <summary>Seconds it stays open before closing by itself. Zero or less stays open.</summary>
	public float CloseAfterSeconds;

	/// <summary>The list index of the door that opens with it (the other half of a pair), or -1.</summary>
	public int Sibling = -1;

	/// <summary>Which of the game's kinds of door noise it makes.</summary>
	public int SoundKind;


	public static PdDoor Read( byte[] file, int at, int index )
	{
		if ( at + 0xC0 > file.Length ) return null;
		int flags = Be.U16( file, at + 0x70 );
		int sibling = Be.S32( file, at + 0xBC );
		return new PdDoor
		{
			Kind = Be.U16( file, at + 0x72 ),
			MaxFrac = Be.S32( file, at + 0x5C ) / 65536f,
			AccelPerSecond = Be.S32( file, at + 0x64 ) / 65536000f * 3600,
			DecelPerSecond = Be.S32( file, at + 0x68 ) / 65536000f * 3600,
			SpeedPerSecond = Be.S32( file, at + 0x6C ) / 65536f * 60,
			Automatic = (flags & AutomaticFlag) != 0,
			Flip = (flags & FlipFlag) != 0,
			KeyFlags = Be.U32( file, at + 0x74 ),
			CloseAfterSeconds = Be.S32( file, at + 0x78 ) / 60f,
			Sibling = sibling == 0 ? -1 : index + sibling,
			SoundKind = at + 0xC7 <= file.Length ? (sbyte)file[at + 0xC6] : 0,
		};
	}
}

/// <summary>Where a door goes as it opens, worked out from its pad.</summary>
public sealed class PdDoorMotion
{
	const uint OpensToFront = 0x20000000;
	public const uint TwoWay = 0x80000000;

	/// <summary>The hinge turns away from the person using a two-way door, from either side.</summary>
	public static int SwingSign( int sign, bool twoWay, bool inFront, bool flipped )
		=> !twoWay ? sign : inFront != flipped ? 1 : -1;

	/// <summary>True for a door on a hinge; otherwise it slides along <see cref="Travel"/>.</summary>
	public bool Swings;

	/// <summary>How far and which way it has gone when fully across (multiply by how open it is).</summary>
	public float[] Travel = new float[3];

	/// <summary>For a swinging door: a point on the hinge, the line it turns about, and which way round (1 or -1).</summary>
	public float[] Hinge = new float[3], Axis = new float[3];
	public int Sign = 1;

	/// <summary>
	/// A door's pad lies on its side: its "up" runs across the doorway and its "look" up it. A
	/// sliding door goes its own width back along "up"; one that rises goes its own height along
	/// "look"; one that swings turns about the edge at the low end of "up".
	/// </summary>
	public static PdDoorMotion Of( PdPad pad, PdDoor door, uint objectFlags )
	{
		var motion = new PdDoorMotion();
		var box = pad.Box ?? new float[6];
		float[] up = { pad.UpX, pad.UpY, pad.UpZ }, look = { pad.LookX, pad.LookY, pad.LookZ }, at = { pad.X, pad.Y, pad.Z };

		if ( door.Kind == PdDoor.Laser ) return motion;
		if ( door.Kind is PdDoor.Swings or PdDoor.Hull )
		{
			motion.Swings = true;
			motion.Sign = (objectFlags & OpensToFront) != 0 ? -1 : 1;
			for ( int i = 0; i < 3; i++ )
			{
				motion.Hinge[i] = at[i] + up[i] * box[2];
				motion.Axis[i] = look[i];
			}
			if ( door.Kind == PdDoor.Hull )
			{
				for ( int i = 0; i < 3; i++ )
				{
					int j = (i + 1) % 3, k = (i + 2) % 3;
					motion.Hinge[i] += look[i] * box[4];
					motion.Axis[i] = up[j] * look[k] - up[k] * look[j];
				}
			}
		}
		else if ( door.Kind == PdDoor.Rises )
		{
			for ( int i = 0; i < 3; i++ ) motion.Travel[i] = look[i] * (box[5] - box[4]);
		}
		else
		{
			for ( int i = 0; i < 3; i++ ) motion.Travel[i] = up[i] * (box[2] - box[3]);
		}
		return motion;
	}

	/// <summary>
	/// Moves a door towards how open it should be: gathering speed up to its fastest, and stopping
	/// dead on arrival. A door whose record gives no speed moves at a pace of this mount's choosing.
	/// </summary>
	public static void Step( PdDoor door, ref float frac, ref float speed, float target, float seconds )
	{
		if ( door.Kind == PdDoor.Laser )
		{
			// DOORTYPE_LASER fades for 60 ticks. Only its opacity changes.
			speed = 0;
			frac += Math.Clamp( target - frac, -seconds, seconds );
			return;
		}
		float fastest = door.SpeedPerSecond > 0 ? door.SpeedPerSecond : Math.Max( door.MaxFrac, 0.01f );
		float gather = door.AccelPerSecond > 0 ? door.AccelPerSecond : fastest * 100;

		float left = target - frac;
		if ( Math.Abs( left ) < 1e-5f ) { frac = target; speed = 0; return; }

		speed = Math.Min( speed + gather * seconds, fastest );
		float move = speed * seconds;
		if ( move >= Math.Abs( left ) ) { frac = target; speed = 0; }
		else frac += Math.Sign( left ) * move;
	}
}

/// <summary>
/// Reads the object list from a level's setup file (Usetup*Z). The file starts with eight offsets;
/// the fifth is the list. Each entry is a run of 32-bit words whose length depends on its type, the
/// low byte of the first word, and the list ends at type 0x34. Entries that are objects start the
/// same way: extra scale (as a fraction of 256), type, model number, pad number, flags.
///
/// Format reference: setupGetCmdLength in src/game/setuputils.c and port/include/preprocess/setup.h,
/// fgsfdsfgs/perfect_dark. Scripting, characters and objectives are stepped over, not read.
/// </summary>
public static class PdSetup
{
	const int End = 0x34;

	/// <summary>How many words each entry type takes. Types not listed take one.</summary>
	static readonly Dictionary<int, int> Words = new()
	{
		[0x01] = 55, [0x02] = 2, [0x03] = 23, [0x04] = 24, [0x05] = 23, [0x06] = 49, [0x07] = 24, [0x08] = 26,
		[0x09] = 11, [0x0A] = 53, [0x0B] = 140, [0x0C] = 23, [0x0D] = 43, [0x0E] = 2, [0x0F] = 23, [0x11] = 23,
		[0x12] = 2, [0x13] = 5, [0x14] = 42, [0x15] = 26, [0x16] = 4, [0x17] = 4, [0x18] = 1, [0x19] = 2,
		[0x1A] = 2, [0x1B] = 2, [0x1C] = 2, [0x1D] = 2, [0x1E] = 4, [0x1F] = 1, [0x20] = 4, [0x21] = 5,
		[0x22] = 1, [0x23] = 4, [0x24] = 23, [0x25] = 10, [0x26] = 4, [0x27] = 34, [0x28] = 35, [0x2A] = 24,
		[0x2B] = 23, [0x2C] = 5, [0x2D] = 32, [0x2E] = 7, [0x2F] = 26, [0x30] = 37, [0x31] = 5, [0x32] = 4,
		[0x33] = 56, [0x35] = 39, [0x36] = 29, [0x37] = 38, [0x38] = 3, [0x39] = 58, [0x3A] = 26, [0x3B] = 27,
	};

	/// <summary>The types that begin with the common object fields.</summary>
	static readonly HashSet<int> Objects = new()
	{
		0x01, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x0A, 0x0B, 0x0C, 0x0D, 0x0F, 0x11, 0x14, 0x15, 0x24,
		0x27, 0x28, 0x2A, 0x2B, 0x2D, 0x2F, 0x30, 0x33, 0x35, 0x36, 0x37, 0x39, 0x3A, 0x3B,
	};

	/// <summary>Every entry of the list in order: its type and where it is in the file. Its place in the result is its index.</summary>
	public static List<(int Type, int At)> ReadEntries( byte[] file )
	{
		var entries = new List<(int, int)>();
		if ( file is null || file.Length < 0x20 ) return entries;

		long o = Be.U32( file, 0x10 );
		while ( o != 0 )
		{
			if ( o < 0x20 || o + 4 > file.Length ) throw new InvalidDataException( "setup object list does not end" );
			int type = file[(int)o + 3];
			entries.Add( (type, (int)o) );
			if ( type == End ) break;
			o += (Words.TryGetValue( type, out int w ) ? w : 1) * 4;
		}
		return entries;
	}

	const int PersonType = 0x09, TagType = 0x16;

	/// <summary>Type 0x31 links a trigger to optional whole and broken versions of a prop.
	/// Offsets count all setup entries, including tags. Zero means the optional prop is absent.</summary>
	public static List<(int Trigger, int Intact, int Broken)> ReadScenery( byte[] file )
	{
		var entries = ReadEntries( file );
		var result = new List<(int, int, int)>();
		for ( int i = 0; i < entries.Count; i++ )
		{
			var (type, at) = entries[i];
			if ( type != 0x31 ) continue;
			int Part( int offset )
			{
				long relative = Be.S32( file, at + offset );
				if ( relative == 0 ) return -1;
				long target = i + relative;
				if ( target < 0 || target >= entries.Count || !Objects.Contains( entries[(int)target].Type ) ) return -2;
				return (int)target;
			}
			int trigger = Part( 4 ), intact = Part( 8 ), broken = Part( 12 );
			if ( trigger >= 0 && intact >= -1 && broken >= -1 ) result.Add( (trigger, intact, broken) );
		}
		return result;
	}

	/// <summary>The characters a level places.</summary>
	public static List<PdPlacedPerson> ReadPeople( byte[] file )
	{
		var people = new List<PdPlacedPerson>();
		var entries = ReadEntries( file );
		for ( int i = 0; i < entries.Count; i++ )
		{
			var (type, at) = entries[i];
			if ( type != PersonType || at + 44 > file.Length ) continue;
			people.Add( new PdPlacedPerson
			{
				Index = i,
				SpawnFlags = Be.U32( file, at + 4 ),
				Number = Be.S16( file, at + 8 ),
				Pad = Be.U16( file, at + 10 ),
				Body = file[at + 12],
				Head = (sbyte)file[at + 13],
				Script = Be.U16( file, at + 14 ),
				PadPreset = Be.U16( file, at + 16 ),
				PersonPreset = Be.U16( file, at + 18 ),
				HearScale = Be.U16( file, at + 20 ),
				ViewDistance = Be.U16( file, at + 22 ),
				Flags = Be.U32( file, at + 24 ),
				Flags2 = Be.U32( file, at + 28 ),
				Team = file[at + 32],
				Squadron = file[at + 33],
				Chair = Be.S16( file, at + 34 ),
				NaturalAnim = file[at + 41],
				VerticalAngle = file[at + 42],
				TeamScanDistance = file[at + 43],
			} );
		}
		return people;
	}

	/// <summary>
	/// The numbers a level gives its objects so that scripts can name them: each tag entry holds a
	/// number and how many entries on the object it names is. Gives tag number to list index.
	/// </summary>
	public static Dictionary<int, int> ReadTags( byte[] file )
	{
		var tags = new Dictionary<int, int>();
		var entries = ReadEntries( file );
		for ( int i = 0; i < entries.Count; i++ )
		{
			var (type, at) = entries[i];
			if ( type == TagType && at + 8 <= file.Length ) tags[Be.U16( file, at + 4 )] = i + Be.S16( file, at + 6 );
		}
		return tags;
	}

	/// <summary>
	/// The list at header word 0x0c: where the player starts and what with. Entries are 32-bit words,
	/// a kind then its values; each kind has its own length and the list ends at kind 12.
	/// </summary>
	public static PdIntro ReadIntro( byte[] file )
	{
		var intro = new PdIntro();
		if ( file is null || file.Length < 0x20 ) return intro;

		long o = Be.U32( file, 0x0c );
		for ( int guard = 0; o != 0 && guard < 256; guard++ )
		{
			if ( o + 4 > file.Length ) break;
			int at = (int)o, kind = Be.S32( file, at );
			if ( kind == 12 ) break;

			int words = kind switch { 0 => 3, 1 => 4, 2 => 4, 3 => 8, 4 => 2, 5 => 2, 6 => 10, 7 => 3, 8 => 2, 9 => 3, 10 => 3, 11 => 2, _ => 1 };
			if ( at + words * 4 > file.Length ) break;

			// A start or a weapon marked for another way of playing (its last value not zero) is passed over.
			if ( kind == 0 && Be.S32( file, at + 8 ) == 0 ) intro.StartPads.Add( Be.S32( file, at + 4 ) );
			if ( kind == 1 && Be.S32( file, at + 12 ) == 0 ) intro.Weapons.Add( Be.S32( file, at + 4 ) );
			if ( kind == 2 && Be.S32( file, at + 12 ) == 0 )
				intro.Reserves[Be.S32( file, at + 4 )] = Be.S32( file, at + 8 );
			if ( kind == 5 ) intro.Outfit = Be.S32( file, at + 4 );
			o += words * 4;
		}
		return intro;
	}

	/// <summary>
	/// Which gun each character is given: a weapon entry flagged as held by a character keeps that
	/// character's number where a pad would be. Gives character number to row of the model table.
	/// </summary>
	public static Dictionary<int, int> ReadHeldWeapons( byte[] file )
	{
		const int Weapon = 0x08;
		var held = new Dictionary<int, int>();
		foreach ( var (type, at) in ReadEntries( file ) )
		{
			if ( type != Weapon || at + 12 > file.Length ) continue;
			if ( (Be.U32( file, at + 8 ) & PdPlacedObject.HeldByCharacter) == 0 ) continue;
			held.TryAdd( Be.S16( file, at + 6 ), Be.S16( file, at + 4 ) );
		}
		return held;
	}

	/// <summary>
	/// Patrol routes, from header word 0x14: rows of where a route's pads are listed, then its id.
	/// A route's pads are 32-bit numbers ending at -1. Gives each route's pads by its id.
	/// </summary>
	/// <summary>The same paths in the setup's own order, with their flags (struct path +0x05), as hovercars walk them.</summary>
	public static List<PdPath> ReadPathList( byte[] file )
	{
		var paths = new List<PdPath>();
		if ( file is null || file.Length < 0x20 ) return paths;
		long table = Be.U32( file, 0x14 );
		for ( int i = 0; table != 0 && i < 1024 && table + i * 8 + 8 <= file.Length; i++ )
		{
			int row = (int)table + i * 8;
			long at = Be.U32( file, row );
			if ( at == 0 || at >= file.Length ) break;
			var pads = new List<int>();
			for ( long p = at; p + 4 <= file.Length && pads.Count < 256; p += 4 )
			{
				int pad = Be.S32( file, (int)p );
				if ( pad < 0 ) break;
				pads.Add( pad );
			}
			paths.Add( new PdPath( file[row + 4], file[row + 5], pads.ToArray() ) );
		}
		return paths;
	}

	public static Dictionary<int, int[]> ReadPaths( byte[] file )
	{
		var routes = new Dictionary<int, int[]>();
		if ( file is null || file.Length < 0x20 ) return routes;

		long table = Be.U32( file, 0x14 );
		for ( int i = 0; table != 0 && i < 1024 && table + i * 8 + 8 <= file.Length; i++ )
		{
			int row = (int)table + i * 8;
			long at = Be.U32( file, row );
			if ( at == 0 || at >= file.Length ) break;

			var pads = new List<int>();
			for ( long p = at; p + 4 <= file.Length && pads.Count < 256; p += 4 )
			{
				int pad = Be.S32( file, (int)p );
				if ( pad < 0 ) break;
				pads.Add( pad );
			}
			routes[file[row + 4]] = pads.ToArray();
		}
		return routes;
	}

	/// <summary>
	/// The level's objectives. Each begins with an entry giving its number, its text and which
	/// difficulties it is asked of; the entries after it, up to an end marker, are what it takes.
	/// </summary>
	public static List<PdObjective> ReadObjectives( byte[] file )
	{
		var objectives = new List<PdObjective>();
		PdObjective open = null;
		foreach ( var (type, at) in ReadEntries( file ) )
		{
			if ( type == 0x17 && at + 16 <= file.Length )
			{
				open = new PdObjective { Index = Be.S32( file, at + 4 ), Text = Be.S32( file, at + 8 ), Difficulties = file[at + 15] };
				objectives.Add( open );
			}
			else if ( type == 0x18 ) open = null;
			else if ( open is not null && type >= 0x19 && type <= 0x21 && at + 8 <= file.Length )
			{
				// Throwing something into a room keeps the room in its third word; the rest keep what they are about in their second.
				open.Needs.Add( (type, Be.S32( file, at + (type == 0x21 ? 8 : 4) )) );
			}
		}
		return objectives;
	}

	public static List<PdPlacedObject> ReadObjects( byte[] file )
	{
		var list = new List<PdPlacedObject>();
		if ( file is null || file.Length < 0x20 ) return list;

		long o = Be.U32( file, 0x10 );
		if ( o == 0 ) return list;
		var entries = ReadEntries( file );
		var inventory = new Dictionary<int, (int Weapon, int Text)>();
		// OBJTYPE_RENAMEOBJ uses a signed relative index and may follow its object.
		// It supplies the inventory identity even for a plain prop, e.g. the radar explosives.
		for ( int i = 0; i < entries.Count; i++ )
		{
			var (kind, address) = entries[i];
			if ( kind != 0x25 || address + 40 > file.Length ) continue;
			long item = (long)i + Be.S32( file, address + 4 );
			if ( item >= 0 && item < entries.Count )
				inventory[(int)item] = (Be.S32( file, address + 8 ), Be.S32( file, address + 28 ));
		}

		for ( int index = 0; index < entries.Count; index++ )
		{
			var (type, at) = entries[index];
			var contents = inventory.GetValueOrDefault( index, (-1, 0) );
			if ( Objects.Contains( type ) && at + 12 <= file.Length )
			{
				int scale = Be.U16( file, at );
				list.Add( new PdPlacedObject
				{
					Index = index,
					MonitorPrograms = PdDisplay.Programs( file, at, type ),
					Opens = type == PdPlacedObject.Door ? PdDoor.Read( file, at, index ) : null,
					HoverHeight = type == 0x35 && at + 0x5c < file.Length
						? file[at + 0x5c] switch { 0 => 90, 1 => 80, 2 => 70, 3 or 4 => 170, _ => 0 } : 0,
					Lift = type == PdPlacedObject.LiftType ? PdLift.Read( file, at, index ) : null,
					Health = at + 0x50 <= file.Length ? PdHits.ObjectHealth( Be.S16( file, at + 0x4e ), Be.S16( file, at + 0x4c ), type ) : 100,
					Ammo = type is PdPickup.AmmoCrate or PdPickup.MultiAmmoCrate ? PdEquipment.Crate( file, at, type ) : null,
					Shield = type == PdPickup.Shield && at + 0x60 <= file.Length ? Be.S32( file, at + 0x5c ) / 65536f : 0,
					WeaponNumber = type is PdPickup.Weapon or PdPlacedObject.Mine && at + 0x5c < file.Length ? file[at + 0x5c] : contents.Item1,
					PickupText = contents.Item2,
					Script = PdPlacedObject.IsVehicle( type ) && at + 0x60 <= file.Length ? (int)Be.U32( file, at + 0x5c ) : -1,
					KeyFlags = type == PdPickup.Key ? PdKeys.ReadKeyFlags( file, at ) : 0,
					Type = type,
					Model = Be.S16( file, at + 4 ),
					Pad = Be.S16( file, at + 6 ),
					Flags = Be.U32( file, at + 8 ),
					Flags2 = at + 16 <= file.Length ? Be.U32( file, at + 12 ) : 0,
					Flags3 = at + 20 <= file.Length ? Be.U32( file, at + 16 ) : 0,
					ExtraScale = scale == 0 ? 1 : scale / 256f,
				} );
			}
		}
		return list;
	}
}

public static class PdPlacement
{
	/// <summary>
	/// Where a placed object ends up. Returns twelve numbers: where the model's X, Y and Z axes
	/// point in the level (their lengths are the scale), then the position of its origin.
	///
	/// The object faces along the pad's look direction with the pad's up as its up. If the pad
	/// has a box and the object is flagged to fill it, each flagged axis is stretched to the box. The
	/// object is then moved so the low end of its own box, along whichever of its axes points most
	/// nearly up, rests on the pad. Objects flagged as turned (panes of glass, mostly) are stood on end.
	/// Given the level's floors, an object standing the right way up then drops to the floor below.
	///
	/// Reference for the rules: setupCreateObject in src/game/setup.c and the two placement
	/// functions it calls in src/game/propobj.c, fgsfdsfgs/perfect_dark.
	/// </summary>
	public static float[] Place( PdPad pad, PdPlacedObject obj, float[] modelBox, float modelScale, Func<float, float, float, float, PdFloor.Ground?> floorBelow = null )
	{
		// The game's frame (setupCreateObject, which hands mtx00016d58 the look direction negated,
		// and that negates it again): Z along look, Y along up, X along up x look.
		float[] up = { pad.UpX, pad.UpY, pad.UpZ };
		float[] look = { pad.LookX, pad.LookY, pad.LookZ };
		float[] z = look;
		float[] y = up;
		float[] x = Cross( y, z );

		float sx = 1, sy = 1, sz = 1, scale = modelScale;
		float[] centre = { pad.X, pad.Y, pad.Z };
		bool turned = (obj.Flags & PdPlacedObject.Rotated90) != 0;

		if ( pad.Box is { } box )
		{
			float[] side = Cross( up, look );
			float cx = (box[0] + box[1]) * 0.5f, cz = (box[4] + box[5]) * 0.5f;
			// The thin COMHUB screen pads describe a recess behind the surface.
			// The wall mesh still spans that recess, so seat the back of the
			// display on the visible plane instead of burying it in the wall.
			float baseY = box[2];
			if ( turned && obj.Model == 176 && box[3] < 0 && box[3] - box[2] < 1 )
			{
				// The reactor's vertical screens clip over a raised keypad.
				// Its lower, tilted console and the flat wall units are flush.
				baseY = obj.MonitorPrograms is [19, ..] && MathF.Abs( up[1] ) < 0.01f ? 10 : 0;
			}
			for ( int i = 0; i < 3; i++ ) centre[i] += side[i] * cx + up[i] * baseY + look[i] * cz;

			if ( modelBox is not null )
			{
				float mx = modelBox[1] - modelBox[0], my = modelBox[3] - modelBox[2], mz = modelBox[5] - modelBox[4];
				float px = box[1] - box[0], py = box[3] - box[2], pz = box[5] - box[4];
				bool fillX = (obj.Flags & PdPlacedObject.FillPadX) != 0;
				bool fillY = (obj.Flags & PdPlacedObject.FillPadY) != 0;
				bool fillZ = (obj.Flags & PdPlacedObject.FillPadZ) != 0;

				if ( fillX && mx > 0 ) sx = px / (mx * modelScale);
				if ( fillY && my > 0 )
				{
					if ( turned ) sz = pz / (my * modelScale); else sy = py / (my * modelScale);
				}
				if ( fillZ && mz > 0 )
				{
					if ( turned ) sy = py / (mz * modelScale); else sz = pz / (mz * modelScale);
				}

				float max = MathF.Max( sx, MathF.Max( sy, sz ) );

				// An axis the model is flat along, and was not asked to fit, takes the largest stretch.
				if ( !fillX && mx == 0 ) sx = max;
				if ( !fillY && my == 0 ) { if ( turned ) sz = max; else sy = max; }
				if ( !fillZ && mz == 0 ) { if ( turned ) sy = max; else sz = max; }

				if ( sx <= 0.000001f || sy <= 0.000001f || sz <= 0.000001f ) sx = sy = sz = 1;
			}
		}

		scale *= obj.ExtraScale;
		sx *= scale; sy *= scale; sz *= scale;

		var m = new float[12];

		if ( turned )
		{
			// Made lying down, stood up by the level: the model's Z runs along the pad's up and its
			// Y through the pad. It rests on the low end of its Z.
			for ( int i = 0; i < 3; i++ )
			{
				m[i] = -x[i] * sx;
				m[3 + i] = z[i] * sz;
				m[6 + i] = y[i] * sy;
			}

			float low = modelBox is null ? 0 : modelBox[4];
			for ( int i = 0; i < 3; i++ ) m[9 + i] = centre[i] - m[6 + i] * low;
			return m;
		}

		if ( (obj.Flags & PdPlacedObject.UpsideDown) != 0 )
		{
			x = new[] { -x[0], -x[1], -x[2] };
			y = new[] { -y[0], -y[1], -y[2] };
		}

		for ( int i = 0; i < 3; i++ )
		{
			m[i] = x[i] * sx;
			m[3 + i] = y[i] * sy;
			m[6 + i] = z[i] * sz;
		}

		// Rest the low end of the model's box, along its most upright axis, on the spot.
		float offset = 0;
		int axis = 1;
		if ( modelBox is not null )
		{
			if ( (obj.Flags & PdPlacedObject.UpsideDown) != 0 ) offset = modelBox[3];
			else if ( (obj.Flags & PdPlacedObject.InAir) != 0 ) offset = modelBox[2];
			else
			{
				float best = -1;
				for ( int a = 0; a < 3; a++ )
				{
					float lean = MathF.Abs( m[a * 3 + 1] );
					if ( lean > best ) (best, axis) = (lean, a);
				}
				offset = m[axis * 3 + 1] < 0 ? modelBox[axis * 2 + 1] : modelBox[axis * 2];
			}
		}

		for ( int i = 0; i < 3; i++ ) m[9 + i] = centre[i] - m[axis * 3 + i] * offset;

		// Standing objects then drop to the floor under their origin, the bottom of their box four
		// units above it; weapons lie right on it, as does anything landing on another object
		// (func0f06a730 and func0f06a620, propobj.c).
		bool stands = (obj.Flags & (PdPlacedObject.UpsideDown | PdPlacedObject.InAir)) == 0;
		// It is as tall as its box along whichever of its axes points up.
		float height = modelBox is null ? 0 : MathF.Abs( m[axis * 3 + 1] ) * (modelBox[axis * 2 + 1] - modelBox[axis * 2]);
		if ( stands && modelBox is not null && floorBelow?.Invoke( m[9], m[10], m[11], height ) is { } floor )
			m[10] = floor.Y - m[axis * 3 + 1] * offset + (floor.OnObject || obj.Type == WeaponType ? 0 : FloorGap);
		return m;
	}

	const int WeaponType = 0x08;
	const float FloorGap = 4;

	/// <summary>Where any placed object ends up: doors by their own rule, everything else by the usual one.</summary>
	public static float[] PlaceObject( PdPad pad, PdPlacedObject obj, float[] modelBox, float modelScale, Func<float, float, float, float, PdFloor.Ground?> floorBelow = null )
		=> (obj.Type == PdPlacedObject.Door ? PlaceDoor( pad, modelBox ) : null) ?? Place( pad, obj, modelBox, modelScale, floorBelow );

	/// <summary>
	/// Where a door ends up, in the same twelve numbers. A door ignores the usual rules: its model
	/// lies on its side (X up the doorway, Y through the wall, Z across it) and is stretched so its
	/// own box exactly fills the pad's. Returns null when either box is missing or flat.
	///
	/// Reference for the rules: setupCreateDoor in src/game/setup.c, fgsfdsfgs/perfect_dark.
	/// </summary>
	public static float[] PlaceDoor( PdPad pad, float[] modelBox )
	{
		if ( pad.Box is not { } box || modelBox is null ) return null;

		float[] up = { pad.UpX, pad.UpY, pad.UpZ };
		float[] look = { pad.LookX, pad.LookY, pad.LookZ };
		float[] through = look;
		float[] across = Cross( up, look );

		float mx = modelBox[1] - modelBox[0], my = modelBox[3] - modelBox[2], mz = modelBox[5] - modelBox[4];
		if ( mx <= 0 || my <= 0 || mz <= 0 ) return null;

		float sx = (box[3] - box[2]) / mx, sy = (box[5] - box[4]) / my, sz = (box[1] - box[0]) / mz;
		if ( sx <= 0.000001f || sy <= 0.000001f || sz <= 0.000001f ) sx = sy = sz = 1;

		var m = new float[12];
		float cx = (modelBox[0] + modelBox[1]) * 0.5f, cy = (modelBox[2] + modelBox[3]) * 0.5f, cz = (modelBox[4] + modelBox[5]) * 0.5f;
		float px = (box[0] + box[1]) * 0.5f, py = (box[2] + box[3]) * 0.5f, pz = (box[4] + box[5]) * 0.5f;
		float[] side = Cross( up, look );
		float[] origin = { pad.X, pad.Y, pad.Z };

		for ( int i = 0; i < 3; i++ )
		{
			m[i] = up[i] * sx;
			m[3 + i] = through[i] * sy;
			m[6 + i] = across[i] * sz;
			float centre = origin[i] + side[i] * px + up[i] * py + look[i] * pz;
			m[9 + i] = centre - (m[i] * cx + m[3 + i] * cy + m[6 + i] * cz);
		}

		return m;
	}

	static float[] Cross( float[] a, float[] b ) => new[]
	{
		a[1] * b[2] - a[2] * b[1],
		a[2] * b[0] - a[0] * b[2],
		a[0] * b[1] - a[1] * b[0],
	};
}

/// <summary>
/// The sounds a kind of door makes, as the game names sounds: one or more on setting off to open
/// or to close, one on arriving open or shut. Which sounds a kind makes is decided in the game's
/// code, not its data, so these lists are taken from the reference (doorPlayOpeningSound,
/// doorPlayClosingSound, doorPlayOpenedSound, doorPlayClosedSound in src/game/propobj.c,
/// fgsfdsfgs/perfect_dark). Each stage stops whatever the door was still making.
/// </summary>
public static class PdDoorSounds
{
	static readonly Dictionary<int, int[]> OpeningSounds = new()
	{
		[1] = new[] { 0x801A, 0x801B }, [2] = new[] { 0x801A, 0x801C }, [3] = new[] { 0x8014, 0x8016 }, [4] = new[] { 0x801E, 0x8020 },
		[5] = new[] { 0x8001 }, [6] = new[] { 0x8004 }, [7] = new[] { 0x8005 }, [8] = new[] { 0x800A, 0x8008 }, [9] = new[] { 0x8004, 0x800B },
		[10] = new[] { 0x800C }, [11] = new[] { 0x800E }, [12] = new[] { 0x8010 }, [13] = new[] { 0x8012 }, [14] = new[] { 0x8017, 0x8019 },
		[15] = new[] { 0x8022 }, [16] = new[] { 0x8026 }, [17] = new[] { 0x801E }, [18] = new[] { 0x81B0, 0x8014, 0x8016 },
		[19] = new[] { 0x81AE, 0x81B3 }, [20] = new[] { 0x81B1, 0x81B6 }, [21] = new[] { 0x81A8, 0x81AA }, [22] = new[] { 0x81AE, 0x81B5 },
		[23] = new[] { 0x80AC, 0x80AE }, [24] = new[] { 0x816B, 0x816C }, [25] = new[] { 0x81B8 }, [26] = new[] { 0x042C, 0x042B },
		[27] = new[] { 0x8014, 0x042B }, [28] = new[] { 0x8007 }, [29] = new[] { 0x8015, 0x801D }, [30] = new[] { 0x816B, 0x81AA },
		[31] = new[] { 0x81AB, 0x81B4 }, [32] = new[] { 0x81AB, 0x81AD },
	};

	/// <summary>The kinds that make no noise on setting off to close.</summary>
	static readonly HashSet<int> QuietClosing = new() { 6, 7, 11, 12, 13, 19, 20, 21, 22, 26, 27, 31, 32 };

	static readonly Dictionary<int, int> OpenedSounds = new()
	{
		[1] = 0x801A, [2] = 0x801A, [3] = 0x8015, [4] = 0x801F, [5] = 0x8002, [8] = 0x801A, [9] = 0x8003, [10] = 0x800D,
		[14] = 0x816D, [15] = 0x8021, [16] = 0x8027, [17] = 0x801F, [18] = 0x8015, [19] = 0x81AF, [20] = 0x81B2, [21] = 0x81A8,
		[22] = 0x81AF, [23] = 0x80AD, [24] = 0x816D, [25] = 0x81B7, [26] = 0x042C, [27] = 0x8015, [28] = 0x801A, [29] = 0x8015,
		[30] = 0x816D, [31] = 0x81AB, [32] = 0x81AB,
	};

	static readonly Dictionary<int, int> ClosedSounds = new()
	{
		[1] = 0x801A, [2] = 0x801A, [3] = 0x8015, [4] = 0x801F, [5] = 0x8002, [6] = 0x8003, [7] = 0x8006, [8] = 0x801A, [9] = 0x8003,
		[10] = 0x800D, [11] = 0x800F, [12] = 0x8011, [13] = 0x8013, [14] = 0x8018, [15] = 0x8021, [16] = 0x8027, [17] = 0x801F,
		[18] = 0x8015, [23] = 0x80AD, [24] = 0x816D, [25] = 0x81B7, [28] = 0x801A, [29] = 0x8015, [30] = 0x816D,
	};

	public static int[] Opening( int kind ) => OpeningSounds.TryGetValue( kind, out var s ) ? s : Array.Empty<int>();
	public static int[] Closing( int kind ) => QuietClosing.Contains( kind ) ? Array.Empty<int>() : Opening( kind );
	public static int Opened( int kind ) => OpenedSounds.TryGetValue( kind, out int s ) ? s : 0;
	public static int Closed( int kind ) => ClosedSounds.TryGetValue( kind, out int s ) ? s : 0;
}

/// <summary>Mission aliases change which object a script refers to, leaving its model and pad in place.</summary>
public static class PdMissionTags
{
	public static bool Shuffle( Dictionary<int, int> tags, int command, int[] a, Random random )
	{
		var changes = new Dictionary<int, int>();
		bool Alias( int dest, int source )
		{
			if ( !tags.TryGetValue( source, out int index ) ) return false;
			changes[dest] = index;
			return true;
		}

		switch ( command )
		{
			case 0x0141:
				// NTSC only draws from the first three computers in each bank.
				if ( a.Length != 7 || a[6] != 0 ) return false;
				int good = random.Next( 3 ), alarm = random.Next( 3 );
				if ( good == alarm ) alarm = good == 0 ? 1 : good - 1;
				if ( !Alias( a[0], a[2 + good] ) || !Alias( a[1], a[2 + alarm] ) ) return false;
				break;
			case 0x01B1:
				if ( a.Length != 16 ) return false;
				var choices = new List<int> { 0, 1, 2, 3, 4 };
				for ( int i = 0; i < 3; i++ )
				{
					int slot = random.Next( choices.Count ), chosen = choices[slot];
					choices.RemoveAt( slot );
					if ( !Alias( a[i], a[3 + chosen] ) || !Alias( a[8 + i], a[11 + chosen] ) ) return false;
				}
				break;
			case 0x01B9:
				var used = new bool[8];
				for ( int i = 0; i < 8; i++ )
				{
					int button = random.Next( 8 );
					if ( used[button] ) button = Array.IndexOf( used, false );
					used[button] = true;
					if ( !Alias( 8 + i, button ) ) return false;
				}
				break;
			default: return false;
		}
		foreach ( var (id, index) in changes ) tags[id] = index;
		return true;
	}

	// Approach pads for the twenty console locations in Investigation.
	static readonly int[] Approach = { 123, 125, 126, 124, 147, 145, 146, 147, 174, 172, 171, 173, 161, 159, 160, 158, 187, 184, 185, 186 };
	public static int TerminalApproach( int pad ) => pad >= 582 && pad < 582 + Approach.Length ? Approach[pad - 582] : -1;
}
