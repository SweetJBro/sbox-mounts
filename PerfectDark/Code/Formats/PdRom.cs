using System;
using System.Collections.Generic;
using System.Text;

namespace PerfectDark.Formats;

public sealed class PdRomException : Exception
{
	public PdRomException( string message ) : base( message ) { }
}

/// <summary>
/// Where things sit in the US final ROM (game id NPDE, revision 1). Other versions keep the same
/// structures at different offsets, so supporting one means adding its numbers here.
/// Reference: port/src/romdata.c in fgsfdsfgs/perfect_dark.
/// </summary>
public static class PdRomLayout
{
	public const int RomSize = 33554432;
	public const string GameId = "NPDE";
	public const int Revision = 1;

	/// <summary>The compressed data segment, which holds the file offset table.</summary>
	public const int DataSegmentOffset = 0x39850;

	/// <summary>The file offset table, inside the inflated data segment.</summary>
	public const int FileTableOffset = 0x28080;

	/// <summary>Inside the data segment: the list of prop models and their sizes.</summary>
	public const int ModelTableOffset = 0x2108C;

	/// <summary>Air Base escalator position tables, g_EscaStepKeyframesX and Z.</summary>
	public const int EscalatorXOffset = 0xfbf8, EscalatorZOffset = 0xfc68;

	/// <summary>Where the data segment sits in the console's memory: what its pointers count from.</summary>
	public const uint DataAddress = 0x80059fe0;

	/// <summary>In the data segment: the length of each script command, and the list of scripts every level shares.</summary>
	public const int ScriptLengthsOffset = 0xec34, SharedScriptsOffset = 0x20c78;

	/// <summary>In the data segment: the sky and fog of levels with fog (g_FogEnvironments), and of those without.</summary>
	public const int FogEnvironmentsOffset = 0x27184, NoFogEnvironmentsOffset = 0x273ec;

	/// <summary>In the data segment: what guards say (four voices of 41 kinds of remark), and each level's three songs.</summary>
	public const int GuardLinesOffset = 0xf018, StageMusicOffset = 0x2a520;

	/// <summary>In the data segment: the file of each bank of text, as two-byte file numbers. Bank 0 is unused.</summary>
	public const int TextBanksOffset = 0x2a144;

	/// <summary>Where the table that turns a sound's name into its number sits in the data segment.</summary>
	public const int SoundMapOffset = 0x3e04;
	public const int AudioConfigOffset = 0x44f8, AudioConfigCount = 64;

	public const int AnimationsOffset = 0x1a15c0;

	/// <summary>The animation table is the last 0x38A0 bytes of the animations segment.</summary>
	public const int AnimationTableOffset = 0x7d0a40 - 0x38a0;
	public const int FontsOffset = 0x7f7860;

	/// <summary>The six fonts sit one after another; each runs to the start of the next.</summary>
	public static readonly (string Name, int Offset)[] Fonts =
	{
		("tahoma", 0x7f7860), ("numeric", 0x7f8b20), ("handelgothic_sm", 0x7f9d30),
		("handelgothic_xs", 0x7fbfb0), ("handelgothic_md", 0x7fdd80), ("handelgothic_lg", 0x8008e0),
	};

	public const int FontsEnd = 0x80a250;
	/// <summary>The rate the game mixes sound at.</summary>
	public const int OutputRate = 22020;

	public const int SfxCtlOffset = 0x80a250;
	public const int SfxCtlSize = 0x2fb80;
	public const int SfxTblOffset = 0x839dd0;
	public const int SfxTblSize = 0x4c2160;
	/// <summary>The rate the music's instrument bank says its samples are at.</summary>
	public const int MusicBankRate = 22050;

	public const int SeqCtlOffset = 0xcfbf30;
	public const int SeqCtlSize = 0xa060;
	public const int SeqTblOffset = 0xd05f90;
	public const int SeqTblSize = 0x17c070;
	public const int SequencesOffset = 0xe82000;
	public const int SequencesSize = 0x563a0;
	public const int TextureDataOffset = 0x1d65f40;
	public const int TextureListOffset = 0x1ff7ca0;
	public const int TextureListEnd = 0x1ffea20;
}

/// <summary>The ROM image and its numbered, named files.</summary>
public sealed class PdRom
{
	readonly int[] _offsets;
	readonly string[] _names;
	Dictionary<string, int> _byName;

	public byte[] Bytes { get; }
	public string GameId { get; }
	public int Revision { get; }
	public byte[] DataSegment { get; }

	/// <summary>One more than the highest file number. File 0 does not exist.</summary>
	public int FileCount => _names.Length;

