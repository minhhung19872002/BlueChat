import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { fileObjectUrl, uploadFile } from "../../api/tus";
import type { FileVersion } from "../../api/types";

/** Where a new version is uploaded: the chat the file is in, or its channel. */
export type VersionTarget = string | { teamId: string; channelId: string };

/**
 * A file's versions (T-122): upload a new version (the file keeps its name and place, every message shows the new content),
 * see earlier ones, download any of them and make an earlier one current again. `canEdit`: the uploader, or anyone in the
 * channel for a file in a channel's Files tab.
 */
export function FileVersions({ fileId, name, target, canEdit, onChanged }: { fileId: string; name: string; target: VersionTarget;
  canEdit: boolean; onChanged?: () => void | Promise<unknown> }) {
  const { t, i18n } = useTranslation();
  const [versions, setVersions] = useState<FileVersion[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string | null>(null);
  const load = async () => {
    try { setVersions(await api.fileVersions(fileId)); } catch { setNotice(t("files.versionsFailed")); }
  };
  const run = async (work: () => Promise<unknown>) => {
    setBusy(true);
    setNotice(null);
    try {
      await work();
      await onChanged?.();
      if (versions) await load();
      setNotice(t("files.versionSaved"));
    } catch {
      setNotice(t("files.versionFailed"));
    } finally {
      setBusy(false);
    }
  };
  const download = async (version: FileVersion) => {
    const url = await fileObjectUrl(version.id);
    const link = document.createElement("a");
    link.href = url;
    link.download = name;
    link.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 60_000);
  };
  const when = (at: string) => new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" }).format(new Date(at));
  return <div className="bc-file-versions">
    {canEdit && <label className="bc-chat-action">{t(busy ? "files.uploadBusy" : "files.newVersion")}
      <input type="file" className="bc-visually-hidden" disabled={busy} aria-label={t("files.newVersionOf", { name })} onChange={(event) => {
        const file = event.currentTarget.files?.[0];
        event.currentTarget.value = "";
        if (file) void run(async () => api.addFileVersion(fileId, await uploadFile(target, file)));
      }} /></label>}
    <button type="button" aria-expanded={versions !== null} onClick={() => versions ? setVersions(null) : void load()}>{t("files.versions")}</button>
    {versions && <ol className="bc-file-versions-list" aria-label={t("files.versionsOf", { name })}>{versions.map((version) => <li key={version.id}>
      <span>{t(version.current ? "files.versionCurrent" : "files.versionNumber", { number: version.version, when: when(version.at) })}</span>
      <button type="button" onClick={() => void download(version)}>{t("files.downloadAction")}</button>
      {canEdit && !version.current && <button type="button" disabled={busy}
        onClick={() => void run(() => api.restoreFileVersion(fileId, version.id))}>{t("files.restoreVersion")}</button>}
    </li>)}</ol>}
    {notice && <p role="status">{notice}</p>}
  </div>;
}
