using System.Runtime.InteropServices;
using PerfectDark.Formats;

namespace PerfectDark;

[StructLayout( LayoutKind.Sequential )]
internal struct PdModelVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord] public Vector2 TexCoord;
	[VertexLayout.Color] public Color32 Color;
	[VertexLayout.BlendIndices] public Color32 BlendIndices;
	[VertexLayout.BlendWeight] public Color32 BlendWeights;
}

/// <summary>Turns decoded geometry into s&box meshes.</summary>
internal static class ModelBuilding
{
	/// <summary>The game works in centimetres, s&box in inches.</summary>
	public const float Inches = 1f / 2.54f;

	/// <summary>
	/// The game has Y up and Z towards the viewer; s&box has Z up and X forward. This is a turn, not a
	/// flip, so triangles keep facing the way they did.
	/// </summary>
	public static Vector3 Point( float x, float y, float z, float scale ) => new( z * scale, x * scale, y * scale );

	public static string JointName( int index ) => $"joint{index:00}";

	/// <summary>How far a decal is lifted off the surface under it, in inches: enough not to flicker, too little to see.</summary>
	const float DecalLift = 0.15f;

	/// <summary>What the name of a material belonging to a numbered, switchable part contains.</summary>
	public static string PartMaterial( int part ) => $"part{part:x2}_";

	/// <summary>Meshes for a model's parts, with each vertex tied to its joint.</summary>
	public static List<Mesh> Meshes( GameMount host, string path, PdModel model, float scale, bool includeOptional, List<Vector3> allPoints = null, HashSet<int> hidden = null, HashSet<int> separate = null, bool level = false, bool inside = false, List<int> allIndices = null, List<int> groups = null )
	{
		// With a list of parts to hide, everything else shows; without one, switchable parts go by the flag.
		var parts = model.Meshes.Where( m => m.Indices.Count > 0
			&& (hidden is null ? includeOptional || !m.Optional : !m.Toggles.Any( hidden.Contains )) ).ToList();
		var normals = PdGeometry.Normals( parts );
		var meshes = new List<Mesh>();

		for ( int m = 0; m < parts.Count; m++ )
		{
			var part = parts[m];
			bool mirrorS = (part.ModeS & 1) != 0, mirrorT = (part.ModeT & 1) != 0;

			// How it draws. A level's surfaces go by the render mode their display list sets; a model's
			// render mode is set by the game per node, so its first list cuts out by texture alpha and
			// its second blends.
			var draw = part.Translucent || part.Surface is PdSurface.Blend or PdSurface.BlendDecal ? MaterialCache.Draw.Blend
				: level ? (part.Surface == PdSurface.CutOut ? MaterialCache.Draw.CutOut : MaterialCache.Draw.Solid)
				: MaterialCache.Draw.CutOut;

			// A part that is switched on and off while the model is shown gets materials of its own,
			// named for the part, so that it alone can be swapped for one that draws nothing.
			int switched = -1;
			if ( separate is not null )
				foreach ( int toggle in part.Toggles )
					if ( separate.Contains( toggle ) ) switched = toggle;

			Material material;
			if ( switched >= 0 )
				material = host.Materials.Create( $"{path}/{PartMaterial( switched )}{m}", part.Embedded >= 0 ? model.Embedded[part.Embedded] : host.Materials.Image( part.Texture ), mirrorS, mirrorT, draw );
			else if ( part.Embedded >= 0 )
				material = host.Materials.Create( $"{path}/embedded{part.Embedded}_{m}", model.Embedded[part.Embedded], mirrorS, mirrorT, draw );
			else
				material = host.Materials.Numbered( part.Texture, mirrorS, mirrorT, draw );

			var vertices = new PdModelVertex[part.Vertices.Count];
			var points = new Vector3[vertices.Length];
			for ( int i = 0; i < vertices.Length; i++ )
			{
				var v = part.Vertices[i];
				int joint = System.Math.Clamp( v.Joint, 0, 255 );
				int parent = joint < model.Joints.Count ? model.Joints[joint].Parent : -1;
				bool shared = v.HalfParent && parent >= 0;

				points[i] = Point( v.X, v.Y, v.Z, scale );
				vertices[i] = new PdModelVertex
				{
					Position = points[i],
					Normal = Point( normals[m][i * 3], normals[m][i * 3 + 1], normals[m][i * 3 + 2], 1 ),
					Tangent = new Vector4( 1, 0, 0, 1 ),

					// A mirrored texture has been unfolded to twice the size, so its coordinates halve.
					TexCoord = new Vector2( mirrorS ? v.U * 0.5f : v.U, mirrorT ? v.V * 0.5f : v.V ),
					Color = new Color32( v.R, v.G, v.B, v.A ),
					BlendIndices = new Color32( (byte)joint, (byte)(shared ? parent : 0), 0, 0 ),
					BlendWeights = shared ? new Color32( 128, 127, 0, 0 ) : new Color32( 255, 0, 0, 0 ),
				};
			}

			// A decal (poster, sign) is drawn on top of the surface it lies on without writing depth;
			// here it is lifted a hair off that surface instead, along its own facing.
			if ( part.Surface is PdSurface.Decal or PdSurface.BlendDecal )
			{
				for ( int i = 0; i < vertices.Length; i++ )
				{
					vertices[i].Position += vertices[i].Normal * DecalLift;
					points[i] = vertices[i].Position;
				}
			}

			var indices = part.Indices;

			// A flipped door is drawn through its placement scaled by -1 (func0f08c424), which turns it
			// through its own centre and mirrors it, and with front faces culled to make up for the
			// mirror. Here the same: every point and facing turned through the centre, and the
			// triangles wound the other way so their outsides still show.
			if ( inside )
			{
				for ( int i = 0; i < vertices.Length; i++ )
				{
					vertices[i].Position = -vertices[i].Position;
					vertices[i].Normal = -vertices[i].Normal;
					points[i] = vertices[i].Position;
				}
				if ( !part.TwoSided ) indices = PdWinding.Reversed( indices );
			}

			// With back-face culling switched off both faces show: the back is a second copy of the
			// vertices facing the other way, wound the other way round.
			if ( part.TwoSided )
			{
				var both = new PdModelVertex[vertices.Length * 2];
				vertices.CopyTo( both, 0 );
				for ( int i = 0; i < vertices.Length; i++ )
				{
					both[vertices.Length + i] = vertices[i];
					both[vertices.Length + i].Normal = -vertices[i].Normal;
				}
				var backs = new List<int>( indices );
				for ( int i = 0; i + 2 < indices.Count; i += 3 )
				{
					backs.Add( indices[i] + vertices.Length );
					backs.Add( indices[i + 2] + vertices.Length );
					backs.Add( indices[i + 1] + vertices.Length );
				}
				(vertices, indices) = (both, backs);
			}

			var mesh = new Mesh( material );
			mesh.CreateVertexBuffer<PdModelVertex>( vertices.Length, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			mesh.Bounds = BBox.FromPoints( points );
			meshes.Add( mesh );
			groups?.Add( part.Toggle );
			if ( allPoints is not null && allIndices is not null )
				foreach ( int i in part.Indices ) allIndices.Add( allPoints.Count + i );
			allPoints?.AddRange( points );
		}

		return meshes;
	}
}
