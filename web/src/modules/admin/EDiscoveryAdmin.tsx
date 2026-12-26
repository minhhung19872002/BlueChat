import { useMutation } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { dateFormat } from "../../format";
import { ApiError } from "../../api/client";
import { ediscoveryApi, RetentionLocation, type EDiscoveryQuery } from "../../api/compliance";

/**
 * eDiscovery (spec §10.3, T-252, docs/00 D58): find messages by words (earlier versions and deleted messages too), see the
 * newest hits, and download them as a ZIP whose manifest carries the SHA-256 of the messages file. Every use is audited.
 */
export function EDiscoveryAdmin() {
  const { t, i18n } = useTranslation();
  const [text, setText] = useState("");
  const [chats, setChats] = useState(true);
  const [channels, setChannels] = useState(true);
  const query = (): EDiscoveryQuery => ({ text: text.trim(), locations: (chats ? RetentionLocation.Chats : 0) | (channels ? RetentionLocation.ChannelMessages : 0) });
  const search = useMutation({ mutationFn: ediscoveryApi.search });
  const download = useMutation({
    mutationFn: ediscoveryApi.export,
    onSuccess: (blob) => {
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = "ediscovery.zip";
      a.click();
      URL.revokeObjectURL(url);
    },
  });
  const when = dateFormat(i18n.language, { dateStyle: "short", timeStyle: "short" });
  const failed = search.error ?? download.error;
  return (
    <section className="bc-admin-section" aria-label={t("admin.ediscovery.title")}>
      <h2>{t("admin.ediscovery.title")}</h2>
      <p>{t("admin.ediscovery.intro")}</p>
      <form className="bc-admin-filters" onSubmit={(e) => { e.preventDefault(); search.mutate(query()); }}>
        <label>{t("admin.ediscovery.words")}<input value={text} maxLength={200} onChange={(e) => setText(e.target.value)} /></label>
        <label><input type="checkbox" checked={chats} onChange={(e) => setChats(e.target.checked)} />{t("admin.compliance.chats")}</label>
        <label><input type="checkbox" checked={channels} onChange={(e) => setChannels(e.target.checked)} />{t("admin.compliance.channels")}</label>
        <button type="submit" disabled={!text.trim() || (!chats && !channels)}>{t("admin.ediscovery.search")}</button>
        <button type="button" disabled={!search.data || search.data.total + (search.data.filesTotal ?? 0) === 0} onClick={() => download.mutate(query())}>{t("admin.ediscovery.export")}</button>
      </form>
      {failed && <p role="alert">{failed instanceof ApiError && failed.title ? failed.title : t("error.generic")}</p>}
      {search.data && <>
        <p role="status">{t("admin.ediscovery.found", { count: search.data.total })}</p>
        <table className="bc-admin-table">
          <thead><tr><th>{t("admin.audit.time")}</th><th>{t("admin.ediscovery.sender")}</th><th>{t("admin.ediscovery.where")}</th><th>{t("admin.ediscovery.text")}</th></tr></thead>
          <tbody>{search.data.first.map((h) => <tr key={h.messageId}>
            <td>{when.format(new Date(h.sentAt))}</td><td>{h.senderName}</td><td>{t(h.where === "channel" ? "admin.compliance.channels" : "admin.compliance.chats")}</td>
            <td>{h.text}{h.deleted && <> <span className="bc-admin-badge">{t("admin.ediscovery.deleted")}</span></>}
              {h.versions > 0 && <> <span className="bc-admin-badge">{t("admin.ediscovery.versions", { count: h.versions })}</span></>}
              {h.parts?.map((part, index) => <div key={index}><small>{part.kind === "forwarded" && part.writerName
                ? t("admin.ediscovery.forwardedFrom", { name: part.writerName }) : t(`admin.ediscovery.part.${part.kind}`)}:</small> {[part.subject, part.text].filter(Boolean).join(" · ")}</div>)}</td>
          </tr>)}</tbody>
        </table>
        {(search.data.files ?? []).length > 0 && <>
          <p role="status">{t("admin.ediscovery.foundFiles", { count: search.data.filesTotal ?? 0 })}</p>
          <table className="bc-admin-table">
            <thead><tr><th>{t("admin.audit.time")}</th><th>{t("admin.ediscovery.savedBy")}</th><th>{t("admin.ediscovery.where")}</th><th>{t("admin.ediscovery.part.file")}</th></tr></thead>
            <tbody>{search.data.files!.map((f) => <tr key={f.fileId}>
              <td>{when.format(new Date(f.savedAt))}</td><td>{f.authorName}</td><td>{f.teamName} · {f.channelName}</td>
              <td>{f.name}{f.deleted && <> <span className="bc-admin-badge">{t("admin.ediscovery.deleted")}</span></>}
                {f.versions > 0 && <> <span className="bc-admin-badge">{t("admin.ediscovery.versions", { count: f.versions })}</span></>}</td>
            </tr>)}</tbody>
          </table>
        </>}
      </>}
    </section>
  );
}
