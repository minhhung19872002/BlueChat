// BlueChat's own ring (no sound files from other products): two short tones every two seconds, made with WebAudio.
// Returns a function that stops it.
export function startRing(): () => void {
  const AudioContextClass = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
  if (!AudioContextClass) return () => undefined;
  let context: AudioContext;
  try {
    context = new AudioContextClass();
  } catch {
    return () => undefined;
  }

  const ring = () => {
    const now = context.currentTime;
    for (const [offset, frequency] of [[0, 660], [0.25, 880]] as const) {
      const oscillator = context.createOscillator();
      const gain = context.createGain();
      oscillator.frequency.value = frequency;
      gain.gain.setValueAtTime(0.0001, now + offset);
      gain.gain.exponentialRampToValueAtTime(0.15, now + offset + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, now + offset + 0.22);
      oscillator.connect(gain).connect(context.destination);
      oscillator.start(now + offset);
      oscillator.stop(now + offset + 0.25);
    }
  };
  ring();
  const timer = window.setInterval(ring, 2000);
  return () => {
    window.clearInterval(timer);
    void context.close().catch(() => undefined);
  };
}
