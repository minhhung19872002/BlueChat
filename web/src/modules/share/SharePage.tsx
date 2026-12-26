import { FileOutlined, MessageOutlined, TeamOutlined, UserOutlined } from "@ant-design/icons";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate, useSearchParams } from "react-router-dom";
import { api } from "../../api/client";
import { ConversationType } from "../../api/types";
import { useSession } from "../../store/session";
import { heldFiles, holdFiles } from "../chat/heldFiles";
import { keepNewChat, keptNewChat, NEW_CHAT, paragraphs, putInDraft } from "../chat/newChat";
import { fold } from "../settings/settingsSearch";
import { dropShared, readShared } from "./shared";
import "./SharePage.css";

/**
 * Something shared from the phone into BlueChat (T-996): the person sees what it is and chooses the chat; it then waits in that chat's
 * message box, where they send it, change it or remove it. This page never sends anything.
 */
export default function SharePage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [params] = useSearchParams();
  const id = params.get("id");
  const problem = params.get("problem");
  const me = useSession((state) => state.me);
  const chatAllowed = me?.chat !== false;
  const shared = useQuery({ queryKey: ["shared", id], queryFn: () => readShared(id), staleTime: Infinity, gcTime: 0, retry: false });
  const self = useQuery({ queryKey: ["chat", "self"], queryFn: () => api.selfConversation() });
  const chats = useQuery({ queryKey: ["chats"], queryFn: () => api.conversations() });
  const [query, setQuery] = useState("");
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const files = useMemo(() => shared.data?.files ?? [], [shared.data]);

  const places = useMemo(() => {
    const mine = self.data?.id;
    const wanted = fold(query.trim());
    return (chats.data ?? []).filter((chat) => chat.id === mine || (chatAllowed && !chat.hasLeft && !chat.externalState && !(chat.external && files.length > 0)
      && chat.type !== ConversationType.ChannelThread && chat.type !== ConversationType.Self))
      .map((chat) => ({ id: chat.id, type: chat.type, title: chat.id === mine ? t("chat.self") : chat.title ?? t("chat.conversation") }))
      .filter((chat) => fold(chat.title).includes(wanted));
  }, [chatAllowed, chats.data, files.length, query, self.data?.id, t]);

  const leave = async (to: string) => {
    // Used or refused: it stays nowhere.
    if (id) await dropShared(id).catch(() => undefined);
    navigate(to, { replace: true });
  };
  const choose = async (chatId: string | null) => {
    if (!shared.data || busy) return;
    setBusy(true);
    setFailed(false);
    const text = shared.data.text;
    try {
      if (chatId) await putInDraft(queryClient, chatId, { html: "", text, importance: 0 }, files);
      else {
        const { people, title, typed } = keptNewChat();
        keepNewChat({ people, title, typed: text ? { ...typed, text: [typed.text, text].filter(Boolean).join("\n"), html: `${typed.html}${paragraphs(text)}` } : typed });
        const waiting = heldFiles(NEW_CHAT);
        holdFiles(NEW_CHAT, [...waiting.files, ...files], waiting.cloud);
      }
      await leave(chatId ? `/chat?c=${chatId}` : "/chat?new=1");
    } catch {
      setBusy(false);
      setFailed(true);
    }
  };

  const nothing = problem !== null || shared.isError || (shared.isSuccess && (!shared.data || (!shared.data.text && files.length === 0)));
  if (nothing) return <div className="bc-share"><h1>{t("share.title")}</h1>
    <p role="alert">{t(problem === "size" ? "share.tooLarge" : problem ? "share.failed" : "share.gone")}</p>
    <button type="button" className="bc-share-button" onClick={() => void leave("/chat")}>{t("share.toChats")}</button></div>;
  if (!shared.data) return <div className="bc-share"><p role="status">{t("app.loading")}</p></div>;

  return <div className="bc-share">
    <h1>{t("share.title")}</h1>
    <section className="bc-share-content" aria-label={t("share.content")}>
      {shared.data.text && <p>{shared.data.text}</p>}
      {files.length > 0 && <ul>{files.map((file, index) => <li key={index}><SharedFile file={file} /></li>)}</ul>}
      {shared.data.left > 0 && <p className="bc-share-note">{t("share.left", { count: shared.data.left })}</p>}
    </section>
    <p className="bc-share-note">{t("share.hint")}</p>
    {failed && <p role="alert">{t("share.notReady")}</p>}
    <div className="bc-share-steps">
      {chatAllowed && <button type="button" className="bc-share-button" disabled={busy} onClick={() => void choose(null)}>{t("people.newChat")}</button>}
      <button type="button" className="bc-share-button" disabled={busy} onClick={() => void leave("/chat")}>{t("share.cancel")}</button>
    </div>
    <input type="search" aria-label={t("share.find")} placeholder={t("share.find")} value={query} onChange={(event) => setQuery(event.target.value)} />
    {chats.isError || self.isError ? <p role="alert">{t("chat.unavailable")}</p> : chats.isPending || self.isPending ? <p role="status">{t("app.loading")}</p>
      : places.length === 0 ? <p>{t("chat.noResults")}</p>
      : <ul className="bc-share-places" aria-label={t("share.places")}>{places.map((chat) => <li key={chat.id}>
        <button type="button" disabled={busy} onClick={() => void choose(chat.id)}>
          {chat.type === ConversationType.OneOnOne ? <UserOutlined aria-hidden="true" /> : chat.type === ConversationType.Self ? <MessageOutlined aria-hidden="true" /> : <TeamOutlined aria-hidden="true" />}
          <span>{chat.title}</span></button></li>)}</ul>}
  </div>;
}

/** A picture as itself, anything else by its name. */
function SharedFile({ file }: { file: File }) {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    if (!/^image\/(png|jpeg|gif|webp|avif)$/.test(file.type)) return;
    const made = URL.createObjectURL(file);
    setUrl(made);
    return () => URL.revokeObjectURL(made);
  }, [file]);
  return url ? <img src={url} alt={file.name} /> : <><FileOutlined aria-hidden="true" /> {file.name}</>;
}
