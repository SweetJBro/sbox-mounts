using System;
using System.Collections.Generic;

namespace PerfectDark.Formats;

/// <summary>
/// Which of a level's songs should be playing, as the game's scripts drive it. There are two
/// layers: the main one (the level's theme, a cutscene's track, or the danger theme) and one
/// underneath (a background track a script puts on for a while).
///
/// Rules from the reference (musicEndCutscene, musicPlayDefaultTracks, musicPlayTrackIsolated,
/// musicStartTemporaryAmbient, musicSetXReason in src/game/music.c, and lv.c, fgsfdsfgs/perfect_dark):
/// nothing plays until a script starts it; ending a cutscene track or asking for the default
/// tracks restarts the theme; the danger theme replaces the main layer while any script still
/// wants it, at least for the shortest time asked and at most the longest.
///
/// Room flags select the stage background track. A temporary ambient song takes
/// precedence and can play even outside the rooms marked for the stage track.
/// </summary>
public sealed class PdMusicState
{
	readonly int _theme, _background, _danger;
	int _main = -1;
	readonly Dictionary<int, (float Least, float Most, bool Held)> _reasons = new();

	public PdMusicState( int theme, int background, int danger ) => (_theme, _background, _danger) = (theme, background, danger);

	/// <summary>The song for the main layer and the one under it; -1 for none.</summary>
	public int Main => _reasons.Count > 0 && _danger >= 0 && _main == _theme ? _danger : _main;
	int _temporary = -1;
	bool _stageMusic;
	public bool AmbientRoom { get; set; }
	public int Under => _temporary >= 0 ? _temporary : _stageMusic && AmbientRoom ? _background : -1;

	public void Defaults() { _main = _theme; _stageMusic = true; _temporary = -1; }
	public void Cutscene( int track ) { _main = track; _stageMusic = false; }
	public void EndCutscene() => Defaults();
	public void Continuous( int track ) => _main = track;
	public void Isolated( int track ) { _reasons.Clear(); _temporary = -1; _main = track; _stageMusic = false; }
	public void TemporaryUnder( int track ) => _temporary = track;
	public void EndUnder() => _temporary = -1;

	public void SetDanger( int reason, float minSeconds, float maxSeconds )
	{
		if ( _reasons.ContainsKey( reason ) ) return;
		_reasons[reason] = (Math.Max( minSeconds, 0 ), maxSeconds > 0 ? maxSeconds : float.MaxValue, true);
	}

	public void UnsetDanger( int reason )
	{
		if ( reason < 0 ) { _reasons.Clear(); return; }
		if ( _reasons.TryGetValue( reason, out var r ) ) _reasons[reason] = (r.Least, r.Most, false);
	}

	/// <summary>Time passes: a reason ends once let go and past its shortest time, or past its longest.</summary>
	public void Tick( float seconds )
	{
		foreach ( int reason in new List<int>( _reasons.Keys ) )
		{
			var (least, most, held) = _reasons[reason];
			(least, most) = (least - seconds, most - seconds);
			if ( most <= 0 || (!held && least <= 0) ) _reasons.Remove( reason );
			else _reasons[reason] = (least, most, held);
		}
	}
}
