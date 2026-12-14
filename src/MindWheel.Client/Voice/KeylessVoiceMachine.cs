namespace MindWheel.Client.Voice;

/// <summary>What the keyless conversation asks of the PC and the engine.</summary>
public interface IKeylessEffects
{
    void StartListening();
    void StopListening();
    void Speak(string text, string utteranceId);
    /// <summary>Stops speech at once and drops everything queued.</summary>
    void StopSpeaking();
    void StartBargeInWatch();
    void StopBargeInWatch();
    void Say(string text);
    void Interrupt();
}

public enum KeylessState { Idle, Listening, Sending, Speaking, Paused }

/// <summary>
/// The keyless engine's turn-taking: listen, send what was heard with <c>voice.say</c>, speak each
/// <c>voice.sentence</c> as it arrives in order, and listen again once the last is spoken. Talking over it
/// (barge-in) stops speech at once, sends <c>voice.interrupt</c> and listens. Not thread-safe: call on one thread.
/// </summary>
public sealed class KeylessVoiceMachine(IKeylessEffects fx)
{
    private string? _turn;
    private bool _turnDone;
    private bool _spokeAny;
    private bool _holdUnknownTurns;
    private int _extra;
    private readonly HashSet<string> _interrupted = [];
    private readonly Dictionary<string, int> _nextIndex = [];
    private readonly Dictionary<string, SortedDictionary<int, string>> _buffered = [];
    private readonly List<string> _outstanding = [];
    private readonly Dictionary<string, string> _pendingDone = [];
    private KeylessState _state = KeylessState.Idle;

    public event Action<KeylessState>? StateChanged;

    public KeylessState State
    {
        get => _state;
        private set
        {
            if (_state == value) return;
            _state = value;
            StateChanged?.Invoke(value);
        }
    }

    public string? CurrentTurn => _turn;
    public int QueuedUtterances => _outstanding.Count;

    public void Start()
    {
        ClearTurn();
        Listen();
    }

    public void Heard(string text)
    {
        if (State != KeylessState.Listening) return;
        if (string.IsNullOrWhiteSpace(text))
        {
            fx.StartListening();
            return;
        }
        ClearTurn();
        State = KeylessState.Sending;
        fx.Say(text);
    }

    /// <summary>The <c>voice.say</c> answer named the turn this reply belongs to.</summary>
    public void TurnStarted(string turnId)
    {
        if (State is not (KeylessState.Sending or KeylessState.Speaking)) return;
        if (_interrupted.Contains(turnId)) return;
        _holdUnknownTurns = false;
        var adopted = _turn;
        if (adopted is not null && adopted != turnId)
        {
            _interrupted.Add(adopted);
            fx.StopSpeaking();
            _outstanding.Clear();
            _spokeAny = false;
            if (State == KeylessState.Speaking)
            {
                fx.StopBargeInWatch();
                State = KeylessState.Sending;
            }
        }
        foreach (var other in _buffered.Keys.Where(k => k != turnId).ToList())
        {
            _interrupted.Add(other);
            _buffered.Remove(other);
            _nextIndex.Remove(other);
        }
        foreach (var other in _pendingDone.Keys.Where(k => k != turnId).ToList()) _pendingDone.Remove(other);
        _turn = turnId;
        Drain(turnId);
        if (_pendingDone.Remove(turnId, out var text)) Done(turnId, text);
    }

    public void Sentence(string turnId, int index, string text)
    {
        if (_interrupted.Contains(turnId)) return;
        if (State is not (KeylessState.Sending or KeylessState.Speaking)) return;
        if (_turn is null && !_holdUnknownTurns) _turn = turnId;
        if (!_buffered.TryGetValue(turnId, out var buf)) _buffered[turnId] = buf = new SortedDictionary<int, string>();
        buf[index] = text;
        _nextIndex.TryAdd(turnId, 0);
        if (turnId == _turn) Drain(turnId);
    }

    public void Done(string turnId, string text)
    {
        if (_interrupted.Contains(turnId)) return;
        if (State is not (KeylessState.Sending or KeylessState.Speaking)) return;
        if (_turn is null && !_holdUnknownTurns) _turn = turnId;
        if (turnId != _turn)
        {
            _pendingDone[turnId] = text;
            return;
        }
        if (_buffered.Remove(turnId, out var rest))
            foreach (var (i, t) in rest) SpeakNow($"{turnId}:{i}", t);
        _turnDone = true;
        if (!_spokeAny && !string.IsNullOrWhiteSpace(text)) SpeakNow($"{turnId}:all", text);
        MaybeFinish();
    }

