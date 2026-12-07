import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { externalChannelsApi, type ExternalTeamInvite } from "../../api/externalChannels";

const errorText = (e: unknown, fallback: string) => e instanceof ApiError && e.title ? e.title : fallback;

/** A shared channel's teams of other organisations (T-073, docs/00 D92), for its owners: invite one through its owner's address, approve
 * it once that owner accepted, remove it. */
export function ExternalTeamSharesSection({ teamId, channelId }: { teamId: string; channelId: string }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["external-team-shares", teamId, channelId];
  const shares = useQuery({ queryKey: key, queryFn: () => externalChannelsApi.teamShares(teamId, channelId) });
  const [address, setAddress] = useState("");
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => {
    setError(null);
    void work.then(() => queryClient.invalidateQueries({ queryKey: key }), (e: unknown) => setError(errorText(e, t("error.generic"))));
  };
  return <section aria-label={t("teams.externalTeams")}>
    <h3>{t("teams.externalTeams")}</h3>
    <ul>{(shares.data ?? []).map((share) => <li key={share.id}>
      {share.teamName ?? t("teams.externalTeamOf", { name: share.ownerName })} <small>{share.organisation} · {t(`teams.externalTeamStatus${share.status}`)}</small>
      {share.status === 2 && <button type="button" onClick={() => run(externalChannelsApi.approveTeam(teamId, channelId, share.id))}>{t("teams.approve")}</button>}
      <button type="button" onClick={() => run(externalChannelsApi.removeTeam(teamId, channelId, share.id))}>{t("bots.remove")}</button>
    </li>)}</ul>
    <form onSubmit={(e) => { e.preventDefault(); run(externalChannelsApi.inviteTeam(teamId, channelId, address.trim()).then(() => setAddress(""))); }}>
      <p className="bc-teams-status">{t("teams.externalTeamHint")}</p>
      <input type="email" aria-label={t("teams.externalTeamOwner")} placeholder={t("teams.externalTeamOwner")} value={address} onChange={(e) => setAddress(e.target.value)} />
      <button type="submit" className="bc-people-primary" disabled={!address.includes("@")}>{t("teams.externalTeamInvite")}</button>
    </form>
    {error && <p role="alert">{error}</p>}
  </section>;
}

/** At home: invites of other organisations' shared channels for teams I own; accepting names one of them (answered through the host). */
export function ExternalTeamInvites({ invites, ownedTeams }: { invites: ExternalTeamInvite[]; ownedTeams: { id: string; name: string }[] }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [choice, setChoice] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | null>(null);
  const run = (work: Promise<unknown>) => {
    setError(null);
    void work.then(() => queryClient.invalidateQueries({ queryKey: ["external-channel-invites"] }), (e: unknown) => setError(errorText(e, t("error.generic"))));
  };
  if (invites.length === 0) return null;
  return <section aria-label={t("teams.externalInvites")}>
    <h3>{t("teams.externalInvites")}</h3>
    <ul>{invites.map((invite) => {
      const team = choice[invite.shareId] ?? ownedTeams[0]?.id ?? "";
      return <li key={invite.shareId}>
        <p># {invite.channelName} <small>{invite.teamName} · {t("teams.externalHost", { name: invite.hostName })}
          {invite.invitedByName && <> · {t("teams.externalInvitedBy", { name: invite.invitedByName })}</>}</small></p>
        <select aria-label={t("teams.externalInviteTeam")} value={team} onChange={(e) => setChoice((all) => ({ ...all, [invite.shareId]: e.target.value }))}>
          {ownedTeams.map((owned) => <option key={owned.id} value={owned.id}>{owned.name}</option>)}
        </select>
        <button type="button" className="bc-primary" disabled={!team} onClick={() => run(externalChannelsApi.acceptInvite(invite, team))}>{t("teams.acceptInviteShort")}</button>
        <button type="button" onClick={() => run(externalChannelsApi.declineInvite(invite))}>{t("teams.declineInviteShort")}</button>
      </li>;
    })}</ul>
    {error && <p role="alert">{error}</p>}
  </section>;
}
