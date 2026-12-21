using System;
using System.Collections.Generic;
using System.IO;

namespace PerfectDark.Formats;

/// <summary>A point in a model's skeleton. Vertices are stored relative to one of these.</summary>
public sealed class PdJoint
{
	/// <summary>Index of the parent joint, or -1.</summary>
	public int Parent = -1;

	/// <summary>The part number animations use to address this joint.</summary>
	public int Part;

	/// <summary>
	/// The number the model file gives this joint in its list of numbered parts, or -1. The game
	/// finds particular places on a model by these: on a character, 3 is the right hand and 5 the left.
	/// </summary>
	public int Number = -1;

	/// <summary>Which of the model's matrices this joint fills; display lists pick joints by this.</summary>
	public int MatrixIndex;

	/// <summary>Offset from the parent joint.</summary>
	public float X, Y, Z;

	/// <summary>Position in the model's rest pose.</summary>
	public float WorldX, WorldY, WorldZ;
}

public struct PdVertex
{
	/// <summary>Position in the model's rest pose.</summary>
	public float X, Y, Z;
	public float U, V;
	public byte R, G, B, A;
	public int Joint;

	/// <summary>Lit by the console's lights rather than coloured: its colour slot held this facing instead.</summary>
	public bool Lit;
	public sbyte NX, NY, NZ;

	/// <summary>
	/// The vertex follows its joint's position but only half of its turn, which softens elbows and
	/// knees. Sharing the vertex equally between the joint and the joint's parent comes to the same.
	/// </summary>
	public bool HalfParent;
}

/// <summary>What the reader met and could not place. All zero for a model it fully understood.</summary>
public sealed class PdModelStats
{
	/// <summary>Display lists picked a matrix no joint fills.</summary>
	public int UnmappedMatrices;

	/// <summary>Triangles naming a vertex slot nothing was loaded into.</summary>
	public int DroppedTriangles;

	public int UntexturedTriangles;

	/// <summary>Display list commands the reader does not act on, by opcode.</summary>
	public SortedDictionary<int, int> IgnoredCommands = new();

	/// <summary>Drawing modes switched on (positive) and off (negative), and how often.</summary>
	public SortedDictionary<long, int> Modes = new();
}

/// <summary>Triangles that share a texture and draw mode.</summary>
public sealed class PdMesh
{
	/// <summary>Texture number, or -1 for untextured.</summary>
	public int Texture = -1;

	/// <summary>Index into the model's own textures, or -1. Used instead of <see cref="Texture"/>.</summary>
	public int Embedded = -1;
	/// <summary>The first image of a paired load in a morphing title model.</summary>
	public int FirstTexture = -1;

	/// <summary>Came from the node's second, translucent display list.</summary>
	public bool Translucent;

	/// <summary>How the surface is drawn (see PdSurface); its env colour's alpha; and whether both faces show.</summary>
	public PdSurface Surface;
	public int EnvAlpha = 255;
	public bool TwoSided;

	/// <summary>Sampled blocky (G_TF_POINT) rather than smoothed, as the display list asked.</summary>
	public bool Point;

	/// <summary>
	/// The numbers of the switchable parts this mesh is inside, outermost first. The game shows or
	/// hides these by number: a gun's spare magazine, its silencer, a hand, a muzzle flash. -2 is
	/// one with no number.
	/// </summary>
	public int[] Toggles = System.Array.Empty<int>();

	/// <summary>The innermost switchable part, or -1 if it is always shown.</summary>
	public int Toggle
	{
		get => Toggles.Length == 0 ? -1 : Toggles[^1];
		set => Toggles = value == -1 ? System.Array.Empty<int>() : new[] { value };
	}

	public bool Optional => Toggles.Length > 0;

	/// <summary>How the texture repeats along each axis, in the console's numbering: 0 wrap, 1 mirror, 2 clamp.</summary>
	public int ModeS, ModeT;

	public List<PdVertex> Vertices = new();
	public List<int> Indices = new();
}

/// <summary>
/// How a surface is drawn, from the render mode its display list sets (G_SETOTHERMODE_L, the
/// render-mode bits in gbi.h): solid; a decal laid on top of another surface without writing
/// depth (posters, signs); a cut-out by its texture's alpha; see-through; a see-through decal; or
/// drawn with no depth test at all.
/// </summary>
public enum PdSurface { Solid, Decal, CutOut, Blend, BlendDecal, NoDepth }

