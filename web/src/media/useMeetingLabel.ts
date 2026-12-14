import { useEffect, useState } from "react";
import { meetingLabelsApi, type MeetingLabel } from "../api/meetingLabels";

/** The sensitivity label of a meeting's chat (T-607), for people of the organisation in it; null when none or not a meeting. */
export function useMeetingLabel(conversationId: string | null | undefined): MeetingLabel | null {
  const [label, setLabel] = useState<MeetingLabel | null>(null);
  useEffect(() => {
    setLabel(null);
    if (!conversationId) return;
    let live = true;
    void meetingLabelsApi.applied(conversationId).then((value) => { if (live) setLabel(value); }).catch(() => undefined);
    return () => { live = false; };
  }, [conversationId]);
  return label;
}
