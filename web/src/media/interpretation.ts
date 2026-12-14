/**
 * Language interpretation in meetings (T-597; Microsoft Support "Use language interpretation in Microsoft Teams meetings", read
 * 2026-12-15): interpreters hear everyone and speak one language; each attendee chooses "Original audio" or a language, and "Balance
 * volume" sets how loud the original is beside the interpreter. This works out each voice's volume on my side.
 */
export interface MeetingInterpreter { userId: string; from: string; to: string }

/** The languages offered for interpreting (language tags). */
export const INTERPRETATION_LANGUAGES = ["ar", "de", "en", "es", "fr", "hi", "id", "it", "ja", "ko", "nl", "pl", "pt-BR", "ru", "th", "tr", "uk", "vi", "zh"] as const;

/** A language's own name in the language the app shows. */
export function languageName(tag: string, uiLanguage: string): string {
  try {
    return new Intl.DisplayNames([uiLanguage], { type: "language" }).of(tag) ?? tag;
  } catch {
    return tag;
  }
}

/** A person's id in the room (32 hex digits) from their user id. */
const roomId = (userId: string) => userId.replace(/-/g, "").toLowerCase();

/**
 * The interpreters as they interpret now (T-598): one who "can switch between interpreting one language into the other" and did so
 * speaks their first language, and hears the other.
 */
export function interpretingNow(interpreters: MeetingInterpreter[], participants: { userId: string; interpretingInto?: string | null }[] | undefined) {
  return interpreters.map((i) => {
    const into = participants?.find((p) => roomId(p.userId) === roomId(i.userId))?.interpretingInto;
    return into === i.from ? { ...i, from: i.to, to: i.from } : i;
  });
}

/** The languages I can listen in: what the interpreters speak, once each, in order. */
export function listenLanguages(interpreters: MeetingInterpreter[]): string[] {
  return [...new Set(interpreters.map((i) => i.to))].sort();
}

/**
 * How loud one voice plays for me (0–1). With the original audio, interpreters are silent. With a language, the interpreters into it
 * play in full, other interpreters are silent and everyone else plays at the balance. An interpreter always hears the original.
 */
export function voiceVolume(owner: string | undefined, interpreters: MeetingInterpreter[], listen: string, balance: number, me: string | undefined): number {
  if (interpreters.length === 0 || owner === undefined) return 1;
  const interpreting = interpreters.filter((i) => roomId(i.userId) === roomId(owner));
  const amInterpreter = me !== undefined && interpreters.some((i) => roomId(i.userId) === roomId(me));
  if (!listen || amInterpreter || !listenLanguages(interpreters).includes(listen)) return interpreting.length > 0 ? 0 : 1;
  if (interpreting.length === 0) return Math.min(1, Math.max(0, balance));
  return interpreting.some((i) => i.to === listen) ? 1 : 0;
}

/** What I can choose to listen in: the languages the interpreters were set to speak, and the ones they switched to. */
export function choosableLanguages(interpreters: MeetingInterpreter[], now: MeetingInterpreter[]): string[] {
  return [...new Set([...listenLanguages(interpreters), ...listenLanguages(now)])].sort();
}
