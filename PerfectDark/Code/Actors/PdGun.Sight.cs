using PerfectDark.Formats;
using Style = PerfectDark.Formats.PdReticle.Style;

namespace PerfectDark;

public sealed partial class PdGun
{
	[ConVar( "perfectdark.sight", ConVarFlags.Saved, Help = "Perfect Dark sights: 0 off, 1 open target and hold Walk for the weapon sight, 2 always show the weapon sight." )]
	public static int Sight { get; set; } = 1;

	PdGuard _tracked;
	float _acquired;
	Texture _classic;

	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		var director = PdDirector.Of( Scene );
		if ( Sight <= 0 || MeleeRange > 0 || director is { HideSight: true } or { Passive: true } ) return;
		using var scope = painter.Scope();
		var bounds = painter.Bounds;
		bool aiming = Sight >= 2 || Input.Down( "Walk" );
		var target = aiming ? OnSomeone() : null;
		if ( _tracked != target )
		{
			_tracked = target;
			_acquired = Time.Now;
		}
		bool acquired = target.IsValid();
		bool ally = acquired && director?.FriendOfPlayer( target ) == true;
		var sight = PdReticle.For( GameNumber, aiming, acquired, bounds.Width, bounds.Height );
		var green = new Color( 0, 1, 0, 40f / 255 );
		var mark = !acquired ? green : ally ? new Color( 0, 0, 1, 96f / 255 ) : new Color( 1, 0, 0, 96f / 255 );
		float u = sight.Unit;
		painter.BlendMode = BlendMode.Normal;
		painter.Stroke = Stroke.None;

		// The engine supplies the projected shot position, including in third person.
		// Centre every mark on that position rather than the gun model or window.
		void Bar( Painter painter, Vector2 a, Vector2 b, Color ink )
		{
			painter.Fill = ink;
			painter.Rect( new Rect( System.Math.Min( a.x, b.x ) - u / 2, System.Math.Min( a.y, b.y ) - u / 2,
				System.Math.Abs( b.x - a.x ) + u, System.Math.Abs( b.y - a.y ) + u ) );
		}

		if ( sight.Shape == Style.Classic )
		{
			// The GE crosshair is a single point-sampled image, texture 000b
			// in the cartridge's g_TcGeCrosshairConfigs.
			_classic ??= Texture.Load( "mount://perfectdark/textures/000b.vtex" );
			if ( _classic is not null && !_classic.IsError )
			{
				painter.Fill = Fill.Image( _classic, Color.White.WithAlpha( 127f / 255 ), filter: Sandbox.Rendering.FilterMode.Point );
				float size = sight.ClassicSize;
				painter.Rect( new Rect( center.x - size / 2, center.y - size / 2, size, size ) );
				return;
			}
			// The standard idle mark still gives a point of aim if a ROM is incomplete.
			sight = PdReticle.For( GameNumber, false, false, bounds.Width, bounds.Height );
		}

		for ( int i = 0; i < 4; i++ )
		{
			var d = i switch { 0 => new Vector2( 1, 0 ), 1 => new Vector2( 0, 1 ), 2 => new Vector2( -1, 0 ), _ => new Vector2( 0, -1 ) };
			var across = new Vector2( -d.y, d.x );
			float range = i switch
			{
				0 => bounds.Right - center.x, 1 => bounds.Bottom - center.y,
				2 => center.x - bounds.Left, _ => center.y - bounds.Top
			};
			range -= (i % 2 == 0 ? 48 : 10) * u;

			if ( sight.Shape == Style.Maian )
			{
				float r = sight.MaianRadius;
				var edge = center + d * r;
				float half = i % 2 == 0 ? bounds.Width * 0.5f - 48 * u : bounds.Height * 0.5f - 10 * u;
				var point = bounds.Center + d * half;
				painter.Fill = Fill.LinearGradient( point, edge, green.WithAlpha( 15f / 255 ),
					acquired ? mark : green.WithAlpha( 68f / 255 ) );
				painter.Triangle( edge - across * r, edge + across * r, point );
				Bar( painter, edge - across * r, edge + across * r, green );
				continue;
			}
			if ( sight.Shape == Style.Skedar )
			{
				static void Triangle( Painter painter, Vector2 point, Vector2 outward, float unit, Color colour )
				{
					var basePoint = point + outward * (7 * unit);
					var wing = new Vector2( -outward.y, outward.x ) * (5 * unit);
					painter.Fill = Fill.LinearGradient( point, basePoint, colour, colour.WithAlpha( 8f / 255 ) );
					painter.Triangle( point, basePoint + wing, basePoint - wing );
				}

				var idle = new Color( 1f / 3, 1, 1f / 3, 100f / 255 );
				var locking = new Color( 1, 1f / 3, 1f / 3, 100f / 255 );
				var locked = new Color( 1, 0, 0, 178f / 255 );
				float time = acquired ? Time.Now - _acquired : 0;
				float quarter = (i % 2 == 0 ? bounds.Width : bounds.Height) / 4;
				float along = Vector2.Dot( center - bounds.Center, d );
				float acrossOffset = Vector2.Dot( center - bounds.Center, across );
				float limit = (i % 2 == 0 ? bounds.Height : bounds.Width) / 4;
				float pad = System.Math.Clamp( acrossOffset, -limit, limit );
				var tip = center + d * sight.Wedge( quarter - along, time );
				bool offEdge = !acquired && pad != acrossOffset;
				if ( offEdge ) tip += across * (pad - acrossOffset);
				var outward = offEdge ? across * -System.Math.Sign( acrossOffset ) : d;
				Triangle( painter, tip, outward, u, !acquired && !offEdge ? idle : time < PdReticle.LockSeconds ? locking : locked );
				// During acquisition four stationary tips remain at the target
				// until the moving set meets them.
				if ( !acquired || time < PdReticle.LockSeconds )
					Triangle( painter, center + d * (2 * u), d, u, acquired ? locking : idle );
				continue;
			}
			if ( sight.Box > 0 )
			{
				float r = sight.Box;
				var mid = center + d * r;
				if ( range > r ) Bar( painter, mid - d * (2 * u), center + d * range, green );
				Bar( painter, mid - across * r, mid + across * r, mark );
				for ( int sign = -1; sign <= 1; sign += 2 )
					Bar( painter, mid + across * (sight.CornerGap * sign), mid + across * (r * sign), mark );
				if ( sight.Shape == Style.Scope )
				{
					var corner = bounds.Center + new Vector2( (i == 0 || i == 3 ? 1 : -1) * (bounds.Width / 2 - 48 * u),
						(i < 2 ? 1 : -1) * (bounds.Height / 2 - 10 * u) );
					Bar( painter, corner, corner + new Vector2( (i == 0 || i == 3 ? -20 : 20) * u, 0 ), green );
					Bar( painter, corner, corner + new Vector2( 0, (i < 2 ? -38 : 38) * u ), green );
				}
			}
			if ( !sight.Ticks ) continue;
			// A faint outer run and brighter inner run, with a clear centre pixel.
			Bar( painter, center + d * sight.Gap, center + d * sight.Arm, green );
			Bar( painter, center + d * sight.Gap, center + d * (4 * u), green );
		}
	}
}
