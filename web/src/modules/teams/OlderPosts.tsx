import { Component, createRef, useEffect, useRef, useState, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { opensAtLastRead } from "./channelOpening";

/** Loading what is older than the posts shown (BUG-334). */
export interface OlderPostsSource {
  more: boolean;
  onLoad: () => Promise<void>;
  /** An older post opened from a link, a pin or a search: those between it and the rest are not loaded. */
  gap: string | null;
}

const SCROLLER = ".bc-posts, .bc-threads-main";
/** How far before the end of the loaded posts the next ones are asked for. */
const AHEAD = "600px 0px";

/**
 * The end of the loaded posts: more come by themselves when it is near, and by its button (the keyboard's way, and the only one while there is a
 * gap: filling it by itself would never stop, as the opened post stays in view).
 */
export function OlderPosts({ older, loaded }: { older: OlderPostsSource; loaded: number }) {
  const { t } = useTranslation();
  const [state, setState] = useState<"idle" | "loading" | "failed">("idle");
  const row = useRef<HTMLLIElement>(null);
  const busy = useRef(false);
  const load = useRef(async () => undefined as void);
  load.current = async () => {
    if (busy.current) return;
    busy.current = true;
    setState("loading");
    try { await older.onLoad(); setState("idle"); } catch { setState("failed"); } finally { busy.current = false; }
  };
  const byItself = older.gap === null && state === "idle";
  // Watched anew after every page: one that did not fill the screen asks for the next.
  useEffect(() => {
    const scroller = row.current?.closest(SCROLLER);
    if (!byItself || !scroller || typeof IntersectionObserver === "undefined") return;
    const watcher = new IntersectionObserver((entries) => { if (entries.some((entry) => entry.isIntersecting)) void load.current(); }, { root: scroller, rootMargin: AHEAD });
    watcher.observe(row.current!);
    return () => watcher.disconnect();
  }, [byItself, loaded]);
  return <li className="bc-posts-older" ref={row}>
    {older.gap !== null && <p>{t("posts.gap")}</p>}
    {state === "failed" && <p role="alert">{t("posts.olderFailed")}</p>}
    <button type="button" className="bc-chat-action" aria-disabled={state === "loading"} onClick={() => void load.current()}>{t("posts.loadOlder")}</button>
    <span className="bc-teams-sr" role="status">{state === "loading" ? t("app.loading") : ""}</span>
  </li>;
}

/** `since`: the visit before this one, which may be known only after the posts are on the screen. */
interface PlaceProps { newestFirst: boolean; since: string | null; className: string; children: ReactNode }
interface Place { rows: [Element, number][]; atEnd: boolean; focused: boolean }

/**
 * The list of posts, keeping what the person reads where it is when posts come above it. It opens at the "New messages" line or at the newest post,
 * as the person chose (T-1046); with the newest last it stays at the end while the person is there.
 */
export class PostList extends Component<PlaceProps> {
  private readonly list = createRef<HTMLOListElement>();
  private scroller = () => this.list.current?.closest<HTMLElement>(SCROLLER) ?? null;

  private toOpening() {
    const scroller = this.scroller();
    if (!scroller) return;
    const { newestFirst } = this.props;
    const line = opensAtLastRead(newestFirst) ? this.list.current?.querySelector(".bc-chat-new-line") : null;
    // With the newest on top what is unread is above the line, so it stays in view too.
    if (line) line.scrollIntoView?.({ block: newestFirst ? "center" : "start" }); else scroller.scrollTop = newestFirst ? 0 : scroller.scrollHeight;
  }

  override componentDidMount() { if (!this.props.newestFirst || this.props.since) this.toOpening(); }

  override getSnapshotBeforeUpdate(): Place | null {
    const scroller = this.scroller();
    if (!scroller) return null;
    const top = scroller.getBoundingClientRect().top;
    const rows = [...this.list.current!.children].filter((row) => !row.classList.contains("bc-posts-older"));
    const first = rows.findIndex((row) => row.getBoundingClientRect().bottom > top);
    // Some around the first one in view: one of them may itself be moved, by an answer.
    const around = first < 0 ? [] : rows.slice(Math.max(0, first - 1), first + 4);
    return { rows: scroller.scrollTop > 0 ? around.map((row) => [row, row.getBoundingClientRect().top]) : [],
      atEnd: !this.props.newestFirst && scroller.scrollHeight - scroller.clientHeight - scroller.scrollTop < 8,
      focused: document.activeElement?.closest(".bc-posts-older") !== null && document.activeElement !== null };
  }

  override componentDidUpdate(before: PlaceProps, _state: unknown, place: Place | null) {
    const scroller = this.scroller();
    if (!scroller || !place) return;
    if (before.newestFirst !== this.props.newestFirst || (this.props.since && before.since !== this.props.since)) { this.toOpening(); return; }
    // The last page takes the button away: the keyboard stays with the posts.
    if (place.focused && document.activeElement === document.body) (this.list.current?.querySelector<HTMLElement>(this.props.newestFirst ? ":scope > li:last-child [id^='bc-post-msg-']" : "[id^='bc-post-msg-']"))?.focus({ preventScroll: true });
    if (place.atEnd) { scroller.scrollTop = scroller.scrollHeight; return; }
    const moved = place.rows.filter(([row]) => row.isConnected).map(([row, top]) => row.getBoundingClientRect().top - top).sort((a, b) => a - b);
    const by = moved[Math.floor(moved.length / 2)] ?? 0;
    if (Math.abs(by) >= 1) scroller.scrollTop += by;
  }

  override render() { return <ol className={this.props.className} ref={this.list}>{this.props.children}</ol>; }
}
