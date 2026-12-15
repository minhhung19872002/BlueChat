import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useNavigate } from "react-router-dom";
import { externalChannelsApi, type ExternalChannel } from "../../api/externalChannels";
import type { ActivityEntry } from "../../api/types";

/** One organisation where I have activity: its name, the first of my channels there (to read through it), what happened. */
interface OrgActivity { hostId: string; hostName: string; entries: ActivityEntry[] }

/**
 * Activity in other organisations (T-675; techcommunity.microsoft.com "What's New in Microsoft Teams | October - December 2026", updated
 * 2026-12-10, read 2026-12-15: "Open the Activity in other accounts and orgs panel in your main Teams window to see updates from chats and
 * channels"): the activity each organisation whose shared channels I am in keeps for me (T-073), read through that organisation, beside my own
 * feed. Opening an organisation's updates goes to its shared channels.
 */
export function OtherOrgsActivity() {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const channels = useQuery({ queryKey: ["external-channels"], queryFn: externalChannelsApi.list, retry: false });
  const hosts = [...new Map((channels.data ?? []).map((c) => [c.hostId, c])).values()];
  const activity = useQuery({
    queryKey: ["external-org-activity", hosts.map((c) => c.hostId).join(",")],
    queryFn: async (): Promise<OrgActivity[]> => Promise.all(hosts.map(async (c: ExternalChannel) => ({
      hostId: c.hostId, hostName: c.hostName, entries: await externalChannelsApi.activity(c).catch(() => []),
    }))),
    enabled: hosts.length > 0, refetchInterval: 60_000,
  });
  if (hosts.length === 0) return null;
  const orgs = activity.data ?? [];
  const unread = orgs.reduce((sum, org) => sum + org.entries.filter((entry) => !entry.read).length, 0);
  const when = new Intl.DateTimeFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  return <section className="bc-activity-other-orgs" aria-label={t("activity.otherOrgs")}>
    <button type="button" aria-expanded={open} onClick={() => setOpen((value) => !value)}>
      {t("activity.otherOrgs")}{unread > 0 && <span className="bc-activity-other-count"> · {t("activity.otherOrgsUnread", { count: unread })}</span>}
    </button>
    {open && <div className="bc-activity-other-panel">
      {orgs.map((org) => <section key={org.hostId} aria-label={org.hostName}>
        <header><h2>{org.hostName}</h2>
          <button type="button" onClick={() => navigate("/teams?external=1")}>{t("activity.otherOrgsOpen")}</button></header>
        {org.entries.length === 0 ? <p>{t("activity.otherOrgsNone")}</p> : <ul>
          {org.entries.map((entry) => <li key={entry.id} className={entry.read ? undefined : "bc-activity-other-unread"}>
            <strong>{entry.actorName ?? t("posts.someone")}</strong>{entry.place ? ` · ${entry.place}` : ""}
            {entry.preview && <span> — {entry.preview}</span>}
            <time dateTime={entry.createdAt}> {when.format(new Date(entry.createdAt))}</time>
          </li>)}
        </ul>}
      </section>)}
    </div>}
  </section>;
}
