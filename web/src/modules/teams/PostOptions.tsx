import { LockOutlined } from "@ant-design/icons";
import { useState } from "react";
import { useTranslation } from "react-i18next";

/** What the writer chose for a new post besides its text; what is as usual is left out. */
export interface PostOptions {
  /** Only the writer and the channel's moderators may reply (T-987). */
  repliesLimited?: true;
}

/** The last arguments of posting: a banner image and the choices, as far as there are any. */
export const postExtras = (banner: string | null, options: PostOptions): [banner?: string | null, options?: PostOptions] =>
  Object.keys(options).length > 0 ? [banner, options] : banner ? [banner] : [];

/** The choices of a new post as buttons of its compose box, with a line that says what is on. */
export function usePostOptions() {
  const { t } = useTranslation();
  const [options, setOptions] = useState<PostOptions>({});
  const repliesLimited = options.repliesLimited === true;
  return {
    options,
    restore: (kept: { repliesLimited?: boolean }) => setOptions(kept.repliesLimited ? { repliesLimited: true } : {}),
    clear: () => setOptions({}),
    buttons: <button type="button" className="bc-chat-action bc-post-format" aria-pressed={repliesLimited} aria-label={t("posts.limitReplies")} title={t("posts.limitReplies")}
      onClick={() => setOptions(({ repliesLimited: on, ...others }) => on ? others : { ...others, repliesLimited: true })}><LockOutlined aria-hidden="true" /></button>,
    note: repliesLimited ? <p className="bc-post-limited" role="status"><LockOutlined aria-hidden="true" /> {t("posts.repliesLimitedForMine")}</p> : null,
  };
}

/** Under a post whose replies are limited: who may reply. */
export function RepliesLimited({ author }: { author: string }) {
  const { t } = useTranslation();
  return <p className="bc-post-limited"><LockOutlined aria-hidden="true" /> {t("posts.repliesLimited", { name: author })}</p>;
}
