import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/errors";
import { brandedReactionsApi, type BrandedReaction } from "../../api/brandedReactions";

/** One reaction's image, loaded with the session. */
function ReactionImage({ id }: { id: string }) {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    let live = true;
    let made: string | null = null;
    void brandedReactionsApi.image(id).then((value) => { made = value; if (live) setUrl(value); else URL.revokeObjectURL(value); }).catch(() => undefined);
    return () => { live = false; if (made) URL.revokeObjectURL(made); };
  }, [id]);
  return url ? <img className="bc-admin-reaction" src={url} alt="" /> : null;
}

/**
 * Branded meeting reactions (T-341; Microsoft Support "Use meeting themes in Microsoft Teams": "If your IT admin uploaded branded
 * reactions, they'll be available for you to use automatically"): up to 10 images everyone in the organisation can react with in meetings.
 */
export function BrandedReactionsAdmin({ canEdit }: { canEdit: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const reactions = useQuery({ queryKey: ["admin-branded-reactions"], queryFn: brandedReactionsApi.list });
  const [name, setName] = useState("");
  const [file, setFile] = useState<File | null>(null);
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => queryClient.invalidateQueries({ queryKey: ["admin-branded-reactions"] }))
      .catch((e: unknown) => { setError(e instanceof ApiError && e.title ? e.title : t("error.generic")); throw e; });
  };
  const list: BrandedReaction[] = reactions.data ?? [];
  return <section className="bc-admin-section" aria-label={t("admin.brandedReactions.title")}>
    <h2>{t("admin.brandedReactions.title")}</h2>
    <p className="bc-admin-hint">{t("admin.brandedReactions.hint")}</p>
    {error && <p role="alert">{error}</p>}
    <ul className="bc-admin-list">
      {list.map((item) => <li key={item.id}>
        <ReactionImage id={item.id} /><strong>{item.name}</strong>
        {canEdit && <span className="bc-admin-actions">
          <button type="button" onClick={() => { if (window.confirm(t("admin.brandedReactions.confirmDelete", { name: item.name }))) void run(brandedReactionsApi.remove(item.id)).catch(() => undefined); }}>
            {t("admin.policies.delete")}</button>
        </span>}
      </li>)}
    </ul>
    {reactions.data?.length === 0 && <p>{t("admin.brandedReactions.none")}</p>}
    {canEdit && list.length < 10 && <form className="bc-admin-form" aria-label={t("admin.brandedReactions.add")} onSubmit={(event) => {
      event.preventDefault();
      if (!file) return;
      void run(brandedReactionsApi.add(name.trim(), file)).then(() => { setName(""); setFile(null); event.currentTarget?.reset(); }).catch(() => undefined);
    }}>
      <label>{t("admin.brandedReactions.name")}<input value={name} maxLength={32} onChange={(e) => setName(e.target.value)} /></label>
      <label>{t("admin.brandedReactions.image")}<input type="file" accept="image/png,image/gif,image/jpeg,image/webp" onChange={(e) => setFile(e.target.files?.[0] ?? null)} /></label>
      <button type="submit" className="bc-primary" disabled={!file || name.trim().length < 2}>{t("admin.brandedReactions.add")}</button>
    </form>}
  </section>;
}
