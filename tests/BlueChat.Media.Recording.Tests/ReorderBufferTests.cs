using BlueChat.Media.Recording;

namespace BlueChat.Media.Recording.Tests;

/// <summary>Packets back in order before frames are assembled (docs/00 D45).</summary>
public sealed class ReorderBufferTests
{
    private static byte[] Packet(ushort sequence) => [0x80, 96, (byte)(sequence >> 8), (byte)sequence, 0, 0, 0, 0, 0, 0, 0, 1];

    private static ushort[] Sequences(List<(byte[] Packet, long Arrival)> released) =>
        released.Select(p => (ushort)(p.Packet[2] << 8 | p.Packet[3])).ToArray();

    [Fact]
    public void In_order_packets_go_on_at_once_and_a_retransmitted_one_takes_its_place()
    {
        var buffer = new ReorderBuffer();
        Sequences(buffer.Add(Packet(10), 0)).Should().Equal(10);
        Sequences(buffer.Add(Packet(12), 20_000)).Should().BeEmpty("11 may still come");
        Sequences(buffer.Add(Packet(13), 40_000)).Should().BeEmpty();
        Sequences(buffer.Add(Packet(11), 90_000)).Should().Equal((ushort)11, (ushort)12, (ushort)13);
    }

    [Fact]
    public void A_packet_that_never_comes_is_given_up_after_the_hold_time_and_a_late_one_or_a_duplicate_is_dropped()
    {
        var buffer = new ReorderBuffer(holdMicros: 300_000);
        buffer.Add(Packet(1), 0);
        buffer.Add(Packet(3), 10_000).Should().BeEmpty();
        Sequences(buffer.Add(Packet(4), 310_001)).Should().Equal((ushort)3, (ushort)4);
        buffer.Add(Packet(2), 320_000).Should().BeEmpty();
        buffer.Add(Packet(4), 330_000).Should().BeEmpty();
        buffer.Dropped.Should().Be(2);
    }

    [Fact]
    public void Sequence_numbers_wrap_and_the_rest_is_flushed_in_order_at_the_end()
    {
        var buffer = new ReorderBuffer();
        Sequences(buffer.Add(Packet(65534), 0)).Should().Equal(65534);
        Sequences(buffer.Add(Packet(65535), 1)).Should().Equal(65535);
        Sequences(buffer.Add(Packet(1), 2)).Should().BeEmpty();
        Sequences(buffer.Add(Packet(0), 3)).Should().Equal((ushort)0, (ushort)1);
        buffer.Add(Packet(5), 4);
        buffer.Add(Packet(3), 5);
        Sequences(buffer.Flush()).Should().Equal((ushort)3, (ushort)5);
    }
}
