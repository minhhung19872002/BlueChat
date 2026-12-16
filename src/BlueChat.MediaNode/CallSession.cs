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
    private string? _screenMid;

    // Upstream (this participant as sender): receive statistics for receiver reports, NACKs for lost video, RTX → primary.
    private readonly object _up = new();
    private readonly Dictionary<uint, Upstream> _upstream = [];
    private readonly Dictionary<uint, uint> _rtxToPrimary = [];
    private readonly byte[] _unwrapped = new byte[PacketCache.MaxPacket + 64];
    private readonly byte[] _rtcpOut = new byte[1500];
    private long _lastReportTicks;

    private readonly UplinkWindow _uplinkAudio = new();

    private sealed class Upstream(uint ssrc, MediaKind kind)
    {
        public MediaKind Kind { get; } = kind;

        public ReceiveStats Stats { get; } = new(ssrc, kind == MediaKind.Audio ? 48_000 : 90_000);

        public NackGenerator? Nacks { get; } = kind == MediaKind.Video ? new NackGenerator() : null;

        /// <summary>Packets at the last report: a second without any (muted) says nothing about the network.</summary>
        public long ReceivedAtReport { get; set; }
    }

    public CallSession(CallRoom room, Participant participant, PeerTransport transport, string displayName)
    {
        Room = room;
        Participant = participant;
        Transport = transport;
        Bwe = new DownstreamBwe();
        Downlink = new DownlinkController(Bwe, room.Clock);
        DisplayName = displayName;
        transport.RtpReceived += OnRtp;
        transport.RtcpReceived += OnRtcp;
    }

    public CallRoom Room { get; }

    /// <summary>
    /// The estimate of this participant's downlink from their transport-cc feedback (spec §6.5, docs/00 D35): it decides
    /// each second which layer every tile they watch gets.
    /// </summary>
    public DownstreamBwe Bwe { get; }

    /// <summary>The allocation, probing and audio redundancy for their downlink.</summary>
    public DownlinkController Downlink { get; }

    /// <summary>What their tiles would cost at the layers they asked for, plus audio (bps).</summary>
    public long Desired => Downlink.Desired;

    /// <summary>Probe packets sent (RTX copies paced with the media).</summary>
    public long ProbePackets { get; private set; }

    /// <summary>The audio the node sends them now (bps): what their audio slots carry, half again with two frames of RED.</summary>
    private long AudioNow() =>
        Participant.AudioSlots.Sum(slot => slot.Source == 0 ? 0 : Room.Room.RateOf(slot.Source)) * (Downlink.RedDepth + 1) / 2;

    private ushort _tccSequence = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue);
    private (int Cluster, long TargetBps, long StartUs, long Bytes, int Packets) _probe = (-1, 0, 0, 0, 0);
    private const int ProbePacketCount = 15;

    public Participant Participant { get; }

    public PeerTransport Transport { get; }

    /// <summary>Changed by a Rename from the API (T-664).</summary>
    public string DisplayName { get; internal set; }

    /// <summary>The person (the ticket's subject, N format); differs from the participant id on their second device (T-718).</summary>
    public string UserId { get; internal set; } = "";

    public int AudioPt { get; private set; } = -1;

    public int VideoPt { get; private set; } = -1;

    public int RtxPt { get; private set; } = -1;

    /// <summary>RED for Opus (RFC 2198) when this browser negotiated it, else −1.</summary>
    public int RedPt { get; private set; } = -1;

    /// <summary>Payload types inside the room (D35): every sender's Opus and RED are renumbered to these on arrival and to each
    /// receiver's own numbers on the way out.</summary>
    internal const byte RoomOpusPt = 111;
    internal const byte RoomRedPt = 63;

    /// <summary>"red/48000/2": redundant audio, so a lost packet is rebuilt from the next one (D35).</summary>
    private static readonly SdpCodecPreference Red = new("audio", "red", 48000, 2);

    public byte MidExtensionId { get; private set; }

    public byte AudioLevelExtensionId { get; private set; }

    public byte RidExtensionId { get; private set; }

    public byte RepairedRidExtensionId { get; private set; }

    public byte TransportCcExtensionId { get; private set; }

    // Transport-wide feedback for everything this browser sends (its congestion control sets its send rate from it).
    private readonly TwccRecorder _twcc = new();

    // Simulcast (RFC 8853): layer of each RID per section (order of a=simulcast send, smallest first), and its SSRC once seen.
    private readonly Dictionary<string, Dictionary<string, int>> _ridLayers = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Mid, string Rid), uint> _ridSsrcs = [];

    public long Received { get; private set; }

    public long Sent { get; private set; }

    public long Retransmitted { get; private set; }

    /// <summary>The last minute of this person's audio as it reached the node (T-242): loss and jitter averages, seconds with audio.</summary>
    public UplinkWindow.Summary? UplinkAudio()
    {
        lock (_up)
        {
            return _uplinkAudio.Summarise();
        }
    }

    /// <summary>What this sender's streams look like on arrival (for diagnostics): ssrc, packets, expected-minus-received.</summary>
    public IReadOnlyList<(uint Ssrc, long Received, int Lost, int MissingNow)> UpstreamStats()
    {
        lock (_up)
        {
            return _upstream.Values.Select(u => (u.Stats.Ssrc, u.Stats.Received, u.Stats.Peek().CumulativeLost, u.Nacks?.Missing ?? 0)).ToList();
        }
    }

    /// <summary>Answers an offer (first one or a renegotiation): every audio section carries an audio slot, every video section a video slot.</summary>
    public SdpSession Answer(SdpSession offer, IceCredentials localIce, MediaNodeHost host, IReadOnlyList<SdpCandidate> candidates, string? screenMid = null)
    {
        _screenMid = screenMid;
        var audioSlots = Participant.AudioSlots;
        // A section the browser only sends on (its shared screen) brings no slot down.
        static bool Receives(SdpMedia m) => m.EffectiveDirection is SdpDirection.SendRecv or SdpDirection.RecvOnly;
        var videoCount = offer.Media.Count(m => m.Kind == "video" && !m.IsRejected && Receives(m));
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
                else if (m.Kind == "video" && !Receives(m))
                {
                    _sections[m.Mid!] = (MediaKind.Video, sends);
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
            Codecs = [Red, SdpCodecPreference.Opus, SdpCodecPreference.Vp8],
            HeaderExtensions = new HashSet<string>(StringComparer.Ordinal)
            {
                RtpExtensions.MidUri, RtpExtensions.AudioLevelUri, RtpExtensions.RidUri, RtpExtensions.RepairedRidUri,
                RtpExtensions.TransportWideCcUri,
            },
            RtcpFeedback = new HashSet<string>(StringComparer.Ordinal) { "nack", "nack pli", "ccm fir", "transport-cc" },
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
                else if (ext.Uri == RtpExtensions.TransportWideCcUri)
                {
                    TransportCcExtensionId = (byte)ext.Id;
                }
                else if (ext.Uri == RtpExtensions.RidUri)
                {
                    RidExtensionId = (byte)ext.Id;
                }
                else if (ext.Uri == RtpExtensions.RepairedRidUri)
                {
                    RepairedRidExtensionId = (byte)ext.Id;
                }
                else if (ext.Uri == RtpExtensions.AudioLevelUri && m.Kind == "audio")
                {
                    AudioLevelExtensionId = (byte)ext.Id;
                }
            }

            if (m.Kind == "audio" && AudioPt < 0)
            {
                AudioPt = m.RtpMaps.First(r => r.EncodingName.Equals("opus", StringComparison.OrdinalIgnoreCase)).PayloadType;
                RedPt = m.RtpMaps.FirstOrDefault(r => r.EncodingName.Equals("red", StringComparison.OrdinalIgnoreCase))?.PayloadType ?? -1;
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
            if (m.Mid is not null && m.Simulcast is { Send.Count: > 0 } simulcast)
            {
                // Layers in the order the browser lists them: our client sends quarter, half, full (smallest first).
                var layers = simulcast.Send.Select((alternatives, i) => (Rid: alternatives[0].Id, Layer: i)).ToDictionary(x => x.Rid, x => x.Layer, StringComparer.Ordinal);
                lock (_send)
                {
                    _ridLayers[m.Mid] = layers;
                }
            }

            var kind = m.Kind == "audio" ? MediaKind.Audio : MediaKind.Video;
            var repair = m.SsrcGroups.Where(g => g.Semantics == "FID" && g.Ssrcs.Count == 2).Select(g => g.Ssrcs[1]).ToHashSet();
            lock (_up)
            {
                foreach (var group in m.SsrcGroups.Where(g => g.Semantics == "FID" && g.Ssrcs.Count == 2))
                {
                    _rtxToPrimary[group.Ssrcs[1]] = group.Ssrcs[0];
                }
            }

            foreach (var ssrc in m.Ssrcs.Select(s => s.Ssrc).Distinct().Where(s => !repair.Contains(s)).Take(1))
            {
                Room.Room.Publish(Participant.Id, ssrc, kind, isScreen: m.Mid is not null && m.Mid == _screenMid);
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
        var now = Room.Clock.GetTimestamp();
        if (TransportCcExtensionId != 0 && HeaderExtensionReader.TryFind(packet, header, TransportCcExtensionId, out var tcc))
        {
            lock (_up)
            {
                _twcc.Record(RtpExtensions.ReadTransportSequenceNumber(packet.Slice(tcc.Offset, tcc.Length)),
                    TimeMath.Scale(now, 1_000_000, Room.Clock.TimestampFrequency));
            }
        }

        var retransmission = false;
        if (header.PayloadType == RtxPt)
        {
            // An answer to our NACK (RFC 4588): back to the original packet, then on like any other.
            uint primary;
            lock (_up)
            {
                if (!_rtxToPrimary.TryGetValue(header.Ssrc, out primary) && !LearnRepair(packet, header, out primary)
                    || header.PayloadLength < 2 || packet.Length > _unwrapped.Length)
                {
                    return;
                }
            }

            var osn = BinaryPrimitives.ReadUInt16BigEndian(packet[header.PayloadOffset..]);
            packet[..header.PayloadOffset].CopyTo(_unwrapped);
            packet.Slice(header.PayloadOffset + 2, header.PayloadLength - 2).CopyTo(_unwrapped.AsSpan(header.PayloadOffset));
            var length = header.PayloadOffset + header.PayloadLength - 2;
            _unwrapped[0] &= 0xDF; // no padding in the rebuilt packet
            RtpHeader.WriteSsrc(_unwrapped, primary);
            RtpHeader.WriteSequenceNumber(_unwrapped, osn);
            RtpHeader.WritePayloadType(_unwrapped, (byte)VideoPt);
            packet = _unwrapped.AsSpan(0, length);
            header = RtpHeader.Parse(packet);
            retransmission = true;
        }

        if (Room.Room.PublicationOf(header.Ssrc) is null)
        {
            LearnFromMid(packet, header);
        }

        var isVideo = header.PayloadType == VideoPt;
        var fresh = true;
        if (Room.Room.PublicationOf(header.Ssrc) is { } publication && publication.Participant == Participant.Id)
        {
            lock (_up)
            {
                if (!_upstream.TryGetValue(header.Ssrc, out var up))
                {
                    up = new Upstream(header.Ssrc, publication.Kind);
                    _upstream[header.Ssrc] = up;
                }

                // Retransmissions fill NACK gaps but are not "received" for jitter and loss (RFC 4588 §8).
                if (retransmission)
                {
                    fresh = up.Nacks?.Repaired(header.SequenceNumber) ?? true;
                }
                else
                {
                    // BUG-063: recorded for every stream; "Nacks?.Arrived(Stats.Record(…))" skipped the record for audio.
                    var extended = up.Stats.Record(header.SequenceNumber, header.Timestamp, now, Room.Clock.TimestampFrequency);
                    fresh = up.Nacks?.Arrived(extended, now) ?? true;
                }
            }
        }

        // A video packet already forwarded (a probe copy over RTX, a network duplicate) goes nowhere again: receivers would get one
        // sequence number twice and refuse it as an SRTP replay (BUG-140).
        if (!fresh)
        {
            return;
        }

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

        if (!isVideo && !Normalise(packet, header))
        {
            return;
        }

        if (Room.Ingress(Participant.Id, header.Ssrc, packet, key, isVideo, level))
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

        var layer = -1;
        if (section.Kind == MediaKind.Video && RidExtensionId != 0 && HeaderExtensionReader.TryFind(packet, header, RidExtensionId, out var ridElement))
        {
            var rid = Encoding.ASCII.GetString(packet.Slice(ridElement.Offset, ridElement.Length));
            lock (_send)
            {
                if (_ridLayers.TryGetValue(mid, out var layers) && layers.TryGetValue(rid, out var found))
                {
                    layer = found;
                    _ridSsrcs[(mid, rid)] = header.Ssrc;
                }
            }
        }

        Room.Room.Publish(Participant.Id, header.Ssrc, section.Kind, isScreen: mid == _screenMid, layer: mid == _screenMid ? -1 : layer);
    }

    /// <summary>A simulcast layer's RTX stream names its layer with repaired-rid (RFC 8852): remember RTX → layer SSRC. Called under _up.</summary>
    private bool LearnRepair(ReadOnlySpan<byte> packet, in RtpHeader header, out uint primary)
    {
        primary = 0;
        if (RepairedRidExtensionId == 0 || MidExtensionId == 0
            || !HeaderExtensionReader.TryFind(packet, header, RepairedRidExtensionId, out var ridElement)
            || !HeaderExtensionReader.TryFind(packet, header, MidExtensionId, out var midElement))
        {
            return false;
        }

        var rid = Encoding.ASCII.GetString(packet.Slice(ridElement.Offset, ridElement.Length));
        var mid = Encoding.ASCII.GetString(packet.Slice(midElement.Offset, midElement.Length));
        lock (_send)
        {
            if (!_ridSsrcs.TryGetValue((mid, rid), out primary))
            {
                return false;
            }
        }

        _rtxToPrimary[header.Ssrc] = primary;
        return true;
    }

    private readonly Dictionary<uint, (RedHistory History, uint Source)> _redHistory = [];
    private readonly (uint TimestampOffset, byte[] Data, int Length)[] _redBack = new (uint, byte[], int)[RedHistory.Depth];

    /// <summary>
    /// Writes into <c>_out</c> the audio packet as RED with up to <see cref="RedHistory.Depth"/> earlier frames of this slot,
    /// counting frames the sender's own RED carried (a frame lost on the way up still reaches the receiver). Returns the
    /// length, or −1 when the payload is malformed or does not fit. Runs under the send lock.
    /// </summary>
    private int DeeperRed(SlotForwarder slot, ReadOnlySpan<byte> packet)
    {
        var header = RtpHeader.Parse(packet);
        if (!_redHistory.TryGetValue(slot.Ssrc, out var entry) || entry.Source != slot.Source)
        {
            entry = (entry.History ?? new RedHistory(), slot.Source);
            entry.History.Clear();
            _redHistory[slot.Ssrc] = entry;
        }

        var payload = header.Payload(packet);
        var primary = payload;
        if ((packet[1] & 0x7F) == RoomRedPt)
        {
            Span<(uint TimestampOffset, int Offset, int Length)> blocks = stackalloc (uint, int, int)[RedPayload.MaxBlocks + 1];
            var count = RedPayload.ReadBlocks(payload, blocks);
            if (count < 1)
            {
                return -1;
            }

            for (var i = 0; i < count - 1; i++)
            {
                entry.History.Add(header.Timestamp - blocks[i].TimestampOffset, payload.Slice(blocks[i].Offset, blocks[i].Length));
            }

            primary = payload.Slice(blocks[count - 1].Offset, blocks[count - 1].Length);
        }

        var back = entry.History.Before(header.Timestamp, _redBack.AsSpan(0, Downlink.RedDepth));
        var written = RedPayload.Write(_out.AsSpan(header.PayloadOffset, _out.Length - Transport.SendOverhead - header.PayloadOffset),
            (byte)AudioPt, _redBack.AsSpan(0, back), primary);
        if (written < 0)
        {
            return -1;
        }

        _out[0] &= 0xDF; // no padding: the payload was written anew
        entry.History.Add(header.Timestamp, primary);
        return header.PayloadOffset + written;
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

            var length = packet.Length;
            packet.CopyTo(_out);
            if (slot.Kind == MediaKind.Audio && RedPt >= 0 && (packet[1] & 0x7F) is RoomRedPt or RoomOpusPt)
            {
                // RED for this receiver, two frames deep whatever the sender put in (docs/00 D35).
                length = DeeperRed(slot, packet);
                if (length < 0)
                {
                    return;
                }

                pt = RedPt;
            }
            else if (slot.Kind == MediaKind.Audio && (packet[1] & 0x7F) == RoomRedPt)
            {
                var header = RtpHeader.Parse(packet);
                if (RedPayload.TryPrimary(packet.Slice(header.PayloadOffset, header.PayloadLength), out var offset, out var primary))
                {
                    // This browser did not negotiate RED: only the newest (primary) block, as plain Opus.
                    packet.Slice(header.PayloadOffset + offset, primary).CopyTo(_out.AsSpan(header.PayloadOffset));
                    _out[0] &= 0xDF; // padding was RED's
                    length = header.PayloadOffset + primary;
                }
                else
                {
                    return;
                }
            }

            RtpHeader.WritePayloadType(_out, (byte)pt);
            packet = _out.AsSpan(0, length);
            if (slot.Kind == MediaKind.Video && _videoSlots.TryGetValue(slot.Ssrc, out var state))
            {
                var header = RtpHeader.Parse(_out.AsSpan(0, packet.Length));
                state.Cache.Store(_out.AsSpan(0, packet.Length), header.SequenceNumber, Room.Clock.GetTimestamp());
                state.Newest = header.SequenceNumber;
                state.NewestSize = length;
            }

            length = Stamp(_out, length, out var tcc);
            if (Transport.SendRtp(_out, length))
            {
                NoteSent(tcc, length);
                Probe();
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
                if (p.PacketType is not (RtcpPacketType.PayloadFeedback or RtcpPacketType.TransportFeedback or RtcpPacketType.SenderReport))
                {
                    continue;
                }

                var bytes = p.Slice(packet);
                if (p.PacketType == RtcpPacketType.SenderReport)
                {
                    var sr = SenderReport.Read(bytes);

                    lock (_up)
                    {
                        if (_upstream.TryGetValue(sr.Ssrc, out var up))
                        {
                            up.Stats.SenderReport(sr.CompactNtp, Room.Clock.GetTimestamp());
                        }
                    }

                    continue;
                }

                var fb = FeedbackHeader.Read(bytes);
                if (fb.IsTransportCc)
                {
                    OnTransportFeedback(fb.Fci(bytes));
                }
                else if (fb.IsNack)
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

    private TwccPacketStatus[] _twccStatuses = new TwccPacketStatus[256];
    private (ushort, long)[] _twccReports = new (ushort, long)[256];

    /// <summary>
    /// Their browser's transport-cc feedback about what the node sent them: arrival times on their clock (reference time in
    /// 64 ms units, then 250 µs deltas from one received packet to the next), into the estimator.
    /// </summary>
    private void OnTransportFeedback(ReadOnlySpan<byte> fci)
    {
        if (fci.Length < 8)
        {
            return;
        }

        var count = fci[2] << 8 | fci[3];
        if (count > _twccStatuses.Length)
        {
            _twccStatuses = new TwccPacketStatus[Math.Min(TransportCc.MaxStatuses, count * 2)];
            _twccReports = new (ushort, long)[_twccStatuses.Length];
        }

        var feedback = TransportCc.Read(fci, _twccStatuses);
        var arrival = (long)feedback.ReferenceTime * TwccFeedback.ReferenceTimeMs * 1000;
        for (var i = 0; i < feedback.StatusCount; i++)
        {
            var status = _twccStatuses[i];
            if (status.Received)
            {
                arrival += status.DeltaTicks * 250L;
            }

            _twccReports[i] = (status.Sequence, status.Received ? arrival : -1);
        }

        Bwe.OnFeedback(_twccReports.AsSpan(0, feedback.StatusCount), Microseconds());
    }

    private long Microseconds() => TimeMath.Microseconds(Room.Clock);

    /// <summary>
    /// Gives the packet in <c>_out</c> (first <paramref name="length"/> bytes) this connection's next transport-wide sequence
    /// number, as the only header extension (the sender's own are not for this receiver), and notes it for the estimator.
    /// Returns the new length. Runs under the send lock.
    /// </summary>
    private int Stamp(Span<byte> buffer, int length, out ushort sequence)
    {
        sequence = 0;
        if (TransportCcExtensionId == 0)
        {
            return length;
        }

        sequence = _tccSequence++;
        Span<byte> value = stackalloc byte[2];
        RtpExtensions.WriteTransportSequenceNumber(value, sequence);
        var stamped = RtpHeader.SetSingleExtension(buffer[..(buffer.Length - Transport.SendOverhead)], length, TransportCcExtensionId, value);
        return stamped > 0 ? stamped : length;
    }

    private void NoteSent(ushort sequence, int length, int cluster = -1)
    {
        if (TransportCcExtensionId != 0)
        {
            Bwe.Sent(sequence, Microseconds(), length, cluster);
        }
    }

    /// <summary>From the room tick: applies the allocation when one is due, and starts a probe when the controller asks for one.</summary>
    internal void Allocate()
    {
        if (TransportCcExtensionId == 0)
        {
            return;
        }

        var watching = Participant.Watching;
        if (Downlink.Allocate(Room.Room.Demands(Participant.Id), AudioNow()) is { } layers)
        {
            Room.Room.SetAllocation(Participant.Id, watching, layers);
        }

        lock (_send)
        {
            if (_probe.Cluster < 0 && RtxPt >= 0 && _videoSlots.Values.Any(v => v.Newest >= 0) && Downlink.ProbeTarget() is var target and > 0)
            {
                _probe = (Bwe.StartProbe(ProbePacketCount, Microseconds()), target, Microseconds(), 0, 0);
            }
        }
    }

    /// <summary>
    /// While a probe runs, sends RTX copies of the newest video packet so that, with the media, the link carries the probe's
    /// target rate (paced by the media's own packets, at most three copies at a time). Runs under the send lock.
    /// </summary>
    private void Probe()
    {
        if (_probe.Cluster < 0)
        {
            return;
        }

        var now = Microseconds();
        if (_probe.Packets >= ProbePacketCount || now - _probe.StartUs > 300_000)
        {
            _probe = (-1, 0, 0, 0, 0);
            return;
        }

        var due = _probe.TargetBps * (now - _probe.StartUs) / 8 / 1_000_000 + 1;
        for (var copies = 0; copies < 3 && _probe.Bytes < due && _probe.Packets < ProbePacketCount; copies++)
        {
            var state = _videoSlots.Values.Where(v => v.Newest >= 0).MaxBy(v => v.NewestSize);
            if (state is null)
            {
                return;
            }

            var original = state.Cache.Find((ushort)state.Newest, out _);
            if (original.IsEmpty)
            {
                return;
            }

            var length = Rtx.Wrap(original, _rtx, state.RtxSsrc, (byte)RtxPt, state.NextRtxSequence++);
            if (length <= 0)
            {
                return;
            }

            length = Stamp(_rtx, length, out var sequence);
            if (length + Transport.SendOverhead > _rtx.Length || !Transport.SendRtp(_rtx, length))
            {
                return;
            }

            NoteSent(sequence, length, _probe.Cluster);
            _probe = (_probe.Cluster, _probe.TargetBps, _probe.StartUs, _probe.Bytes + length, _probe.Packets + 1);
            ProbePackets++;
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
                if (length <= 0)
                {
                    continue;
                }

                length = Stamp(_rtx, length, out var tcc);
                if (length + Transport.SendOverhead <= _rtx.Length && Transport.SendRtp(_rtx, length))
                {
                    NoteSent(tcc, length);
                    Retransmitted++;
                }
            }
        }
    }

    /// <summary>Renumbers an arriving audio packet to the room's payload types (Opus 111, RED 63 with Opus blocks); false: drop.</summary>
    private bool Normalise(Span<byte> packet, in RtpHeader header)
    {
        if (header.PayloadType == AudioPt)
        {
            RtpHeader.WritePayloadType(packet, RoomOpusPt);
            return true;
        }

        if (RedPt >= 0 && header.PayloadType == RedPt)
        {
            RtpHeader.WritePayloadType(packet, RoomRedPt);
            return RedPayload.RewriteBlockTypes(packet.Slice(header.PayloadOffset, header.PayloadLength), RoomOpusPt);
        }

        return false;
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

    /// <summary>
    /// Every room tick (100 ms): NACKs for this sender's missing video packets, and once a second a receiver report for each
    /// of its streams (loss, jitter, LSR/DLSR) — its congestion control and Opus FEC react to them (RFC 3550 §6.4, RFC 4585).
    /// </summary>
    internal void Tick()
    {
        var now = Room.Clock.GetTimestamp();
        var hz = Room.Clock.TimestampFrequency;
        Span<ushort> due = stackalloc ushort[Nack.MaxPairs * 17];
        Span<ReportBlock> blocks = stackalloc ReportBlock[31];
        lock (_up)
        {
            var reporter = Participant.AudioSlots[0].Ssrc;
            var length = 0;
            var report = now - _lastReportTicks >= hz;
            var blockCount = 0;
            if (report)
            {
                _lastReportTicks = now;
                foreach (var up in _upstream.Values.Take(blocks.Length))
                {
                    var block = up.Stats.Report(now, hz);
                    blocks[blockCount++] = block;
                    if (up.Kind == MediaKind.Audio && up.Stats.Received > up.ReceivedAtReport)
                    {
                        // Audio runs at 48 kHz: jitter in timestamp units / 48 = milliseconds (RFC 3550 §6.4.1).
                        _uplinkAudio.Add(block.FractionLost / 256.0, block.Jitter / 48.0);
                    }

                    up.ReceivedAtReport = up.Stats.Received;
                }
            }

            // A compound packet starts with a report (RFC 3550 §6.1): an empty RR when only NACKs go out.
            length += ReceiverReport.Write(_rtcpOut, reporter, blocks[..blockCount]);
            var nacks = 0;
            foreach (var up in _upstream.Values)
            {
                if (up.Nacks is null)
                {
                    continue;
                }

                var n = up.Nacks.Due(now, hz, due);
                if (n > 0 && length + 12 + 4 * n <= _rtcpOut.Length)
                {
                    length += Nack.Write(_rtcpOut.AsSpan(length), reporter, up.Stats.Ssrc, due[..n]);
                    nacks++;
                }
            }

            var feedback = 0;
            if (_upstream.Count > 0 && length + 512 <= _rtcpOut.Length)
            {
                feedback = _twcc.Build(_rtcpOut.AsSpan(length), reporter, _upstream.Keys.First());
                length += feedback;
            }

            if (blockCount > 0 || nacks > 0 || feedback > 0)
            {
                Transport.SendRtcp(_rtcpOut, length);
            }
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

        /// <summary>The sequence number and size of the newest packet sent on this slot (−1: none yet): what a probe repeats.</summary>
        public int Newest { get; set; } = -1;

        public int NewestSize { get; set; }
    }
}
