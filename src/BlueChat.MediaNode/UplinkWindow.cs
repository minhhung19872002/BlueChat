namespace BlueChat.MediaNode;

/// <summary>
/// The last <see cref="Seconds"/> seconds of one person's audio as it reached the node (T-242): each second the node already
/// computes for its receiver report (RFC 3550 §6.4) adds its fraction lost and interarrival jitter. Not thread-safe (the
/// session's upstream lock).
/// </summary>
public sealed class UplinkWindow
{
    public const int Seconds = 60;

    private readonly double[] _loss = new double[Seconds];
    private readonly double[] _jitterMs = new double[Seconds];
    private int _next;
    private int _count;

    /// <summary>Averages over the seconds in the window that had audio.</summary>
    public sealed record Summary(double LossAvg, double JitterMsAvg, int Seconds);

    public void Add(double lossFraction, double jitterMs)
    {
        _loss[_next] = lossFraction;
        _jitterMs[_next] = jitterMs;
        _next = (_next + 1) % Seconds;
        _count = Math.Min(Seconds, _count + 1);
    }

    public Summary? Summarise()
    {
        if (_count == 0)
        {
            return null;
        }

        double loss = 0, jitter = 0;
        for (var i = 0; i < _count; i++)
        {
            loss += _loss[i];
            jitter += _jitterMs[i];
        }

        return new Summary(Math.Round(loss / _count, 4), Math.Round(jitter / _count, 1), _count);
    }
}
