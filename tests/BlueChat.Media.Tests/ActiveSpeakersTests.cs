namespace BlueChat.Media.Tests;

public sealed class ActiveSpeakersTests
{
    private readonly ManualClock _clock = new();

    /// <summary>Audio packets every 20 ms for <paramref name="duration"/>, each participant at its RFC 6464 level.</summary>
    private void Talk(ActiveSpeakers speakers, TimeSpan duration, params (string Who, int Level)[] voices)
    {
        for (var t = TimeSpan.Zero; t < duration; t += TimeSpan.FromMilliseconds(20))
        {
            foreach (var (who, level) in voices)
            {
                speakers.Report(who, level);
            }

            _clock.Advance(TimeSpan.FromMilliseconds(20));
            speakers.Update();
        }
    }

    [Fact]
    public void The_first_clear_voice_becomes_the_dominant_speaker_and_silence_keeps_it()
    {
        var speakers = new ActiveSpeakers(_clock);
        Talk(speakers, TimeSpan.FromSeconds(1), ("an", 127), ("binh", 127));
        speakers.Dominant.Should().BeNull("nobody spoke");

        Talk(speakers, TimeSpan.FromSeconds(1.5), ("an", 20), ("binh", 127));
        speakers.Dominant.Should().Be("an");

        Talk(speakers, TimeSpan.FromSeconds(3), ("an", 127), ("binh", 127));
        speakers.Dominant.Should().Be("an", "a pause does not take the spotlight away");
    }

    [Fact]
    public void A_short_interjection_does_not_switch_but_a_longer_one_does()
    {
        var speakers = new ActiveSpeakers(_clock);
        Talk(speakers, TimeSpan.FromSeconds(2), ("an", 30), ("binh", 127));
        speakers.Dominant.Should().Be("an");

        // A quarter second of "yes" from Bình while An pauses briefly.
        Talk(speakers, TimeSpan.FromMilliseconds(250), ("an", 127), ("binh", 15));
        Talk(speakers, TimeSpan.FromMilliseconds(500), ("an", 30), ("binh", 127));
        speakers.Dominant.Should().Be("an");

        Talk(speakers, TimeSpan.FromSeconds(3), ("an", 127), ("binh", 15));
        speakers.Dominant.Should().Be("binh");
    }

    [Fact]
    public void The_loudest_list_excludes_the_receiver_and_the_silent()
    {
        var speakers = new ActiveSpeakers(_clock);
        Talk(speakers, TimeSpan.FromSeconds(2), ("an", 10), ("binh", 25), ("chi", 40), ("dung", 127), ("em", 5));
        speakers.Loudest(3).Should().Equal("em", "an", "binh");
        speakers.Loudest(3, except: "em").Should().Equal("an", "binh", "chi");
        speakers.Loudest(10).Should().NotContain("dung");

        speakers.Remove("em");
        speakers.Loudest(1).Should().Equal("an");
    }

    [Fact]
    public void Who_is_heard_changes_only_after_a_lasting_change_in_loudness()
    {
        var speakers = new ActiveSpeakers(_clock);
        Talk(speakers, TimeSpan.FromSeconds(2), ("an", 20), ("binh", 25), ("chi", 30), ("dung", 35), ("em", 127));
        speakers.Heard().Should().BeEquivalentTo(["an", "binh", "chi", "dung"]);

        // Em speaks up for 200 ms while Dung pauses: nobody is swapped yet.
        Talk(speakers, TimeSpan.FromMilliseconds(200), ("an", 20), ("binh", 25), ("chi", 30), ("dung", 127), ("em", 5));
        speakers.Heard().Should().NotContain("em");

        // Em keeps talking and Dung stays quiet: Em takes Dung's place.
        Talk(speakers, TimeSpan.FromSeconds(2), ("an", 20), ("binh", 25), ("chi", 30), ("dung", 127), ("em", 5));
        speakers.Heard().Should().Contain("em").And.NotContain("dung").And.HaveCount(ActiveSpeakers.HeardCount);
    }

    [Fact]
    public void Audio_slots_keep_people_where_they_are_and_fill_free_slots()
    {
        AudioSlotAssignment.Assign([null, null, null], ["an", "binh"]).Should().Equal("an", "binh", null);
        AudioSlotAssignment.Assign(["an", "binh", null], ["chi", "binh", "an"]).Should().Equal("an", "binh", "chi");
        AudioSlotAssignment.Assign(["an", "binh", "chi"], ["dung", "chi", "an"]).Should().Equal("an", "dung", "chi");
        AudioSlotAssignment.Assign(["an", "binh", "chi"], []).Should().Equal(null, null, null);
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks = TimeSpan.TicksPerSecond;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
