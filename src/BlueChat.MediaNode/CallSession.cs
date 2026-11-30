using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using BlueChat.Media;
using BlueChat.Media.Ice;
using BlueChat.Media.Rtp;
using BlueChat.Media.Rtp.Payload;
using BlueChat.Media.Rtp.Rtcp;
using BlueChat.Media.Sdp;
using BlueChat.Media.Transport;

namespace BlueChat.MediaNode;

/// <summary>
/// One participant's connection on this node: their <see cref="PeerTransport"/> (one RTCPeerConnection, spec §6.8), what
/// their SDP says (payload types, sections, header extension ids), the RTX stream and packet cache of each video slot,
/// and RTCP: NACKs answered from the cache, PLI/FIR passed to the slot's sender (merged).
/// </summary>
public sealed class CallSession : IDisposable
{
    private readonly object _send = new();
    private readonly byte[] _out = new byte[PacketCache.MaxPacket + 64];
    private readonly byte[] _rtx = new byte[PacketCache.MaxPacket + 64];
    private readonly Dictionary<uint, VideoSlotState> _videoSlots = [];
    private readonly Dictionary<string, (MediaKind Kind, bool Sends)> _sections = new(StringComparer.Ordinal);

    public CallSession(CallRoom room, Participant participant, PeerTransport transport, string displayName)
    {
        Room = room;
        Participant = participant;
        Transport = transport;
        DisplayName = displayName;
        transport.RtpReceived += OnRtp;
        transport.RtcpReceived += OnRtcp;
    }

    public CallRoom Room { get; }

    public Participant Participant { get; }

    public PeerTransport Transport { get; }

    public string DisplayName { get; }

    public int AudioPt { get; private set; } = -1;

    public int VideoPt { get; private set; } = -1;

    public int RtxPt { get; private set; } = -1;

    public byte MidExtensionId { get; private set; }

    public byte AudioLevelExtensionId { get; private set; }

    public long Received { get; private set; }

    public long Sent { get; private set; }

    public long Retransmitted { get; private set; }

    /// <summary>Answers an offer (first one or a renegotiation): every audio section carries an audio slot, every video section a video slot.</summary>
    public SdpSession Answer(SdpSession offer, IceCredentials localIce, MediaNodeHost host, IReadOnlyList<SdpCandidate> candidates)
    {
        var audioSlots = Participant.AudioSlots;
        var videoCount = offer.Media.Count(m => m.Kind == "video" && !m.IsRejected);
        var videoSlots = Room.Room.EnsureVideoSlots(Participant.Id, videoCount);
        var sendStreams = new Dictionary<string, SdpSendStream>(StringComparer.Ordinal);
        int audioIndex = 0, videoIndex = 0;
        lock (_send)
        {
            _sections.Clear();
            foreach (var m in offer.Media.Where(m => !m.IsRejected && m.Mid is not null))
            {
                var sends = m.EffectiveDirection is SdpDirection.SendRecv or SdpDirection.SendOnly;
                if (m.Kind == "audio" && audioIndex < audioSlots.Count)
                {
                    sendStreams[m.Mid!] = new SdpSendStream(audioSlots[audioIndex++].Ssrc, null, "bluechat", "bluechat", $"audio-{audioIndex}");
                    _sections[m.Mid!] = (MediaKind.Audio, sends);
                }
                else if (m.Kind == "video" && videoIndex < videoSlots.Count)
                {
                    var slot = videoSlots[videoIndex++];
                    if (!_videoSlots.TryGetValue(slot.Ssrc, out var state))
                    {
                        state = new VideoSlotState(slot, NewSsrc());
                        _videoSlots[slot.Ssrc] = state;
                    }

                    sendStreams[m.Mid!] = new SdpSendStream(slot.Ssrc, state.RtxSsrc, "bluechat", "bluechat", $"video-{videoIndex}");
                    _sections[m.Mid!] = (MediaKind.Video, sends);
                }
            }
        }

        var answer = JsepAnswerer.CreateAnswer(offer, new SdpAnswerOptions
        {
            IceUfrag = localIce.Ufrag,
            IcePwd = localIce.Pwd,
            Fingerprint = new SdpFingerprint("sha-256", host.Node.Certificate.Fingerprint),
            Candidates = candidates,
            // One codec per kind for everyone: the SFU forwards, it never transcodes (VP8 has the rewrite support, D33).
            Codecs = [SdpCodecPreference.Opus, SdpCodecPreference.Vp8],
            HeaderExtensions = new HashSet<string>(StringComparer.Ordinal) { RtpExtensions.MidUri, RtpExtensions.AudioLevelUri },
            RtcpFeedback = new HashSet<string>(StringComparer.Ordinal) { "nack", "nack pli", "ccm fir" },
            SendStreams = sendStreams,
        });
        Learn(answer);
        PublishDeclared(offer);
        return answer;
    }

