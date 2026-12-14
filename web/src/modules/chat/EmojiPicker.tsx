import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { useSession } from "../../store/session";
import { addCustomEmoji, deleteCustomEmoji, useCustomEmojis } from "../../api/customEmojis";
import { EmojiGlyph } from "./EmojiGlyph";

/** [emoji, English name, Vietnamese "name · keywords" (CLDR), five one-tone forms from light to dark when it has them]. */
type EmojiEntry = [string, string, string, string[]?];

/** Lower case without accents, so "ten lua" finds "tên lửa". */
function fold(text: string): string {
  return text.normalize("NFD").replace(/\p{M}/gu, "").replace(/đ/g, "d").replace(/Đ/g, "d").toLowerCase();
}
type EmojiGroup = { group: string; emoji: EmojiEntry[] };

/** Swatches for the tone choice; index 0 is the default (yellow) form. */
const TONES = ["✋", "✋🏻", "✋🏼", "✋🏽", "✋🏾", "✋🏿"];
let chosenTone = 0;

/** Unicode's emoji list (scripts/gen-emoji-data.py), loaded only when a picker first opens. */
let catalog: Promise<EmojiGroup[]> | null = null;
function loadCatalog(): Promise<EmojiGroup[]> {
  catalog ??= import("./emojiData.json").then((data) => (data.default as unknown as { groups: EmojiGroup[] }).groups);
  return catalog;
}

const MAX_RESULTS = 120;

/** The one-tone form of each emoji that has one, for skin tone 1-5 (T-430); the others as they are. */
export async function withTone(list: readonly string[], tone: number): Promise<string[]> {
  if (tone < 1 || tone > 5) return [...list];
  const forms = new Map((await loadCatalog()).flatMap((item) => item.emoji).filter((entry) => entry[3]).map((entry) => [entry[0], entry[3]!]));
  return list.map((emoji) => forms.get(emoji)?.[tone - 1] ?? emoji);
}

/** An emoji's name in the language ("vi" takes the Vietnamese CLDR name, before its keywords); null when it is not a Unicode one. */
export async function emojiName(emoji: string, language: string): Promise<string | null> {
  const entry = (await loadCatalog()).flatMap((item) => item.emoji).find((item) => item[0] === emoji || item[3]?.includes(emoji));
  if (!entry) return null;
  const name = language.startsWith("vi") ? entry[2].split(" · ")[0]!.trim() : entry[1];
  return name ? name.charAt(0).toLocaleUpperCase(language) + name.slice(1) : null;
}

/** Emoji whose English or Vietnamese name has a word starting with <paramref name="query"/> (":smi" in the compose box, T-049),
 * the ones whose name starts with it first. */
/** A suggestion: a Unicode emoji, or one of the organisation's (`custom` is its key, "custom:<id>"; T-049, T-062). */
export interface EmojiSuggestion { emoji: string; name: string; custom?: string }

export async function searchEmoji(query: string, limit = 8, custom: readonly { key: string; name: string }[] = []): Promise<EmojiSuggestion[]> {
  const q = fold(query.trim());
  if (q.length < 2) return [];
  const all = (await loadCatalog()).flatMap((item) => item.emoji);
  const words = (text: string) => fold(text).split(/[^a-z0-9]+/);
  // The organisation's emojis come first among equally good matches: people type their names on purpose.
  const own = custom.map((item) => ({ emoji: `:${item.name}:`, name: item.name, custom: item.key,
    score: fold(item.name).startsWith(q) ? 0 : words(item.name).some((word) => word.startsWith(q)) ? 1 : 3 }));
  const scored = all.map(([emoji, name, vi]) => {
    const english = fold(name);
    const score = english.startsWith(q) ? 0 : words(name).some((word) => word.startsWith(q)) ? 1 : words(vi).some((word) => word.startsWith(q)) ? 2 : 3;
    return { emoji, name, score };
  });
  return [...own, ...scored].filter((item) => item.score < 3).sort((a, b) => a.score - b.score).slice(0, limit)
    .map(({ score: _score, ...item }) => item);
}

