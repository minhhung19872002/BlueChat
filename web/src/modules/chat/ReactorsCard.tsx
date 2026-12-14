import { Popover } from "antd";
import { useEffect, useState, type ReactElement } from "react";
import { useTranslation } from "react-i18next";
import { EmojiGlyph } from "./EmojiGlyph";
import { emojiName } from "./EmojiPicker";
import "./ReactorsCard.css";

/** Two letters for a name's circle. */
function initials(name: string): string {
  const words = name.trim().split(/\s+/).filter(Boolean);
  return ((words[0]?.[0] ?? "") + (words.length > 1 ? words[words.length - 1]![0] : "")).toLocaleUpperCase() || "?";
}

function Card({ emoji, people }: { emoji: string; people: string[] }) {
  const { i18n } = useTranslation();
  const [name, setName] = useState<string | null>(null);
  useEffect(() => {
    let live = true;
    void emojiName(emoji, i18n.language).then((found) => { if (live) setName(found); }).catch(() => undefined);
    return () => { live = false; };
  }, [emoji, i18n.language]);
  return <div className="bc-reactors">
    <p className="bc-reactors-title"><EmojiGlyph value={emoji} /> {name ?? ""}</p>
    <ul>{people.map((person, index) => <li key={`${person}-${index}`}><span className="bc-reactors-avatar" aria-hidden="true">{initials(person)}</span>{person}</li>)}</ul>
  </div>;
}

/**
 * Pointing at a reaction shows who reacted with it (T-470): a card titled with the reaction's name, then each person with their
 * initials and name — as Teams desktop shows it ("Like", "Heart" and the people; compared by hand 2026-12-14). The chip keeps its
 * accessible name with the names (T-425), so screen readers do not depend on the card.
 */
export function ReactorsCard({ emoji, people, children }: { emoji: string; people: string[]; children: ReactElement }) {
  if (people.length === 0) return children;
  return <Popover content={<Card emoji={emoji} people={people} />} trigger={["hover", "focus"]} placement="bottom" mouseEnterDelay={0.4} arrow={false}>
    {children}
  </Popover>;
}