/// <summary>
/// A box on a model that stands for one part of the body, for telling where a shot struck.
/// HitPart is the game's number (HITPART_*: 1-6 legs, 7 pelvis, 8 head, 9-14 arms, 15 torso).
/// The box is in the space of the joint it hangs from.
/// </summary>
public sealed class PdHitBox
{
	public int Joint, HitPart;
	public float[] Box;
}

/// <summary>
/// A third-person muzzle flash: a point on a joint, a size, and the address of its texture
/// config. The game draws it as a quad facing the eye, 75% to 125% of this size, on frames the
/// holder fires (struct modelrodata_chrgunfire, modelRenderNodeChrGunfire in model.c).
/// </summary>
public sealed class PdGunfire
{
	public int Joint;
	public float X, Y, Z, Width, Height, Depth;
	public uint Texture;

	/// <summary>The game texture its config names (the config's first word), or -1 if it has none.</summary>
	public int TextureNumber = -1;

	/// <summary>The middle of the flash in the model's space: half its length back along x from its point, on its joint.</summary>
	public (float X, float Y, float Z) Centre( PdModel model )
	{
		var j = Joint >= 0 && Joint < model.Joints.Count ? model.Joints[Joint] : null;
		return (X - Width / 2 + (j?.WorldX ?? 0), Y + (j?.WorldY ?? 0), Z + (j?.WorldZ ?? 0));
	}
}

public sealed class PdModel
{
	/// <summary>Every box node: what part of the body it is and which joint carries it.</summary>
	public List<PdHitBox> HitBoxes = new();

	/// <summary>Where a gun's flash shows when someone else fires it (type 0x0c nodes).</summary>
	public List<PdGunfire> Gunfires = new();

	public float Scale;

	/// <summary>Has a character root node, so its root joint offset is meaningful.</summary>
	public bool IsCharacter;

	public List<PdJoint> Joints = new();
	public List<PdMesh> Meshes = new();
	public PdModelStats Stats = new();

	/// <summary>The model's own box (xmin, xmax, ymin, ymax, zmin, zmax), if the file gives one.</summary>
	public float[] Bounds;

	/// <summary>Box numbered zero, the passenger floor rectangle on lift models.</summary>
	public float[] PartZeroBox;

	/// <summary>Textures stored inside the model file itself.</summary>
	public List<PdImage> Embedded = new();
}

/// <summary>
/// Reads a model file: a tree of nodes, some of which are joints and some of which hold geometry as
/// N64 display lists.
///
/// Addresses in the file are 0x05000000 plus a file offset. Inside display lists, segment 3 is the
/// model's matrices (0x40 bytes each), segment 4 the node's vertices, and segment 6 its colour table,
/// which sits straight after the vertices, aligned to 8.
///
/// Format reference: struct modeldef and friends in src/include/types.h, port/src/preprocess/filemodel.c
/// and gbi.c, and the texture command handling in src/game/tex.c, all in fgsfdsfgs/perfect_dark.
/// </summary>
public static class PdModelReader
{
	const int NodePosition = 0x02, NodeGunDl = 0x04, NodeDistance = 0x08, NodeDl = 0x18, NodeChrInfo = 0x01;
	const int NodeBox = 0x0A, NodeToggle = 0x12, NodePositionHeld = 0x15;
	const int NodeChrGunfire = 0x0c, NodeStarGunfire = 0x16;
	const uint Lighting = 0x00020000, MakeCoordinates = 0x00040000, CullBack = 0x00002000;

	/// <summary>Which kind of surface a render mode draws (the Z_CMP, Z_UPD, ZMODE, CVG_X_ALPHA and FORCE_BL bits of gbi.h).</summary>
	internal static PdSurface SurfaceOf( uint mode )
	{
		const uint DepthTest = 0x10, DepthWrite = 0x20, DepthMode = 0xC00, DecalDepth = 0xC00, CoverageByAlpha = 0x1000, ForceBlend = 0x4000;
		bool decal = (mode & DepthMode) == DecalDepth;
		if ( (mode & DepthTest) == 0 ) return PdSurface.NoDepth;
		if ( (mode & ForceBlend) != 0 && (mode & DepthWrite) == 0 ) return decal ? PdSurface.BlendDecal : PdSurface.Blend;
		if ( decal ) return PdSurface.Decal;
		if ( (mode & CoverageByAlpha) != 0 ) return PdSurface.CutOut;
		return PdSurface.Solid;
	}
	const int MaxNodes = 4096, MaxCommands = 65536, MaxDepth = 8;

