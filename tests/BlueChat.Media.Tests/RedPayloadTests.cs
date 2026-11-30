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
}
