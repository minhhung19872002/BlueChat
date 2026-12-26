import { readdirSync, readFileSync, statSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import en from "./i18n/locales/en.json";
import vi from "./i18n/locales/vi.json";
import { supportedLanguages } from "./i18n";
import { railApps } from "./layout/apps";
import { FILE_VIEWS } from "./modules/files/views";
import { palettes } from "./theme/tokens";

const root = join(__dirname);
const locales: Record<string, unknown> = { en, vi };

function files(dir: string, ext: RegExp): string[] {
  return readdirSync(dir).flatMap((name) => {
    const p = join(dir, name);
    return statSync(p).isDirectory() ? files(p, ext) : ext.test(name) ? [p] : [];
  });
}

function flatten(obj: unknown, prefix = ""): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(obj as Record<string, unknown>)) {
    const key = prefix ? `${prefix}.${k}` : k;
    if (typeof v === "string") out[key] = v;
    else Object.assign(out, flatten(v, key));
  }
  return out;
}

const sources = files(root, /\.(ts|tsx)$/).filter((f) => !f.endsWith(".test.ts") && !f.endsWith(".test.tsx"));

describe("translations", () => {
  const enKeys = Object.keys(flatten(en)).sort();

  it("every language has exactly the keys of English", () => {
    for (const [lang, table] of Object.entries(locales)) {
      expect(Object.keys(flatten(table)).sort(), lang).toEqual(enKeys);
    }
  });

  it("no key is written twice in a section (JSON keeps the last one, silently)", () => {
    for (const lang of ["en", "vi"]) {
      const text = readFileSync(join(root, "i18n", "locales", `${lang}.json`), "utf8");
      const stack: Set<string>[] = [];
      const repeated: string[] = [];
      // One key per line in these files: track keys per open object.
      for (const line of text.split(/\r?\n/)) {
        const key = /^\s*"([^"]+)":/.exec(line)?.[1];
        if (key !== undefined) {
          const current = stack.at(-1);
          if (current?.has(key)) repeated.push(key); else current?.add(key);
        }
        for (const char of line.replace(/"(?:[^"\\]|\\.)*"/g, "")) {
          if (char === "{") stack.push(new Set());
          if (char === "}") stack.pop();
        }
      }
      expect(repeated, lang).toEqual([]);
    }
  });

  it("every literal t('...') key used in code exists", () => {
    const used = new Set<string>();
    for (const f of sources) {
      for (const m of readFileSync(f, "utf8").matchAll(/\bt\(\s*"([a-zA-Z0-9_.]+)"/g)) used.add(m[1]!);
    }
    const missing = [...used].filter((k) => !enKeys.includes(k));
    expect(missing).toEqual([]);
  });

  it("variables are written {name}, the syntax i18n is set up for, never {{name}}", () => {
    for (const [lang, strings] of Object.entries(locales)) {
      const doubled = Object.entries(flatten(strings)).filter(([, text]) => text.includes("{{")).map(([key]) => `${lang}:${key}`);
      expect(doubled).toEqual([]);
    }
  });

  it("interpolation variables match across languages", () => {
    // ICU arguments are "{name}" or "{name, type...}"; plural branches like "{Inbox (#)}" are not arguments.
    const vars = (s: string) => [...s.matchAll(/\{(\w+)\s*[,}]/g)].map((m) => m[1]).sort();
    const enFlat = flatten(en);
    for (const [lang, table] of Object.entries(locales)) {
      for (const [k, v] of Object.entries(flatten(table))) {
        expect(new Set(vars(v)), `${lang}:${k}`).toEqual(new Set(vars(enFlat[k]!)));
      }
    }
  });
});

