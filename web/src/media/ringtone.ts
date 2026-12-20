import { readDevicePrefs } from "./devicePrefs";

/** BlueChat's own rings (T-357; no sound files from other products), made with WebAudio: notes as [offset s, frequency Hz, length s]. */
export const RINGTONES = {
  classic: { every: 2000, notes: [[0, 660, 0.22], [0.25, 880, 0.22]] },
  rise: { every: 2400, notes: [[0, 523, 0.18], [0.2, 659, 0.18], [0.4, 784, 0.18], [0.6, 1047, 0.3]] },
  pulse: { every: 1500, notes: [[0, 740, 0.12], [0.18, 740, 0.12], [0.36, 740, 0.12]] },
  soft: { every: 3000, notes: [[0, 392, 0.6], [0.5, 494, 0.7]] },
} as const satisfies Record<string, { every: number; notes: readonly (readonly [number, number, number])[] }>;

export type RingtoneName = keyof typeof RINGTONES;

/**
 * Starts ringing with the chosen ring (repeating unless <c>once</c>); returns a function that stops it. A call rings the secondary ringer
 * too (T-773), where this browser can send generated sound to a chosen device; a preview (<c>once</c>) plays only here.
 */
export function startRing(name: RingtoneName = "classic", once = false, secondary: string = once ? "" : readDevicePrefs().secondaryRinger): () => void {
  const AudioContextClass = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
  if (!AudioContextClass) return () => undefined;
  const contexts: AudioContext[] = [];
  try {
    contexts.push(new AudioContextClass());
  } catch {
    return () => undefined;
  }

  if (secondary) {
    try {
      const other = new AudioContextClass() as AudioContext & { setSinkId?: (id: string) => Promise<void> };
      if (other.setSinkId) {
        void other.setSinkId(secondary).catch(() => undefined);
        contexts.push(other);
      } else {
        void other.close().catch(() => undefined);
      }
    } catch {
      // No second context: the call rings here only.
    }
  }

  const tone = RINGTONES[name] ?? RINGTONES.classic;
  const ring = () => contexts.forEach((context) => {
    const now = context.currentTime;
    for (const [offset, frequency, length] of tone.notes) {
      const oscillator = context.createOscillator();
      const gain = context.createGain();
      oscillator.frequency.value = frequency;
      gain.gain.setValueAtTime(0.0001, now + offset);
      gain.gain.exponentialRampToValueAtTime(0.15, now + offset + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, now + offset + length);
      oscillator.connect(gain).connect(context.destination);
      oscillator.start(now + offset);
      oscillator.stop(now + offset + length + 0.03);
    }
  });
  ring();
  const timer = once ? undefined : window.setInterval(ring, tone.every);
  return () => {
    if (timer !== undefined) window.clearInterval(timer);
    contexts.forEach((context) => void context.close().catch(() => undefined));
  };
}

/** Every how long the call waiting beep sounds (T-774): "A tone plays every 5 seconds for the duration of an incoming call." */
export const WAITING_BEEP_EVERY = 5000;

/** The call waiting beep (T-774): two short soft tones, BlueChat's own, every five seconds while a second call rings during a call. */
export function startWaitingBeep(): () => void {
  const AudioContextClass = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
  if (!AudioContextClass) return () => undefined;
  let context: AudioContext;
  try {
    context = new AudioContextClass();
  } catch {
    return () => undefined;
  }

  const beep = () => {
    const now = context.currentTime;
    for (const offset of [0, 0.3]) {
      const oscillator = context.createOscillator();
      const gain = context.createGain();
      oscillator.frequency.value = 950;
      gain.gain.setValueAtTime(0.0001, now + offset);
      gain.gain.exponentialRampToValueAtTime(0.06, now + offset + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, now + offset + 0.15);
      oscillator.connect(gain).connect(context.destination);
      oscillator.start(now + offset);
      oscillator.stop(now + offset + 0.18);
    }
  };
  beep();
  const timer = window.setInterval(beep, WAITING_BEEP_EVERY);
  return () => {
    window.clearInterval(timer);
    void context.close().catch(() => undefined);
  };
}

/** BlueChat's hold tone (T-137): one soft low tone every four seconds while the other side holds the call. */
export function startHoldTone(): () => void {
  const AudioContextClass = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
  if (!AudioContextClass) return () => undefined;
  let context: AudioContext;
  try {
    context = new AudioContextClass();
  } catch {
    return () => undefined;
  }

  const tone = () => {
    const now = context.currentTime;
    const oscillator = context.createOscillator();
    const gain = context.createGain();
    oscillator.frequency.value = 440;
    gain.gain.setValueAtTime(0.0001, now);
    gain.gain.exponentialRampToValueAtTime(0.08, now + 0.05);
    gain.gain.exponentialRampToValueAtTime(0.0001, now + 0.6);
    oscillator.connect(gain).connect(context.destination);
    oscillator.start(now);
    oscillator.stop(now + 0.65);
  };
  tone();
  const timer = window.setInterval(tone, 4000);
  return () => {
    window.clearInterval(timer);
    void context.close().catch(() => undefined);
  };
}
