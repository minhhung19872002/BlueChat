/** BlueChat's own notification sounds: short soft tones made with Web Audio (no recorded or borrowed sound). T-574: a sound per kind of
 * notification ("Select the types of notifications you want to hear sounds for and choose a sound type in each dropdown menu"). */
export const CHIMES = {
  chime: [[0, 660], [0.12, 880]],
  bright: [[0, 880], [0.1, 1175], [0.2, 1319]],
  low: [[0, 392], [0.15, 523]],
  tap: [[0, 988]],
} as const satisfies Record<string, readonly (readonly [number, number])[]>;
export type ChimeName = keyof typeof CHIMES;
export const SOUND_KINDS = ["messages", "activity", "urgent", "meetings"] as const;
export type SoundKind = (typeof SOUND_KINDS)[number];

let context: AudioContext | null = null;

export function playChime(name: ChimeName = "chime"): void {
  try {
    context ??= new AudioContext();
    const now = context.currentTime;
    for (const [offset, frequency] of CHIMES[name] ?? CHIMES.chime) {
      const oscillator = context.createOscillator();
      const gain = context.createGain();
      oscillator.type = "sine";
      oscillator.frequency.value = frequency;
      gain.gain.setValueAtTime(0.0001, now + offset);
      gain.gain.exponentialRampToValueAtTime(0.12, now + offset + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, now + offset + 0.25);
      oscillator.connect(gain).connect(context.destination);
      oscillator.start(now + offset);
      oscillator.stop(now + offset + 0.3);
    }
  } catch {
    // No audio (blocked autoplay, no device): the visual notification is enough.
  }
}
