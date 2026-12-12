using BlueChat.MediaNode;

namespace BlueChat.MediaNode.Tests;

/// <summary>The last minute of a person's audio as the node received it (T-242).</summary>
public sealed class UplinkWindowTests
{
    [Fact]
    public void Averages_the_seconds_with_audio_and_keeps_only_the_last_minute()
    {
        var window = new UplinkWindow();
        window.Summarise().Should().BeNull("no second with audio yet");

        window.Add(0.1, 20);
        window.Add(0.3, 40);
        window.Summarise().Should().Be(new UplinkWindow.Summary(0.2, 30, 2));

        // A minute of clean audio pushes the lossy seconds out.
        for (var i = 0; i < UplinkWindow.Seconds; i++)
        {
            window.Add(0, 5);
        }

        window.Summarise().Should().Be(new UplinkWindow.Summary(0, 5, UplinkWindow.Seconds));
    }
}
