namespace PerfectDark.Formats;

/// <summary>Campaign damage factors, from lv_update_solo_handicaps. Health includes the shield.</summary>
public readonly record struct PdCombatScale( float Received, float Dealt, float Explosion, float Turret )
{
	public static PdCombatScale Campaign( int difficulty, bool coop, float health )
	{
		if ( difficulty == 0 )
		{
			float f = coop ? 1 : 0.5f + 0.5f * System.Math.Clamp( (health - 0.125f) / 0.475f, 0f, 1f );
			return new( 0.5f * f, 2, 0.25f * f, 0.5f * f );
		}
		if ( difficulty == 1 && !coop ) return new( 0.6f, 1, 0.75f, 0.75f );
		if ( difficulty == 2 && coop ) return new( 1.5f, 1, 1.5f, 1.5f );
		return new( 1, 1, 1, 1 );
	}

	/// <summary>Grenades use the final 120 ticks. A negative fuse represents an active explosion.</summary>
	public static bool Danger( int flags, int fuse, float distanceCm )
		=> distanceCm < 40 && (fuse < 0 ? (flags & 2) != 0 : (flags & 1) != 0 && fuse < 120);
}
