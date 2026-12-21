using System;
using System.IO;

namespace PerfectDark.Formats;

/// <summary>
/// The title meshes store pairs of display lists with corresponding source
/// vertices. Their triangle order can differ. Decode the second pose on the
/// first pose's topology before interpolating positions and lighting normals.
/// </summary>
public sealed class PdTitleModel
{
	public PdModel Start { get; }
	public PdModel End { get; }

	public PdTitleModel( PdModel start, PdModel end = null )
	{
		Start = start;
		End = end ?? start;
	}

	public static PdTitleModel Load( PdRom rom, string name )
	{
		int file = rom.FindFile( name );
		if ( file < 0 ) return null;
		byte[] data = rom.ReadFile( file );
		bool pairs = name is not ("PrarelogoZ" or "PnintendologoZ");
		var model = PdModelReader.Read( data, _ => (32, 32), pairs );
		if ( !pairs ) return new PdTitleModel( model );

		var reader = new PdModelReader.Reader { D = data };
		int count = Be.S16( data, 12 );
		if ( count < 2 || count > 4096 ) return new PdTitleModel( model );
		int list = reader.Offset( Be.U32( data, 8 ), count * 6 );
		var parts = new int[10];
		for ( int i = 0; i < count; i++ )
		{
			int part = Be.S16( data, list + count * 4 + i * 2 );
			if ( part is < 2 or > 9 ) continue;
			int node = reader.Offset( Be.U32( data, list + i * 4 ), 8 );
			if ( (Be.U16( data, node ) & 255) == 0x18 ) parts[part] = reader.Offset( Be.U32( data, node + 4 ), 24 );
		}

		var target = data.AsSpan().ToArray();
		for ( int part = 2; part < parts.Length; part++ )
		{
			int from = parts[part], to = parts[part ^ 1];
			if ( from == 0 || to == 0 ) continue;
			int positions = Be.U16( data, from + 16 ), colours = Be.U16( data, from + 22 );
			if ( positions != Be.U16( data, to + 16 ) || colours != Be.U16( data, to + 22 ) )
				throw new InvalidDataException( "Title poses have mismatched vertex counts" );
			int vertexBytes = positions * 12;
			int a = reader.Offset( Be.U32( data, from + 12 ), vertexBytes );
			int b = reader.Offset( Be.U32( data, to + 12 ), vertexBytes );
			for ( int offset = 0; offset < vertexBytes; offset += 12 )
				data.AsSpan( b + offset, 6 ).CopyTo( target.AsSpan( a + offset ) );
			a = (a + vertexBytes + 7) & ~7;
			b = (b + vertexBytes + 7) & ~7;
			if ( Math.Max( a, b ) > data.Length - colours * 4 )
				throw new InvalidDataException( "Title normals outside the model" );
			data.AsSpan( b, colours * 4 ).CopyTo( target.AsSpan( a ) );
		}
		return new PdTitleModel( model, PdModelReader.Read( target, _ => (32, 32), pairs ) );
	}
}