	internal sealed class Reader
	{
		public byte[] D;
		public Func<int, (int W, int H)> TextureSize;
		public PdModel Model = new();
		public Dictionary<int, (int Joint, bool Half)> JointByMatrix = new();
		public int NodesSeen;
		public bool PairedTextures;
		public Dictionary<uint, int> EmbeddedByAddress = new();
		readonly Dictionary<(int, int, bool, int, int, string), PdMesh> _meshes = new();

		/// <summary>The render state as the last display list left it; the next one starts from it.</summary>
		public PdSurface Surface;
		public int EnvAlpha = 255;
		public bool Culls = true;
		public bool Point;

		public int Offset( uint address, int need )
		{
			int o = (int)(address & 0xFFFFFF);
			if ( (address >> 24) != 5 || o + need > D.Length ) throw new InvalidDataException( $"model address {address:x8} is outside the file" );
			return o;
		}

		public Dictionary<uint, int> PartNumbers = new();

		/// <summary>Whether the console is lighting what is drawn. It stays as one part leaves it for the next.</summary>
		public bool Lit, Shiny;

		public PdMesh Mesh( int texture, int embedded, bool translucent, int modeS, int modeT, int[] toggles, PdSurface surface = PdSurface.Solid, int envAlpha = 255, bool twoSided = false, bool point = false, int firstTexture = -1 )
		{
			var key = (texture, embedded, translucent, modeS, modeT, $"{string.Join( ',', toggles )}|{surface}|{envAlpha}|{twoSided}|{point}|{firstTexture}");
			if ( !_meshes.TryGetValue( key, out var mesh ) )
			{
				mesh = new PdMesh { Texture = texture, Embedded = embedded, FirstTexture = firstTexture, Translucent = translucent, ModeS = modeS, ModeT = modeT, Toggles = toggles, Surface = surface, EnvAlpha = envAlpha, TwoSided = twoSided, Point = point };
				_meshes[key] = mesh;
				Model.Meshes.Add( mesh );
			}
			return mesh;
		}
	}

	public static PdModel Read( byte[] file, Func<int, (int W, int H)> textureSize, bool pairedTextures = false )
	{
		if ( file is { Length: 0 } ) return new PdModel();
		if ( file is null || file.Length < 0x20 ) throw new InvalidDataException( "model file is too small" );

		var r = new Reader { D = file, TextureSize = textureSize, PairedTextures = pairedTextures };
		r.Model.Scale = Be.F32( file, 0x10 );

		uint root = Be.U32( file, 0 );
		if ( root == 0 ) return r.Model;

		try
		{
			// The file lists its numbered parts: pointers to their nodes, then the numbers in the same order.
			uint list = Be.U32( file, 8 );
			int listed = Be.S16( file, 0x0C );
			if ( list != 0 && listed > 0 && listed < MaxNodes )
			{
				int at = r.Offset( list, listed * 6 );
				for ( int i = 0; i < listed; i++ ) r.PartNumbers[Be.U32( file, at + i * 4 )] = Be.S16( file, at + listed * 4 + i * 2 );
			}

			// Joints first, so geometry anywhere in the tree can refer to any of them.
			WalkJoints( r, root, -1, false );

			// Heads and a few props have no joint of their own; they sit wherever the game puts them.
			if ( r.Model.Joints.Count == 0 )
			{
				r.Model.Joints.Add( new PdJoint { Part = -1 } );
				r.JointByMatrix[0] = (0, false);
			}

			r.NodesSeen = 0;
			WalkGeometry( r, root, System.Array.Empty<int>() );
		}
		catch ( ArgumentOutOfRangeException )
		{
			throw new InvalidDataException( "model data runs past the end of the file" );
		}
		catch ( IndexOutOfRangeException )
		{
			throw new InvalidDataException( "model data runs past the end of the file" );
		}

		return r.Model;
	}

