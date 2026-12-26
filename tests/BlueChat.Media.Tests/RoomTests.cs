using BlueChat.Media.Rtp;

namespace BlueChat.Media.Tests;

public sealed class RoomTests
{
    private const CallPermissions Everything = CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare;

    private readonly ManualClock _clock = new();
    private uint _next = 0x5000;

    private Room NewRoom() => new("call-1", _clock, () => ++_next);

    private static byte[] Packet(uint ssrc, ushort seq, uint ts, bool vp8Key = false, byte pt = 96, int size = 0)
    {
        var buffer = new byte[Math.Max(64, size + 32)];
        var writer = new RtpPacketWriter(buffer, new RtpHeaderFields(false, pt, seq, ts, ssrc));
        // VP8 descriptor with a 15-bit PictureID (key frame when the P bit of the next byte is 0), then filler to size.
        byte[] payload = [0x90, 0x80, 0x80, (byte)seq, (byte)(vp8Key ? 0x00 : 0x01), .. new byte[Math.Max(1, size - 17)]];
        writer.WritePayload(payload);
        return buffer[..writer.Finish()];
    }

    private sealed class Inbox
    {
        public List<(string To, uint Slot, ushort Seq)> Got { get; } = [];

        public void Deliver(Participant receiver, SlotForwarder slot, ReadOnlySpan<byte> packet)
        {
            var header = RtpHeader.Parse(packet);
            header.Ssrc.Should().Be(slot.Ssrc, "every delivered packet carries its slot's SSRC");
            Got.Add((receiver.Id, slot.Ssrc, header.SequenceNumber));
        }
    }

    private void Speak(Room room, Inbox inbox, string who, uint ssrc, int level, int packets = 75)
    {
        for (var i = 0; i < packets; i++)
        {
            room.OnRtp(who, Packet(ssrc, (ushort)i, (uint)(i * 960), pt: 111), false, false, level, inbox.Deliver);
            _clock.Advance(TimeSpan.FromMilliseconds(20));
            room.RefreshAudio();
        }
    }

    [Fact]
    public void The_loudest_others_are_heard_on_the_audio_slots_and_nobody_hears_themselves()
    {
        var room = NewRoom();
        var inbox = new Inbox();
        foreach (var who in new[] { "an", "binh", "chi" })
        {
            room.Join(who, Everything);
        }

        room.Publish("an", 0xA1, MediaKind.Audio).Should().BeTrue();
        room.Publish("binh", 0xB1, MediaKind.Audio).Should().BeTrue();
        Speak(room, inbox, "an", 0xA1, level: 20);

        inbox.Got.Should().Contain(g => g.To == "binh").And.Contain(g => g.To == "chi");
        inbox.Got.Should().NotContain(g => g.To == "an");
        room.Speakers.Dominant.Should().Be("an");
    }

    [Fact]
    public void Someone_whose_policy_turns_audio_off_hears_nobody()
    {
        // T-672 IPAudioMode "DISABLED to prohibit outgoing and incoming audio in the meeting".
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("an", Everything);
        room.Join("binh", CallPermissions.Camera | CallPermissions.NoAudio);
        room.Join("chi", Everything);
        room.Publish("an", 0xA1, MediaKind.Audio);
        Speak(room, inbox, "an", 0xA1, level: 20);

        inbox.Got.Should().Contain(g => g.To == "chi");
        inbox.Got.Should().NotContain(g => g.To == "binh");
    }

