import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { externalChannelsApi, type ExternalChannel } from "../../api/externalChannels";
import { onEvent } from "../../realtime/gateway";

/**
 * Shared channels of other organisations the person is in (T-073, docs/00 D92). The channel lives with its host: the person reads and
 * writes posts and replies there as themselves. The host's activity comes as "channel.external.activity" in the person's own organisation;
 * the open channel is also asked again every minute, in case the connection missed one.
 */
export function ExternalChannelsPanel({ channels, onClose, formatTime }: { channels: ExternalChannel[]; onClose: () => void; formatTime: (iso: string) => string }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [open, setOpen] = useState<ExternalChannel | null>(channels.length === 1 ? channels[0]! : null);
  const key = ["external-channel", open?.hostId, open?.channelId];
  const posts = useQuery({ queryKey: key, queryFn: () => externalChannelsApi.posts(open!), enabled: open !== null, refetchInterval: 60_000 });
  const hostId = open?.hostId; const channelId = open?.channelId;
  useEffect(() => onEvent((event) => {
    if (event.type !== "channel.external.activity") return;
    const p = event.payload as { hostId?: string; channelId?: string } | null;
    if (p?.hostId === hostId && p?.channelId === channelId) void queryClient.invalidateQueries({ queryKey: ["external-channel", hostId, channelId] });
  }), [hostId, channelId, queryClient]);
  const members = useQuery({ queryKey: [...key, "members"], queryFn: () => externalChannelsApi.members(open!), enabled: open !== null });
  const nameOf = (id: string) => members.data?.find((m) => m.userId === id)?.displayName ?? t("teams.externalSomeone");
  const [text, setText] = useState("");
  const [replies, setReplies] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => {
    setError(null);
    return work.then(() => queryClient.invalidateQueries({ queryKey: key }))
      .catch((e: unknown) => setError(e instanceof ApiError && e.title ? e.title : t("error.generic")));
  };
  return <section className="bc-teams-panel" aria-label={t("teams.externalTitle")}>
    <header><h2>{t("teams.externalTitle")}</h2><button type="button" onClick={onClose}>{t("people.close")}</button></header>
    <ul className="bc-external-channels">{channels.map((c) => <li key={`${c.hostId}:${c.channelId}`}>
      <button type="button" aria-pressed={open?.channelId === c.channelId} onClick={() => setOpen(c)}>
        # {c.channelName} <small>{c.teamName} · {t("teams.externalHost", { name: c.hostName })}</small></button>
    </li>)}</ul>
    {error && <p role="alert">{error}</p>}
    {open && <div aria-label={open.channelName}>
      {posts.isLoading && <p>{t("app.loading")}</p>}
      <ol className="bc-external-posts">{(posts.data ?? []).map((p) => <li key={p.postId}>
        <p><strong>{nameOf(p.post.senderId)}</strong> <small>{formatTime(p.post.sentAt)}</small></p>
        {p.subject && <h3>{p.subject}</h3>}
        <p>{p.post.bodyText}</p>
        <ul>{p.replies.map((r) => <li key={r.id}><strong>{nameOf(r.senderId)}</strong> {r.bodyText}</li>)}</ul>
        <form onSubmit={(e) => {
          e.preventDefault();
          const value = (replies[p.postId] ?? "").trim();
          if (value) void run(externalChannelsApi.reply(open, p.postId, value).then(() => setReplies((all) => ({ ...all, [p.postId]: "" }))));
        }}>
          <input aria-label={t("teams.externalReply")} placeholder={t("teams.externalReply")} value={replies[p.postId] ?? ""}
            onChange={(e) => setReplies((all) => ({ ...all, [p.postId]: e.target.value }))} />
        </form>
      </li>)}</ol>
      <form onSubmit={(e) => { e.preventDefault(); if (text.trim()) void run(externalChannelsApi.post(open, text.trim()).then(() => setText(""))); }}>
        <textarea aria-label={t("teams.externalNewPost")} placeholder={t("teams.externalNewPost")} value={text} onChange={(e) => setText(e.target.value)} />
        <button type="submit" disabled={!text.trim()}>{t("teams.externalPost")}</button>
      </form>
    </div>}
  </section>;
}
