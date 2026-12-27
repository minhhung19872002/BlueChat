import { ForwardedCopies, forwardedViews } from "../chat/ForwardedCopies";
import { backInBox } from "../../api/backInBox";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { externalChannelsApi, type ExternalChannel } from "../../api/externalChannels";
import type { ChatMessage } from "../../api/types";
import { onEvent } from "../../realtime/gateway";
import type { CallTicket } from "../../api/calls";
import { enterExternalMeeting, ExternalMeeting } from "./ExternalMeeting";
import type { CallConnection } from "../../media/callConnection";

/** What is written and not sent, by where it goes: a post by its channel, a reply by its post. Never shown in another channel (BUG-362), and still
 * there when the panel is opened again, until the page is closed. */
const written = new Map<string, string>();
export const forgetWritten = () => written.clear();

/**
 * Shared channels of other organisations the person is in (T-073, docs/00 D92). The channel lives with its host: the person reads and
 * writes posts and replies there as themselves. The host's activity comes as "channel.external.activity" in the person's own organisation;
 * the open channel is also asked again every minute, in case the connection missed one.
 */
export function ExternalChannelsPanel({ channels, onClose, formatTime, invites }: { channels: ExternalChannel[]; onClose: () => void;
  formatTime: (iso: string) => string; invites?: React.ReactNode }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [open, setOpen] = useState<ExternalChannel | null>(channels.length === 1 ? channels[0]! : null);
  const key = ["external-channel", open?.hostId, open?.channelId];
  const posts = useQuery({ queryKey: key, queryFn: () => externalChannelsApi.posts(open!), enabled: open !== null, refetchInterval: 60_000 });
  // Unread mentions and replies of one's own, per host (each host keeps them); opening a channel clears its own.
  const hosts = [...new Map(channels.map((c) => [c.hostId, c])).values()];
  const unread = useQuery({ queryKey: ["external-activity", hosts.map((c) => c.hostId).join(",")],
    queryFn: async () => (await Promise.all(hosts.map((c) => externalChannelsApi.unread(c).catch(() => [])))).flat(), refetchInterval: 60_000 });
  const unreadIn = (c: ExternalChannel) => (unread.data ?? []).filter((item) => item.channelId === c.channelId).length;
  // Bold with a dot for something new there (T-954), as one's own organisation's channels; not the one being read.
  const isNew = (c: ExternalChannel) => Boolean(c.unread) && open?.channelId !== c.channelId;
  const hostId = open?.hostId; const channelId = open?.channelId;
  useEffect(() => {
    if (!open || !(unread.data?.some((item) => item.channelId === open.channelId) || channels.some((c) => c.hostId === open.hostId && c.channelId === open.channelId && c.unread))) return;
    void externalChannelsApi.markRead(open).then(() => Promise.all(["external-activity", "external-channels"].map((name) => queryClient.invalidateQueries({ queryKey: [name] }))), () => undefined);
  }, [open, unread.data, channels, queryClient]);
  useEffect(() => onEvent((event) => {
    if (event.type === "activity.external") { void queryClient.invalidateQueries({ queryKey: ["external-activity"] }); return; }
    if (event.type !== "channel.external.activity") return;
    const p = event.payload as { hostId?: string; channelId?: string } | null;
    if (p?.hostId === hostId && p?.channelId === channelId) void queryClient.invalidateQueries({ queryKey: ["external-channel", hostId, channelId] });
  }), [hostId, channelId, queryClient]);
  const members = useQuery({ queryKey: [...key, "members"], queryFn: () => externalChannelsApi.members(open!), enabled: open !== null });
  const nameOf = (id: string) => members.data?.find((m) => m.userId === id)?.displayName ?? t("teams.externalSomeone");
  const [texts, setTexts] = useState<Record<string, string>>(() => Object.fromEntries(written));
  const write = (place: string, change: (typed: string) => string) => {
    written.set(place, change(written.get(place) ?? ""));
    setTexts(Object.fromEntries(written));
  };
  const [files, setFiles] = useState<Record<string, File | undefined>>({});
  /** Sends what is written there. The box is free at once: what is typed meanwhile stays, and what could not be sent comes back (BUG-175). */
  const sendFrom = (place: string, send: (value: string, fileIds: string[]) => Promise<unknown>) => {
    const value = (written.get(place) ?? "").trim();
    const file = files[place];
    if (!value && !file) return;
    write(place, () => "");
    void run(withFile(file).then((ids) => send(value, ids))
      .then(() => setFiles((all) => all[place] === file ? { ...all, [place]: undefined } : all),
        (failure: unknown) => { write(place, (typed) => backInBox(value, typed)); throw failure; }));
  };
  const [meeting, setMeeting] = useState<{ connection: CallConnection; ticket: CallTicket } | null>(null);
  const join = (c: ExternalChannel, postId: string) => void run(externalChannelsApi.joinMeeting(c, postId)
    .then((joined) => externalChannelsApi.ticket(c, joined.call.id)).then((ticket) => setMeeting({ connection: enterExternalMeeting(c, ticket), ticket })));
  const withFile = async (file: File | undefined) => file && open ? [await externalChannelsApi.upload(open, file)] : [];
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => queryClient.invalidateQueries({ queryKey: key }))
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  };
  if (meeting) return <ExternalMeeting connection={meeting.connection} ticket={meeting.ticket} onLeave={() => setMeeting(null)} />;
  return <section className="bc-teams-panel" aria-label={t("teams.externalTitle")}>
    <header><h2>{t("teams.externalTitle")}</h2><button type="button" onClick={onClose}>{t("people.close")}</button></header>
    {invites}
    <ul className="bc-external-channels">{channels.map((c) => <li key={`${c.hostId}:${c.channelId}`}>
      <button type="button" data-unread={isNew(c) || undefined} aria-pressed={open?.channelId === c.channelId} onClick={() => { if (open?.channelId !== c.channelId) setFiles({}); setOpen(c); }}>
        # {c.channelName} <small>{c.teamName} · {t("teams.externalHost", { name: c.hostName })}</small>
        {unreadIn(c) > 0 && <span className="bc-team-badge" aria-label={t("teams.externalUnread", { count: unreadIn(c) })}>{unreadIn(c)}</span>}
        {isNew(c) && unreadIn(c) === 0 && <span className="bc-channel-unread" role="img" aria-label={t("teams.unreadMark")} />}</button>
    </li>)}</ul>
    {error && <p role="alert">{error}</p>}
    {open && <div aria-label={open.channelName}>
      {posts.isLoading && <p>{t("app.loading")}</p>}
      <ol className="bc-external-posts">{(posts.data ?? []).map((p) => <li key={p.postId}>
        <p><strong>{nameOf(p.post.senderId)}</strong> <small>{formatTime(p.post.sentAt)}</small></p>
        {p.subject && <h3>{p.subject}</h3>}
        {p.meetingId && p.meetingLive && <button type="button" className="bc-primary" onClick={() => join(open, p.postId)}>{t("teams.externalJoinMeeting")}</button>}
        <ExternalMessage channel={open} postId={p.postId} message={p.post} run={run} />
        <ul>{p.replies.map((r) => <li key={r.id}><strong>{nameOf(r.senderId)}</strong> <ExternalMessage channel={open} postId={p.postId} message={r} run={run} /></li>)}</ul>
        <form onSubmit={(e) => {
          e.preventDefault();
          sendFrom(p.postId, (value, ids) => externalChannelsApi.reply(open, p.postId, value, ids));
        }}>
          <input aria-label={t("teams.externalReply")} placeholder={t("teams.externalReply")} value={texts[p.postId] ?? ""}
            onChange={(e) => write(p.postId, () => e.target.value)} />
          <input type="file" aria-label={t("teams.externalAttach")} onChange={(e) => { const f = e.target.files?.[0]; setFiles((all) => ({ ...all, [p.postId]: f })); }} />
          <button type="submit">{t("teams.externalSend")}</button>
        </form>
      </li>)}</ol>
      {/* A new form for each channel: a file chosen for one is not another's, nor kept. */}
      <form key={open.channelId} onSubmit={(e) => {
        e.preventDefault();
        sendFrom(open.channelId, (value, ids) => externalChannelsApi.post(open, value, ids));
      }}>
        <textarea aria-label={t("teams.externalNewPost")} placeholder={t("teams.externalNewPost")} value={texts[open.channelId] ?? ""} onChange={(e) => write(open.channelId, () => e.target.value)} />
        <input type="file" aria-label={t("teams.externalAttach")} onChange={(e) => { const f = e.target.files?.[0]; setFiles((all) => ({ ...all, [open.channelId]: f })); }} />
        <button type="submit" disabled={!texts[open.channelId]?.trim() && !files[open.channelId]}>{t("teams.externalPost")}</button>
      </form>
    </div>}
  </section>;
}