	static void WalkJoints( Reader r, uint address, int parentJoint, bool underJoint )
	{
		while ( address != 0 )
		{
			if ( ++r.NodesSeen > MaxNodes ) throw new InvalidDataException( "model node tree does not end" );

			int o = r.Offset( address, 0x18 );
			int type = Be.U16( r.D, o ) & 0xFF;
			uint rodata = Be.U32( r.D, o + 4 );
			uint next = Be.U32( r.D, o + 12 );
			uint child = Be.U32( r.D, o + 20 );
			int joint = parentJoint;

			if ( type == NodeBox )
			{
				int p = r.Offset( rodata, 0x1C );
				var box = new float[6];
				for ( int k = 0; k < 6; k++ ) box[k] = Be.F32( r.D, p + 4 + k * 4 );
				r.Model.Bounds ??= box;
				if ( r.PartNumbers.TryGetValue( address, out int part ) && part == 0 ) r.Model.PartZeroBox = box;

				// Each box also says which part of the body it is, for telling where a shot struck.
				r.Model.HitBoxes.Add( new PdHitBox { Joint = parentJoint, HitPart = Be.S32( r.D, p ), Box = box } );
			}

			if ( type == NodeChrGunfire )
			{
				int p = r.Offset( rodata, 0x1C );
				r.Model.Gunfires.Add( new PdGunfire
				{
					Joint = parentJoint,
					X = Be.F32( r.D, p ), Y = Be.F32( r.D, p + 4 ), Z = Be.F32( r.D, p + 8 ),
					Width = Be.F32( r.D, p + 12 ), Height = Be.F32( r.D, p + 16 ), Depth = Be.F32( r.D, p + 20 ),
					Texture = Be.U32( r.D, p + 24 ),
					TextureNumber = TextureNumberAt( r, Be.U32( r.D, p + 24 ) ),
				} );
			}

			if ( type == NodeChrInfo )
			{
				// The character node is the root joint: animations move the whole body through it.
				int p = r.Offset( rodata, 0x0C );
				r.Model.IsCharacter = true;
				var j = new PdJoint { Number = r.PartNumbers.TryGetValue( address, out int listedAs ) ? listedAs : -1, Parent = parentJoint, Part = Be.U16( r.D, p ), MatrixIndex = Be.S16( r.D, p + 2 ) };
				if ( parentJoint >= 0 )
				{
					var up = r.Model.Joints[parentJoint];
					(j.WorldX, j.WorldY, j.WorldZ) = (up.WorldX, up.WorldY, up.WorldZ);
				}
				joint = r.Model.Joints.Count;
				r.Model.Joints.Add( j );
				if ( j.MatrixIndex >= 0 ) r.JointByMatrix.TryAdd( j.MatrixIndex, (joint, false) );
			}

			if ( type == NodePosition || type == NodePositionHeld )
			{
				bool held = type == NodePositionHeld;
				int p = r.Offset( rodata, held ? 0x0E : 0x18 );
				var j = new PdJoint
				{
					Number = r.PartNumbers.TryGetValue( address, out int numbered ) ? numbered : -1,
					Parent = parentJoint,
					X = Be.F32( r.D, p ),
					Y = Be.F32( r.D, p + 4 ),
					Z = Be.F32( r.D, p + 8 ),
					Part = held ? -1 : Be.U16( r.D, p + 12 ),
					MatrixIndex = held ? Be.S16( r.D, p + 12 ) : Be.S16( r.D, p + 14 ),
				};

				// A prop's root is wherever the prop is put, so its position is dropped; but a model made to
				// be held keeps its offset from the hand (src/lib/model.c applies it for this node type).
				if ( parentJoint < 0 && !r.Model.IsCharacter && !held ) j.X = j.Y = j.Z = 0;

				if ( parentJoint >= 0 )
				{
					var up = r.Model.Joints[parentJoint];
					j.WorldX = up.WorldX + j.X;
					j.WorldY = up.WorldY + j.Y;
					j.WorldZ = up.WorldZ + j.Z;
				}
				else
				{
					j.WorldX = j.X;
					j.WorldY = j.Y;
					j.WorldZ = j.Z;
				}

				joint = r.Model.Joints.Count;
				r.Model.Joints.Add( j );
				if ( j.MatrixIndex >= 0 ) r.JointByMatrix.TryAdd( j.MatrixIndex, (joint, false) );

				// The second and third matrices sit at the joint but turn only part of the way.
				for ( int extra = 16; !held && extra <= 18; extra += 2 )
				{
					int index = Be.S16( r.D, p + extra );
					if ( index >= 0 ) r.JointByMatrix.TryAdd( index, (joint, parentJoint >= 0) );
				}
			}

			if ( child != 0 ) WalkJoints( r, child, joint, underJoint || type == NodePosition || type == NodePositionHeld );
			if ( type == NodeChrInfo ) parentJoint = joint;
			address = next;
		}
	}

