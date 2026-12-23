import { useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import "./ConnectionNotice.css";

/** A short break is not worth a notice. */
const SAY_AFTER_MS = 4_000;
/** Not everyone reads everything again in the same moment after the Gateway restarted. */
const SPREAD_MS = 2_000;

/**
 * Says when BlueChat is not connected (T-937), and reads again what is on screen once it is: events sent meanwhile are not replayed
 * (BUG-179). What never goes stale by itself (message threads, which fetch only their changes, and pictures) is left alone.
 */
export function ConnectionNotice() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [down, setDown] = useState(false);
  useEffect(() => {
    let say: number | undefined;
    let read: number | undefined;
    let before = false;
    const lost = () => { say ??= window.setTimeout(() => setDown(true), SAY_AFTER_MS); };
    const back = () => {
      window.clearTimeout(say);
      say = undefined;
      setDown(false);
      // The first connection comes a moment after the page read its data: only the chats can have changed by then.
      const first = !before;
      before = true;
      window.clearTimeout(read);
      read = window.setTimeout(() => void queryClient.invalidateQueries(first ? { queryKey: ["chats"] }
        : { predicate: (query) => query.queryKey[2] !== "messages" && !query.observers.some((observer) => observer.options.staleTime === Infinity) }),
      first ? 0 : Math.random() * SPREAD_MS);
    };
    window.addEventListener("bc:connected", back);
    window.addEventListener("bc:disconnected", lost);
    return () => {
      window.removeEventListener("bc:connected", back);
      window.removeEventListener("bc:disconnected", lost);
      window.clearTimeout(say);
      window.clearTimeout(read);
    };
  }, [queryClient]);
  return down ? <p className="bc-connection-notice" role="status">{t("app.reconnecting")}</p> : null;
}
