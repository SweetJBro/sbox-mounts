using System;
using System.Collections.Generic;
using System.IO;

namespace PerfectDark.Formats;

/// <summary>One row of the game's animation table.</summary>
public sealed class PdAnimationInfo
{
	public int Index, Frames, BytesPerFrame, Data, HeaderLength, AngleBits;
	public byte Flags;

	/// <summary>How many skeleton parts the animation describes. 0 for an empty row.</summary>
	public int Parts;

	/// <summary>One of the parts is a camera, so this is a cutscene shot rather than a movement.</summary>
	public bool HasCamera;

	public bool Loops => (Flags & 0x01) != 0;
	public bool HasRepeats => (Flags & 0x04) != 0;
}

/// <summary>What one skeleton part does in one frame. Angles are in radians, about X, Y and Z.</summary>
public struct PdPartPose
{
	public float RotX, RotY, RotZ;
	public float X, Y, Z;
	/// <summary>Camera channel in thousandths on disk. Channels 1 and 2 hold vertical FOV and blur.</summary>
	public float Camera;

	/// <summary>
	/// A root part: X and Z are how far the body travels this frame and Y is its height. Other
	/// parts either have no movement (all zero) or an offset to add to the joint's own.
	/// </summary>
	public bool Root;

	/// <summary>An animated prop can have no starting pad. A translation
	/// on a non-root part places it in the world, including during play.</summary>
	public readonly bool PlacesObject => !Root && (X != 0 || Y != 0 || Z != 0);

	/// <summary>Only the end-frame sentinel with an absolute translation
	/// places a performer. Root deltas are relative to the previous frame.</summary>
	public readonly bool SceneMark( int frame, float scale, float ground ) =>
		frame == 0xfffe && !Root && (X != 0 || Z != 0) && Y * scale - ground is >= -4 and <= 200;
}

/// <summary>
/// The game's animations. They live in one segment of the ROM whose last 0x38A0 bytes are a table:
/// a count, then twelve bytes per animation (frame count, bytes per frame, offset of its data in the
/// segment, header length, bits per angle, flags). An animation's data is a header followed by
/// fixed-size frames. The header describes each skeleton part in turn: a flags byte, then for each
/// value the part has a base number and a bit count. A frame is a run of bit fields, one per value,
/// each added to its base.
///
/// Format reference: src/lib/anim.c in fgsfdsfgs/perfect_dark.
/// </summary>
public sealed class PdAnimations
{
	const int RootBlock = 0x08, ShortMove = 0x02, LongMove = 0x20, ShortTurn = 0x01, FloatTurn = 0x10, Camera = 0x40, FloatScale = 0x80;

	readonly byte[] _rom;
	readonly int _segment;
	readonly List<PdAnimationInfo> _all = new();

	public IReadOnlyList<PdAnimationInfo> All => _all;

	public PdAnimations( byte[] rom, int segmentOffset, int tableOffset )
	{
		_rom = rom;
		_segment = segmentOffset;

		if ( tableOffset < 0 || tableOffset + 4 > rom.Length ) throw new InvalidDataException( "animation table is outside the ROM" );
		long count = Be.U32( rom, tableOffset );
		if ( count > 0xFFFF || tableOffset + 4 + count * 12 > rom.Length ) throw new InvalidDataException( "animation table has an impossible count" );

		for ( int i = 0; i < count; i++ )
		{
			int o = tableOffset + 4 + i * 12;
			var info = new PdAnimationInfo
			{
				Index = i,
				Frames = Be.U16( rom, o ),
				BytesPerFrame = Be.U16( rom, o + 2 ),
				Data = Be.S32( rom, o + 4 ),
				HeaderLength = Be.U16( rom, o + 8 ),
				AngleBits = rom[o + 10],
				Flags = rom[o + 11],
			};

			long end = (long)segmentOffset + info.Data + info.HeaderLength;
			if ( info.Frames > 0 && (info.Data < 0 || end > rom.Length) ) info.Frames = 0;
			if ( info.Frames > 0 ) CountParts( info );
			_all.Add( info );
		}
	}

	/// <summary>One part's entry in a header: where each value's base and bit count are.</summary>
	struct Fields
	{
		public int Flags;
		public int Move, Turn;   // offsets of the first base/bits triple, or -1
		public int Bits;         // bits this part takes in a frame
		public int Next;         // offset of the next part's entry
	}

