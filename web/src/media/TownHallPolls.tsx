import { CloseOutlined } from "@ant-design/icons";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import type { PollInfo } from "../api/polls";
import { townHallsApi } from "../api/townhalls";
import { PollCard } from "../modules/chat/PollCard";

/** How often an attendee's polls are asked again: attendees get no chat events. */
export const TOWN_HALL_POLLS_MS = 15_000;

/** A town hall's polls for one of its attendees (T-811), asked again every few seconds; the newest first. */
export function useTownHallPolls(meetingId: string | null, attendee: boolean): PollInfo[] {
  const [polls, setPolls] = useState<PollInfo[]>([]);
  useEffect(() => {
    if (!meetingId || !attendee) return;
    let live = true;
    const load = () => void townHallsApi.polls(meetingId).then((loaded) => { if (live) setPolls(loaded); }).catch(() => undefined);
    load();
    const timer = window.setInterval(load, TOWN_HALL_POLLS_MS);
    return () => { live = false; window.clearInterval(timer); };
  }, [meetingId, attendee]);
  return polls;
}

/** Opens by itself when a poll the attendee has not seen arrives ("Get real-time feedback from your audience by creating a poll"). */
export function useNewPollOpens(polls: PollInfo[], open: () => void) {
  const seen = useRef<Set<string> | null>(null);
  useEffect(() => {
    const ids = polls.map((p) => p.id);
    if (seen.current === null) {
      seen.current = new Set(ids);
      if (ids.length > 0) open();
      return;
    }
    const fresh = ids.some((id) => !seen.current!.has(id));
    ids.forEach((id) => seen.current!.add(id));
    if (fresh) open();
    // Only when the list changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [polls]);
}

export function TownHallPollsPanel({ polls, onClose }: { polls: PollInfo[]; onClose: () => void }) {
  const { t } = useTranslation();
  return <aside className="bc-call-chat bc-call-polls" aria-label={t("townHall.polls")}>
    <header><h2>{t("townHall.polls")}</h2>
      <button type="button" aria-label={t("townHall.pollsClose")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
    {polls.map((poll) => <PollCard key={poll.id} poll={poll} />)}
  </aside>;
}
