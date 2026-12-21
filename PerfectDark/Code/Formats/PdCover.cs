using System.Collections.Generic;
using System.IO;

namespace PerfectDark.Formats;

/// <summary>The padded cover definitions at the end of the stage pads file.
/// Cover points are independent of the route waypoints.</summary>
public readonly record struct PdCover( float X, float Y, float Z, float LookX, float LookY, float LookZ, int Flags )
{
	public bool Special => (Flags & 0xe0) != 0;
	public bool Omnidirectional => (Flags & 0x10) != 0;

	public static List<PdCover> Read( byte[] file )
	{
		if ( file is null || file.Length < 20 ) throw new InvalidDataException( "Missing pads header" );
		const int stride = 28;
		int count = Be.S32( file, 4 ), at = Be.S32( file, 16 );
		if ( count == 0 ) return new();
		if ( count < 0 || at < 20 || at + (long)count * stride > file.Length )
			throw new InvalidDataException( "Cover definitions exceed pads file" );
		var points = new List<PdCover>( count );
		for ( int i = 0; i < count; i++, at += stride )
			points.Add( new PdCover( Be.F32( file, at ), Be.F32( file, at + 4 ), Be.F32( file, at + 8 ),
				Be.F32( file, at + 12 ), Be.F32( file, at + 16 ), Be.F32( file, at + 20 ), Be.U16( file, at + 24 ) ) );
		return points;
	}

	public const int Retreat = 0x090a;
	public static bool InRange( int flags, bool sameRoom, bool neighbouring )
	{
		bool within = (flags & 0x100) != 0 ? neighbouring : sameRoom || (flags & 0x80) != 0 && neighbouring;
		if ( (flags & 0x40) != 0 ) return !within;
		return (flags & 0x120) == 0 || within;
	}
}
