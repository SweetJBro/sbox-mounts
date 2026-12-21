using System;

namespace PerfectDark.Formats;

/// <summary>The screen programs and quad locations in setup and model files.</summary>
public static class PdDisplay
{
	public static int[] Programs( byte[] data, int start, int type )
	{
		int count = type == 10 ? 1 : type == 11 ? 4 : 0;
		int offset = start + (type == 10 ? 0xd3 : 0x22c);
		if ( data is null || count == 0 || start < 0 || offset < 0 || offset > data.Length - count ) return null;
		var programs = new int[count];
		for ( int i = 0; i < count; i++ ) programs[i] = data[offset + i];
		return programs;
	}

	/// <summary>A TV replaces the first four vertices of its numbered display list.</summary>
	public static (int X, int Y, int Z)[] Quad( byte[] model, int slot )
	{
		if ( model is null || model.Length < 16 || slot is < 0 or > 3 ) return null;
		int Pointer( int offset ) => (int)(Be.U32( model, offset ) & 0xffffff);
		int parts = Pointer( 8 ), count = Be.S16( model, 12 );
		if ( parts == 0 || count <= 0 || parts + count * 6 > model.Length ) return null;
		for ( int i = 0; i < count; i++ )
		{
			if ( Be.S16( model, parts + count * 4 + i * 2 ) != slot ) continue;
			int node = Pointer( parts + i * 4 );
			if ( node == 0 || node + 8 > model.Length || (Be.U16( model, node ) & 255) != 0x18 ) return null;
			int list = Pointer( node + 4 );
			if ( list == 0 || list + 18 > model.Length || Be.S16( model, list + 16 ) < 4 ) return null;
			int start = Pointer( list + 12 );
			if ( start == 0 || start + 48 > model.Length ) return null;
			var v = new (int, int, int)[4];
			for ( int corner = 0; corner < 4; corner++, start += 12 )
				v[corner] = (Be.S16( model, start ), Be.S16( model, start + 2 ), Be.S16( model, start + 4 ));
			return v;
		}
		return null;
	}

	public static int Face( int request, int previous, int frame, Func<int> random )
		=> request switch { >= 0 and <= 5 => request, 7 when frame % 4 == 2 => random(), 8 => random(), _ => previous };

	public static int Colour( int program, int ticks )
	{
		if ( program is 15 or 16 )
		{
			int phase = ticks % 70;
			float t = phase <= 60 ? phase / 60f : (70 - phase) / 10f;
			int r = program == 15 ? (int)(50 + 170 * t) : 50;
			int g = program == 15 ? (int)(50 - 10 * t) : (int)(50 + 150 * t);
			return (r << 16) | (g << 8) | (int)(50 - 10 * t);
		}
		return program switch
		{
			1 or 2 => 0x202020, 4 => 0x280000, 5 => 0x003c00, 6 => 0x404000, 7 => 0x004040,
			17 => 0x323232, 18 => 0xdc2828, 19 => 0x32c832, 20 => 0, >= 22 and <= 29 => 0xffffff,
			_ => 0x008000
		};
	}

	public static int Texture( int program ) => program switch
	{
		1 or 2 => 0xc4e, 6 or 7 or 8 or >= 30 and <= 35 => 0x12,
		>= 15 and <= 19 => 0xc61, 20 => 0xf, 21 => 0xc62,
		22 => 0xc63, >= 23 and <= 29 => 0xc78 + program - 23,
		_ => 0x11
	};
}