	static void WalkGeometry( Reader r, uint address, int[] optional )
	{
		while ( address != 0 )
		{
			if ( ++r.NodesSeen > MaxNodes ) throw new InvalidDataException( "model node tree does not end" );

			int o = r.Offset( address, 0x18 );
			int type = Be.U16( r.D, o ) & 0xFF;
			uint rodata = Be.U32( r.D, o + 4 );
			uint next = Be.U32( r.D, o + 12 );
			uint child = Be.U32( r.D, o + 20 );
			bool descend = true;

			switch ( type )
			{
				case NodeDl:
				{
					int p = r.Offset( rodata, 0x18 );
					Draw( r, Be.U32( r.D, p ), Be.U32( r.D, p + 4 ), Be.U32( r.D, p + 8 ), Be.U32( r.D, p + 12 ), Be.S16( r.D, p + 16 ), optional );
					break;
				}
				case NodeGunDl:
				{
					int p = r.Offset( rodata, 0x14 );
					Draw( r, Be.U32( r.D, p ), Be.U32( r.D, p + 4 ), 0, Be.U32( r.D, p + 12 ), Be.S16( r.D, p + 16 ), optional );
					break;
				}
				case NodeDistance:
				{
					// Lower levels of detail hang off distance nodes that start further away.
					int p = r.Offset( rodata, 0x10 );
					descend = Be.F32( r.D, p ) <= 0;
					break;
				}
				case NodeStarGunfire:
				{
					// A first-person flash with arms: quads drawn see-through from its own vertex table,
					// which the game copies each frame with the texture square turned at random.
					int p = r.Offset( rodata, 0x10 );
					int quads = Be.S32( r.D, p );
					if ( quads > 0 && quads < 64 ) Draw( r, 0, Be.U32( r.D, p + 8 ), 0, Be.U32( r.D, p + 4 ), quads * 4, optional, star: true );
					descend = false;
					break;
				}
				case NodeChrGunfire:
					descend = false;
					break;
			}

			if ( descend && child != 0 )
			{
				var inside = optional;
				if ( type == NodeToggle )
				{
					inside = new int[optional.Length + 1];
					optional.CopyTo( inside, 0 );
					inside[^1] = r.PartNumbers.TryGetValue( address, out int number ) ? number : -2;
				}
				WalkGeometry( r, child, inside );
			}
			address = next;
		}
	}

	static void Draw( Reader r, uint opaque, uint translucent, uint colours, uint vertices, int vertexCount, int[] optional, bool star = false )
	{
		if ( vertices == 0 || vertexCount <= 0 ) return;

		// A model's render state is set by the game for each node it draws (modelRender), not
		// carried from the node before: each node starts solid, culled, with an opaque env colour.
		(r.Surface, r.EnvAlpha, r.Culls, r.Point) = (PdSurface.Solid, 255, true, false);

		int vertexBase = r.Offset( vertices, vertexCount * 12 );
		int colourBase = colours != 0 ? r.Offset( colours, 0 ) : (vertexBase + vertexCount * 12 + 7) & ~7;

		var state = new DrawState { Optional = optional, VertexBase = vertexBase, ColourBase = colourBase, ColourTable = colourBase, Lit = r.Lit, Shiny = r.Shiny, Star = star };
		if ( opaque != 0 ) Run( r, state, r.Offset( opaque, 8 ), false, 0 );
		if ( translucent != 0 ) Run( r, state, r.Offset( translucent, 8 ), true, 0 );
	}

	/// <summary>
	/// The texture coordinates the game gives a star flash quad's corners (modelRenderNodeStarGunfire):
	/// a square about texel 16,16, here without the random turn it adds each frame (cos 0 = 723/32
	/// texels, sin 0 = nothing), in 1/32 texels.
	/// </summary>
	static (int S, int T) StarCorner( int corner )
	{
		const int centre = 0x200, c = 723, sn = 0;
		return corner switch
		{
			0 => (centre - c, centre - sn),
			1 => (centre + sn, centre - c),
			2 => (centre + c, centre + sn),
			_ => (centre - sn, centre + c),
		};
	}