	PdRom( byte[] rom )
	{
		Bytes = rom;
		GameId = Encoding.ASCII.GetString( rom, 0x3B, 4 );
		Revision = rom[0x3F];

		if ( !Rzip.Is1173( rom, PdRomLayout.DataSegmentOffset ) )
			throw new PdRomException( "This ROM's data segment is not where it should be. The dump may be damaged." );

		try
		{
			DataSegment = Rzip.Inflate( rom, PdRomLayout.DataSegmentOffset, out _ );
		}
		catch ( System.IO.InvalidDataException e )
		{
			throw new PdRomException( $"This ROM's data segment could not be unpacked ({e.Message}). The dump may be damaged." );
		}

		// Offsets run from index 1 until a zero. The last one is the name table rather than a file.
		var offsets = new List<int> { 0 };
		for ( int o = PdRomLayout.FileTableOffset + 4; o + 4 <= DataSegment.Length; o += 4 )
		{
			uint value = Be.U32( DataSegment, o );
			if ( value == 0 ) break;
			if ( value >= rom.Length ) throw new PdRomException( "This ROM's file table points outside the ROM. The dump may be damaged." );
			offsets.Add( (int)value );
		}

		if ( offsets.Count < 2 ) throw new PdRomException( "This ROM's file table is empty. The dump may be damaged." );

		_offsets = offsets.ToArray();
		int count = _offsets.Length - 1;
		int nameTable = _offsets[count];
		_names = new string[count];

		for ( int i = 1; i < count; i++ )
		{
			int entry = nameTable + i * 4;
			if ( entry + 4 > rom.Length ) break;
			long at = nameTable + (long)Be.U32( rom, entry );
			if ( at <= nameTable || at >= rom.Length ) continue;

			int end = (int)at;
			while ( end < rom.Length && rom[end] != 0 && end - at < 64 ) end++;
			_names[i] = Encoding.ASCII.GetString( rom, (int)at, end - (int)at );
		}
	}

	/// <summary>Check a ROM image and read its tables. Throws <see cref="PdRomException"/> with a message fit to show.</summary>
	public static PdRom Open( byte[] rom )
	{
		if ( rom is null || rom.Length < 0x40 )
			throw new PdRomException( "The Perfect Dark ROM is empty or unreadable." );

		// A .v64 or .n64 dump has the same bytes in a different order.
		uint magic = Be.U32( rom, 0 );
		if ( magic == 0x37804012 || magic == 0x40123780 )
			throw new PdRomException( "The Perfect Dark ROM is in the wrong byte order. It needs to be a big-endian .z64 dump." );

		if ( rom.Length != PdRomLayout.RomSize )
			throw new PdRomException( $"The Perfect Dark ROM is the wrong size ({rom.Length} bytes, expected {PdRomLayout.RomSize})." );

		string id = Encoding.ASCII.GetString( rom, 0x3B, 4 );
		if ( id != PdRomLayout.GameId )
			throw new PdRomException( $"This ROM is '{id}'. Only the US final version ({PdRomLayout.GameId}) is supported." );

		if ( rom[0x3F] != PdRomLayout.Revision )
			throw new PdRomException( $"This ROM is revision {rom[0x3F]}. Only revision {PdRomLayout.Revision} of the US version is supported." );

		return new PdRom( rom );
	}

	void Check( int i )
	{
		if ( i < 1 || i >= FileCount ) throw new ArgumentOutOfRangeException( nameof( i ), $"No file {i}" );
	}

	public string FileName( int i )
	{
		Check( i );
		return _names[i] ?? $"file{i:x4}";
	}

	/// <summary>The file number with this name, or -1.</summary>
	public int FindFile( string name )
	{
		if ( _byName is null )
		{
			var map = new Dictionary<string, int>();
			for ( int i = 1; i < FileCount; i++ )
				if ( _names[i] is { } n ) map.TryAdd( n, i );
			_byName = map;
		}

		return name is not null && _byName.TryGetValue( name, out int index ) ? index : -1;
	}

	/// <summary>The file's bytes as stored in the ROM.</summary>
	public ArraySegment<byte> RawFile( int i )
	{
		Check( i );
		return new ArraySegment<byte>( Bytes, _offsets[i], Math.Max( 0, _offsets[i + 1] - _offsets[i] ) );
	}

	public bool FileIsCompressed( int i )
	{
		var raw = RawFile( i );
		return raw.Count >= Rzip.HeaderSize && Rzip.Is1173( Bytes, raw.Offset );
	}

	/// <summary>The file's contents, unpacked if it is stored compressed.</summary>
	public byte[] ReadFile( int i )
	{
		var raw = RawFile( i );
		if ( FileIsCompressed( i ) ) return Rzip.Inflate( Bytes, raw.Offset, out _ );

		var copy = new byte[raw.Count];
		Array.Copy( Bytes, raw.Offset, copy, 0, raw.Count );
		return copy;
	}
}
