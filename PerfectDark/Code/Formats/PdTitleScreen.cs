using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>Draw the cartridge's title models into a reusable 4:3 frame.</summary>
public sealed class PdTitleScreen
{
	public const int Width = 400, Height = 300;
	readonly byte[] _image = new byte[Width * Height * 4];
	readonly float[] _depth = new float[Width * Height];
	readonly Dictionary<string, PdTitleModel> _models = new();
	readonly Func<string, PdTitleModel> _load;
	static readonly PdImage White = new() { Width = 1, Height = 1, Rgba = new byte[] { 255, 255, 255, 255 } };

	public PdTitleScreen( Func<string, PdTitleModel> load ) => _load = load;

	public byte[] Draw( PdTitle title )
	{
		Array.Clear( _image );
		for ( int i = 3; i < _image.Length; i += 4 ) _image[i] = 255;
		Array.Fill( _depth, float.MaxValue );
		int time = title.Frame;
		float t = Math.Clamp( time / 240f, 0, 1 );
		switch ( title.Mode )
		{
			case PdTitle.Rare when time > 0:
				DrawModel( "PrarelogoZ", t * 0.25f + 1, (1 - t) * MathF.PI / 2, 0, 60, Math.Min( 1, 10 * t ), light: (0.5f - t) * MathF.Tau );
				break;
			case PdTitle.Nintendo:
				float tilt = (1 + MathF.Cos( Math.Min( 1, t / 0.4f ) * MathF.PI )) * MathF.PI / 4;
				DrawModel( "PnintendologoZ", t * 0.2f + 1, (1 + MathF.Cos( t * MathF.PI )) * 0.175f, tilt, 60,
					Math.Min( 1, 10 * Math.Min( t, 1 - t ) ), light: (0.5f - t) * MathF.PI * 1.5f );
				break;
			case PdTitle.Main when time >= 3:
				// The initial spin stops on a quarter turn as the model
				// rocks forward and the side faces darken.
				const int slow = PdTitle.MorphStart + 199 + 29;
				const float rate = 0.018846555f;
				float yaw = 4.240475f + (Math.Min( time, slow ) - 2) * rate;
				if ( time > slow )
				{
					float gap = 2 * MathF.Tau - yaw;
					float stop = Math.Clamp( 1 - (time - slow) * rate / (2 * gap), 0, 1 );
					yaw = -gap * stop * stop;
				}
				float pitch = 0.471164f * (1 + MathF.Cos( Math.Clamp( (time - (PdTitle.MorphStart + 199)) / 130f, 0, 1 ) * MathF.PI )) / 2;
				DrawModel( title.Combined ? "PnlogoZ" : "Pnlogo2Z", 0.35f, yaw, pitch, 46, 1, 0, title.Morph, title.Ambient );
				if ( title.Step > 0 )
				{
					Array.Fill( _depth, float.MaxValue );
					float blend = title.Step == 2 ? 1 - title.Progress : title.Progress;
					DrawModel( title.Step == 1 ? "PpdthreeZ" : "PpdtwoZ", (0.9f + time / 4500f) * 0.308f, 0, 0, 46,
						title.Step == 1 ? title.Progress : 1, title.Progress < 0.5f ? 0 : 1, blend,
						light: (title.Light - 1) * MathF.PI, elevation: 0.15f * MathF.PI * title.Light );
				}
				break;
		}
		return _image;
	}

	void DrawModel( string name, float scale, float yaw, float pitch, float fov, float alpha,
		int part = -1, float fraction = 0, float sides = 1, float light = 0, float elevation = 0 )
	{
		if ( !_models.TryGetValue( name, out var model ) ) _models[name] = model = _load( name );
		if ( model is null ) return;
		float tan = MathF.Tan( fov * MathF.PI / 360 );
		float sy = MathF.Sin( yaw ), cy = MathF.Cos( yaw ), sx = MathF.Sin( pitch ), cx = MathF.Cos( pitch );
		float lx = MathF.Sin( light ) * MathF.Cos( elevation ), ly = MathF.Sin( elevation ), lz = MathF.Cos( light ) * MathF.Cos( elevation );
		float morph = part == 1 ? 1 - fraction : fraction;
		Span<float> points = stackalloc float[18];
		for ( int i = 0; i < model.Start.Meshes.Count; i++ )
		{
			var mesh = model.Start.Meshes[i];
			if ( part >= 0 && mesh.Toggle != part ) continue;
			var target = model.End.Meshes[i];
			var texture = mesh.Embedded >= 0 ? model.Start.Embedded[mesh.Embedded] : White;
			var firstTexture = mesh.FirstTexture >= 0 ? model.Start.Embedded[mesh.FirstTexture] : null;
			for ( int j = 0; j + 2 < mesh.Indices.Count; j += 3 )
			{
				for ( int k = 0; k < 3; k++ )
				{
					int index = mesh.Indices[j + k];
					var a = mesh.Vertices[index];
					var b = target.Vertices[index];
					var p = points.Slice( k * 6, 6 );
					float x = a.X + (b.X - a.X) * morph, y = a.Y + (b.Y - a.Y) * morph, z = a.Z + (b.Z - a.Z) * morph;
					float depth = z * cy - x * sy;
					p[0] = (x * cy + z * sy) * scale;
					p[1] = (y * cx - depth * sx) * scale;
					p[2] = 4000 - (y * sx + depth * cx) * scale;
					float nx = a.NX + (b.NX - a.NX) * morph, ny = a.NY + (b.NY - a.NY) * morph, nz = a.NZ + (b.NZ - a.NZ) * morph;
					float length = Math.Max( 1, MathF.Sqrt( nx * nx + ny * ny + nz * nz ) );
					float rx = (nx * cy + nz * sy) / length, rz = (nz * cy - nx * sy) / length;
					float ry = ny / length * cx - rz * sx;
					rz = ny / length * sx + rz * cx;
					float brightness = Math.Max( 0, lx * rx + ly * ry + lz * rz );
					p[3] = alpha * (0.58f + brightness * 0.68f);
					if ( sides < 1 && a.Z < 1234 ) p[3] *= sides;
					// Environment maps use the rotated normal, unlike printed lettering.
					bool shine = MathF.Abs( a.U - 0.5f - a.NX / 254f ) < 0.001f && MathF.Abs( a.V - 0.5f + a.NY / 254f ) < 0.001f;
					p[4] = shine ? 0.5f + rx / 2 : a.U;
					p[5] = shine ? 0.5f - ry / 2 : a.V;
				}
				if ( points[2] <= 0 || points[8] <= 0 || points[14] <= 0 ) continue;
				PdThumbnail.Fill( _image, _depth, Width, Height, tan * Width / Height, tan,
					points.Slice( 0, 6 ), points.Slice( 6, 6 ), points.Slice( 12, 6 ), texture, firstTexture, morph );
			}
		}
	}
}
