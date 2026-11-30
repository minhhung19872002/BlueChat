using BlueChat.Media.Rtp.Rtcp;

namespace BlueChat.Media.Tests;

public sealed class TwccRecorderTests
{
    private static (TwccFeedback Feedback, TwccPacketStatus[] Statuses) Parse(ReadOnlySpan<byte> packet)
    {
        var header = FeedbackHeader.Read(packet);
        header.Format.Should().Be(15, "transport-cc is RTPFB FMT 15");
        var statuses = new TwccPacketStatus[1100];
        var feedback = TransportCc.Read(header.Fci(packet), statuses);
        return (feedback, statuses[..feedback.StatusCount]);
    }

    [Fact]
    public void Feedback_names_every_sequence_number_once_with_arrival_deltas_the_sender_can_add_up()
    {
        var twcc = new TwccRecorder();
        // 10 packets 5 ms apart from t = 1 s, number 4 lost, number 7 arriving late (after 8).
        var arrivals = new Dictionary<ushort, long>();
        foreach (var seq in new ushort[] { 100, 101, 102, 103, 105, 106, 108, 107, 109 })
        {
            var t = 1_000_000L + (seq - 100) * 5_000 + (seq == 107 ? 6_000 : 0);
            arrivals[seq] = t;
            twcc.Record(seq, t);
        }

        var buffer = new byte[1500];
        var length = twcc.Build(buffer, 0x1111, 0x2222);
        length.Should().BeGreaterThan(0);
        var (feedback, statuses) = Parse(buffer.AsSpan(0, length));
        feedback.BaseSequence.Should().Be(100);
        statuses.Select(s => s.Sequence).Should().Equal(Enumerable.Range(100, 10).Select(i => (ushort)i));
        statuses.Single(s => s.Sequence == 104).Received.Should().BeFalse();

        // The sender rebuilds arrival times from the reference time and the deltas (to the 250 µs tick).
        var time = (long)feedback.ReferenceTime * TwccFeedback.ReferenceTimeMs * 1000;
        foreach (var s in statuses.Where(s => s.Received))
        {
            time += s.DeltaTicks * 250L;
            Math.Abs(time - arrivals[s.Sequence]).Should().BeLessThan(250);
        }

        twcc.Build(buffer, 0x1111, 0x2222).Should().Be(0, "everything was reported");
    }

    [Fact]
    public void The_next_feedback_continues_and_counts_up_and_late_packets_are_not_reported_twice()
    {
        var twcc = new TwccRecorder();
        var buffer = new byte[1500];
        twcc.Record(65534, 10_000);
        twcc.Record(65535, 12_000);
        var (first, _) = Parse(buffer.AsSpan(0, twcc.Build(buffer, 1, 2)));

        twcc.Record(65533, 13_000); // before what was reported: dropped
        twcc.Record(0, 14_000);
        twcc.Record(1, 16_000);
        var (second, statuses) = Parse(buffer.AsSpan(0, twcc.Build(buffer, 1, 2)));
        second.BaseSequence.Should().Be(0, "continues across the wrap");
        statuses.Should().HaveCount(2);
        second.FeedbackPacketCount.Should().Be((byte)(first.FeedbackPacketCount + 1));
        twcc.Pending.Should().Be(0);
    }
}
