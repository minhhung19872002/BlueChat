import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { api, ApiError } from "../../api/client";
import "../calendar/CalendarWorkspace.css";
import { QrCode } from "../../lib/QrCode";

/** The address a group chat's join link opens (T-642). */
export function joinLinkUrl(token: string): string {
  return `${window.location.origin}/chat?join=${encodeURIComponent(token)}`;
}

/**
 * "Join with a link" for a group chat (T-642): every member sees the link while it is on; members whose messaging policy allows it
 * (AllowGroupChatJoinLinks) turn it on or off. Off ends the link; on again makes a new one.
 */
export function JoinLinkSetting({ conversationId, canChange }: { conversationId: string; canChange: boolean }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["chat", conversationId, "joinLink"];
  const link = useQuery({ queryKey: key, queryFn: () => api.joinLink(conversationId) });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  // The link as a QR code (T-644), for someone to scan with a phone.
  const [showQr, setShowQr] = useState(false);
  const on = link.data?.on === true;
  if (!link.data || (!on && !canChange)) return null;
  const change = async (value: boolean) => {
    setBusy(true);
    setError(null);
    setCopied(false);
    try { queryClient.setQueryData(key, await api.setJoinLink(conversationId, value)); }
    catch (problem) { setError(problem instanceof ApiError ? problem.title : t("joinLink.changeFailed")); }
    finally { setBusy(false); }
  };
  const url = link.data.token ? joinLinkUrl(link.data.token) : "";
  return (
    <div className="bc-join-link" role="group" aria-label={t("joinLink.title")}>
      <label><input type="checkbox" checked={on} disabled={!canChange || busy} onChange={(event) => void change(event.target.checked)} />
        {t("joinLink.allow")}</label>
      {on && <div className="bc-people-row">
        <input readOnly aria-label={t("joinLink.address")} value={url} onFocus={(event) => event.currentTarget.select()} />
        <button type="button" className="bc-chat-action" onClick={() => void navigator.clipboard.writeText(url).then(() => setCopied(true), () => undefined)}>
          {t(copied ? "joinLink.copied" : "joinLink.copy")}</button>
        <button type="button" className="bc-chat-action" aria-expanded={showQr} onClick={() => setShowQr((value) => !value)}>{t("joinLink.qr")}</button>
      </div>}
      {on && showQr && <QrCode text={url} label={t("joinLink.qrLabel")} />}
      {on && <small>{t("joinLink.note")}</small>}
      {error && <p className="bc-composer-error" role="alert">{error}</p>}
    </div>
  );
}

/** Opening a join link (T-642): the chat's name and people, then "Join"; someone already in it goes straight there. */
export function JoinChatDialog({ token, onOpen, onClose }: { token: string; onOpen: (conversationId: string) => void; onClose: () => void }) {
  const { t } = useTranslation();
  const preview = useQuery({ queryKey: ["chat", "join", token], queryFn: () => api.joinPreview(token), retry: false });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const join = async () => {
    setBusy(true);
    setError(null);
    try { onOpen((await api.joinByLink(token)).conversationId); }
    catch (problem) { setError(problem instanceof ApiError ? problem.title : t("joinLink.joinFailed")); setBusy(false); }
  };
  const data = preview.data;
  const others = data ? data.count - data.people.length : 0;
  return (
    <section className="bc-meeting-dialog bc-join-chat" role="dialog" aria-label={t("joinLink.joinTitle")}>
      <h2>{t("joinLink.joinTitle")}</h2>
        {preview.isLoading && <p>{t("joinLink.loading")}</p>}
        {preview.isError && <p role="alert">{preview.error instanceof ApiError ? preview.error.title : t("joinLink.gone")}</p>}
        {data && <>
          <p className="bc-join-chat-title">{data.title || data.people.join(", ")}</p>
          <p>{others > 0 ? t("joinLink.peopleMore", { people: data.people.join(", "), count: others }) : data.people.join(", ")}</p>
          <p>{t("joinLink.historyNote")}</p>
        </>}
        {error && <p className="bc-composer-error" role="alert">{error}</p>}
        <div className="bc-meeting-actions">
          {data && (data.member
            ? <button type="button" className="bc-primary" onClick={() => onOpen(data.conversationId)}>{t("joinLink.open")}</button>
            : <button type="button" className="bc-primary" disabled={busy} onClick={() => void join()}>{t("joinLink.join")}</button>)}
          <button type="button" onClick={onClose}>{t("joinLink.cancel")}</button>
        </div>
      </section>
  );
}
