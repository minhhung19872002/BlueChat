namespace BlueChat.Media.Tests;

public sealed class RedPayloadTests
{
    /// <summary>RFC 2198 §3 example shape: one redundant block (F=1, PT 111, offset 960, length 3), then the primary (PT 111).</summary>
    private static byte[] Red(byte[] redundant, byte[] primary)
    {
        var header = new byte[] { 0x80 | 111, (byte)(960 >> 6), (byte)(((960 & 0x3F) << 2) | (redundant.Length >> 8)), (byte)redundant.Length, 111 };
        return [.. header, .. redundant, .. primary];
    }

    [Fact]
    public void The_primary_block_is_found_after_the_redundant_ones()
    {
        var payload = Red([1, 2, 3], [9, 8, 7, 6]);
        RedPayload.TryPrimary(payload, out var offset, out var length).Should().BeTrue();
        payload.AsSpan(offset, length).ToArray().Should().Equal(9, 8, 7, 6);

        RedPayload.TryPrimary([111, 5, 5], out offset, out length).Should().BeTrue("only a primary block");
        (offset, length).Should().Be((1, 2));
    }

    [Fact]
    public void Block_types_are_rewritten_and_malformed_payloads_refused()
    {
        var payload = Red([1, 2, 3], [9, 8]);
        RedPayload.RewriteBlockTypes(payload, 109).Should().BeTrue();
        (payload[0] & 0x7F).Should().Be(109);
        (payload[0] & 0x80).Should().Be(0x80, "the F bit stays");
        payload[4].Should().Be(109);
        payload.AsSpan(5).ToArray().Should().Equal([1, 2, 3, 9, 8], "data untouched");

        RedPayload.TryPrimary([0x80 | 111, 0, 0], out _, out _).Should().BeFalse("truncated header");
        RedPayload.TryPrimary([0x80 | 111, 0, 0, 50, 111, 1], out _, out _).Should().BeFalse("redundant block longer than the payload");
        RedPayload.TryPrimary([], out _, out _).Should().BeFalse();
    }

    [Fact]
    public void Blocks_are_read_with_their_timestamp_offsets_and_the_primary_last()
    {
        Span<(uint, int, int)> blocks = stackalloc (uint, int, int)[RedPayload.MaxBlocks + 1];
        var payload = Red([1, 2, 3], [9, 8, 7, 6]);
        RedPayload.ReadBlocks(payload, blocks).Should().Be(2);
        blocks[0].Should().Be((960u, 5, 3));
        blocks[1].Should().Be((0u, 8, 4));
        RedPayload.ReadBlocks([0x80 | 111, 0, 0, 50, 111, 1], blocks).Should().Be(-1, "a block longer than the payload");
    }

    [Fact]
    public void A_receiver_gets_two_frames_back_including_one_the_sender_s_red_recovered()
    {
        var history = new RedHistory();
        history.Add(1000, [1]);
        // Frame 1960 was lost on the way up; the packet at 2920 carried it as its redundant block.
        history.Add(1960, [2]);
        history.Add(1960, [99]); // the same frame again changes nothing
        Span<(uint, byte[], int)> back = new (uint, byte[], int)[RedHistory.Depth];
        var n = history.Before(2920, back);
        n.Should().Be(2);
        back[0].Item1.Should().Be(1920u, "oldest first");
        back[0].Item2[0].Should().Be(1);
        back[1].Item1.Should().Be(960u);
        back[1].Item2[0].Should().Be(2);

        var dest = new byte[64];
        var length = RedPayload.Write(dest, 111, back[..n], [7, 7]);
        Span<(uint, int, int)> blocks = stackalloc (uint, int, int)[RedPayload.MaxBlocks + 1];
        RedPayload.ReadBlocks(dest.AsSpan(0, length), blocks).Should().Be(3);
        blocks[0].Item1.Should().Be(1920u);
        blocks[1].Item1.Should().Be(960u);
        dest.AsSpan(blocks[2].Item2, blocks[2].Item3).ToArray().Should().Equal(7, 7);
        RedPayload.TryPrimary(dest.AsSpan(0, length), out var offset, out var primary).Should().BeTrue();
        dest.AsSpan(offset, primary).ToArray().Should().Equal(7, 7);

        history.Add(2920, [3]);
        history.Add(3880, [4]);
        history.Before(4840, back).Should().Be(2);
        back[0].Item2[0].Should().Be(3, "the oldest frame went");
        history.Before(3880 + 0x4000, back).Should().Be(0, "too far back for a 14-bit offset");
        history.Clear();
        history.Before(4840, back).Should().Be(0);
    }
}