    private void Learn(SdpSession answer)
    {
        foreach (var m in answer.Media.Where(m => !m.IsRejected))
        {
            foreach (var ext in m.Extmaps)
            {
                if (ext.Uri == RtpExtensions.MidUri)
                {
                    MidExtensionId = (byte)ext.Id;
                }
                else if (ext.Uri == RtpExtensions.AudioLevelUri && m.Kind == "audio")
                {
                    AudioLevelExtensionId = (byte)ext.Id;
                }
            }

            if (m.Kind == "audio" && AudioPt < 0)
            {
                AudioPt = m.RtpMaps.First(r => r.EncodingName.Equals("opus", StringComparison.OrdinalIgnoreCase)).PayloadType;
            }
            else if (m.Kind == "video" && VideoPt < 0)
            {
                var codec = m.RtpMaps.First(r => !r.EncodingName.Equals("rtx", StringComparison.OrdinalIgnoreCase));
                VideoPt = codec.PayloadType;
                RtxPt = m.RtpMaps.FirstOrDefault(r => r.EncodingName.Equals("rtx", StringComparison.OrdinalIgnoreCase)
                                                      && m.FmtpOf(r.PayloadType)?.Contains($"apt={VideoPt}", StringComparison.Ordinal) == true)?.PayloadType ?? -1;
            }
        }
    }

    /// <summary>Streams the offer declares with a=ssrc (the primary SSRC of an FID group for video).</summary>
    private void PublishDeclared(SdpSession offer)
    {
        foreach (var m in offer.Media.Where(m => !m.IsRejected && m.EffectiveDirection is SdpDirection.SendRecv or SdpDirection.SendOnly))
        {
            var kind = m.Kind == "audio" ? MediaKind.Audio : MediaKind.Video;
            var repair = m.SsrcGroups.Where(g => g.Semantics == "FID" && g.Ssrcs.Count == 2).Select(g => g.Ssrcs[1]).ToHashSet();
            foreach (var ssrc in m.Ssrcs.Select(s => s.Ssrc).Distinct().Where(s => !repair.Contains(s)).Take(1))
            {
                Room.Room.Publish(Participant.Id, ssrc, kind);
            }
        }
    }

    private void OnRtp(PeerTransport t, Span<byte> packet)
    {
        if (!RtpHeader.TryParse(packet, out var header, out _))
        {
            return;
        }

        Received++;
        if (header.PayloadType == RtxPt)
        {
            return; // upstream retransmissions: the SFU does not ask senders for them yet (D33 lát 5)
        }

        if (Room.Room.PublicationOf(header.Ssrc) is null)
        {
            LearnFromMid(packet, header);
        }

        var isVideo = header.PayloadType == VideoPt;
        var level = -1;
        if (!isVideo && AudioLevelExtensionId != 0 && HeaderExtensionReader.TryFind(packet, header, AudioLevelExtensionId, out var element))
        {
            level = RtpExtensions.ReadAudioLevel(packet.Slice(element.Offset, element.Length)).Level;
        }

        var key = isVideo && Vp8.ReadFrameInfo(packet.Slice(header.PayloadOffset, header.PayloadLength)).IsKeyFrame;
        // Header extension ids are per connection: blank them (all padding) so no receiver misreads another's ids.
        if (header.Extension && header.ExtensionLength > 0)
        {
            packet.Slice(header.ExtensionOffset, header.ExtensionLength).Clear();
        }

        if (Room.Room.OnRtp(Participant.Id, packet, key, isVideo, level, Room.DeliverDelegate))
        {
            RequestKeyFrame(header.Ssrc);
        }
    }

    /// <summary>No a=ssrc in the offer (simulcast, some browsers): the MID header extension names the section.</summary>
    private void LearnFromMid(ReadOnlySpan<byte> packet, in RtpHeader header)
    {
        if (MidExtensionId == 0 || !HeaderExtensionReader.TryFind(packet, header, MidExtensionId, out var element))
        {
            return;
        }

        var mid = Encoding.ASCII.GetString(packet.Slice(element.Offset, element.Length));
        (MediaKind Kind, bool Sends) section;
        lock (_send)
        {
            if (!_sections.TryGetValue(mid, out section) || !section.Sends)
            {
                return;
            }
        }

        Room.Room.Publish(Participant.Id, header.Ssrc, section.Kind);
    }

