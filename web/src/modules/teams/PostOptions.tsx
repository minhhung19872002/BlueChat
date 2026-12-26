import { ExclamationCircleOutlined, LockOutlined } from "@ant-design/icons";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { Importance } from "../../api/types";

/** What the writer chose for a new post besides its text; what is as usual is left out. */
export interface PostOptions {
  /** Only the writer and the channel's moderators may reply (T-987). */
  repliesLimited?: true;
  /** Marked as important (T-997); a channel has no urgent messages. */
  importance?: typeof Importance.Important;
}

/** The last arguments of posting: a banner image and the choices, as far as there are any. */
export const postExtras = (banner: string | null, options: PostOptions): [banner?: string | null, options?: PostOptions] =>
  Object.keys(options).length > 0 ? [banner, options] : banner ? [banner] : [];

/** The choices of a new post as buttons of its compose box, with lines that say what is on. */
export function usePostOptions() {
  const { t } = useTranslation();
  const [options, setOptions] = useState<PostOptions>({});
  const limited = options.repliesLimited === true;
  const important = options.importance === Importance.Important;
  const toggleImportant = () => setOptions(({ importance: on, ...others }) => on ? others : { ...others, importance: Importance.Important });
  return {
    options,
    restore: (kept: { repliesLimited?: boolean; importance?: number }) => setOptions({ ...(kept.repliesLimited ? { repliesLimited: true as const } : {}),
      ...(kept.importance === Importance.Important ? { importance: Importance.Important } : {}) }),
    clear: () => setOptions({}),
    /** Ctrl+Shift+I marks it, as in a chat's compose box. */
    onKeyDown: (event: React.KeyboardEvent) => {
      if (!(event.ctrlKey || event.metaKey) || !event.shiftKey || event.altKey || event.code !== "KeyI") return;
      event.preventDefault();
      toggleImportant();
    },
    buttons: <>
      <button type="button" className="bc-chat-action bc-post-format" aria-pressed={important} aria-label={t("posts.markImportant")} title={t("posts.markImportant")}
        onClick={toggleImportant}><ExclamationCircleOutlined aria-hidden="true" /></button>
      <button type="button" className="bc-chat-action bc-post-format" aria-pressed={limited} aria-label={t("posts.limitReplies")} title={t("posts.limitReplies")}
        onClick={() => setOptions(({ repliesLimited: on, ...others }) => on ? others : { ...others, repliesLimited: true })}><LockOutlined aria-hidden="true" /></button>
    </>,
    note: <PostMarks importance={options.importance} limited={limited ? t("posts.repliesLimitedForMine") : null} live />,
  };
}

/** What a post not sent yet is marked with. */
export function PostMarks({ importance, limited, live }: { importance?: number; limited: string | null; live?: boolean }) {
  return <>
    {importance === Importance.Important && <p className="bc-post-limited" role={live ? "status" : undefined}><ImportantLabel /></p>}
    {limited && <p className="bc-post-limited" role={live ? "status" : undefined}><LockOutlined aria-hidden="true" /> {limited}</p>}
  </>;
}

/** The mark of an important post, as on an important chat message. */
export function ImportantLabel() {
  const { t } = useTranslation();
  return <span className="bc-chat-importance"><ExclamationCircleOutlined aria-hidden="true" /> {t("chat.importantLabel")}</span>;
}

/** Under a post whose replies are limited: who may reply. */
export function RepliesLimited({ author }: { author: string }) {
  const { t } = useTranslation();
  return <p className="bc-post-limited"><LockOutlined aria-hidden="true" /> {t("posts.repliesLimited", { name: author })}</p>;
}