	internal sealed class DrawState
	{
		public int VertexBase, ColourBase, ColourTable;
		public int Joint;
		public bool Half;
		public int Texture = -1, Embedded = -1, ModeS, ModeT;
		public int FirstTexture = -1;
		public bool PendingTexture;
		public float ScaleS = 1, ScaleT = 1;
		public int TexW, TexH;
		public PdVertex[] Slots = new PdVertex[16];
		public bool[] Loaded = new bool[16];
		public int Commands;
		public int[] Optional = System.Array.Empty<int>();

		/// <summary>The console is lighting what is drawn, so the colour slot holds directions, not colours.</summary>
		public bool Lit;

		/// <summary>With lighting: place the texture from which way each vertex faces, the console's chrome.</summary>
		public bool Shiny;

		/// <summary>A star flash: each quad's texture square is set by the game, not read from the vertices.</summary>
		public bool Star;
	}

	static int TextureModeToConsole( int mode ) => mode switch { 1 => 2, 2 => 1, _ => mode };

	internal static void Run( Reader r, DrawState s, int at, bool translucent, int depth )
	{
		var d = r.D;
		PdMesh mesh = null;

		while ( true )
		{
			if ( ++s.Commands > MaxCommands || at + 8 > d.Length ) throw new InvalidDataException( "model display list does not end" );

			uint w0 = Be.U32( d, at ), w1 = Be.U32( d, at + 4 );
			at += 8;

			switch ( w0 >> 24 )
			{
				case 0xB8: // end
					return;

				case 0x01: // pick the matrix, and so the joint, that following vertices belong to
					if ( (w1 >> 24 & 0xF) == 3 )
					{
						if ( r.JointByMatrix.TryGetValue( (int)(w1 & 0xFFFFFF) / 0x40, out var found ) ) (s.Joint, s.Half) = found;
						else
						{
							(s.Joint, s.Half) = (0, false);
							r.Model.Stats.UnmappedMatrices++;
						}
					}
					break;

				case 0x07: // load a window of the colour table
					s.ColourTable = ((w1 >> 24 & 0xF) == 5 ? 0 : s.ColourBase) + (int)(w1 & 0xFFFFFF);
					break;

				case 0xB9: // the low half of the other modes: shift 3 is the render mode
					if ( (w0 >> 8 & 0xFF) == 3 )
					{
						var surface = SurfaceOf( w1 );
						if ( surface != r.Surface ) { r.Surface = surface; mesh = null; }
					}
					break;

				case 0xBA: // the high half of the other modes: shift 12 is the texture filter
					if ( (w0 >> 8 & 0xFF) == 12 )
					{
						bool point = (w1 & 0x3000) == 0;
						if ( point != r.Point ) { r.Point = point; mesh = null; }
					}
					break;

				case 0xFB: // the env colour; its alpha is how see-through some levels' surfaces are
					if ( (int)(w1 & 0xFF) != r.EnvAlpha ) { r.EnvAlpha = (int)(w1 & 0xFF); mesh = null; }
					break;

				case 0xB7: // switch drawing modes on
					r.Model.Stats.Modes[w1] = r.Model.Stats.Modes.GetValueOrDefault( w1 ) + 1;
					if ( (w1 & CullBack) != 0 && !r.Culls ) { r.Culls = true; mesh = null; }
					if ( (w1 & Lighting) != 0 ) r.Lit = s.Lit = true;
					if ( (w1 & MakeCoordinates) != 0 ) r.Shiny = s.Shiny = true;
					break;

				case 0xB6: // and off
					r.Model.Stats.Modes[-(long)w1] = r.Model.Stats.Modes.GetValueOrDefault( -(long)w1 ) + 1;
					if ( (w1 & CullBack) != 0 && r.Culls ) { r.Culls = false; mesh = null; }
					if ( (w1 & Lighting) != 0 ) r.Lit = s.Lit = false;
					if ( (w1 & MakeCoordinates) != 0 ) r.Shiny = s.Shiny = false;
					break;

				case 0x04: // load vertices into slots
				{
					int count = (int)(w0 >> 20 & 0xF) + 1;
					int slot = (int)(w0 >> 16 & 0xF);
					// Segment 4 is this node's vertices; gun models use segment 5, the file itself.
					int from = ((w1 >> 24 & 0xF) == 5 ? 0 : s.VertexBase) + (int)(w1 & 0xFFFFFF);
					var j = s.Joint < r.Model.Joints.Count ? r.Model.Joints[s.Joint] : null;

					for ( int i = 0; i < count && slot + i < 16; i++ )
					{
						int v = from + i * 12;
						int c = s.ColourTable + d[v + 7];
						var vertex = new PdVertex
						{
							X = Be.S16( d, v ) + (j?.WorldX ?? 0),
							Y = Be.S16( d, v + 2 ) + (j?.WorldY ?? 0),
							Z = Be.S16( d, v + 4 ) + (j?.WorldZ ?? 0),
							Joint = j is null ? -1 : s.Joint,
							HalfParent = j is not null && s.Half,
							R = 255, G = 255, B = 255, A = 255,
						};

						if ( c + 4 <= d.Length )
						{
							if ( !s.Lit ) { vertex.R = d[c]; vertex.G = d[c + 1]; vertex.B = d[c + 2]; }
							else (vertex.Lit, vertex.NX, vertex.NY, vertex.NZ) = (true, (sbyte)d[c], (sbyte)d[c + 1], (sbyte)d[c + 2]);
							vertex.A = d[c + 3];
						}

						if ( s.TexW > 0 && s.TexH > 0 )
						{
							vertex.U = Be.S16( d, v + 8 ) / 32f / s.TexW * s.ScaleS;
							vertex.V = Be.S16( d, v + 10 ) / 32f / s.TexH * s.ScaleT;
						}

						// The console turns the direction as the view turns, so the shine slides over the
						// surface. Here it is fixed to the model: the look of chrome, without the sliding.
						if ( s.Lit && s.Shiny && c + 4 <= d.Length )
						{
							vertex.U = 0.5f + (sbyte)d[c] / 254f;
							vertex.V = 0.5f - (sbyte)d[c + 1] / 254f;
						}

						if ( s.Star && s.TexW > 0 && s.TexH > 0 )
						{
							var (cs, ct) = StarCorner( (v - s.VertexBase) / 12 % 4 );
							vertex.U = cs / 32f / s.TexW * s.ScaleS;
							vertex.V = ct / 32f / s.TexH * s.ScaleT;
						}

						s.Slots[slot + i] = vertex;
						s.Loaded[slot + i] = true;
					}
					break;
				}

				case 0xBB: // texture scale, as 0.16 fixed point where ffff is as good as one
				{
					uint ss = w1 >> 16, st = w1 & 0xFFFF;
					s.ScaleS = ss >= 0xFFFF ? 1 : ss / 65536f;
					s.ScaleT = st >= 0xFFFF ? 1 : st / 65536f;
					break;
				}

				case 0xC0: // the game's own "use texture number N" command
				{
					s.Texture = (int)(w1 & 0xFFF);
					s.Embedded = -1;
					// This command numbers wrap 0, clamp 1, mirror 2 (TXMODE_* in src/game/tex.c);
					// turned into the console's numbering, mirror 1, clamp 2, used everywhere else.
					s.ModeS = TextureModeToConsole( (int)(w0 >> 22 & 3) );
					s.ModeT = TextureModeToConsole( (int)(w0 >> 20 & 3) );
					(s.TexW, s.TexH) = r.TextureSize?.Invoke( s.Texture ) ?? (0, 0);
					mesh = null;
					break;
				}

				case 0xFD: // use a texture stored in this file
					if ( (w1 >> 24) == 5 )
					{
						s.Texture = -1;
						if ( r.PairedTextures )
						{
							s.FirstTexture = s.PendingTexture ? s.Embedded : -1;
							s.PendingTexture = true;
						}
						s.Embedded = EmbeddedTexture( r, w1 );
						s.ModeS = s.ModeT = 0;
						(s.TexW, s.TexH) = s.Embedded < 0 ? (0, 0) : (r.Model.Embedded[s.Embedded].Width, r.Model.Embedded[s.Embedded].Height);
						mesh = null;
					}
					break;

				case 0xF5: // describe a tile; tile 0 is the one drawn with, and carries the wrap modes
					if ( (w1 >> 24 & 7) == 0 && s.Embedded >= 0 )
					{
						s.ModeS = (int)(w1 >> 8 & 3);
						s.ModeT = (int)(w1 >> 18 & 3);
						mesh = null;
					}
					break;

				case 0xB1: // up to four triangles, vertex slots as nibbles
				{
					for ( int t = 0; t < 4; t++ )
					{
						int a = (int)(w1 >> (t * 8) & 0xF);
						int b = (int)(w1 >> (t * 8 + 4) & 0xF);
						int c = (int)(w0 >> (t * 4) & 0xF);
						Triangle( r, s, ref mesh, translucent, a, b, c );
					}
					break;
				}

				case 0xBF: // one triangle, vertex slots times ten
					Triangle( r, s, ref mesh, translucent, (int)(w1 >> 16 & 0xFF) / 10, (int)(w1 >> 8 & 0xFF) / 10, (int)(w1 & 0xFF) / 10 );
					break;

				case 0x06: // another display list in this file
					if ( (w1 >> 24 & 0xF) == 5 && depth < MaxDepth )
					{
						Run( r, s, r.Offset( w1, 8 ), translucent, depth + 1 );
						mesh = null;
						if ( (w0 >> 16 & 0xFF) == 1 ) return;
					}
					break;

				default:
				{
					var ignored = r.Model.Stats.IgnoredCommands;
					int op = (int)(w0 >> 24);
					ignored[op] = (ignored.TryGetValue( op, out int had ) ? had : 0) + 1;
					break;
				}
			}
		}
	}

