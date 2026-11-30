using BlueChat.Media;

namespace BlueChat.Media.Tests;

public sealed class DownstreamCapTests
{
    private readonly ManualClock _clock = new();

    private void Seconds(DownstreamCap cap, int seconds, double loss)
    {
        for (var i = 0; i < seconds; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            cap.Report(loss);
        }
    }

    [Fact]
    public void Heavy_loss_steps_down_one_layer_at_a_time_and_not_below_the_smallest()
    {
        var cap = new DownstreamCap(_clock);
        cap.Cap.Should().Be(Room.MaxLayer);
        Seconds(cap, 1, 0.15);
        cap.Cap.Should().Be(Room.MaxLayer, "the first two seconds after start hold the cap");
        Seconds(cap, 1, 0.15);
        cap.Cap.Should().Be(1);
        Seconds(cap, 1, 0.15);
        cap.Cap.Should().Be(1, "at most one step every two seconds");
        Seconds(cap, 10, 0.15);
        cap.Cap.Should().Be(0);
        cap.Lowered.Should().Be(2);
    }

    [Fact]
    public void Clean_reports_for_eight_seconds_step_up_and_middling_loss_restarts_the_wait()
    {
        var cap = new DownstreamCap(_clock);
        Seconds(cap, 4, 0.2);
        cap.Cap.Should().Be(0);

        Seconds(cap, 6, 0.0);
        Seconds(cap, 1, 0.05);
        Seconds(cap, 7, 0.0);
        cap.Cap.Should().Be(0, "5 % loss is neither good nor bad: the clean time starts again");
        Seconds(cap, 1, 0.01);
        cap.Cap.Should().Be(1);
        Seconds(cap, 8, 0.0);
        cap.Cap.Should().Be(2);
        Seconds(cap, 30, 0.0);
        cap.Cap.Should().Be(Room.MaxLayer);
        cap.Raised.Should().Be(2);
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks = TimeSpan.TicksPerSecond;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