    [Fact]
    public void A_locked_or_muted_microphone_and_an_undeclared_stream_are_never_forwarded()
    {
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("an", Everything);
        room.Join("binh", Everything);
        room.Publish("an", 0xA1, MediaKind.Audio);
        Speak(room, inbox, "an", 0xA1, level: 20, packets: 40);
        inbox.Got.Should().NotBeEmpty();

        room.SetPermissions("an", CallPermissions.Camera);
        inbox.Got.Clear();
        Speak(room, inbox, "an", 0xA1, level: 20, packets: 10);
        inbox.Got.Should().BeEmpty("the organiser locked the microphone: the server does not forward it");

        room.SetPermissions("an", Everything);
        room.ForceMute("an");
        Speak(room, inbox, "an", 0xA1, level: 20, packets: 10);
        inbox.Got.Should().BeEmpty();
        room.Unmute("an");
        // Long enough to rise above silence in the 1.5 s window again.
        Speak(room, inbox, "an", 0xA1, level: 20, packets: 75);
        inbox.Got.Should().NotBeEmpty();

        inbox.Got.Clear();
        room.OnRtp("an", Packet(0xDEAD, 1, 1, pt: 111), false, false, 10, inbox.Deliver);
        room.OnRtp("binh", Packet(0xA1, 99, 1, pt: 111), false, false, 10, inbox.Deliver);
        inbox.Got.Should().BeEmpty("an SSRC nobody declared, or someone else's SSRC, goes nowhere");

        room.Join("chi", CallPermissions.Microphone);
        room.Publish("chi", 0xC2, MediaKind.Video).Should().BeFalse("no camera right");
        room.Publish("binh", 0xA1, MediaKind.Audio).Should().BeFalse("SSRC already taken by someone else");
    }

    [Fact]
    public void Video_goes_only_to_receivers_watching_that_tile_and_starts_at_a_key_frame()
    {
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("an", Everything);
        room.Join("binh", Everything);
        room.Join("chi", Everything);
        room.Publish("an", 0xA2, MediaKind.Video);
        var slots = room.Subscribe("binh", ["an"]);
        slots.Should().HaveCount(1);
        room.Subscribe("chi", []);

        room.OnRtp("an", Packet(0xA2, 1, 3000), false, true, -1, inbox.Deliver).Should().BeTrue("Bình waits for a key frame");
        inbox.Got.Should().BeEmpty();
        room.OnRtp("an", Packet(0xA2, 2, 6000, vp8Key: true), true, true, -1, inbox.Deliver).Should().BeFalse();
        room.OnRtp("an", Packet(0xA2, 3, 9000), false, true, -1, inbox.Deliver);
        inbox.Got.Should().Equal(("binh", slots[0].Ssrc, (ushort)2), ("binh", slots[0].Ssrc, (ushort)3));

        // Tiles change: Bình now watches Chi in the same slot; Chi's camera arrives later.
        room.Subscribe("binh", ["chi"]);
        room.Publish("chi", 0xC2, MediaKind.Video);
        inbox.Got.Clear();
        room.OnRtp("an", Packet(0xA2, 4, 12000), false, true, -1, inbox.Deliver);
        room.OnRtp("chi", Packet(0xC2, 500, 1, vp8Key: true), true, true, -1, inbox.Deliver);
        inbox.Got.Should().ContainSingle().Which.Should().Be(("binh", slots[0].Ssrc, (ushort)4));
    }

    [Fact]
    public void A_tile_gets_the_simulcast_layer_its_size_asks_for_and_switches_at_a_key_frame()
    {
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("an", Everything);
        room.Join("binh", Everything);
        room.Publish("an", 0xA0, MediaKind.Video, layer: 0).Should().BeTrue();
        room.Publish("an", 0xA1, MediaKind.Video, layer: 1);
        room.Publish("an", 0xA2, MediaKind.Video, layer: 2);

        var slot = room.Subscribe("binh", ["an"], [0])[0];
        slot.PendingSource.Should().Be(0xA0u, "a small tile takes the quarter-size layer");
        room.OnRtp("an", Packet(0xA0, 1, 1, vp8Key: true), true, true, -1, inbox.Deliver);
        slot.Source.Should().Be(0xA0u);

        // The tile grows: the full layer once it sends a key frame; until then the small one keeps playing.
        room.OnRtp("an", Packet(0xA1, 1, 1), false, true, -1, inbox.Deliver); // every layer flows
        room.OnRtp("an", Packet(0xA2, 0, 1), false, true, -1, inbox.Deliver);
        room.Subscribe("binh", ["an"], [2]);
        slot.PendingSource.Should().Be(0xA2u);
        room.OnRtp("an", Packet(0xA0, 2, 2), false, true, -1, inbox.Deliver);
        room.OnRtp("an", Packet(0xA2, 1, 2), false, true, -1, inbox.Deliver).Should().BeTrue("asks the full layer for a key frame");
        room.OnRtp("an", Packet(0xA2, 2, 3, vp8Key: true), true, true, -1, inbox.Deliver);
        slot.Source.Should().Be(0xA2u);
        inbox.Got.Select(g => g.Seq).Should().BeInAscendingOrder("one continuous stream for the receiver");

        // A layer the sender does not have: the best one below it, else the smallest.
        room.Subscribe("binh", ["an"], [1]);
        slot.PendingSource.Should().Be(0xA1u);
    }