    /// <summary>A rewritten packet for this receiver on one of its slots.</summary>
    internal void Deliver(SlotForwarder slot, ReadOnlySpan<byte> packet)
    {
        lock (_send)
        {
            var pt = slot.Kind == MediaKind.Audio ? AudioPt : VideoPt;
            if (pt < 0 || packet.Length + Transport.SendOverhead > _out.Length)
            {
                return;
            }

            packet.CopyTo(_out);
            RtpHeader.WritePayloadType(_out, (byte)pt);
            if (slot.Kind == MediaKind.Video && _videoSlots.TryGetValue(slot.Ssrc, out var state))
            {
                var header = RtpHeader.Parse(_out.AsSpan(0, packet.Length));
                state.Cache.Store(_out.AsSpan(0, packet.Length), header.SequenceNumber, Room.Clock.GetTimestamp());
            }

            if (Transport.SendRtp(_out, packet.Length))
            {
                Sent++;
            }
        }
    }

    private void OnRtcp(PeerTransport t, Span<byte> packet)
    {
        Span<ushort> lost = stackalloc ushort[Nack.MaxPairs * 17];
        try
        {
            foreach (var p in new RtcpCompoundReader(packet))
            {
                if (p.PacketType is not (RtcpPacketType.PayloadFeedback or RtcpPacketType.TransportFeedback))
                {
                    continue;
                }

                var bytes = p.Slice(packet);
                var fb = FeedbackHeader.Read(bytes);
                if (fb.IsNack)
                {
                    var n = Nack.ReadLost(fb.Fci(bytes), lost);
                    Retransmit(fb.MediaSsrc, lost[..n]);
                }
                else if (fb.IsPli)
                {
                    Room.KeyFrameFor(Participant, fb.MediaSsrc);
                }
                else if (fb.IsFir)
                {
                    var fci = fb.Fci(bytes);
                    for (var i = 0; i < Fir.Count(fci); i++)
                    {
                        Room.KeyFrameFor(Participant, Fir.Get(fci, i).Ssrc);
                    }
                }
            }
        }
        catch (RtpParseException)
        {
            // Malformed RTCP from the browser: the rest of this compound packet is ignored.
        }
    }

    private void Retransmit(uint slotSsrc, ReadOnlySpan<ushort> lost)
    {
        lock (_send)
        {
            if (!_videoSlots.TryGetValue(slotSsrc, out var state) || RtxPt < 0)
            {
                return;
            }

            foreach (var seq in lost)
            {
                var original = state.Cache.Find(seq, out _);
                if (original.IsEmpty)
                {
                    continue;
                }

                var length = Rtx.Wrap(original, _rtx, state.RtxSsrc, (byte)RtxPt, state.NextRtxSequence++);
                if (length > 0 && length + Transport.SendOverhead <= _rtx.Length && Transport.SendRtp(_rtx, length))
                {
                    Retransmitted++;
                }
            }
        }
    }

    /// <summary>Sends a PLI for one of this participant's own streams (they are the sender).</summary>
    internal void SendPli(uint mediaSsrc)
    {
        lock (_send)
        {
            var reporter = Participant.AudioSlots[0].Ssrc;
            _out[0] = 0x80;
            _out[1] = RtcpPacketType.ReceiverReport;
            BinaryPrimitives.WriteUInt16BigEndian(_out.AsSpan(2), 1);
            BinaryPrimitives.WriteUInt32BigEndian(_out.AsSpan(4), reporter);
            var n = 8 + Pli.Write(_out.AsSpan(8), reporter, mediaSsrc);
            Transport.SendRtcp(_out, n);
        }
    }

    private void RequestKeyFrame(uint senderSsrc) => Room.KeyFrameFromSender(Participant.Id, senderSsrc);

    public void Dispose()
    {
        Transport.RtpReceived -= OnRtp;
        Transport.RtcpReceived -= OnRtcp;
        Transport.Dispose();
    }

    private static uint NewSsrc() => BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4)) | 1;

    private sealed class VideoSlotState(SlotForwarder slot, uint rtxSsrc)
    {
        public SlotForwarder Slot { get; } = slot;

        public uint RtxSsrc { get; } = rtxSsrc;

        public ushort NextRtxSequence { get; set; } = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue);

        public PacketCache Cache { get; } = new();
    }
}
