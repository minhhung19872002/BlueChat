import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { customEmojiImage, isCustomEmoji, useCustomEmojis } from "../../api/customEmojis";

/** A reaction's emoji: the character itself, or the organisation's image for a custom one (`custom:<id>`). */
export function EmojiGlyph({ value }: { value: string }) {
  const { t } = useTranslation();
  const custom = isCustomEmoji(value);
  const library = useCustomEmojis(custom);
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    if (!custom) return;
    let live = true;
    void customEmojiImage(value).then((loaded) => { if (live) setUrl(loaded); }).catch(() => undefined);
    return () => { live = false; };
  }, [custom, value]);
  if (!custom) return <>{value}</>;
  // A deleted emoji is no longer in the library but keeps its image on old reactions.
  const name = library?.emojis.find((item) => item.key === value)?.name;
  const label = name ? `:${name}:` : t("emoji.customOne");
  return url ? <img className="bc-custom-emoji" src={url} alt={label} title={label} /> : <span className="bc-custom-emoji" aria-label={label} />;
}

/** The text a screen reader hears for a reaction's emoji. */
export function useEmojiLabel(value: string): string {
  const { t } = useTranslation();
  const library = useCustomEmojis(isCustomEmoji(value));
  if (!isCustomEmoji(value)) return value;
  const name = library?.emojis.find((item) => item.key === value)?.name;
  return name ? `:${name}:` : t("emoji.customOne");
}