	/// <summary>The model's texture table says how big each of its own textures is and how it is stored.</summary>
	/// <summary>The texture number at the start of a texture config in this file, or -1.</summary>
	static int TextureNumberAt( Reader r, uint config )
	{
		if ( config >> 24 != 5 || (config & 0xFFFFFF) + 4 > r.D.Length ) return -1;
		uint number = Be.U32( r.D, (int)(config & 0xFFFFFF) );
		return number < 0x10000 ? (int)number : -1;
	}

	static int EmbeddedTexture( Reader r, uint address )
	{
		if ( r.EmbeddedByAddress.TryGetValue( address, out int known ) ) return known;

		var d = r.D;
		int count = Be.U16( d, 0x16 );
		uint table = Be.U32( d, 0x18 );
		int found = -1;

		if ( count > 0 && table != 0 )
		{
			int t = r.Offset( table, count * 12 );
			for ( int i = 0; i < count; i++, t += 12 )
			{
				if ( Be.U32( d, t ) != address ) continue;
				PdImage image = null;
				try
				{
					image = PdTextureCodec.DecodeN64( d, r.Offset( address, 0 ), d[t + 4], d[t + 5], d[t + 7], d[t + 8] );
				}
				catch ( InvalidDataException )
				{
					// One model's table describes a texture bigger than the file. Draw it untextured.
				}

				if ( image is not null )
				{
					found = r.Model.Embedded.Count;
					r.Model.Embedded.Add( image );
				}
				break;
			}
		}

		return r.EmbeddedByAddress[address] = found;
	}

	static void Triangle( Reader r, DrawState s, ref PdMesh mesh, bool translucent, int a, int b, int c )
	{
		if ( a == b || b == c || a == c ) return;
		if ( a > 15 || b > 15 || c > 15 || !s.Loaded[a] || !s.Loaded[b] || !s.Loaded[c] )
		{
			r.Model.Stats.DroppedTriangles++;
			return;
		}

		if ( s.Texture < 0 && s.Embedded < 0 ) r.Model.Stats.UntexturedTriangles++;

		s.PendingTexture = false;
		mesh ??= r.Mesh( s.Texture, s.Embedded, translucent, s.ModeS, s.ModeT, s.Optional, r.Surface, r.EnvAlpha, !r.Culls, r.Point, s.FirstTexture );
		int first = mesh.Vertices.Count;
		mesh.Vertices.Add( s.Slots[a] );
		mesh.Vertices.Add( s.Slots[b] );
		mesh.Vertices.Add( s.Slots[c] );
		mesh.Indices.Add( first );
		mesh.Indices.Add( first + 1 );
		mesh.Indices.Add( first + 2 );
	}
}