describe("wording (T-992, glossary in docs/00)", () => {
  const server = (lang: string): Record<string, string> =>
    JSON.parse(readFileSync(join(root, "..", "..", "src", "BlueChat.Infrastructure", "Localization", "Resources", `${lang}.json`), "utf8")) as Record<string, string>;
  const texts = (lang: "en" | "vi") => [...Object.entries(flatten(locales[lang])), ...Object.entries(server(lang))];
  const wrong = (lang: "en" | "vi", pattern: RegExp) =>
    texts(lang).filter(([, text]) => pattern.test(text.replace(/\{\w+\}/g, ""))).map(([key, text]) => `${key}: ${text}`);

  it("a list that could not be loaded says so and what to do, not that the version lacks it (BUG-328)", () => {
    const shown = flatten(en);
    for (const module of ["chat", "teams", "files", "activity"]) expect(shown[`${module}.unavailable`], module).toMatch(/reload/i);
    expect(wrong("en", /being prepared$|not available in this version/)).toEqual(["recap.recordingPreparing: being prepared"]);
  });

  it("the shared failure texts do not name one action: polls, stickers, roles and tabs show them too (BUG-329)", () => {
    expect([flatten(en)["people.failed"], flatten(en)["meeting.failed"]].join(" ")).not.toMatch(/\b(chat|meeting|created)\b/);
    expect([flatten(vi)["people.failed"], flatten(vi)["meeting.failed"]].join(" ")).not.toMatch(/chat|cuộc họp/);
  });

  it("English counts have a singular (BUG-330)", () => {
    const nouns = "members|people|replies|votes|responses|messages|channels|meetings|seats|tabs|networks|chats|questions";
    expect(Object.entries(flatten(en)).filter(([key, text]) => new RegExp(`\\{\\w+\\} (new |earlier |more )?(${nouns})\\b`).test(text) && !["chat.typingMany", "webinar.seatedOf"].includes(key)).map(([key]) => key)).toEqual([]);
  });

  it("one spelling in every text (BUG-330)", () => {
    expect(wrong("en", /organiz|customiz|\bcolor|favorite|e-mail/i)).toEqual([]);
    // Tone marks go on the last vowel of oa, oe, uy, as in the rest of the product; "micro", "email", "liên kết".
    expect(wrong("vi", /[tTxXhHkK](òa|óa|ỏa|õa|ọa)(?!\p{L})|(?<![qQ])(ủy|úy|ùy|ũy|ụy)(?!\p{L})|micrô|\bmic\b|e-mail|\blink\b/iu)).toEqual([]);
  });

  it("one Vietnamese name for each thing (BUG-330)", () => {
    expect(wrong("vi", /khán giả|chủ sở hữu|town ?hall|hội thảo trực tuyến|nhóm chat|phòng xanh|phòng nhóm nhỏ|tắt tiếng|điều tiết|biểu cảm|một-một|1:1/iu)).toEqual([]);
  });
});

