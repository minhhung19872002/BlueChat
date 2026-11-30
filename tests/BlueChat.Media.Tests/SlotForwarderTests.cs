using System.Buffers.Binary;
using BlueChat.Media.Rtp;
using BlueChat.Media.Rtp.Payload;

namespace BlueChat.Media.Tests;

public sealed class SlotForwarderTests
{
    private const long TicksPerSecond = 1_000_000;
    private const uint SlotSsrc = 0x51070001;

    /// <summary>A VP8 packet with a 15-bit PictureID and TL0PICIDX (RFC 7741 §4.2); key frame when the P bit is 0.</summary>
    private static byte[] Vp8Packet(uint ssrc, ushort seq, uint ts, int pictureId, byte tl0, bool keyFrame, bool startOfFrame = true)
    {
        var payload = new byte[]
        {
            (byte)(0x80 | (startOfFrame ? 0x10 : 0)), 0xC0, (byte)(0x80 | (pictureId >> 8)), (byte)pictureId, tl0,
            (byte)(keyFrame ? 0x00 : 0x01), 0xAA, 0xBB,
        };
        var buffer = new byte[64];
        var writer = new RtpPacketWriter(buffer, new RtpHeaderFields(false, 96, seq, ts, ssrc));
        writer.WritePayload(payload);
        return buffer[..writer.Finish()];
    }

    private static byte[] OpusPacket(uint ssrc, ushort seq, uint ts)
    {
        var buffer = new byte[32];
        var writer = new RtpPacketWriter(buffer, new RtpHeaderFields(false, 111, seq, ts, ssrc));
        writer.WritePayload([0xFC, 0x01, 0x02]);
        return buffer[..writer.Finish()];
    }

    private static (ForwardResult Result, RtpHeader Out, Vp8Descriptor Vp8) Send(SlotForwarder slot, byte[] packet, long now, bool vp8 = true)
    {
        var header = RtpHeader.Parse(packet);
        var key = vp8 && Vp8.ReadDescriptor(packet.AsSpan(header.PayloadOffset, header.PayloadLength)).IsKeyFrame;
        var result = slot.Forward(packet, header, key, vp8, now, TicksPerSecond);
        var after = RtpHeader.Parse(packet);
        return (result, after, vp8 ? Vp8.ReadDescriptor(packet.AsSpan(after.PayloadOffset, after.PayloadLength)) : default);
    }

    [Fact]
    public void Video_waits_for_a_key_frame_and_then_carries_the_source_under_the_slot_ssrc()
    {
        var slot = new SlotForwarder(SlotSsrc, MediaKind.Video, 90_000);
        slot.SetSource(0xA);

        Send(slot, Vp8Packet(0xA, 100, 3000, 7, 1, keyFrame: false), 0).Result.Should().Be(ForwardResult.NeedKeyFrame);
        Send(slot, Vp8Packet(0xB, 5, 1, 1, 1, keyFrame: true), 0).Result.Should().Be(ForwardResult.Drop, "not this slot's source");

        var first = Send(slot, Vp8Packet(0xA, 101, 6000, 8, 2, keyFrame: true), 0);
        first.Result.Should().Be(ForwardResult.Send);
        first.Out.Ssrc.Should().Be(SlotSsrc);
        first.Out.SequenceNumber.Should().Be(101);
        first.Out.Timestamp.Should().Be(6000u);
        first.Vp8.PictureId.Should().Be(8);
        slot.Source.Should().Be(0xA);
        Send(slot, Vp8Packet(0xA, 102, 9000, 9, 3, keyFrame: false), 33_000).Out.SequenceNumber.Should().Be(102);
    }

    [Fact]
    public void Switching_source_keeps_numbers_continuous_and_time_moving_forward()
    {
        var slot = new SlotForwarder(SlotSsrc, MediaKind.Video, 90_000);
        slot.SetSource(0xA);
        Send(slot, Vp8Packet(0xA, 65534, 4_000_000_000, 32766, 254, keyFrame: true), 0);
        var last = Send(slot, Vp8Packet(0xA, 65535, 4_000_003_000, 32767, 255, keyFrame: false), 33_333);

        slot.SetSource(0xB);
        // The old source still plays until B sends a key frame; B's delta frames ask for one.
        Send(slot, Vp8Packet(0xB, 10, 500, 100, 9, keyFrame: false), 50_000).Result.Should().Be(ForwardResult.NeedKeyFrame);
        Send(slot, Vp8Packet(0xA, 0, 4_000_006_000, 0, 0, keyFrame: false), 66_666).Out.SequenceNumber.Should().Be(0, "wraps like A did");

        var switched = Send(slot, Vp8Packet(0xB, 11, 3000, 101, 10, keyFrame: true), 100_000);
        switched.Result.Should().Be(ForwardResult.Send);
        switched.Out.Ssrc.Should().Be(SlotSsrc);
        switched.Out.SequenceNumber.Should().Be(1, "one after the last number sent");
        // 33.3 ms after the last packet at 90 kHz: about 3000 ticks later than A's last timestamp.
        var tsStep = (int)(switched.Out.Timestamp - 4_000_006_000u);
        tsStep.Should().BeInRange(2900, 3100);
        switched.Vp8.PictureId.Should().Be(1, "PictureID continues after A's 0 (15-bit wrap)");
        switched.Vp8.Tl0PicIdx.Should().Be(1, "TL0PICIDX continues after A's 0");
        slot.Source.Should().Be(0xB);

        Send(slot, Vp8Packet(0xA, 1, 4_000_009_000, 1, 1, keyFrame: true), 110_000).Result.Should().Be(ForwardResult.Drop, "A is no longer the source");
        var next = Send(slot, Vp8Packet(0xB, 12, 6000, 102, 11, keyFrame: false), 133_000);
        next.Out.SequenceNumber.Should().Be(2);
        next.Out.Timestamp.Should().Be(switched.Out.Timestamp + 3000);
        next.Vp8.PictureId.Should().Be(2);
        last.Out.Ssrc.Should().Be(SlotSsrc);
    }

