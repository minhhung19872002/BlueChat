using System.Buffers.Binary;
using BlueChat.Media.Rtp;

namespace BlueChat.Media.Recording.Tests;

public sealed class EbmlTests
{
    [Theory]
    [InlineData(0UL, new byte[] { 0x80 })]
    [InlineData(126UL, new byte[] { 0xFE })]
    [InlineData(127UL, new byte[] { 0x40, 0x7F })] // 0xFF alone would read as "unknown size"
    [InlineData(16382UL, new byte[] { 0x7F, 0xFE })]
    [InlineData(16383UL, new byte[] { 0x20, 0x3F, 0xFF })]
    public void Sizes_use_the_shortest_vint_and_never_the_reserved_all_ones(ulong value, byte[] expected) => Ebml.Size(value).Should().Equal(expected);

    [Fact]
    public void A_fixed_length_size_keeps_its_room_for_patching() => Ebml.Size(5, 8).Should().Equal(0x01, 0, 0, 0, 0, 0, 0, 5);

    [Fact]
    public void Ids_keep_their_marker_bits() => Ebml.Id(MatroskaIds.Segment).Should().Equal(0x18, 0x53, 0x80, 0x67);
}

public sealed class Vp8AssemblerTests
{
    private static byte[] Packet(ushort sequence, uint timestamp, bool marker, bool start, bool keyFrame, byte[] data)
    {
        // RFC 7741 descriptor: X=1, S, PID=0; I=1 with a 15-bit picture ID.
        var descriptor = new byte[] { (byte)(0x80 | (start ? 0x10 : 0)), 0x80, 0x80, 0x01 };
        var payload = start ? [.. descriptor, (byte)(keyFrame ? 0x00 : 0x01), .. data] : descriptor.Concat(data).ToArray();
        var buffer = new byte[12 + payload.Length];
        var writer = new RtpPacketWriter(buffer, new RtpHeaderFields(marker, 96, sequence, timestamp, 0x1234));
        writer.WritePayload(payload);
        return buffer[..writer.Finish()];
    }

    /// <summary>A key frame's start: the 3-byte tag (P bit 0), start code, 640×360.</summary>
    private static readonly byte[] KeyHeader = [0x00, 0x00, 0x9D, 0x01, 0x2A, 0x80, 0x02, 0x68, 0x01];

    [Fact]
    public void Packets_of_a_frame_join_without_their_descriptors_and_a_key_frame_gives_its_size()
    {
        var assembler = new Vp8Assembler();
        assembler.Push(Packet(10, 3000, false, true, true, [.. KeyHeader, 1, 2])).Should().BeNull();
        assembler.Push(Packet(11, 3000, false, false, true, [3, 4])).Should().BeNull();
        var frame = assembler.Push(Packet(12, 3000, true, false, true, [5]))!;
        frame.KeyFrame.Should().BeTrue();
        frame.Data.Should().Equal([0x00, .. KeyHeader, 1, 2, 3, 4, 5]);
        (frame.Width, frame.Height).Should().Be((640, 360));
        frame.RtpTime.Should().Be(3000);
    }

    [Fact]
    public void After_a_loss_nothing_is_written_until_the_next_key_frame()
    {
        var assembler = new Vp8Assembler();
        assembler.Push(Packet(1, 0, true, true, true, [.. KeyHeader])).Should().NotBeNull();
        assembler.Push(Packet(2, 3000, true, true, false, [9])).Should().NotBeNull();
        // Packet 3 is lost: a frame split over 4–5 loses its first half…
        assembler.Push(Packet(5, 9000, true, false, false, [7])).Should().BeNull();
        // …and the whole frames after it refer to what was lost.
        assembler.Push(Packet(6, 12000, true, true, false, [8])).Should().BeNull();
        var key = assembler.Push(Packet(7, 15000, true, true, true, [.. KeyHeader]));
        key.Should().NotBeNull();
        key!.KeyFrame.Should().BeTrue();
        assembler.Push(Packet(8, 18000, true, true, false, [1])).Should().NotBeNull();
    }

    [Fact]
    public void A_packet_that_makes_no_sense_costs_its_frame_and_not_the_recording()
    {
        // BUG-371: a VP8 descriptor that says more follows than there is ended the whole recording.
        var assembler = new Vp8Assembler();
        assembler.Push(Packet(1, 3000, marker: true, start: true, keyFrame: true, KeyHeader)).Should().NotBeNull();
        assembler.Push([0x80, 96, 0, 2, 0, 0, 0x17, 0x70, 0, 0, 0, 1, 0xFC]).Should().BeNull();
        assembler.WaitingForKeyFrame.Should().BeTrue();
        assembler.Push(Packet(3, 9000, marker: true, start: true, keyFrame: false, [1, 2])).Should().BeNull();
        assembler.Push(Packet(4, 12000, marker: true, start: true, keyFrame: true, KeyHeader)).Should().NotBeNull();
    }

    [Fact]
    public void Sequence_numbers_and_timestamps_keep_counting_across_their_wrap()
    {
        var assembler = new Vp8Assembler();
        var first = assembler.Push(Packet(65535, uint.MaxValue - 1499, true, true, true, [.. KeyHeader]))!;
        var second = assembler.Push(Packet(0, 1500, true, true, false, [2]))!;
        second.Should().NotBeNull("65535 → 0 is not a gap");
        (second.RtpTime - first.RtpTime).Should().Be(3000);
    }
}

