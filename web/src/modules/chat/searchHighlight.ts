/** One piece of a search result: plain text, or text that matched the query. */
export interface SearchPiece {
  text: string;
  match: boolean;
}

/** Folds one character the way the server's search does: no case, no accents, "đ" as "d". */
function foldChar(char: string): string {
  return char.normalize("NFD").replace(/\p{M}/gu, "").replace(/đ/gi, "d").toLowerCase();
}

/** Folds text the way the server's search does, for matching sample data locally. */
export function foldText(text: string): string {
  return [...text].map(foldChar).join("");
}

/**
 * Splits `text` into pieces with every match of `query` marked, ignoring case and
 * accents like the server ("dang" marks "Đặng"). When the first match is further in than `lead`
 * characters, the start is cut to an ellipsis so the match is visible in a one-line result.
 */
export function highlightMatches(text: string, query: string, lead = 30): SearchPiece[] {
  const needle = [...query.trim()].map(foldChar).join("");
  if (needle.length === 0 || text.length === 0) return text ? [{ text, match: false }] : [];

  // folded[i] came from the original character that starts at origin[i].
  const chars = [...text];
  let folded = "";
  const origin: number[] = [];
  let offset = 0;
  for (const char of chars) {
    const part = foldChar(char);
    for (let i = 0; i < part.length; i++) origin.push(offset);
    folded += part;
    offset += char.length;
  }
  origin.push(text.length);
  const startOf = (foldedAt: number) => origin[foldedAt] ?? text.length;
  const endOf = (foldedEnd: number) => {
    // The match ends after the whole original character that produced its last folded character.
    const start = startOf(foldedEnd - 1);
    let end = start + String.fromCodePoint(text.codePointAt(start) ?? 0).length;
    // Take along combining accents that follow it (they fold to nothing).
    while (end < text.length && foldChar(String.fromCodePoint(text.codePointAt(end) ?? 0)) === "") end += 1;
    return end;
  };

  const ranges: [number, number][] = [];
  for (let at = folded.indexOf(needle); at >= 0; at = folded.indexOf(needle, at + needle.length)) {
    ranges.push([startOf(at), endOf(at + needle.length)]);
  }
  const first = ranges[0]?.[0];
  if (first === undefined) return [{ text, match: false }];

  const pieces: SearchPiece[] = [];
  let cursor = 0;
  if (first > lead) {
    // Cut at a space when there is one near, so words are not split.
    const cut = text.lastIndexOf(" ", first - lead / 2);
    cursor = cut > 0 && cut > first - lead ? cut + 1 : first - Math.floor(lead / 2);
    // Never start in the middle of a surrogate pair.
    if (/[\uDC00-\uDFFF]/.test(text.charAt(cursor))) cursor -= 1;
    pieces.push({ text: "…", match: false });
  }
  for (const [start, end] of ranges) {
    if (start > cursor) pieces.push({ text: text.slice(cursor, start), match: false });
    pieces.push({ text: text.slice(start, end), match: true });
    cursor = end;
  }
  if (cursor < text.length) pieces.push({ text: text.slice(cursor), match: false });
  return pieces;
}
