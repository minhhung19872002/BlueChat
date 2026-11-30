namespace BlueChat.Media;

/// <summary>
/// Who is speaking (spec §6.5 "người đang nói: từ mức âm, cửa sổ trượt, chống nhảy"). Each participant's audio packets
/// carry the RFC 6464 level (0 = loudest, 127 = silence, in −dBov). Levels go into a sliding window per participant;
/// the dominant speaker changes only when someone else has been clearly louder for <see cref="SwitchAfter"/>, so a cough
/// or a short "yes" does not move the spotlight. Audio slots follow <see cref="Loudest"/>. Thread-safe.
/// </summary>
public sealed class ActiveSpeakers(TimeProvider clock)
{
    /// <summary>Window over which loudness is averaged.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMilliseconds(1500);

    /// <summary>How long a challenger must stay louder before the dominant speaker changes.</summary>
    public static readonly TimeSpan SwitchAfter = TimeSpan.FromMilliseconds(800);

    /// <summary>Louder by this much (score points, 0–127 scale) to count as "clearly louder".</summary>
    public const double Margin = 6;

    /// <summary>A participant whose loudest 100 ms in the window stays below this is silent (quieter than about −70 dBov).</summary>
    public const double SilencePeak = 57;

    /// <summary>How many people the room keeps audible (D35: three audio slots each, plus the receiver themself).</summary>
    public const int HeardCount = 4;

    /// <summary>A newcomer joins the heard set after being among the loudest this long (when the set is full).</summary>
    public static readonly TimeSpan JoinAfter = TimeSpan.FromMilliseconds(300);

    /// <summary>A member leaves the heard set after being out of the loudest this long.</summary>
    public static readonly TimeSpan LeaveAfter = TimeSpan.FromMilliseconds(500);

    private const int Buckets = 15; // 100 ms each
    private readonly List<string> _heard = [];
    private readonly Dictionary<string, long> _inTopSince = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _outOfTopSince = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private readonly Dictionary<string, Meter> _meters = new(StringComparer.Ordinal);
    private string? _dominant;
    private string? _challenger;
    private long _challengerSince;

    public string? Dominant
    {
        get
        {
            lock (_sync)
            {
                return _dominant;
            }
        }
    }

    /// <summary>One audio packet's level of <paramref name="participant"/> (RFC 6464: 0 loudest … 127 silent).</summary>
    public void Report(string participant, int level)
    {
        var now = clock.GetTimestamp();
        lock (_sync)
        {
            if (!_meters.TryGetValue(participant, out var meter))
            {
                meter = new Meter();
                _meters[participant] = meter;
            }

            meter.Add(BucketOf(now), 127 - Math.Clamp(level, 0, 127));
        }
    }

    public void Remove(string participant)
    {
        lock (_sync)
        {
            _meters.Remove(participant);
            if (_dominant == participant)
            {
                _dominant = null;
            }

            if (_challenger == participant)
            {
                _challenger = null;
            }

            _heard.Remove(participant);
            _inTopSince.Remove(participant);
            _outOfTopSince.Remove(participant);
        }
    }

    /// <summary>Re-evaluates the dominant speaker; returns true when it changed (the room tells everyone).</summary>
    public bool Update()
    {
        var now = clock.GetTimestamp();
        lock (_sync)
        {
            var bucket = BucketOf(now);
            UpdateHeard(now, bucket);
            var (loudest, score) = _meters.Where(kv => kv.Value.Peak(bucket) >= SilencePeak)
                .Select(kv => (kv.Key, Score: kv.Value.Score(bucket)))
                .OrderByDescending(x => x.Score).ThenBy(x => x.Key, StringComparer.Ordinal).FirstOrDefault();
            if (loudest is null)
            {
                _challenger = null;
                return false; // silence keeps the last speaker on screen
            }

            if (_dominant is null)
            {
                _dominant = loudest;
                _challenger = null;
                return true;
            }

            var current = _meters.TryGetValue(_dominant, out var m) ? m.Score(bucket) : 0;
            if (loudest == _dominant || score < current + Margin)
            {
                _challenger = null;
                return false;
            }

            if (_challenger != loudest)
            {
                _challenger = loudest;
                _challengerSince = now;
                return false;
            }

            if (clock.GetElapsedTime(_challengerSince, now) < SwitchAfter)
            {
                return false;
            }

            _dominant = loudest;
            _challenger = null;
            return true;
        }
    }

    /// <summary>The <paramref name="count"/> loudest non-silent participants, loudest first, never <paramref name="except"/>.</summary>
    public IReadOnlyList<string> Loudest(int count, string? except = null)
    {
        var bucket = BucketOf(clock.GetTimestamp());
        lock (_sync)
        {
            return _meters.Where(kv => kv.Key != except && kv.Value.Peak(bucket) >= SilencePeak)
                .Select(kv => (kv.Key, Score: kv.Value.Score(bucket)))
                .OrderByDescending(x => x.Score).ThenBy(x => x.Key, StringComparer.Ordinal)
                .Take(count).Select(x => x.Key).ToList();
        }
    }