public sealed class WebmWriterTests
{
    /// <summary>A minimal EBML reader for the checks: (id, size, data offset) of each top-level child in a range.</summary>
    private static List<(uint Id, long Size, long Data)> Children(byte[] file, long from, long to)
    {
        var list = new List<(uint, long, long)>();
        var at = from;
        while (at < to)
        {
            var idLength = 1;
            while ((file[at] & (0x80 >> (idLength - 1))) == 0)
            {
                idLength++;
            }

            uint id = 0;
            for (var i = 0; i < idLength; i++)
            {
                id = id << 8 | file[at + i];
            }

            at += idLength;
            var sizeLength = 1;
            while ((file[at] & (0x80 >> (sizeLength - 1))) == 0)
            {
                sizeLength++;
            }

            long size = file[at] & (0xFF >> sizeLength);
            for (var i = 1; i < sizeLength; i++)
            {
                size = size << 8 | file[at + i];
            }

            at += sizeLength;
            list.Add((id, size, at));
            at += size;
        }

        return list;
    }

    [Fact]
    public void A_finished_file_has_its_sizes_duration_and_cues_pointing_at_key_frame_clusters()
    {
        using var stream = new MemoryStream();
        var writer = new WebmWriter(stream, new Vp8Track(640, 360));
        for (var i = 0; i < 90; i++)
        {
            writer.Write(i * 33, i % 30 == 0, new byte[] { (byte)i, 1, 2, 3 });
        }

        writer.Finish(33);
        var file = stream.ToArray();
        var top = Children(file, 0, file.Length);
        top.Select(e => e.Id).Should().Equal(MatroskaIds.Ebml, MatroskaIds.Segment);
        var segment = top[1];
        (segment.Data + segment.Size).Should().Be(file.Length, "the segment's size was filled in");

        var inside = Children(file, segment.Data, segment.Data + segment.Size);
        inside.Select(e => e.Id).Should().StartWith([MatroskaIds.SeekHead, MatroskaIds.Info, MatroskaIds.Tracks]);
        inside.Count(e => e.Id == MatroskaIds.Cluster).Should().Be(3, "one cluster per key frame, one every 30 frames");

        var info = inside.Single(e => e.Id == MatroskaIds.Info);
        var duration = Children(file, info.Data, info.Data + info.Size).Single(e => e.Id == MatroskaIds.Duration);
        BinaryPrimitives.ReadDoubleBigEndian(file.AsSpan((int)duration.Data, 8)).Should().Be(89 * 33 + 33);

        var cues = inside.Single(e => e.Id == MatroskaIds.Cues);
        var points = Children(file, cues.Data, cues.Data + cues.Size);
        points.Should().HaveCount(3);
        foreach (var point in points)
        {
            var positions = Children(file, point.Data, point.Data + point.Size).Single(e => e.Id == MatroskaIds.CueTrackPositions);
            var clusterPosition = Children(file, positions.Data, positions.Data + positions.Size).Single(e => e.Id == MatroskaIds.CueClusterPosition);
            long position = 0;
            for (var i = 0; i < clusterPosition.Size; i++)
            {
                position = position << 8 | file[clusterPosition.Data + i];
            }

            BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)(segment.Data + position), 4)).Should().Be(MatroskaIds.Cluster);
        }

        // The SeekHead's entry for Cues points at them.
        var seekHead = inside.Single(e => e.Id == MatroskaIds.SeekHead);
        var seeks = Children(file, seekHead.Data, seekHead.Data + seekHead.Size);
        var cuesSeek = seeks.Select(s => Children(file, s.Data, s.Data + s.Size))
            .Single(s => file[s[0].Data] == 0x1C);
        var cuesPosition = BinaryPrimitives.ReadInt64BigEndian(file.AsSpan((int)cuesSeek[1].Data, 8));
        // Positions are from the start of the Segment's data to the element's ID (4 octets for Cues, then its size).
        var cuesElementStart = cues.Data - Ebml.Size((ulong)cues.Size).Length - 4;
        (segment.Data + cuesPosition).Should().Be(cuesElementStart);
    }

    [Fact]
    public void Opus_carries_its_identification_header_and_codec_delay()
    {
        WebmWriter.OpusHead().Should().Equal([.. "OpusHead"u8.ToArray(), 1, 2, 0x38, 0x01, 0x80, 0xBB, 0, 0, 0, 0, 0]);
        using var stream = new MemoryStream();
        var writer = new WebmWriter(stream, new OpusTrack());
        for (var i = 0; i < 400; i++)
        {
            writer.Write(i * 20, true, new byte[] { 0xFC, (byte)i });
        }

        writer.Finish(20);
        var file = stream.ToArray();
        var segment = Children(file, 0, file.Length)[1];
        Children(file, segment.Data, segment.Data + segment.Size).Count(e => e.Id == MatroskaIds.Cluster).Should().Be(2, "audio starts a cluster every 5 s");
    }
}