    [Fact]
    public void A_late_packet_from_before_the_switch_point_is_dropped()
    {
        var slot = new SlotForwarder(SlotSsrc, MediaKind.Video, 90_000);
        slot.SetSource(0xA);
        Send(slot, Vp8Packet(0xA, 200, 1000, 1, 1, keyFrame: true), 0);
        Send(slot, Vp8Packet(0xA, 199, 1000, 1, 1, keyFrame: false), 1000).Result.Should().Be(ForwardResult.Drop);
        var reordered = Send(slot, Vp8Packet(0xA, 202, 1000, 1, 1, keyFrame: false), 2000);
        Send(slot, Vp8Packet(0xA, 201, 1000, 1, 1, keyFrame: false), 3000).Out.SequenceNumber.Should().Be(201, "reordering after the switch is kept");
        reordered.Out.SequenceNumber.Should().Be(202);
    }

    [Fact]
    public void Audio_switches_at_once_and_stops_when_the_source_is_cleared()
    {
        var slot = new SlotForwarder(SlotSsrc, MediaKind.Audio, 48_000);
        slot.SetSource(0xA);
        Send(slot, OpusPacket(0xA, 1, 960), 0, vp8: false).Out.SequenceNumber.Should().Be(1);
        slot.SetSource(0xB);
        var b = Send(slot, OpusPacket(0xB, 900, 77_000), 20_000, vp8: false);
        b.Result.Should().Be(ForwardResult.Send);
        b.Out.SequenceNumber.Should().Be(2);
        b.Out.Timestamp.Should().Be(960u + 960u, "20 ms at 48 kHz");

        slot.SetSource(0);
        Send(slot, OpusPacket(0xB, 901, 78_000), 40_000, vp8: false).Result.Should().Be(ForwardResult.Drop);
    }

    [Fact]
    public void The_cache_answers_a_nack_with_an_rtx_packet_carrying_the_original_sequence_number()
    {
        var cache = new PacketCache(8);
        var packet = Vp8Packet(SlotSsrc, 42, 9000, 5, 5, keyFrame: true);
        cache.Store(packet, 42, 123);
        cache.Find(41, out _).IsEmpty.Should().BeTrue();

        var found = cache.Find(42, out var sentAt).ToArray();
        sentAt.Should().Be(123);
        var rtx = new byte[PacketCache.MaxPacket];
        var length = Rtx.Wrap(found, rtx, 0x0BADBEEF, 97, 7);
        var header = RtpHeader.Parse(rtx.AsSpan(0, length));
        header.Ssrc.Should().Be(0x0BADBEEFu);
        header.PayloadType.Should().Be(97);
        header.SequenceNumber.Should().Be(7);
        header.Timestamp.Should().Be(9000u);
        BinaryPrimitives.ReadUInt16BigEndian(rtx.AsSpan(header.PayloadOffset)).Should().Be(42);
        rtx.AsSpan(header.PayloadOffset + 2, header.PayloadLength - 2).ToArray()
            .Should().Equal(packet.AsSpan(RtpHeader.Parse(packet).PayloadOffset).ToArray());

        // Overwritten after a full turn of the ring.
        cache.Store(Vp8Packet(SlotSsrc, 50, 1, 1, 1, false), 50, 0);
        cache.Find(42, out _).IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Key_frame_requests_to_a_sender_are_merged_to_one_per_half_second()
    {
        var clock = new ManualClock();
        var requests = new KeyFrameRequests(clock);
        requests.Due().Should().BeTrue();
        requests.Due().Should().BeFalse();
        clock.Advance(TimeSpan.FromMilliseconds(499));
        requests.Due().Should().BeFalse();
        clock.Advance(TimeSpan.FromMilliseconds(2));
        requests.Due().Should().BeTrue();
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks = 1;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