    /// <summary>
    /// The people whose audio the room forwards, with hysteresis (D35): changing who is heard every time the loudness order
    /// shifts makes receivers conceal audio at every switch. Loudest first among the members.
    /// </summary>
    public IReadOnlyList<string> Heard()
    {
        lock (_sync)
        {
            var bucket = BucketOf(clock.GetTimestamp());
            return _heard.OrderByDescending(p => _meters.TryGetValue(p, out var m) ? m.Score(bucket) : 0).ThenBy(p => p, StringComparer.Ordinal).ToList();
        }
    }

    private void UpdateHeard(long now, long bucket)
    {
        var top = _meters.Where(kv => kv.Value.Peak(bucket) >= SilencePeak)
            .Select(kv => (kv.Key, Score: kv.Value.Score(bucket)))
            .OrderByDescending(x => x.Score).ThenBy(x => x.Key, StringComparer.Ordinal)
            .Take(HeardCount).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var who in _meters.Keys)
        {
            if (top.Contains(who))
            {
                _inTopSince.TryAdd(who, now);
                _outOfTopSince.Remove(who);
            }
            else
            {
                _outOfTopSince.TryAdd(who, now);
                _inTopSince.Remove(who);
            }
        }

        // Members out of the top long enough leave.
        _heard.RemoveAll(who => _outOfTopSince.TryGetValue(who, out var since) && clock.GetElapsedTime(since, now) >= LeaveAfter);
        // Newcomers: at once while there is room, otherwise after JoinAfter in place of a member out of the top.
        foreach (var who in top.Where(w => !_heard.Contains(w)).OrderBy(w => _inTopSince[w]))
        {
            if (_heard.Count < HeardCount)
            {
                _heard.Add(who);
            }
            else if (clock.GetElapsedTime(_inTopSince[who], now) >= JoinAfter
                     && _heard.Where(h => _outOfTopSince.ContainsKey(h)).OrderBy(h => _outOfTopSince[h]).FirstOrDefault() is { } replaced)
            {
                _heard[_heard.IndexOf(replaced)] = who;
            }
        }
    }

    private long BucketOf(long timestamp) => timestamp * 10 / clock.TimestampFrequency;

    /// <summary>Average loudness per 100 ms bucket over the window; a bucket without packets counts as silence.</summary>
    private sealed class Meter
    {
        private readonly long[] _bucket = new long[Buckets];
        private readonly double[] _sum = new double[Buckets];
        private readonly int[] _count = new int[Buckets];

        public void Add(long bucket, int loudness)
        {
            var i = (int)(bucket % Buckets);
            if (_bucket[i] != bucket)
            {
                _bucket[i] = bucket;
                _sum[i] = 0;
                _count[i] = 0;
            }

            _sum[i] += loudness;
            _count[i]++;
        }

        /// <summary>The loudest 100 ms bucket of the window.</summary>
        public double Peak(long nowBucket)
        {
            double peak = 0;
            for (var i = 0; i < Buckets; i++)
            {
                if (_count[i] > 0 && nowBucket - _bucket[i] < Buckets)
                {
                    peak = Math.Max(peak, _sum[i] / _count[i]);
                }
            }

            return peak;
        }

        public double Score(long nowBucket)
        {
            double total = 0;
            for (var i = 0; i < Buckets; i++)
            {
                if (_count[i] > 0 && nowBucket - _bucket[i] < Buckets)
                {
                    total += _sum[i] / _count[i];
                }
            }

            return total / Buckets;
        }
    }
}

/// <summary>
/// Assigns one receiver's audio slots to the loudest other participants (docs/00 D33: three audio slots, like Last-N for
/// audio). A participant who stays among the loudest keeps the slot they are on, so their stream is not moved around.
/// </summary>
public static class AudioSlotAssignment
{
    /// <summary>New source per slot (null = silent slot), changing as few slots as possible.</summary>
    public static string?[] Assign(IReadOnlyList<string?> current, IReadOnlyList<string> loudest)
    {
        var next = new string?[current.Count];
        var placed = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < current.Count; i++)
        {
            if (current[i] is { } keep && loudest.Contains(keep))
            {
                next[i] = keep;
                placed.Add(keep);
            }
        }

        var waiting = new Queue<string>(loudest.Where(p => !placed.Contains(p)));
        for (var i = 0; i < next.Length && waiting.Count > 0; i++)
        {
            next[i] ??= waiting.Dequeue();
        }

        return next;
    }
}
