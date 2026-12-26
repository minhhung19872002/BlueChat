import { CloseOutlined } from "@ant-design/icons";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { channelEmailApi, type ChannelEmail, type ChannelEmailSenders } from "../../api/channelEmail";

/**
 * "Get email address" (T-754; Microsoft Support "Send an email to a channel in Microsoft Teams", read 2026-12-20): the channel's address
 * with Copy; who may send (anyone, only people in the organisation, only some domains); remove the address. Mail sent to it becomes a
 * post anyone can reply to; replies do not go back to the sender.
 */
export function ChannelEmailPanel({ teamId, channelId, channelName, onClose }: { teamId: string; channelId: string; channelName: string; onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["channel-email", channelId];
  const email = useQuery({ queryKey: key, queryFn: () => channelEmailApi.get(teamId, channelId) });
  const [senders, setSenders] = useState<ChannelEmailSenders>("Anyone");
  const [domains, setDomains] = useState("");
  const [status, setStatus] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [confirmRemove, setConfirmRemove] = useState(false);
  useEffect(() => {
    if (email.data) { setSenders(email.data.senders); setDomains(email.data.domains.join(", ")); }
  }, [email.data]);
  const run = async (action: () => Promise<ChannelEmail>, done?: string) => {
    setError(null);
    setStatus(null);
    try {
      queryClient.setQueryData(key, await action());
      if (done) setStatus(done);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : t("channelEmail.failed"));
    }
  };
  const data = email.data;
  return <section className="bc-people-panel bc-team-panel" aria-label={t("channelEmail.title", { name: channelName })}
    onKeyDown={(event) => { if (event.key === "Escape") { event.stopPropagation(); onClose(); } }}>
    <header><h2>{t("channelEmail.title", { name: channelName })}</h2>
      <button type="button" className="bc-chat-more" aria-label={t("people.close")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
    {data && !data.available && <p>{t("channelEmail.unavailable")}</p>}
    {data?.available && !data.address && <>
      <p>{t("channelEmail.help")}</p>
      <button type="button" className="bc-primary" onClick={() => void run(() => channelEmailApi.create(teamId, channelId))}>{t("channelEmail.get")}</button>
    </>}
    {data?.available && data.address && <>
      <p>{t("channelEmail.help")}</p>
      <div className="bc-channel-email-address">
        <input readOnly value={data.address} aria-label={t("channelEmail.address")} onFocus={(event) => event.currentTarget.select()} />
        <button type="button" onClick={() => void navigator.clipboard?.writeText(data.address!).then(() => setStatus(t("channelEmail.copied")), () => setError(t("channelEmail.failed")))}>
          {t("channelEmail.copy")}</button>
      </div>
      <p className="bc-meeting-note">{t("channelEmail.replyNote")}</p>
      {data.youMayManage && <fieldset className="bc-channel-email-senders">
        <legend>{t("channelEmail.whoMaySend")}</legend>
        {(["Anyone", "Organization", "Domains"] as const).map((value) => <label key={value}>
          <input type="radio" name={`channel-email-${channelId}`} checked={senders === value} onChange={() => setSenders(value)} />{t(`channelEmail.senders${value}`)}
        </label>)}
        {senders === "Domains" && <label className="bc-channel-email-domains">{t("channelEmail.domains")}
          <input value={domains} placeholder="example.com, partner.vn" onChange={(event) => setDomains(event.target.value)} /></label>}
        <button type="button" onClick={() => void run(() => channelEmailApi.setSenders(teamId, channelId, senders,
          senders === "Domains" ? domains.split(/[\s,;]+/).map((d) => d.trim()).filter(Boolean) : []), t("channelEmail.saved"))}>{t("channelEmail.save")}</button>
      </fieldset>}
      {data.youMayManage && (confirmRemove
        ? <p role="alert">{t("channelEmail.removeConfirm")}{" "}
          <button type="button" onClick={() => { setConfirmRemove(false); void run(() => channelEmailApi.remove(teamId, channelId)); }}>{t("channelEmail.remove")}</button>
          <button type="button" onClick={() => setConfirmRemove(false)}>{t("channelEmail.cancel")}</button></p>
        : <button type="button" onClick={() => setConfirmRemove(true)}>{t("channelEmail.remove")}</button>)}
    </>}
    {status && <p role="status">{status}</p>}
    {error && <p role="alert">{error}</p>}
  </section>;
}
