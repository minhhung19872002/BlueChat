const made = new Map<string, Intl.DateTimeFormat>();
const MAX = 200;

/**
 * An `Intl.DateTimeFormat`, made once for each language and options. Making one is slow and holds memory outside the page's heap: a chat
 * list and its messages made hundreds at every draw, which kept a processor busy and grew the page by gigabytes (BUG-357).
 * Without a time zone it follows the computer's, so one made before the computer changed zone is not used after.
 */
export function dateTimeFormat(language: string | undefined, options: Intl.DateTimeFormatOptions): Intl.DateTimeFormat {
  const key = `${language ?? ""}|${options.timeZone ? "" : new Date().getTimezoneOffset()}|${JSON.stringify(options)}`;
  let format = made.get(key);
  if (!format) {
    format = new Intl.DateTimeFormat(language, options);
    if (made.size >= MAX) made.clear();
    made.set(key, format);
  }
  return format;
}
