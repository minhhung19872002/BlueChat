import { useEffect, useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { addSticker, deleteSticker, stickerImage, useStickers, type Sticker } from "../../api/stickers";

/** The organisation's stickers (docs/00 D82): pick one to send it at once; add one; remove those the caller may. */
export function StickerPicker({ onPick, onClose, disabled }: { onPick: (sticker: Sticker) => void; onClose: () => void; disabled?: boolean }) {
  const { t } = useTranslation();
  const library = useStickers();
  const [query, setQuery] = useState("");
  const shown = useMemo(() => {
    const words = query.trim().toLocaleLowerCase();
    return (library?.stickers ?? []).filter((sticker) => !words || sticker.name.toLocaleLowerCase().includes(words));
  }, [library, query]);
  return (
    <div className="bc-sticker-picker" role="dialog" aria-label={t("sticker.title")} onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
      {!library ? <p className="bc-chat-status">{t("app.loading")}</p>
        : !library.enabled ? <p className="bc-chat-status">{t("sticker.off")}</p>
        : <>
          <input type="search" className="bc-emoji-search" aria-label={t("sticker.search")} placeholder={t("sticker.search")} value={query}
            onChange={(event) => setQuery(event.target.value)} autoFocus />
          {shown.length === 0 ? <p className="bc-chat-status">{t(library.stickers.length === 0 ? "sticker.empty" : "sticker.none")}</p>
            : <div className="bc-sticker-grid">{shown.map((sticker) => <button key={sticker.id} type="button" disabled={disabled}
                aria-label={t("sticker.send", { name: sticker.name })} title={sticker.name} onClick={() => onPick(sticker)}>
                <StickerImage stickerKey={sticker.key} name={sticker.name} /></button>)}</div>}
          <StickerTools stickers={library.stickers} canUpload={library.canUpload} />
        </>}
    </div>
  );
}

export function StickerImage({ stickerKey, name }: { stickerKey: string; name: string }) {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    let live = true;
    void stickerImage(stickerKey).then((loaded) => { if (live) setUrl(loaded); }).catch(() => undefined);
    return () => { live = false; };
  }, [stickerKey]);
  return url ? <img src={url} alt={name} className="bc-sticker" /> : <span className="bc-sticker-pending">{name}</span>;
}

function StickerTools({ stickers, canUpload }: { stickers: Sticker[]; canUpload: boolean }) {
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
    if (file && name.trim() && !busy) void run(async () => { await addSticker(name.trim(), file); setName(""); setFile(null); });
  };
  const deletable = stickers.filter((sticker) => sticker.canDelete);
  return <div className="bc-emoji-custom-tools">
    {/* Not a <form>: the picker sits inside the composer's form, and a nested form submits the page in a real browser. */}
    {canUpload && <div role="group" aria-label={t("sticker.add")}>
      <input aria-label={t("sticker.name")} placeholder={t("sticker.name")} value={name} maxLength={40} onChange={(event) => setName(event.target.value)}
        onKeyDown={(event) => { if (event.key === "Enter") { event.preventDefault(); add(); } }} />
      <input type="file" aria-label={t("sticker.image")} accept="image/png,image/gif,image/jpeg,image/webp" onChange={(event) => setFile(event.target.files?.[0] ?? null)} />
      <button type="button" className="bc-people-primary" disabled={busy || !file || !name.trim()} onClick={add}>{t("sticker.add")}</button>
    </div>}
    {deletable.length > 0 && <ul className="bc-emoji-custom-list">{deletable.map((sticker) => <li key={sticker.id}>{sticker.name}
      <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("sticker.delete", { name: sticker.name })}
        onClick={() => void run(() => deleteSticker(sticker.id))}>{t("teams.remove")}</button></li>)}</ul>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </div>;
}
