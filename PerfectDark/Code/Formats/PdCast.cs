using System;

namespace PerfectDark.Formats;

/// <summary>Body and equipment selection for the player seen by a scripted camera.</summary>
public static class PdCast
{
	// Outfit identifiers in the introduction record. A head belongs to a
	// particular outfit and isn't selected from the generic guard head pool.
	public static (string Body, string Head) Costume( int outfit ) => outfit switch
	{
		1 => ("CthekingZ", "CheadelvisZ"),
		2 => ("CtrentZ", "CheadtrentZ"),
		3 => ("Cdark_trenchZ", "Cheaddark_combatZ"),
		4 => ("Cdark_rippedZ", "Cheaddark_frockZ"),
		5 => ("Cdark_frockZ", "Cheaddark_frockZ"),
		6 => ("Cdark_leatherZ", "Cheaddark_combatZ"),
		7 => ("CdarkwetZ", "Cheaddark_combatZ"),
		8 => ("CdarkaqualungZ", "CheaddarkaquaZ"),
		9 => ("CdarksnowZ", "Cheaddark_snowZ"),
		10 => ("CdarklabZ", "Cheaddark_combatZ"),
		11 => ("Cdark_af1Z", "Cheaddark_frockZ"),
		12 => ("CmrblondeZ", "CheadmrblondeZ"),
		13 => ("Celvis1Z", "Cheadmaian_sZ"),
		_ => ("Cdark_combatZ", "Cheaddark_combatZ")
	};

	/// <summary>255 keeps the current gun. With two 255s only a sidearm stays visible.</summary>
	public static int Weapon( int right, int fallback, int held )
	{
		if ( right != 255 ) return right;
		if ( fallback != 255 ) return held > 1 ? held : fallback;
		return held is >= 2 and <= 10 ? held : 0;
	}

	/// <summary>Steer towards a mark in degrees and inches. A zero pace means turn in place.</summary>
	public static (float Speed, float Yaw, float Pitch, bool Done) Walk( float range, float stop, int pace,
		int turn, int look, float yaw, float pitch, float heading, float dt )
	{
		float difference = (heading - yaw) % 360;
		if ( difference > 180 ) difference -= 360;
		if ( difference < -180 ) difference += 360;
		float limit = turn * 2.5f * dt;
		if ( Math.Abs( difference ) > 0.09f * 180 / MathF.PI )
			yaw += Math.Clamp( difference, -limit, limit );
		if ( look > 0 && pitch > -30 ) pitch = Math.Max( -30, pitch - look * MathF.PI / 180 * 60 * dt );
		bool done = pace == 0 ? Math.Abs( difference ) <= 0.2f * 180 / MathF.PI : range <= stop;
		float speed = done ? 0 : pace * 2 * (stop > 0 ? Math.Min( range / (2 * stop), 1 ) : 1);
		return (speed, yaw, pitch, done);
	}

	public static bool TimerVisible( bool shown, bool locked, int flags ) => shown && (!locked || (flags & 4) != 0);

	public static string Clock( float remaining )
	{
		int ticks = Math.Max( 0, (int)MathF.Ceiling( remaining * 100 ) );
		return $"{ticks / 6000:00}:{ticks / 100 % 60:00}.{ticks % 100:00}";
	}

	/// <summary>Fit the text to the viewport using the current font's measured advance.</summary>
	public static string Wrap( string text, float width, Func<string, float> measure )
	{
		var lines = new System.Collections.Generic.List<string>();
		foreach ( var paragraph in text.Split( '\n' ) )
		{
			string line = "";
			foreach ( var token in paragraph.Split( ' ', StringSplitOptions.RemoveEmptyEntries ) )
			{
				string word = token;
				if ( line.Length > 0 )
				{
					string joined = line + " " + word;
					if ( measure( joined ) <= width ) { line = joined; continue; }
					lines.Add( line );
				}
				while ( word.Length > 1 && measure( word ) > width )
				{
					int take = 1;
					while ( take + 1 < word.Length && measure( word[..(take + 1)] ) <= width ) take++;
					lines.Add( word[..take] );
					word = word[take..];
				}
				line = word;
			}
			lines.Add( line );
		}
		return string.Join( "\n", lines );
	}

	public static float Fade( float seconds ) => Math.Clamp( 1 - seconds * (60f / 90), 0, 1 );

	public static (float Tail, float Drop, float Alpha) Spark( float seconds, float lifetime )
	{
		float tail = Math.Max( seconds - 0.035f, 0 );
		return (tail, 190 * seconds * seconds, Math.Clamp( 1 - seconds / lifetime, 0, 1 ));
	}

	public static int Frame( int start, int end, int divisor, int ticks )
		=> Math.Clamp( start + Math.Max( 0, ticks ) / Math.Max( 1, divisor ), start, Math.Max( start, end - 1 ) );
}
