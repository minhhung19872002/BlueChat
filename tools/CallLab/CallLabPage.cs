internal static class CallLabPage
{
    // Query: ?call=<guid>&name=<name>&tiles=<video slots>. window.callResult(ms) resolves with what the browser measured.
    public const string Html = """
        <!doctype html>
        <meta charset="utf-8">
        <title>BlueChat call lab</title>
        <div id="tiles"></div>
        <pre id="out">running…</pre>
        <script type="module">
        const q = new URLSearchParams(location.search);
        const call = q.get('call'), name = q.get('name') ?? 'tester', tiles = Number(q.get('tiles') ?? 2);
        const width = Number(q.get('w') ?? 640), height = Math.round(width * 9 / 16);
        const simulcast = q.get('simulcast') === '1', layer = q.has('layer') ? Number(q.get('layer')) : null;
        const log = [];
        const state = { roster: [], slots: null, speaker: null, errors: [] };

        const { ticket, participant } = await (await fetch(`/ticket?call=${call}&name=${encodeURIComponent(name)}`)).json();
        const pc = new RTCPeerConnection({ bundlePolicy: 'max-bundle', rtcpMuxPolicy: 'require' });
        const media = await navigator.mediaDevices.getUserMedia({ audio: true, video: { width, height } });
        // One connection (spec §6.8): my mic and camera go up on the first sections; every section brings one slot down.
        pc.addTransceiver(media.getAudioTracks()[0], { direction: 'sendrecv', streams: [media] });
        pc.addTransceiver('audio', { direction: 'recvonly' });
        pc.addTransceiver('audio', { direction: 'recvonly' });
        // Simulcast (RFC 8853): quarter, half and full resolution, smallest first (the order the node reads layers in).
        pc.addTransceiver(media.getVideoTracks()[0], { direction: 'sendrecv', streams: [media], sendEncodings: simulcast
          ? [{ rid: 'q', scaleResolutionDownBy: 4, maxBitrate: 150000 }, { rid: 'h', scaleResolutionDownBy: 2, maxBitrate: 500000 }, { rid: 'f', maxBitrate: 1200000 }]
          : undefined });
        for (let i = 1; i < tiles; i++) pc.addTransceiver('video', { direction: 'recvonly' });
        pc.ontrack = e => { const v = document.createElement(e.track.kind === 'video' ? 'video' : 'audio');
          v.autoplay = true; v.muted = true; v.srcObject = new MediaStream([e.track]); document.getElementById('tiles').appendChild(v); };

        const ws = new WebSocket(`${location.origin.replace('http', 'ws')}/media/ws?ticket=${ticket}`);
        const send = m => ws.send(JSON.stringify({ v: 1, ...m }));
        ws.onmessage = async e => {
          const m = JSON.parse(e.data);
          log.push(m.type);
          if (m.type === 'answer') await pc.setRemoteDescription({ type: 'answer', sdp: m.sdp });
          else if (m.type === 'roster') {
            state.roster = m.participants;
            const others = m.participants.map(p => p.id).filter(id => id !== participant);
            send({ type: 'watch', participants: others, ...(layer === null ? {} : { layers: others.map(() => layer) }) });
          }
          else if (m.type === 'slots') state.slots = m;
          else if (m.type === 'speaker') state.speaker = m.participant;
          else if (m.type === 'error') state.errors.push(m.code);
        };
        await new Promise(r => ws.onopen = r);
        await pc.setLocalDescription(await pc.createOffer());
        send({ type: 'offer', sdp: pc.localDescription.sdp });

        async function stats() {
          const inbound = [];
          (await pc.getStats()).forEach(r => { if (r.type === 'inbound-rtp') inbound.push({ kind: r.kind, ssrc: r.ssrc,
            packets: r.packetsReceived, lost: r.packetsLost, frames: r.framesDecoded ?? 0, width: r.frameWidth ?? 0,
            nack: r.nackCount ?? 0, pli: r.pliCount ?? 0,
            // Spec §12 bad-network measures: video freezes, concealed (made-up) audio.
            freezes: r.freezeCount ?? 0, freezeSeconds: r.totalFreezesDuration ?? 0,
            concealed: r.concealedSamples ?? 0, samples: r.totalSamplesReceived ?? 0, fec: r.fecPacketsReceived ?? 0 }); });
          // What the node reported back about my own streams (RTCP RR → remote-inbound-rtp).
          (await pc.getStats()).forEach(r => { if (r.type === 'remote-inbound-rtp') inbound.push({ kind: 'remote-' + r.kind,
            fractionLost: r.fractionLost ?? null, lost: r.packetsLost ?? null, rtt: r.roundTripTime ?? null }); });
          return inbound;
        }

        // Measured over a steady window: a first snapshot after the warm-up, the difference to the second (spec §12).
        window.callResult = async (ms, warmup = 0) => {
          if (warmup) await new Promise(r => setTimeout(r, warmup));
          const before = await stats();
          await new Promise(r => setTimeout(r, ms));
          const after = await stats();
          const minus = (a, b) => a.map(x => { const y = b.find(z => z.kind === x.kind && z.ssrc === x.ssrc);
            if (!y || x.kind.startsWith('remote')) return x;
            const d = { ...x }; for (const k of ['packets', 'lost', 'frames', 'freezes', 'freezeSeconds', 'concealed', 'samples', 'fec']) d[k] = (x[k] ?? 0) - (y[k] ?? 0); return d; });
          return { participant, name, connection: pc.connectionState, roster: state.roster.map(p => p.name), slots: state.slots,
                   speaker: state.speaker, errors: state.errors, inbound: minus(after, before), messages: log };
        };
        window.hangUp = () => { ws.close(); pc.close(); media.getTracks().forEach(t => t.stop()); };
        document.getElementById('out').textContent = 'joined as ' + name;
        </script>
        """;
}