    /// <summary>Says something that isn't part of a reply (an error, the fallback notice), then listens again.</summary>
    public void Announce(string text)
    {
        if (State is KeylessState.Idle or KeylessState.Paused || string.IsNullOrWhiteSpace(text)) return;
        if (State == KeylessState.Listening) fx.StopListening();
        _turnDone = true;
        SpeakNow($"note:{_extra++}", text);
    }

    public void UtteranceDone(string utteranceId)
    {
        if (_outstanding.Remove(utteranceId)) MaybeFinish();
    }

    /// <summary>The user started talking (or pressed stop) while the reply was coming.</summary>
    public void BargeIn()
    {
        if (State is not (KeylessState.Speaking or KeylessState.Sending)) return;
        var wasSpeaking = State == KeylessState.Speaking;
        fx.StopSpeaking();
        _outstanding.Clear();
        foreach (var k in _buffered.Keys) _interrupted.Add(k);
        _buffered.Clear();
        if (_turn is { } t) _interrupted.Add(t); else _holdUnknownTurns = true;
        if (wasSpeaking) fx.StopBargeInWatch();
        fx.Interrupt();
        ClearTurn();
        Listen();
    }

    public void Pause()
    {
        if (State == KeylessState.Idle) return;
        fx.StopSpeaking();
        fx.StopListening();
        if (State == KeylessState.Speaking) fx.StopBargeInWatch();
        _outstanding.Clear();
        if (_turn is { } t) _interrupted.Add(t);
        ClearTurn();
        State = KeylessState.Paused;
    }

    public void Resume()
    {
        if (State == KeylessState.Paused) Listen();
    }

    public void End()
    {
        if (State == KeylessState.Idle) return;
        fx.StopSpeaking();
        fx.StopListening();
        fx.StopBargeInWatch();
        _outstanding.Clear();
        ClearTurn();
        State = KeylessState.Idle;
    }

    private void Drain(string turnId)
    {
        if (!_buffered.TryGetValue(turnId, out var buf) || !_nextIndex.TryGetValue(turnId, out var next)) return;
        while (buf.Remove(next, out var text))
        {
            SpeakNow($"{turnId}:{next}", text);
            next++;
        }
        _nextIndex[turnId] = next;
    }

    private void SpeakNow(string id, string text)
    {
        if (State != KeylessState.Speaking)
        {
            State = KeylessState.Speaking;
            fx.StartBargeInWatch();
        }
        _outstanding.Add(id);
        _spokeAny = true;
        fx.Speak(text, id);
    }

    private void MaybeFinish()
    {
        if (!_turnDone || _outstanding.Count > 0) return;
        if (State == KeylessState.Speaking) fx.StopBargeInWatch();
        if (State is KeylessState.Speaking or KeylessState.Sending)
        {
            ClearTurn();
            Listen();
        }
    }

    private void Listen()
    {
        State = KeylessState.Listening;
        fx.StartListening();
    }

    private void ClearTurn()
    {
        _pendingDone.Clear();
        _turn = null;
        _turnDone = false;
        _spokeAny = false;
        _outstanding.Clear();
    }
}

/// <summary>
/// A plain energy detector for barge-in: speech is a run of frames clearly louder than the room's noise floor (learnt
/// as it goes), held a short while so a cough doesn't count. Feeds on RMS levels, as <c>platform.speech.level</c> gives.
/// </summary>
public sealed class EnergyVad(int frameMs = 20, int holdMs = 180, double marginDb = 12, double minDb = -45, int warmupMs = 250)
{
    private double _floorDb = -60;
    private int _loudMs;
    private int _elapsedMs;

    public void Reset()
    {
        _loudMs = 0;
        _elapsedMs = 0;
    }

    /// <summary>One frame's RMS (0–1); true once the user is talking.</summary>
    public bool FeedRms(double rms)
    {
        var db = rms <= 1e-6 ? -96 : 20 * Math.Log10(rms);
        _elapsedMs += frameMs;
        var threshold = Math.Max(minDb, _floorDb + marginDb);
        if (db > threshold && _elapsedMs > warmupMs)
        {
            _loudMs += frameMs;
        }
        else
        {
            _loudMs = 0;
            _floorDb = db < _floorDb ? db : _floorDb * 0.95 + db * 0.05;
        }
        return _loudMs >= holdMs;
    }

    public static double Rms(ReadOnlySpan<short> samples)
    {
        if (samples.Length == 0) return 0;
        double sum = 0;
        foreach (var s in samples)
        {
            var v = s / 32768.0;
            sum += v * v;
        }
        return Math.Sqrt(sum / samples.Length);
    }
}