    [Fact]
    public void Allocation_sets_each_tile_s_layer_from_measured_rates_pauses_what_does_not_fit_and_is_dropped_for_new_tiles()
    {
        var room = NewRoom();
        var inbox = new Inbox();
        foreach (var id in new[] { "an", "binh", "chi" })
        {
            room.Join(id, Everything);
        }

        foreach (var (ssrc, layer) in new[] { (0xA0u, 0), (0xA1u, 1), (0xA2u, 2) })
        {
            room.Publish("an", ssrc, MediaKind.Video, layer: layer);
        }

        room.Publish("binh", 0xB0, MediaKind.Video);
        room.UpdateRates();
        // Half a second: an's layers bring 100 / 400 / 1000 bytes, binh's single camera 300.
        ushort seq = 1;
        foreach (var (ssrc, bytes) in new[] { (0xA0u, 100), (0xA1u, 400), (0xA2u, 1000), (0xB0u, 300) })
        {
            room.OnRtp(ssrc >> 4 == 0xA ? "an" : "binh", Packet(ssrc, seq++, 1, size: bytes), false, true, -1, inbox.Deliver);
        }

        _clock.Advance(TimeSpan.FromMilliseconds(500));
        room.UpdateRates();
        room.RateOf(0xA2).Should().BeGreaterThan(14_000, "about 8 kbit in half a second");

        var slots = room.Subscribe("chi", ["an", "binh"], [2, 2]);
        var demands = room.Demands("chi");
        demands[0].LayerRates.Should().HaveCount(3);
        demands[0].LayerRates[0].Should().BeLessThan(demands[0].LayerRates[2]);
        demands[1].LayerRates[0].Should().BeGreaterThan(0, "a camera without simulcast is layer 0");

        room.SetAllocation("chi", ["an", "binh"], [0, -1]);
        slots[0].PendingSource.Should().Be(0xA0u, "the quarter layer fits");
        slots[1].PendingSource.Should().Be(0u, "paused: no room for binh's camera");
        room.SetAllocation("chi", ["binh", "an"], [2, 2]);
        slots[0].PendingSource.Should().Be(0xA0u, "an allocation for other tiles is ignored");

        room.Subscribe("chi", ["binh", "an"], [2, 2]);
        slots[0].PendingSource.Should().Be(0xB0u, "new tiles: the layers they ask for until the next allocation");
        slots[1].PendingSource.Should().Be(0xA2u);
    }

    [Fact]
    public void A_sender_learns_which_of_its_layers_anyone_watches_and_the_smallest_always_counts()
    {
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("an", Everything);
        room.Join("binh", Everything);
        room.Join("chi", Everything);
        room.WatchedLayers("an").Should().BeEmpty("no simulcast published yet");
        foreach (var (ssrc, layer) in new[] { (0xA0u, 0), (0xA1u, 1), (0xA2u, 2) })
        {
            room.Publish("an", ssrc, MediaKind.Video, layer: layer);
            room.OnRtp("an", Packet(ssrc, 1, 1), false, true, -1, inbox.Deliver);
        }

        room.WatchedLayers("an").Should().Equal(true, false, false);
        room.Subscribe("binh", ["an"], [1]);
        room.WatchedLayers("an").Should().Equal(new[] { true, true, false }, "binh is switching to the half layer");
        room.SetAllocation("binh", ["an"], [0]);
        room.WatchedLayers("an").Should().Equal(new[] { true, true, false },
            "kept although the allocation gives binh the quarter layer: it may raise him to the half one");
        room.Subscribe("chi", ["an"], [2]);
        room.WatchedLayers("an").Should().Equal(true, true, true);
        room.Subscribe("chi", ["an"], [0]);
        room.SetAllocation("binh", ["an"], [0]);
        room.WatchedLayers("an").Should().Equal(new[] { true, true, false }, "nobody asks for the full layer any more");
        room.Subscribe("binh", [], []);
        room.Subscribe("chi", [], []);
        room.WatchedLayers("an").Should().Equal(new[] { true, false, false }, "nobody watches: only the smallest stays on");
    }