describe("source conventions", () => {
  const tsx = sources.filter((f) => f.endsWith(".tsx"));

  it("no colour literals in TSX (colours come from theme tokens)", () => {
    const offenders = tsx.filter((f) => /#[0-9a-fA-F]{3,8}\b|rgba?\(|hsla?\(/.test(readFileSync(f, "utf8")));
    expect(offenders).toEqual([]);
  });

  it("no `any` type", () => {
    const offenders = sources.filter((f) => /:\s*any\b|<any>|as any\b/.test(readFileSync(f, "utf8")));
    expect(offenders).toEqual([]);
  });

  it("no hard-coded text between JSX tags", () => {
    const offenders: string[] = [];
    for (const f of tsx) {
      // Text after a real tag end (not "=>" / "->"), without code characters, before the next tag.
      for (const m of readFileSync(f, "utf8").matchAll(/(?<![=-])>\s*([^<>{}\n()"'=&?;:]*\p{L}{2,}[^<>{}\n()"'=&?;:]*)\s*</gu)) {
        offenders.push(`${f}: ${m[1]!.trim()}`);
      }
    }
    expect(offenders).toEqual([]);
  });

  it("no physical left/right in styles (RTL-safe logical properties)", () => {
    const css = files(root, /\.css$/).map((f) => readFileSync(f, "utf8")).join("\n");
    const code = sources.map((f) => readFileSync(f, "utf8")).join("\n");
    expect(css + code).not.toMatch(/\b(margin|padding)-(left|right)\b|\b(marginLeft|marginRight|paddingLeft|paddingRight)\b|text-align:\s*(left|right)/);
  });

  it("HTTP only through src/api", () => {
    const offenders = sources.filter((f) => !f.includes(join("src", "api")) && !f.endsWith("config.ts") && /\bfetch\(/.test(readFileSync(f, "utf8")));
    expect(offenders).toEqual([]);
  });
});

describe("dynamic keys", () => {
  const enKeys = new Set(Object.keys(flatten(en)));

  it("every rail app and module has a label and an empty state in English", () => {
    for (const key of [...railApps.map((a) => a.key), "admin"]) {
      expect(enKeys.has(`nav.${key}`), key).toBe(true);
      expect(enKeys.has(`empty.${key}.title`), key).toBe(true);
      expect(enKeys.has(`empty.${key}.body`), key).toBe(true);
    }
  });

  it("every way of listing files has a label in every language (BUG-105)", () => {
    for (const [lang, table] of Object.entries(locales)) {
      const keys = flatten(table);
      for (const view of FILE_VIEWS) expect(typeof keys[`files.view.${view}`], `${lang} ${view}`).toBe("string");
    }
  });

  it("every supported language has a display name", () => {
    for (const l of supportedLanguages) expect(enKeys.has(`languageName.${l}`), l).toBe(true);
  });
});

describe("layout", () => {
  it("the top bar with the search box (Ctrl+E) shows on wide screens too, not only on phones (BUG-107)", () => {
    const css = readFileSync(join(__dirname, "styles.css"), "utf8");
    // The wide-screen defaults: the rules left once every @media block is taken out.
    let top = css.replace(/\/\*[\s\S]*?\*\//g, "");
    for (let at = top.indexOf("@media"); at >= 0; at = top.indexOf("@media")) {
      let i = top.indexOf("{", at) + 1;
      for (let depth = 1; depth > 0; i++) depth += top[i] === "{" ? 1 : top[i] === "}" ? -1 : 0;
      top = top.slice(0, at) + top.slice(i);
    }
    const rules = [...top.matchAll(/([^{}]*)\{([^}]*)\}/g)].filter((m) => m[1]?.trim() === ".bc-topbar").map((m) => m[2] ?? "");
    expect(rules.length).toBeGreaterThan(0);
    for (const rule of rules) expect(rule).not.toMatch(/display:\s*none/);
  });

  it("a page of one pane (no list beside it) shows that pane on phones too (BUG-109)", () => {
    const css = readFileSync(join(__dirname, "styles.css"), "utf8");
    const pages = sources.filter((file) => file.endsWith(".tsx") && !file.endsWith(".test.tsx"))
      .map((file) => readFileSync(file, "utf8"))
      .filter((code) => code.includes("\"bc-module") && !code.includes("bc-list"))
      .flatMap((code) => [...code.matchAll(/className="bc-module ([\w-]+)"/g)].map((m) => m[1] ?? ""));
    expect(pages.length).toBeGreaterThan(0);
    for (const page of pages) {
      expect(css, page).toMatch(new RegExp(`\\.${page} \\{[^}]*grid-template-columns: minmax\\(0, 1fr\\)`));
      expect(css, page).toMatch(new RegExp(`\\.${page} \\.bc-content \\{[^}]*display: flex`));
    }
  });

  it("the call's side panels stay above its controls, however many rows the controls wrap to (BUG-115)", () => {
    const css = readFileSync(join(__dirname, "media", "calls.css"), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
    // Placed in the grid rows above the controls (row 4), an absolute panel takes those rows as its box.
    for (const panel of ["bc-call-chat", "bc-call-people", "bc-call-add", "bc-call-view-menu", "bc-call-self", "bc-call-reaction-bar", "bc-call-notice"]) {
      const rule = [...css.matchAll(/([^{}]*)\{([^}]*)\}/g)]
        .find((m) => (m[1] ?? "").includes(`.bc-call > .${panel}`) && /grid-row:\s*1 \/ 4/.test(m[2] ?? ""));
      expect(rule, panel).toBeTruthy();
    }
  });

  it("the phone's bottom rail shares the width out, whatever the text size: its list may be narrower than its labels (BUG-123)", () => {
    const css = readFileSync(join(__dirname, "styles.css"), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
    const phone = css.slice(css.indexOf("@media (max-width: 720px)"));
    const list = [...phone.matchAll(/([^{}]*)\{([^}]*)\}/g)].find((m) => (m[1] ?? "").trim() === ".bc-rail-apps");
    expect(list?.[2]).toMatch(/min-inline-size:\s*0/);
  });

  it("the name of someone waiting in the lobby keeps room to be read: the buttons go to the next line instead (BUG-124)", () => {
    const css = readFileSync(join(__dirname, "media", "calls.css"), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
    const rule = (selector: string) => [...css.matchAll(/([^{}]*)\{([^}]*)\}/g)].find((m) => (m[1] ?? "").trim() === selector)?.[2] ?? "";
    expect(rule(".bc-call-lobby-list li")).toMatch(/flex-wrap:\s*wrap/);
    expect(rule(".bc-call-lobby-list li span")).toMatch(/flex:\s*1 1 \d+(\.\d+)?rem/);
  });

  it("the admin page is as wide as the screen: a wide table scrolls inside its own section, not the whole page sideways (BUG-132)", () => {
    const css = readFileSync(join(__dirname, "modules", "admin", "AdminPage.css"), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
    const rule = (selector: string) => [...css.matchAll(/([^{}]*)\{([^}]*)\}/g)].find((m) => (m[1] ?? "").trim() === selector)?.[2] ?? "";
    expect(rule(".bc-admin")).toMatch(/grid-template-columns:\s*minmax\(0,\s*1fr\)/);
    expect(rule(".bc-admin-section")).toMatch(/overflow-x:\s*auto/);
  });
});

describe("shortcuts", () => {
  it("a component drawn as a meeting dialog loads the dialog's styles itself, wherever it opens (BUG-130)", () => {
    // The styles live with the calendar, whose code is loaded only when it opens: a dialog opened from chat or a team before
    // the calendar was ever opened showed unstyled, in the page's flow, its URL cut short.
    const users = sources.filter((f) => f.endsWith(".tsx") && readFileSync(f, "utf8").includes("bc-meeting-dialog"));
    expect(users.length).toBeGreaterThan(0);
    for (const file of users) {
      expect(readFileSync(file, "utf8"), file).toMatch(/import\s+"[./]*(calendar\/)?CalendarWorkspace\.css";/);
    }
  });

  it("Ctrl+Shift+<n> maps to the n-th app; plain Ctrl+<n> stays with the browser", async () => {
    const { appForShortcut } = await import("./layout/apps");
    const k = (code: string, mods: Partial<KeyboardEvent>) =>
      appForShortcut({ ctrlKey: false, metaKey: false, shiftKey: false, altKey: false, code, ...mods });
    expect(k("Digit2", { ctrlKey: true, shiftKey: true })?.key).toBe("chat");
    expect(k("Digit7", { ctrlKey: true, shiftKey: true })?.key).toBe("apps");
    expect(k("Digit8", { ctrlKey: true, shiftKey: true })?.key).toBe("events");
    expect(k("Digit9", { ctrlKey: true, shiftKey: true })).toBeNull();
    expect(k("Digit2", { ctrlKey: true })).toBeNull();
    expect(k("Digit2", { altKey: true })).toBeNull();
    // The desktop app has no tabs: Ctrl+<n> opens the app there (T-408).
    expect(appForShortcut({ ctrlKey: true, metaKey: false, shiftKey: false, altKey: false, code: "Digit2" }, true)?.key).toBe("chat");
    expect(appForShortcut({ ctrlKey: true, metaKey: false, shiftKey: false, altKey: true, code: "Digit2" }, true)).toBeNull();
  });
});

describe("auth", () => {
  it("returns only to same-origin, non-callback paths after sign-in", async () => {
    const { safeReturnPath } = await import("./auth/auth");
    expect(safeReturnPath("/chat?x=1")).toBe("/chat?x=1");
    expect(safeReturnPath("//evil.example/")).toBe("/");
    expect(safeReturnPath("/\\evil.example/")).toBe("/");
    expect(safeReturnPath("/\nevil.example/")).toBe("/");
    expect(safeReturnPath("https://evil.example/")).toBe("/");
    expect(safeReturnPath("/auth/callback")).toBe("/");
    expect(safeReturnPath(undefined)).toBe("/");
  });
  it("reads the claims of an insufficient_claims answer and sends the CSRF header, never a token", async () => {
    const { insufficientClaims, sessionHeaders } = await import("./auth/auth");
    expect(insufficientClaims('Bearer error="insufficient_claims", error_description="token revoked: x", claims="eyJhIjoxfQ"')).toBe("eyJhIjoxfQ");
    expect(insufficientClaims('Bearer error="invalid_token"')).toBeNull();
    expect(insufficientClaims(null)).toBeNull();
    expect(sessionHeaders()).toEqual({ "X-BlueChat-Csrf": "1" });
  });
});

describe("styles", () => {
  it("every --bc- variable the styles read is a colour of the palettes or is set somewhere, so no theme falls back to another's colour (BUG-161)", () => {
    const all = [...sources, ...files(root, /\.css$/)].map((f) => [f, readFileSync(f, "utf8")] as const);
    const known = new Set([...Object.keys(palettes.light), "onHighlight"]);
    for (const [, text] of all) for (const m of text.matchAll(/--bc-([\w-]+)["'\]\s]*(?:as string)?\]?\s*:/g)) known.add(m[1]!);
    const optional = new Set(["call-bg", "onEvent"]); // set by nobody today: their fallback is the design
    const missing = all.flatMap(([f, text]) => [...text.matchAll(/var\(--bc-([\w-]+)/g)].filter((m) => !known.has(m[1]!) && !optional.has(m[1]!)).map((m) => `${f}: ${m[1]}`));
    expect(missing).toEqual([]);
  });

  it("a phone keeps the join bar, notifications and submenus inside the screen and off the app bar (BUG-213, BUG-215)", () => {
    const styles = readFileSync(join(root, "styles.css"), "utf8");
    expect(styles).toMatch(/\.bc-topbar > \.bc-join-bar \{[^}]*box-sizing: border-box/);
    expect(styles).toMatch(/\.ant-notification-bottomRight, \.ant-notification-bottomLeft \{ margin-block-end: /);
    expect(styles).toMatch(/\.ant-dropdown-menu-submenu-popup \{ inset-inline-start: [^;]+ !important/);
  });

  it("each plain class rule lives in one stylesheet, so one screen's styles cannot leak into another's", () => {
    const owners = new Map<string, Set<string>>();
    for (const file of files(root, /\.css$/)) {
      const text = readFileSync(file, "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
      for (const match of text.matchAll(/([^{}]+)\{/g)) {
        const selector = match[1]!.trim();
        if (selector.startsWith("@")) continue;
        for (const part of selector.split(",")) {
          const name = /^\.([\w-]+)$/.exec(part.trim())?.[1];
          if (name) owners.set(name, (owners.get(name) ?? new Set()).add(file.slice(root.length + 1)));
        }
      }
    }
    expect([...owners].filter(([, where]) => where.size > 1).map(([name, where]) => `${name}: ${[...where].join(", ")}`)).toEqual([]);
  });
});

