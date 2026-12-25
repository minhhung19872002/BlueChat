namespace BlueChat.MediaNode;

/// <summary>
/// Whose shared screens the room shows (T-959), first come first: two at once when both people may share beside another
/// (<see cref="BlueChat.Media.CallPermissions.ShareTogether"/>), otherwise the one started last. Whoever has to make room is told to stop, once.
/// Used by one thread (the room's tick); <see cref="Shown"/> and <see cref="Told"/> by any.
/// </summary>
internal sealed class SharedScreens
{
    public const int Most = 2;

    /// <summary>For how many ticks (a tenth of a second each) a screen that fell silent keeps its place: a still picture is sent about once a second.</summary>
    public const int KeptFor = 30;

    private readonly List<string> _started = [];
    private readonly Dictionary<string, int> _silent = [];
    /// <summary>Told to stop, or said to have stopped: their last packets do not bring the screen back.</summary>
    private readonly HashSet<string> _stopped = [];
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Id, bool On)> _told = new();
    private IReadOnlyList<string> _shown = [];

    public IReadOnlyList<string> Shown => Volatile.Read(ref _shown);

    /// <summary>What the person's client says of their own sharing.</summary>
    public void Told(string id, bool on) => _told.Enqueue((id, on));

    /// <summary>Takes whose screens are flowing now; returns who has to stop, or an empty list.</summary>
    public IReadOnlyList<string> Update(IReadOnlyList<string> flowing, Func<string, bool> mayShareTogether)
    {
        while (_told.TryDequeue(out var told))
        {
            _started.Remove(told.Id);
            _silent.Remove(told.Id);
            if (told.On)
            {
                _stopped.Remove(told.Id);
            }
            else
            {
                _stopped.Add(told.Id);
            }
        }

        foreach (var id in _started.ToList())
        {
            var silent = flowing.Contains(id) ? 0 : _silent.GetValueOrDefault(id) + 1;
            _silent[id] = silent;
            if (silent >= KeptFor)
            {
                _started.Remove(id);
                _silent.Remove(id);
            }
        }

        _stopped.RemoveWhere(id => !flowing.Contains(id));
        _started.AddRange(flowing.Where(id => !_started.Contains(id)));
        List<string> stop = [];
        var candidates = _started.Where(id => flowing.Contains(id) && !_stopped.Contains(id)).ToList();
        while (candidates.Count > Most || (candidates.Count > 1 && !candidates.TrueForAll(id => mayShareTogether(id))))
        {
            stop.Add(candidates[0]);
            _stopped.Add(candidates[0]);
            candidates.RemoveAt(0);
        }

        if (!candidates.SequenceEqual(_shown))
        {
            Volatile.Write(ref _shown, candidates);
        }

        return stop;
    }
}
