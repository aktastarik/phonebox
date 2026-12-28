namespace PhoneBox.Agent;

/// <summary>
/// Some players (Apple Music in a browser) put the whole listening session on one timeline instead of one per track:
/// the position is a clock that keeps counting across tracks, and the length is that position plus a roughly constant
/// amount, so it only ever grows and says nothing about the track. This notices such a timeline (the length rises
/// together with the position while playing) and then reports the position counted from where the current track began
/// (the position when its title changed) and no length at all. A player with a normal timeline is passed through untouched.
/// </summary>
internal sealed class StreamTimeline
{
    // a window is judged once the position has moved this far; the player updates its timeline only every ten seconds or so
    private const long WindowMs = 30_000;
    // a timeline that has not grown for this long while the position moved is a normal one after all
    private const long GiveUpMs = 180_000;
    // at a track change a session's clock goes on from where it was; this much leaves room for an estimated position
    private const long BackMs = 15_000, AheadMs = 30_000;
    // a position this small is the start of a track on any timeline
    private const long NearStartMs = 5_000;
    // a zero-length timeline counts as live once its position advances this far while playing (confirms on the next 1 s poll)
    private const long LiveAdvanceMs = 500;

    private string? _source;
    private (string? Title, string? Artist)? _track;
    private long _base, _refPos, _refDur, _lastPos;
    private long _zeroDurRef = -1;
    private bool _stream, _sawStart, _livePos;

    /// <summary>What to add to a position on the track to get the player's own position (0 for a normal timeline).</summary>
    public long Base => _stream ? _base : 0;

    /// <summary>The player's timeline spans the whole session.</summary>
    public bool IsSession => _stream;

    /// <summary>The track's position is right although the player gives no length: either a session timeline whose start
    /// was seen (not the track that was already playing when the agent first looked), or a zero-length timeline whose
    /// position is advancing while playing.</summary>
    public bool PositionKnown => _stream ? _sawStart : _livePos;

    /// <param name="gap">The player was not looked at for a while, so a new track may have begun long ago.</param>
    public (long PosMs, long DurMs) Apply(string source, (string? Title, string? Artist) track, long posMs, long durMs, bool playing, bool gap = false)
    {
        if (source != _source) { _source = source; _track = null; _stream = false; _livePos = false; _zeroDurRef = -1; }
        if (track != _track)
        {
            // the clock jumped: another page of the same browser took over, with a timeline of its own, and its track may have
            // been playing for a while
            var goesOn = posMs >= _lastPos - BackMs && posMs <= _lastPos + AheadMs;
            _sawStart = _track is not null && !gap && (goesOn || posMs < NearStartMs);
            // (after a gap the session's clock may be far ahead, but it is never behind)
            if (_stream && (posMs < _lastPos - BackMs || (!gap && !goesOn))) _stream = false;
            _track = track;
            _base = posMs;
            _livePos = false;
            _zeroDurRef = !_stream && durMs <= 0 && playing && posMs >= 0 ? posMs : -1;
            if (!_stream) { _refPos = posMs; _refDur = durMs; }
        }
        else if (playing)
        {
            if (_stream || durMs > 0)
            {
                _livePos = false;
                _zeroDurRef = -1;
            }
            else if (posMs <= 0)
            {
                // stuck at 0 while playing: the player is not reporting a live position
                if (_lastPos <= 0) _livePos = false;
                _zeroDurRef = 0;
            }
            else if (gap && !_livePos)
            {
                _zeroDurRef = posMs;
            }
            else if (_zeroDurRef < 0 || posMs < _zeroDurRef)
            {
                _zeroDurRef = posMs;
            }
            else if (posMs - _zeroDurRef >= LiveAdvanceMs)
            {
                _livePos = true;
            }
        }
        else
        {
            // paused: keep a confirmed live position so lyrics stay on the paused line, unless a real length arrived
            if (_stream || durMs > 0) _livePos = false;
            _zeroDurRef = -1;
        }
        _lastPos = posMs;
        return _stream ? (Math.Max(0, posMs - _base), 0) : (posMs, durMs);
    }
}