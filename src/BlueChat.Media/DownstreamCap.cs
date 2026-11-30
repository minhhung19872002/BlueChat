namespace BlueChat.Media;

/// <summary>
/// Downstream adaptation for one receiver (spec §6.5, docs/00 D35): the highest simulcast layer the node sends them,
/// from the loss their receiver reports give for the video it forwards. Loss-based, like the loss half of GCC
/// (draft-ietf-rmcat-gcc §6): 10 % or more steps one layer down, at most every <see cref="DownHold"/>; 2 % or less
/// for <see cref="UpAfter"/> steps one layer up; in between nothing moves and the clean time starts again.
/// Not thread-safe: one receiver's reports arrive on its own transport.
/// </summary>
public sealed class DownstreamCap(TimeProvider clock)
{
    public const double HighLoss = 0.10;
    public const double LowLoss = 0.02;
    public static readonly TimeSpan DownHold = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan UpAfter = TimeSpan.FromSeconds(8);

    private long _changedAt = clock.GetTimestamp();
    private long _cleanSince = clock.GetTimestamp();

    /// <summary>The layer cap now: <see cref="Room.MaxLayer"/> until loss says otherwise.</summary>
    public int Cap { get; private set; } = Room.MaxLayer;

    /// <summary>How often the cap went down and up (shown in the node's status).</summary>
    public int Lowered { get; private set; }

    public int Raised { get; private set; }

    /// <summary>One report: the highest fraction lost (0–1) among the receiver's video slots. True when <see cref="Cap"/> changed.</summary>
    public bool Report(double fractionLost)
    {
        var now = clock.GetTimestamp();
        if (fractionLost >= HighLoss)
        {
            _cleanSince = now;
            if (Cap > 0 && clock.GetElapsedTime(_changedAt, now) >= DownHold)
            {
                Cap--;
                Lowered++;
                _changedAt = now;
                return true;
            }

            return false;
        }

        if (fractionLost > LowLoss)
        {
            _cleanSince = now;
            return false;
        }

        if (Cap < Room.MaxLayer && clock.GetElapsedTime(_cleanSince, now) >= UpAfter && clock.GetElapsedTime(_changedAt, now) >= UpAfter)
        {
            Cap++;
            Raised++;
            _changedAt = now;
            _cleanSince = now;
            return true;
        }

        return false;
    }
}
