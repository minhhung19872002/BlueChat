/**
 * The search box's modifiers (T-685; Microsoft Support "Search for messages and more in Microsoft Teams", read 2026-12-15: "From: Person's
 * name", "In: Channel or group chat name", "Subject: Keyword…", "Sent: Date"; "there's no space between the colon and the search terms";
 * "Use an asterisk * to get results for any words with a matching prefix"; "Use quotation marks to search for an exact match").
 * BlueChat matches any part of a word and the words in order already, so a trailing * and the quotation marks only leave the words;
 * the modifiers become the page's own filters; Subject: searches channel post subjects and In: a group chat too (T-709). A value with spaces goes in quotation marks: From:"Lan Anh".
 */
export interface SearchSyntax {
  /** What is left to match in the text. */
  text: string;
  from?: string;
  in?: string;
  /** Words of a channel post's subject (T-709). */
  subject?: string;
  /** Days as yyyy-mm-dd: one day (both the same) or from..to. */
  sentFrom?: string;
  sentTo?: string;
}

const MODIFIER = /(^|\s)(from|in|subject|sent):(?:"([^"]*)"|(\S+))/gi;
const DAY = /^\d{4}-\d{2}-\d{2}$/;

export function parseSearchSyntax(query: string): SearchSyntax {
  const found: SearchSyntax = { text: "" };
  const words: string[] = [];
  const rest = query.replace(MODIFIER, (_all, lead: string, key: string, quoted: string | undefined, bare: string | undefined) => {
    const value = (quoted ?? bare ?? "").trim();
    if (!value) return lead;
    switch (key.toLowerCase()) {
      case "from": found.from = value; break;
      case "in": found.in = value; break;
      // Searched in channel post subjects (T-709).
      case "subject": found.subject = value; break;
      case "sent": {
        const [first = "", last = first] = value.split("..");
        if (DAY.test(first) && DAY.test(last)) { found.sentFrom = first <= last ? first : last; found.sentTo = first <= last ? last : first; }
        else words.push(`sent:${value}`);
        break;
      }
    }
    return lead;
  });
  const plain = rest.replace(/"/g, " ").split(/\s+/).filter(Boolean).map((word) => word.replace(/\*+$/, "")).filter(Boolean);
  found.text = [...plain, ...words].join(" ");
  return found;
}
