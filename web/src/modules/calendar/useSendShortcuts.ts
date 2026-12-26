import { useEffect, useRef } from "react";

/**
 * "Save or send meeting request." Ctrl+S (T-394), "Send a meeting." Ctrl+Enter and "Discard draft." Esc (T-397) (Microsoft Support
 * "Keyboard shortcuts for Microsoft Teams", read 2026-12-14), for every scheduling form: meetings, webinars and town halls.
 * Discarding something typed asks first; nothing happens once the form is done.
 */
export function useSendShortcuts({ active, ready, typed, send, onClose, discardPrompt }: {
  active: boolean; ready: boolean; typed: boolean; send: () => Promise<unknown> | void; onClose: () => void; discardPrompt: string;
}) {
  const sendRef = useRef(send);
  sendRef.current = send;
  useEffect(() => {
    if (!active) return;
    const onKey = (event: KeyboardEvent) => {
      // A key a field of the form has used is not the form's: Esc closing a list of people must not throw the form away (T-991).
      if (event.defaultPrevented) return;
      const command = (event.ctrlKey || event.metaKey) && !event.shiftKey && !event.altKey;
      if (command && (event.code === "KeyS" || event.key === "Enter")) {
        event.preventDefault(); // never the browser's "save page"
        if (ready) void sendRef.current();
      } else if (event.key === "Escape" && !event.ctrlKey && !event.altKey && !event.metaKey) {
        event.preventDefault();
        if (!typed || window.confirm(discardPrompt)) onClose();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [active, ready, typed, onClose, discardPrompt]);
}