const LIKE = "👍";

/** One message of the host's channel: its text and likes; the person's own they edit or delete (T-073). */
function ExternalMessage({ channel, postId, message, run }: { channel: ExternalChannel; postId: string; message: ChatMessage;
  run: (work: Promise<unknown>) => Promise<unknown> }) {
  const { t } = useTranslation();
  const [draft, setDraft] = useState<string | null>(null);
  if (message.isDeleted) return <span className="bc-post-deleted">{t("posts.deleted")}</span>;
  const own = message.senderId === channel.meId;
  const likes = message.reactions.find((r) => r.emoji === LIKE)?.userIds ?? [];
  const liked = likes.includes(channel.meId);
  if (draft !== null) {
    return <form onSubmit={(e) => { e.preventDefault(); if (draft.trim()) void run(externalChannelsApi.edit(channel, postId, message.id, draft.trim())).then(() => setDraft(null)); }}>
      <input aria-label={t("posts.edit")} value={draft} onChange={(e) => setDraft(e.target.value)} />
      <button type="submit">{t("posts.save")}</button> <button type="button" onClick={() => setDraft(null)}>{t("posts.cancel")}</button>
    </form>;
  }
  const openFile = (fileId: string, name: string) => void run(externalChannelsApi.open(channel, fileId).then((url) => {
    const link = document.createElement("a");
    link.href = url; link.download = name; link.click();
    setTimeout(() => URL.revokeObjectURL(url), 60_000);
  }));
  return <span className="bc-external-message">{message.bodyText}{message.forwarded && <ForwardedCopies copies={forwardedViews(message.forwarded, channel.meId, t("chat.you"), () => "", false)} />}{message.editedAt && <small> {t("chat.edited")}</small>}
    {(message.attachments ?? []).map((a) => <button key={a.fileId} type="button" className="bc-external-file" onClick={() => openFile(a.fileId, a.name)}>
      📎 {a.name}</button>)}
    {" "}<button type="button" aria-pressed={liked} aria-label={t("teams.externalLike", { count: likes.length })}
      onClick={() => void run(externalChannelsApi.react(channel, postId, message.id, LIKE, !liked))}>{LIKE} {likes.length > 0 ? likes.length : ""}</button>
    {own && <> <button type="button" onClick={() => setDraft(message.bodyText)}>{t("posts.edit")}</button>
      <button type="button" onClick={() => void run(externalChannelsApi.remove(channel, postId, message.id))}>{t("posts.delete")}</button></>}
  </span>;
}
