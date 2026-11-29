import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";

type EmojiGroup = { group: string; emoji: [string, string][] };

/** Unicode's emoji list (scripts/gen-emoji-data.py), loaded only when a picker first opens. */
let catalog: Promise<EmojiGroup[]> | null = null;
function loadCatalog(): Promise<EmojiGroup[]> {
  catalog ??= import("./emojiData.json").then((data) => (data.default as unknown as { groups: EmojiGroup[] }).groups);
  return catalog;
}

const MAX_RESULTS = 120;

/** Every emoji, by group or by searching the English Unicode names; Escape closes. */
export function EmojiPicker({ onPick, onClose, label }: { onPick: (emoji: string) => void; onClose: () => void; label: string }) {
  const { t } = useTranslation();
  const [groups, setGroups] = useState<EmojiGroup[] | null>(null);
  const [group, setGroup] = useState("smileys");
  const [query, setQuery] = useState("");
  const search = useRef<HTMLInputElement>(null);
  useEffect(() => {
    let live = true;
    void loadCatalog().then((loaded) => { if (live) setGroups(loaded); });
    search.current?.focus();
    return () => { live = false; };
  }, []);
  const shown = useMemo(() => {
    if (!groups) return [];
    const q = query.trim().toLocaleLowerCase();
    if (!q) return groups.find((item) => item.group === group)?.emoji ?? [];
    return groups.flatMap((item) => item.emoji).filter(([, name]) => name.includes(q)).slice(0, MAX_RESULTS);
  }, [group, groups, query]);
  return (
    <div className="bc-emoji-picker" role="dialog" aria-label={label} onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
      <input ref={search} type="search" className="bc-emoji-search" aria-label={t("emoji.search")} placeholder={t("emoji.search")}
        value={query} onChange={(event) => setQuery(event.target.value)} />
      {!query && groups && <div className="bc-emoji-groups" role="group" aria-label={t("emoji.groups")}>
        {groups.map((item) => <button key={item.group} type="button" aria-pressed={group === item.group} onClick={() => setGroup(item.group)}>
          {t(`emoji.group.${item.group}`)}</button>)}
      </div>}
      {!groups ? <p className="bc-chat-status">{t("app.loading")}</p>
        : shown.length === 0 ? <p className="bc-chat-status">{t("emoji.none")}</p>
        : <div className="bc-emoji-grid">
          {shown.map(([emoji, name]) => <button key={emoji} type="button" aria-label={name} title={name} onClick={() => onPick(emoji)}>{emoji}</button>)}
        </div>}
    </div>
  );
}
