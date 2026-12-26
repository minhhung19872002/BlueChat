import { dateFormat } from "../../format";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import { withDlpReason } from "../../api/dlp";
import { ApiError } from "../../api/errors";
import { uploadFile } from "../../api/tus";
import { askDlpReason } from "./askDlpReason";
import type { FileVersion } from "../../api/types";
import "./FilesWorkspace.css";
import { downloadFile } from "../../store/downloads";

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
    } catch (error) {
      setNotice(error instanceof ApiError && error.title ? error.title : t("files.versionFailed"));
    } finally {
      setBusy(false);
    }
  };
  const download = async (version: FileVersion) => {
    await downloadFile(version.id, name);
  };
  const when = (at: string) => dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" }).format(new Date(at));
  return <div className="bc-file-versions">
    {canEdit && <label className="bc-chat-action">{t(busy ? "files.uploadBusy" : "files.newVersion")}
      <input type="file" className="bc-visually-hidden" disabled={busy} aria-label={t("files.newVersionOf", { name })} onChange={(event) => {
        const file = event.currentTarget.files?.[0];
        event.currentTarget.value = "";
        if (file) void run(async () => {
          const uploaded = await uploadFile(target, file);
          await withDlpReason((reason) => api.addFileVersion(fileId, uploaded, reason), () => askDlpReason(t, [file.name]));
        });
      }} /></label>}
    <button type="button" aria-expanded={versions !== null} onClick={() => versions ? setVersions(null) : void load()}>{t("files.versions")}</button>
    {versions && <ol className="bc-file-versions-list" aria-label={t("files.versionsOf", { name })}>{versions.map((version) => <li key={version.id}>
      <span>{t(version.current ? "files.versionCurrent" : "files.versionNumber", { number: version.version, when: when(version.at) })}</span>
      <button type="button" onClick={() => void download(version)}>{t("files.downloadAction")}</button>
      {canEdit && !version.current && <button type="button" disabled={busy}
        onClick={() => void run(() => withDlpReason((reason) => api.restoreFileVersion(fileId, version.id, reason), () => askDlpReason(t, [name])))}>{t("files.restoreVersion")}</button>}
    </li>)}</ol>}
    {notice && <p role="status">{notice}</p>}
  </div>;
}