	Fields ReadFields( int at, int end )
	{
		if ( at >= end ) throw new InvalidDataException( "animation header is cut short" );
		var f = new Fields { Flags = _rom[at], Move = -1, Turn = -1 };
		int p = at + 1;

		if ( (f.Flags & RootBlock) != 0 )
		{
			f.Move = p;
			f.Bits += _rom[p + 2] + _rom[p + 5] + _rom[p + 8] + _rom[p + 11];
			p += 12;
		}
		else if ( (f.Flags & ShortMove) != 0 )
		{
			f.Move = p;
			f.Bits += _rom[p + 2] + _rom[p + 5] + _rom[p + 8];
			p += 9;
		}
		else if ( (f.Flags & LongMove) != 0 )
		{
			f.Move = p;
			f.Bits += _rom[p] + _rom[p + 5] + _rom[p + 10];
			p += 15;
		}

		if ( (f.Flags & ShortTurn) != 0 )
		{
			f.Turn = p;
			f.Bits += _rom[p + 2] + _rom[p + 5] + _rom[p + 8];
			p += 9;
		}
		else if ( (f.Flags & FloatTurn) != 0 ) f.Bits += 96;

		if ( (f.Flags & Camera) != 0 )
		{
			f.Bits += _rom[p];
			p += 5;
		}

		if ( (f.Flags & FloatScale) != 0 ) f.Bits += 96;

		if ( p > end ) throw new InvalidDataException( "animation header is cut short" );
		f.Next = p;
		return f;
	}

	/// <summary>
	/// Where the part entries end. The game reads them until the header runs out
	/// (animGetRotTranslateScale in src/lib/anim.c); a header with held runs of frames ends with a
	/// list of them, read backwards and closed by a negative number, and the entries stop there.
	/// </summary>
	int EntriesEnd( PdAnimationInfo info )
	{
		int start = _segment + info.Data, end = start + info.HeaderLength;
		if ( !info.HasRepeats ) return end;
		int p = end - 2;
		while ( p >= start && Be.S16( _rom, p ) >= 0 ) p -= 4;
		return Math.Max( p, start );
	}

	/// <summary>
	/// How many parts the header has entries for. A part whose fields take no bits is a fixed pose,
	/// still a part. An entry that would run past the end stops the count.
	/// </summary>
	void CountParts( PdAnimationInfo info )
	{
		int at = _segment + info.Data, end = EntriesEnd( info );
		while ( at < end )
		{
			Fields f;
			try { f = ReadFields( at, end ); }
			catch ( InvalidDataException ) { break; }
			at = f.Next;
			info.Parts++;
			if ( (f.Flags & Camera) != 0 ) info.HasCamera = true;
		}
	}

	/// <summary>Which stored frame to read for a frame number, allowing for held runs.</summary>
	int StoredFrame( PdAnimationInfo info, int frame )
	{
		if ( !info.HasRepeats ) return frame;

		// The header ends with pairs (last frame of a run, first frame of the run), read backwards
		// and closed by a negative number. A frame in a run reads the run's stored frame; frames
		// after a run are stored that much earlier.
		int start = _segment + info.Data;
		int p = start + info.HeaderLength - 2;
		int stored = frame;
		while ( p - 2 >= start )
		{
			int first = Be.S16( _rom, p );
			if ( first < 0 ) break;
			int last = Be.S16( _rom, p - 2 );
			p -= 4;
			if ( first > frame ) continue;
			if ( last < frame ) stored -= last - first + 1;
			else return stored - (frame - first);
		}
		return stored;
	}

	/// <summary>Command 0175 turns the player towards the final shot before
	/// returning control. Convert its forward axis (-Z) to s&amp;box yaw.</summary>
	public static float ExitYaw( PdPartPose final, float previous )
	{
		var m = new float[9];
		PdPosing.Turn( m, final.RotX, final.RotY, final.RotZ );
		return m[6] * m[6] + m[8] * m[8] < 0.000001f ? previous
			: MathF.Atan2( -m[6], -m[8] ) * (180 / MathF.PI);
	}

	/// <summary>Blend from the last camera shot to the player's own view (player_tick_cutscene).</summary>
	public static float ReturnWeight( int frames, float frame, int duration )
	{
		if ( duration <= 0 ) return 0;
		var frac = 1 - Math.Clamp( (frames - 1 - frame) / duration, 0, 1 );
		return 1 - MathF.Cos( MathF.PI * 0.5f * frac );
	}

	uint Bits( int frameStart, int frameBytes, ref int bit, int count )
	{
		uint value = 0;
		for ( int i = 0; i < count; i++, bit++ )
		{
			int index = bit >> 3;
			if ( index >= frameBytes ) throw new InvalidDataException( "animation frame is cut short" );
			value = value << 1 | (uint)(_rom[frameStart + index] >> (7 - (bit & 7)) & 1);
		}
		return value;
	}

	int SignedBits( int frameStart, int frameBytes, ref int bit, int count )
	{
		uint value = Bits( frameStart, frameBytes, ref bit, count );
		if ( count > 0 && count < 16 && (value & 1u << (count - 1)) != 0 ) value |= ~0u << count;
		return (short)value;
	}