    [Fact]
    public void A_layer_the_sender_paused_is_not_waited_for_and_comes_back_when_it_flows_again()
    {
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("an", Everything);
        room.Join("binh", Everything);
        room.Publish("an", 0xA0, MediaKind.Video, layer: 0);
        room.Publish("an", 0xA1, MediaKind.Video, layer: 1);
        var slot = room.Subscribe("binh", ["an"], [1])[0];
        room.OnRtp("an", Packet(0xA1, 1, 1, vp8Key: true), true, true, -1, inbox.Deliver);
        room.OnRtp("an", Packet(0xA0, 1, 1, vp8Key: true), true, true, -1, inbox.Deliver);
        slot.Source.Should().Be(0xA1u);

        // The sender's congestion control pauses the half layer; only the quarter layer keeps flowing.
        for (var i = 0; i < 15; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(100));
            room.OnRtp("an", Packet(0xA0, (ushort)(2 + i), 1, vp8Key: i == 14), i == 14, true, -1, inbox.Deliver);
            room.RefreshAudio();
        }

        slot.Source.Should().Be(0xA0u, "the tile falls back to the layer that flows");

        // The half layer comes back: the tile returns to it at its next key frame.
        room.OnRtp("an", Packet(0xA1, 50, 1), false, true, -1, inbox.Deliver);
        room.RefreshAudio();
        slot.PendingSource.Should().Be(0xA1u);
    }

    [Fact]
    public void A_shared_screen_is_its_own_tile_and_only_while_it_flows()
    {
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("an", Everything);
        room.Join("binh", Everything);
        room.Join("chi", CallPermissions.Microphone | CallPermissions.Camera);
        room.Publish("an", 0xA2, MediaKind.Video);
        room.Publish("an", 0x5C, MediaKind.Video, isScreen: true).Should().BeTrue();
        room.Publish("chi", 0xC5, MediaKind.Video, isScreen: true).Should().BeFalse("no right to share a screen");
        room.Sharing().Should().BeEmpty("nothing sent yet");

        room.OnRtp("an", Packet(0x5C, 1, 1, vp8Key: true), true, true, -1, inbox.Deliver);
        room.Sharing().Should().Equal("an");
        var slots = room.Subscribe("binh", ["screen:an", "an"], [2, 0]);
        slots[0].PendingSource.Should().Be(0x5Cu, "the screen tile carries the screen");
        slots[1].PendingSource.Should().Be(0xA2u, "the camera tile the camera");

        _clock.Advance(TimeSpan.FromSeconds(2));
        room.Sharing().Should().BeEmpty("sharing stopped (no packets for a second)");
    }

    [Fact]
    public void Someone_on_hold_neither_sends_nor_receives_until_they_resume()
    {
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("an", Everything);
        room.Join("binh", Everything);
        room.Publish("an", 0xA1, MediaKind.Audio);
        room.Publish("binh", 0xB1, MediaKind.Audio);
        Speak(room, inbox, "an", 0xA1, level: 20, packets: 40);
        inbox.Got.Should().Contain(g => g.To == "binh");

        room.SetHold("binh", true);
        room.OnHold().Should().Equal("binh");
        inbox.Got.Clear();
        Speak(room, inbox, "an", 0xA1, level: 20, packets: 10);
        Speak(room, inbox, "binh", 0xB1, level: 20, packets: 10);
        inbox.Got.Should().BeEmpty("nothing goes to or comes from someone on hold");

        room.SetHold("binh", false);
        Speak(room, inbox, "an", 0xA1, level: 20, packets: 10);
        inbox.Got.Should().Contain(g => g.To == "binh");
    }

    [Fact]
    public void Leaving_frees_the_slots_that_carried_the_participant()
    {
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("an", Everything);
        room.Join("binh", Everything);
        room.Publish("an", 0xA1, MediaKind.Audio);
        room.Publish("an", 0xA2, MediaKind.Video);
        room.Subscribe("binh", ["an"]);
        Speak(room, inbox, "an", 0xA1, level: 20, packets: 20);

        room.Leave("an");
        room.Count.Should().Be(1);
        var binh = room.Join("binh", Everything);
        binh.AudioSlots.Should().OnlyContain(slot => slot.Source == 0 && slot.PendingSource == 0);
        binh.Watching.Should().BeEmpty();
        room.Publish("binh", 0xA1, MediaKind.Audio).Should().BeTrue("the SSRC is free again");
    }

    [Fact]
    public void Someone_leaving_keeps_everyone_else_on_the_slot_they_play_on()
    {
        // BUG-276: the tiles after the one who left all moved up a slot, so each waited for a key frame and meanwhile showed another
        // person's picture under its name.
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("me", Everything);
        string[] others = ["an", "binh", "chi", "dung", "em"];
        uint Camera(string who) => 0xA0u + (uint)Array.IndexOf(others, who);
        foreach (var who in others)
        {
            room.Join(who, Everything);
            room.Publish(who, Camera(who), MediaKind.Video);
        }

        var slots = room.Subscribe("me", ["an", "binh", "chi", "dung"]);
        foreach (var who in others)
        {
            room.OnRtp(who, Packet(Camera(who), 1, 3000, vp8Key: true), true, true, -1, inbox.Deliver);
        }

        slots.Select(s => s.Source).Should().Equal(Camera("an"), Camera("binh"), Camera("chi"), Camera("dung"));
        room.Leave("an");
        slots.Select(s => s.Source).Should().Equal(0u, Camera("binh"), Camera("chi"), Camera("dung"));
        slots.Should().OnlyContain(s => s.PendingSource == 0);

        // The next person takes the free slot; the others play on.
        room.Subscribe("me", ["binh", "chi", "dung", "em"]);
        slots.Select(room.CarriedBy).Should().Equal("em", "binh", "chi", "dung");
        slots[0].PendingSource.Should().Be(Camera("em"));

        // Another page: nobody of the old one is sent any more, not even until the new pictures start.
        room.Subscribe("me", ["em"]);
        inbox.Got.Clear();
        foreach (var who in new[] { "binh", "chi", "dung" })
        {
            room.OnRtp(who, Packet(Camera(who), 2, 6000), false, true, -1, inbox.Deliver);
        }

        inbox.Got.Should().BeEmpty();
    }

    [Fact]
    public void A_slot_given_to_another_person_stops_the_old_picture_at_once()
    {
        // BUG-276: until the new person's key frame the slot, already named after them, went on showing the one before.
        var room = NewRoom();
        var inbox = new Inbox();
        room.Join("me", Everything);
        room.Join("an", Everything);
        room.Join("binh", Everything);
        room.Publish("an", 0xA2, MediaKind.Video);
        room.Publish("binh", 0xB2, MediaKind.Video);
        var slot = room.Subscribe("me", ["an"])[0];
        room.OnRtp("an", Packet(0xA2, 1, 3000, vp8Key: true), true, true, -1, inbox.Deliver);
        inbox.Got.Should().ContainSingle();

        room.Subscribe("me", ["binh"]);
        room.CarriedBy(slot).Should().Be("binh");
        room.OnRtp("an", Packet(0xA2, 2, 6000), false, true, -1, inbox.Deliver);
        inbox.Got.Should().ContainSingle("an is not on the page any more");
        room.OnRtp("binh", Packet(0xB2, 700, 1, vp8Key: true), true, true, -1, inbox.Deliver);
        inbox.Got.Should().HaveCount(2);
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks = TimeSpan.TicksPerSecond;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
