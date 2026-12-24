/** Two letters for a name's circle. */
export function initials(name: string): string {
  const words = name.trim().split(/\s+/).filter(Boolean);
  const first = (word: string) => Array.from(word)[0] ?? "";
  return (first(words[0] ?? "") + (words.length > 1 ? first(words[words.length - 1]!) : "")).toLocaleUpperCase() || "?";
}

/** One of six tones for a person, always the same one for the same id. */
export function toneOf(id: string): number {
  let sum = 0;
  for (const char of id) sum = (sum * 31 + char.charCodeAt(0)) >>> 0;
  return sum % 6;
}
