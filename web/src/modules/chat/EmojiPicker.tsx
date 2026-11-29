import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";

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

/** Every emoji, by group or by searching the English Unicode names; Escape closes. */
export function EmojiPicker({ onPick, onClose, label }: { onPick: (emoji: string) => void; onClose: () => void; label: string }) {
  const { t, i18n } = useTranslation();
  const vietnamese = i18n.language?.startsWith("vi") ?? false;
  const [groups, setGroups] = useState<EmojiGroup[] | null>(null);
  const [group, setGroup] = useState("smileys");
  const [query, setQuery] = useState("");
  // Remembered while the page is open, like the last group a person used.
  const [tone, setTone] = useState(chosenTone);
  const search = useRef<HTMLInputElement>(null);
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
          onClick={() => { chosenTone = index; setTone(index); }}>{swatch}</button>)}
      </div>
      {!query && groups && <div className="bc-emoji-groups" role="group" aria-label={t("emoji.groups")}>
        {groups.map((item) => <button key={item.group} type="button" aria-pressed={group === item.group} onClick={() => setGroup(item.group)}>
          {t(`emoji.group.${item.group}`)}</button>)}
      </div>}
      {!groups ? <p className="bc-chat-status">{t("app.loading")}</p>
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
