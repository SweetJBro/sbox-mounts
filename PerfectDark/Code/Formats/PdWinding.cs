using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>Triangle winding: which way round a triangle's corners go decides which side of it shows.</summary>
public static class PdWinding
{
	/// <summary>The same triangles wound the other way, so they show from behind instead.</summary>
	public static List<int> Reversed( IReadOnlyList<int> indices )
	{
		var turned = new List<int>( indices.Count );
		for ( int i = 0; i + 2 < indices.Count; i += 3 ) { turned.Add( indices[i] ); turned.Add( indices[i + 2] ); turned.Add( indices[i + 1] ); }
		return turned;
	}
}