/** Every emoji, by group or by searching the English Unicode names; Escape closes. */
export function EmojiPicker({ onPick, onClose, label, custom = false }: { onPick: (emoji: string) => void; onClose: () => void; label: string;
  /** Offer the organisation's own emojis too (reactions, T-062): they are picked as their key, "custom:<id>". */
  custom?: boolean }) {
  const { t, i18n } = useTranslation();
  const vietnamese = i18n.language?.startsWith("vi") ?? false;
  const [groups, setGroups] = useState<EmojiGroup[] | null>(null);
  const [group, setGroup] = useState("smileys");
  const [query, setQuery] = useState("");
  // The tone is my setting (T-429), kept on the server once settings have loaded; before that, while the page is open.
  const settings = useSession((state) => state.settings);
  const setSettings = useSession((state) => state.setSettings);
  const [tone, setTone] = useState(settings?.skinTone ?? chosenTone);
  const chooseTone = (index: number) => {
    chosenTone = index;
    setTone(index);
    if (!settings || settings.skinTone === index) return;
    const next = { ...settings, skinTone: index };
    setSettings(next);
    // Loaded when needed: the picker is used in many places that never change a setting.
    void import("../../api/client").then(({ api }) => api.saveSettings(next)).then(setSettings).catch(() => undefined);
  };
  const search = useRef<HTMLInputElement>(null);
  const library = useCustomEmojis(custom);
  const showCustom = custom && library?.enabled === true && (library.emojis.length > 0 || library.canUpload);
  const customShown = useMemo(() => {
    if (!library) return [];
    const q = fold(query.trim());
    return library.emojis.filter((item) => !q || item.name.includes(q));
  }, [library, query]);
  useEffect(() => {
    let live = true;
    void loadCatalog().then((loaded) => { if (live) setGroups(loaded); });
    // With a mouse the search takes the focus at once; on a touch screen that would raise the keyboard over the grid.
    if (!window.matchMedia?.("(pointer: coarse)").matches) search.current?.focus();
    return () => { live = false; };
  }, []);
  const shown = useMemo(() => {
    if (!groups) return [];
    const q = fold(query.trim());
    if (!q) return groups.find((item) => item.group === group)?.emoji ?? [];
    // English names and Vietnamese names or keywords both match, whatever the interface language.
    return groups.flatMap((item) => item.emoji).filter(([, name, vi]) => fold(name).includes(q) || fold(vi).includes(q)).slice(0, MAX_RESULTS);
  }, [group, groups, query]);
  return (
    <div className="bc-emoji-picker" role="dialog" aria-label={label} onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
      <input ref={search} type="search" className="bc-emoji-search" aria-label={t("emoji.search")} placeholder={t("emoji.search")}
        value={query} onChange={(event) => setQuery(event.target.value)} />
      <div className="bc-emoji-groups" role="group" aria-label={t("emoji.tone")}>
        {TONES.map((swatch, index) => <button key={swatch} type="button" aria-pressed={tone === index} aria-label={t(`emoji.tones.${index}`)}
          onClick={() => chooseTone(index)}>{swatch}</button>)}
      </div>
      {!query && groups && <div className="bc-emoji-groups" role="group" aria-label={t("emoji.groups")}>
        {groups.map((item) => <button key={item.group} type="button" aria-pressed={group === item.group} onClick={() => setGroup(item.group)}>
          {t(`emoji.group.${item.group}`)}</button>)}
        {showCustom && <button type="button" aria-pressed={group === "custom"} onClick={() => setGroup("custom")}>{t("emoji.group.custom")}</button>}
      </div>}
      {showCustom && (group === "custom" || query.trim()) && customShown.length > 0 && <div className="bc-emoji-grid" aria-label={t("emoji.group.custom")}>
        {customShown.map((item) => <button key={item.id} type="button" aria-label={`:${item.name}:`} title={`:${item.name}:`} onClick={() => onPick(item.key)}>
          <EmojiGlyph value={item.key} /></button>)}
      </div>}
      {showCustom && group === "custom" && !query.trim() && library && <CustomEmojiTools library={library.emojis} canUpload={library.canUpload} />}
      {group === "custom" && !query.trim() ? null : !groups ? <p className="bc-chat-status">{t("app.loading")}</p>
        : shown.length === 0 ? <p className="bc-chat-status">{t("emoji.none")}</p>
        : <div className="bc-emoji-grid">
          {shown.map(([emoji, name, vi, tones]) => {
            const value = tone > 0 && tones ? tones[tone - 1]! : emoji;
            const label = vietnamese && vi ? vi.split(" · ")[0]! : name;
            return <button key={emoji} type="button" aria-label={label} title={label} onClick={() => onPick(value)}>{value}</button>;
          })}
        </div>}
    </div>
  );
}

/** Adding an emoji (name and image) and, for those allowed, deleting one. */
function CustomEmojiTools({ library, canUpload }: { library: { id: string; name: string; canDelete: boolean }[]; canUpload: boolean }) {
  const { t } = useTranslation();
  const [name, setName] = useState("");
  const [file, setFile] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const run = async (action: () => Promise<void>) => {
    setBusy(true);
    setError(null);
    try { await action(); } catch (failure) { setError(failure instanceof ApiError ? failure.title : t("people.failed")); } finally { setBusy(false); }
  };
  const add = () => {
    if (file && name.trim().length >= 2 && !busy) void run(async () => { await addCustomEmoji(name.trim(), file); setName(""); setFile(null); });
  };
  const deletable = library.filter((item) => item.canDelete);
  return <div className="bc-emoji-custom-tools">
    {/* Not a <form>: the picker sits inside the composer's form, and a nested form submits the page in a real browser. */}
    {canUpload && <div role="group" aria-label={t("emoji.customAdd")}>
      <input aria-label={t("emoji.customName")} placeholder={t("emoji.customName")} value={name} maxLength={32}
        onChange={(event) => setName(event.target.value.toLowerCase())} onKeyDown={(event) => { if (event.key === "Enter") { event.preventDefault(); add(); } }} />
      <input type="file" aria-label={t("emoji.customImage")} accept="image/png,image/gif,image/jpeg,image/webp" onChange={(event) => setFile(event.target.files?.[0] ?? null)} />
      <button type="button" className="bc-people-primary" disabled={busy || !file || name.trim().length < 2} onClick={add}>{t("emoji.customAdd")}</button>
      <small>{t("emoji.customHint")}</small>
    </div>}
    {deletable.length > 0 && <ul className="bc-emoji-custom-list">{deletable.map((item) => <li key={item.id}>:{item.name}:
      <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("emoji.customDelete", { name: item.name })}
        onClick={() => void run(() => deleteCustomEmoji(item.id))}>{t("teams.remove")}</button></li>)}</ul>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </div>;
}
