import { useEffect, useState } from "react";
import { callsApi, type CallContext, type CallInfo } from "../api/calls";

/**
 * Call context (T-784; Microsoft Support "View call context for transferred calls", read 2026-12-20): what the one who transferred the call
 * to me told me about it, while the call lasts. Nothing when the call carries none for me.
 */
export function useCallContext(call: CallInfo | undefined | null, me: string | undefined): CallContext | null {
  const [context, setContext] = useState<CallContext | null>(null);
  const id = call && me && call.contextFor === me ? call.id : null;
  useEffect(() => {
    setContext(null);
    if (!id) return;
    let live = true;
    void callsApi.context(id).then((found) => { if (live) setContext(found); }).catch(() => undefined);
    return () => { live = false; };
  }, [id]);
  return context;
}