	/// <summary>Every part's turn and move for one frame. Parts past the animation's own are left at rest.</summary>
	public PdPartPose[] Sample( int animation, int frame, int parts )
	{
		if ( animation < 0 || animation >= _all.Count ) throw new InvalidDataException( "no such animation" );
		var info = _all[animation];
		if ( frame < 0 || frame >= info.Frames ) throw new InvalidDataException( "no such frame" );

		var pose = new PdPartPose[parts];
		int header = _segment + info.Data, headerEnd = header + info.HeaderLength;
		int stored = StoredFrame( info, frame );
		long frameStartLong = (long)headerEnd + (long)stored * info.BytesPerFrame;
		if ( stored < 0 || frameStartLong + info.BytesPerFrame > _rom.Length ) throw new InvalidDataException( "animation frame is outside the ROM" );
		int frameStart = (int)frameStartLong, size = info.BytesPerFrame;

		int bit = 0, at = header;
		int count = Math.Min( parts, info.Parts );
		headerEnd = EntriesEnd( info );
		for ( int part = 0; part < count; part++ )
		{
			var f = ReadFields( at, headerEnd );
			at = f.Next;
			ref var p = ref pose[part];
			int m = f.Move;

			if ( (f.Flags & RootBlock) != 0 )
			{
				p.Root = true;
				p.X = (short)(SignedBits( frameStart, size, ref bit, _rom[m + 2] ) + Be.U16( _rom, m ));
				p.Y = (short)(SignedBits( frameStart, size, ref bit, _rom[m + 5] ) + Be.U16( _rom, m + 3 ));
				p.Z = (short)(SignedBits( frameStart, size, ref bit, _rom[m + 8] ) + Be.U16( _rom, m + 6 ));
				bit += _rom[m + 11];   // how far the body turns this frame: not used
			}
			else if ( (f.Flags & ShortMove) != 0 )
			{
				p.X = (short)(SignedBits( frameStart, size, ref bit, _rom[m + 2] ) + Be.U16( _rom, m ));
				p.Y = (short)(SignedBits( frameStart, size, ref bit, _rom[m + 5] ) + Be.U16( _rom, m + 3 ));
				p.Z = (short)(SignedBits( frameStart, size, ref bit, _rom[m + 8] ) + Be.U16( _rom, m + 6 ));
			}
			else if ( (f.Flags & LongMove) != 0 )
			{
				p.X = (int)(Bits( frameStart, size, ref bit, _rom[m] ) + Be.U32( _rom, m + 1 )) * 0.001f;
				p.Y = (int)(Bits( frameStart, size, ref bit, _rom[m + 5] ) + Be.U32( _rom, m + 6 )) * 0.001f;
				p.Z = (int)(Bits( frameStart, size, ref bit, _rom[m + 10] ) + Be.U32( _rom, m + 11 )) * 0.001f;
			}

			if ( f.Turn >= 0 )
			{
				int t = f.Turn, shift = Math.Max( 16 - info.AngleBits, 0 );
				p.RotX = Angle( Bits( frameStart, size, ref bit, _rom[t + 2] ) + Be.U16( _rom, t ), shift );
				p.RotY = Angle( Bits( frameStart, size, ref bit, _rom[t + 5] ) + Be.U16( _rom, t + 3 ), shift );
				p.RotZ = Angle( Bits( frameStart, size, ref bit, _rom[t + 8] ) + Be.U16( _rom, t + 6 ), shift );
			}
			else if ( (f.Flags & FloatTurn) != 0 )
			{
				p.RotX = BitConverter.UInt32BitsToSingle( Bits( frameStart, size, ref bit, 32 ) );
				p.RotY = BitConverter.UInt32BitsToSingle( Bits( frameStart, size, ref bit, 32 ) );
				p.RotZ = BitConverter.UInt32BitsToSingle( Bits( frameStart, size, ref bit, 32 ) );
			}

			if ( (f.Flags & Camera) != 0 )
			{
				int field = f.Next - 5;
				p.Camera = (int)(Bits( frameStart, size, ref bit, _rom[field] ) + Be.U32( _rom, field + 1 )) * 0.001f;
			}
			if ( (f.Flags & FloatScale) != 0 ) bit += 96;
		}

		return pose;
	}

	static float Angle( uint value, int shift ) => (ushort)(value << shift) * (MathF.PI * 2 / 65536f);
}

/// <summary>Turns one frame of an animation into where every joint of a model is.</summary>
public static class PdPosing
{
	/// <summary>
	/// For each joint, twelve numbers in model space: where the joint's X, Y and Z axes point, then
	/// where the joint is. A joint turns about X, then Y, then Z, relative to its parent. A root part
	/// keeps its height but not its travel across the floor, so the body animates on the spot.
	/// Joints the animation has no part for stay rigid on their parent.
	///
	/// Reference for the rules: modelUpdatePositionNodeMtx in src/lib/model.c, fgsfdsfgs/perfect_dark.
	/// </summary>
	public static float[][] Pose( PdModel model, PdPartPose[] parts ) => Pose( model, parts, 1 );

	/// <summary>
	/// As above, with every move the animation makes scaled by the body's animation scale, as
	/// modelUpdatePositionNodeMtx does with the model's animscale (body.c sets it from the body table).
	/// </summary>
	public static float[][] Pose( PdModel model, PdPartPose[] parts, float animScale )
	{
		var world = new float[model.Joints.Count][];
		for ( int i = 0; i < world.Length; i++ )
		{
			var joint = model.Joints[i];
			var local = new float[12] { 1, 0, 0, 0, 1, 0, 0, 0, 1, joint.X, joint.Y, joint.Z };

			if ( joint.Part >= 0 && joint.Part < parts.Length )
			{
				var p = parts[joint.Part];
				Turn( local, p.RotX, p.RotY, p.RotZ );

				if ( p.Root )
				{
					local[9] = 0;
					local[10] = p.Y * animScale;
					local[11] = 0;
				}
				else if ( p.X != 0 || p.Y != 0 || p.Z != 0 )
				{
					local[9] = p.X * animScale;
					local[10] = p.Y * animScale;
					local[11] = p.Z * animScale;
					if ( joint.Parent >= 0 )
					{
						local[9] += joint.X;
						local[10] += joint.Y;
						local[11] += joint.Z;
					}
				}
			}

			// Joints are stored parent first, so the parent is already placed.
			world[i] = joint.Parent >= 0 && joint.Parent < i ? Combine( world[joint.Parent], local ) : local;
		}

		return world;
	}

	/// <summary>The axes of a turn about X, then Y, then Z.</summary>
	public static void Turn( float[] m, float x, float y, float z )
	{
		float cx = MathF.Cos( x ), sx = MathF.Sin( x ), cy = MathF.Cos( y ), sy = MathF.Sin( y ), cz = MathF.Cos( z ), sz = MathF.Sin( z );
		m[0] = cy * cz; m[1] = cy * sz; m[2] = -sy;
		m[3] = sx * sy * cz - cx * sz; m[4] = sx * sy * sz + cx * cz; m[5] = sx * cy;
		m[6] = cx * sy * cz + sx * sz; m[7] = cx * sy * sz - sx * cz; m[8] = cx * cy;
	}

	/// <summary>A child's axes and position, given its parent's and its own relative to the parent.</summary>
	static float[] Combine( float[] parent, float[] child )
	{
		var m = new float[12];
		for ( int axis = 0; axis < 4; axis++ )
			for ( int k = 0; k < 3; k++ )
				m[axis * 3 + k] = parent[k] * child[axis * 3] + parent[3 + k] * child[axis * 3 + 1] + parent[6 + k] * child[axis * 3 + 2] + (axis == 3 ? parent[9 + k] : 0);
		return m;
	}

	/// <summary>Where a point bound to a joint ends up once the joint is posed.</summary>
	public static (float X, float Y, float Z) Move( float[] pose, PdJoint bind, float x, float y, float z )
	{
		float dx = x - bind.WorldX, dy = y - bind.WorldY, dz = z - bind.WorldZ;
		return (pose[0] * dx + pose[3] * dy + pose[6] * dz + pose[9],
			pose[1] * dx + pose[4] * dy + pose[7] * dz + pose[10],
			pose[2] * dx + pose[5] * dy + pose[8] * dz + pose[11]);
	}

	/// <summary>
	/// Moves every point of the model to where a pose puts it. A point shared with its joint's
	/// parent goes half way between where each would take it.
	/// </summary>
	public static void Apply( PdModel model, float[][] pose )
	{
		foreach ( var mesh in model.Meshes )
		{
			for ( int i = 0; i < mesh.Vertices.Count; i++ )
			{
				var v = mesh.Vertices[i];
				if ( v.Joint < 0 || v.Joint >= pose.Length ) continue;

				var joint = model.Joints[v.Joint];
				var (x, y, z) = Move( pose[v.Joint], joint, v.X, v.Y, v.Z );
				if ( v.HalfParent && joint.Parent >= 0 )
				{
					var (px, py, pz) = Move( pose[joint.Parent], model.Joints[joint.Parent], v.X, v.Y, v.Z );
					(x, y, z) = ((x + px) * 0.5f, (y + py) * 0.5f, (z + pz) * 0.5f);
				}

				(v.X, v.Y, v.Z) = (x, y, z);
				mesh.Vertices[i] = v;
			}
		}
	}
}
