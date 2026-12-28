import { CloseOutlined } from "@ant-design/icons";
import { useEffect, useState, type ReactNode } from "react";
import { dateFormat } from "../../format";
import { PersonFace } from "../../presence/PersonPhoto";
import { useTranslation } from "react-i18next";
import { ApiError } from "../../api/client";
import { ChannelRole, ChannelType, TeamRole, TeamVisibility, type DeletedChannel, type Person, type ChannelModeration, type ChannelShare, type TeamTemplate, type ChannelInvite, ChannelShareStatus, type PrivateChannelMember, type PrivateChannelSummary, type PublicTeam, type Team, type TeamJoinRequest, type TeamLink, type TeamMember, type TeamSettings, type TeamTag } from "../../api/types";
import { PeoplePicker } from "../chat/ChatPeople";
import "../chat/ChatWorkspace.css";
import { NO_LABEL, type TeamLabel } from "../../api/teamLabels";
import { TeamLabelSelect, useNewTeamLabel } from "./TeamLabelSelect";
import { BuiltInAvatar, TEAM_AVATARS, avatarOf } from "./TeamAvatar";

/** Runs an action and turns a failure into the message the server gave (or a generic one). */
function useAction() {
  const { t } = useTranslation();
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const run = async (action: () => Promise<unknown>) => {
    setError(null);
    setBusy(true);
    try { await action(); } catch (failure) { setError(failure instanceof ApiError ? failure.title : t("people.failed")); } finally { setBusy(false); }
  };
  return { error, busy, run };
}

function Panel({ title, onClose, children }: { title: string; onClose: () => void; children: ReactNode }) {
  const { t } = useTranslation();
  return <section className="bc-people-panel bc-team-panel" aria-label={title}>
    <header><h2>{title}</h2><button type="button" className="bc-chat-more" aria-label={t("people.close")} onClick={onClose}><CloseOutlined aria-hidden="true" /></button></header>
    {children}
  </section>;
}

/** New team: name, optional description, private (default) or public, the first channel's name and first members. */
export function CreateTeamPanel({ search, onCreate, onClose, ownedTeams = [], onCopy, templates = [], orgWide = false, labels = [] }: {
  /** The caller may make an org-wide team (admin, T-053). */
  orgWide?: boolean;
  search: (query: string) => Promise<Person[]>;
  onCreate: (team: { name: string; description: string | null; visibility: number; firstChannelName: string; memberIds: string[]; templateId?: string | null; labelId?: string | null }) => Promise<void>;
  /** The organisation's sensitivity labels (T-918). */
  labels?: TeamLabel[];
  /** Templates to start from (T-051): BlueChat's own and the organisation's. */
  templates?: TeamTemplate[];
  onClose: () => void;
  /** Teams the user owns, offered as the source of a copy (T-052). */
  ownedTeams?: { id: string; name: string; label?: TeamLabel | null }[];
  onCopy?: (sourceId: string, copy: { name: string; description: string | null; visibility: number | null; copyChannels: boolean; copySettings: boolean; copyMembers: boolean; labelId?: string }) => Promise<void>;
}) {
  const { t } = useTranslation();
  const [source, setSource] = useState<string | null>(null);
  const [templateId, setTemplateId] = useState<string | null>(null);
  const template = templates.find((item) => item.id === templateId);
  const chooseTemplate = (id: string) => {
    setSource(null);
    setTemplateId(id);
    setVisibility(templates.find((item) => item.id === id)?.visibility ?? TeamVisibility.Private);
  };
  const [parts, setParts] = useState({ copyChannels: true, copySettings: true, copyMembers: false });
  const [name, setName] = useState("");
  const [description, setDescription] = useState("");
  const [asked, setVisibility] = useState<number>(TeamVisibility.Private);
  const fresh = useNewTeamLabel(labels);
  // A copy carries its source's label, when it has one; a label that sets the privacy decides who can join.
  const copied = source !== null ? ownedTeams.find((team) => team.id === source)?.label : null;
  const label = copied ?? labels.find((item) => item.id === fresh.labelId);
  const visibility = label?.privacy ?? asked;
  const locked = label?.privacy != null;
  const [firstChannel, setFirstChannel] = useState(() => t("teams.firstChannelDefault"));
  const [people, setPeople] = useState<Person[]>([]);
  const { error, busy, run } = useAction();
  return <Panel title={t("teams.create")} onClose={onClose}>
    {((onCopy && ownedTeams.length > 0) || templates.length > 0) && <fieldset className="bc-team-choice"><legend>{t("teams.startFrom")}</legend>
      <label><input type="radio" name="bc-team-start" checked={source === null && templateId === null} onChange={() => { setSource(null); setTemplateId(null); }} />{t("teams.fromScratch")}</label>
      {templates.length > 0 && <label><input type="radio" name="bc-team-start" checked={templateId !== null} onChange={() => chooseTemplate(templates[0]!.id)} />{t("teams.fromTemplate")}</label>}
      {onCopy && ownedTeams.length > 0 && <label><input type="radio" name="bc-team-start" checked={source !== null}
        onChange={() => { setTemplateId(null); setSource(ownedTeams[0]!.id); }} />{t("teams.fromTeam")}</label>}
      {source !== null && <select aria-label={t("teams.sourceTeam")} value={source} onChange={(event) => setSource(event.target.value)}>
        {ownedTeams.map((team) => <option key={team.id} value={team.id}>{team.name}</option>)}
      </select>}
      {templateId !== null && <select aria-label={t("teams.template")} value={templateId} onChange={(event) => chooseTemplate(event.target.value)}>
        {templates.map((item) => <option key={item.id} value={item.id}>{item.name}{item.builtIn ? "" : ` · ${t("teams.templateOrganisation")}`}</option>)}
      </select>}
      {template && <div className="bc-team-template">
        {template.description && <p>{template.description}</p>}
        <small>{t("teams.templateChannels")}</small>
        <ul>{template.channels.map((channel) => <li key={channel.name}><strong>{channel.name}</strong>{channel.description && <small> · {channel.description}</small>}</li>)}</ul>
      </div>}
    </fieldset>}
    <input aria-label={t("teams.name")} placeholder={t("teams.name")} value={name} maxLength={256} onChange={(event) => setName(event.target.value)} />
    <textarea className="bc-team-textarea" aria-label={t("teams.description")} placeholder={t("teams.description")} value={description} maxLength={1024} onChange={(event) => setDescription(event.target.value)} />
    {copied ? <p className="bc-team-label-choice">{t("teams.labels.copied", { name: copied.name })}</p> : <TeamLabelSelect labels={labels} value={fresh.labelId} onChange={fresh.setLabelId} />}
    <fieldset className="bc-team-choice" disabled={locked}><legend>{t("teams.visibility")}</legend>
      {locked && <small>{t("teams.labels.privacyLocked")}</small>}
      <label><input type="radio" name="bc-team-visibility" checked={visibility === TeamVisibility.Private} onChange={() => setVisibility(TeamVisibility.Private)} />{t("teams.private")}<small>{t("teams.privateHint")}</small></label>
      <label><input type="radio" name="bc-team-visibility" checked={visibility === TeamVisibility.Public} onChange={() => setVisibility(TeamVisibility.Public)} />{t("teams.public")}<small>{t("teams.publicHint")}</small></label>
      {orgWide && !template && <label><input type="radio" name="bc-team-visibility" checked={visibility === TeamVisibility.OrgWide} onChange={() => setVisibility(TeamVisibility.OrgWide)} />{t("teams.orgWide")}<small>{t("teams.orgWideHint")}</small></label>}
    </fieldset>
    {source === null ? <>
      <input aria-label={t("teams.firstChannel")} placeholder={t("teams.firstChannel")} value={firstChannel} maxLength={50} onChange={(event) => setFirstChannel(event.target.value)} />
      <h3>{t("teams.firstMembers")}</h3>
      <PeoplePicker search={search} chosen={people} onChange={setPeople} />
    </> : <fieldset className="bc-team-choice"><legend>{t("teams.copyParts")}</legend>
      {(["copyChannels", "copySettings", "copyMembers"] as const).map((part) => <label key={part}><input type="checkbox" checked={parts[part]}
        onChange={(event) => setParts((current) => ({ ...current, [part]: event.target.checked }))} />{t(`teams.${part}`)}</label>)}
      <small>{t("teams.copyNote")}</small>
    </fieldset>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
    <button type="button" className="bc-people-primary" disabled={busy || !name.trim() || (source === null && !firstChannel.trim()) || (!copied && fresh.missing)} onClick={() => void run(() => source !== null && onCopy
      ? onCopy(source, { name: name.trim(), description: description.trim() || null, visibility, ...parts, ...(copied ? {} : fresh.body) })
      : onCreate({ name: name.trim(), description: description.trim() || null, visibility, firstChannelName: firstChannel.trim(), memberIds: people.map((person) => person.userId),
        templateId, ...fresh.body }))}>
      {t("teams.createAction")}</button>
  </Panel>;
}

/** A channel's notifications for the user (T-082): every new post, "Activity" only or with a pop-up, every reply. */
export type ChannelNotificationSettings = { newPosts: boolean; banner: boolean; includeThreadReplies: boolean; muted?: boolean; tagMentions?: boolean; followNewPosts?: boolean };
export type ChannelNotificationChange = { notifyNewPosts?: boolean; notifyBanner?: boolean; includeThreadReplies?: boolean; muted?: boolean; notifyTagMentions?: boolean; followNewPosts?: boolean };

/**
 * A channel's notifications (T-082, T-096). T-524 (Microsoft Tech Community "What's new in Microsoft Teams | October - December 2026",
 * read 2026-12-14: "Choose from three options for each channel: All new messages, @mentions and replies, or Mute." and "adjust settings
 * for unfollowed threads and tag mentions"): the three levels, replies in posts one does not follow, and tag mentions on their own.
 */
export function ChannelNotificationsPanel({ channelName, notifications, onChange, onClose }: {
  channelName: string;
  notifications: ChannelNotificationSettings;
  onChange: (change: ChannelNotificationChange) => Promise<void>;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { error, busy, run } = useAction();
  const muted = notifications.muted === true;
  const level = muted ? "mute" : notifications.newPosts ? "all" : "mentions";
  return <Panel title={t("teams.channelNotifications", { name: channelName })} onClose={onClose}>
    <fieldset className="bc-team-choice"><legend>{t("teams.notifyLevel")}</legend>
      <label><input type="radio" name="bc-channel-level" checked={level === "all"} disabled={busy}
        onChange={() => void run(() => onChange({ notifyNewPosts: true, muted: false }))} />{t("teams.notifyNewPosts")}</label>
      <label><input type="radio" name="bc-channel-level" checked={level === "mentions"} disabled={busy}
        onChange={() => void run(() => onChange({ notifyNewPosts: false, muted: false }))} />{t("teams.notifyMentionsReplies")}</label>
      <label><input type="radio" name="bc-channel-level" checked={level === "mute"} disabled={busy}
        onChange={() => void run(() => onChange({ muted: true }))} />{t("teams.notifyMute")}</label>
    </fieldset>
    <label className="bc-team-toggle"><input type="checkbox" checked={notifications.includeThreadReplies} disabled={busy || muted}
      onChange={(event) => void run(() => onChange({ includeThreadReplies: event.target.checked }))} />{t("teams.notifyAllReplies")}</label>
    <label className="bc-team-toggle"><input type="checkbox" checked={notifications.tagMentions !== false} disabled={busy || muted}
      onChange={(event) => void run(() => onChange({ notifyTagMentions: event.target.checked }))} />{t("teams.notifyTagMentions")}</label>
    {/* T-981: every new post counts as followed; its replies show in the followed posts, never in Activity. */}
    <label className="bc-team-toggle"><input type="checkbox" checked={notifications.followNewPosts === true} disabled={busy || muted} aria-describedby="bc-follow-new-hint"
      onChange={(event) => void run(() => onChange({ followNewPosts: event.target.checked }))} />{t("teams.followNewPosts")}</label>
    <small id="bc-follow-new-hint">{t("teams.followNewPostsHint", { view: t("quickViews.view.followed") })}</small>
    <fieldset className="bc-team-choice" disabled={muted}><legend>{t("teams.notifyWhere")}</legend>
      <label><input type="radio" name="bc-channel-banner" checked={notifications.banner} disabled={busy} onChange={() => void run(() => onChange({ notifyBanner: true }))} />{t("teams.notifyBanner")}</label>
      <label><input type="radio" name="bc-channel-banner" checked={!notifications.banner} disabled={busy} onChange={() => void run(() => onChange({ notifyBanner: false }))} />{t("teams.notifyFeedOnly")}</label>
    </fieldset>
    <small>{t(muted ? "teams.notifyMuteHint" : "teams.notifyHint")}</small>
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </Panel>;
}

/** Public teams of the organisation the user is not in, found as they type, and joined with one press. */
/** Someone opened a link to a team they are not in (T-056): a public team they join, a private one they ask to join. */
export function TeamLinkPanel({ link, failed, onJoin, onClose }: { link: TeamLink | null; failed: boolean;
  /** True when the person is now in the team; false when the owners were asked. */
  onJoin: () => Promise<boolean>; onClose: () => void }) {
  const { t } = useTranslation();
  const { error, busy, run } = useAction();
  const [asked, setAsked] = useState(false);
  const isPrivate = link?.visibility === TeamVisibility.Private;
  return <Panel title={link?.name ?? t("teams.linkTitle")} onClose={onClose}>
    {failed ? <p className="bc-teams-status" role="status">{t("teams.linkGone")}</p>
      : link === null ? <p className="bc-teams-status">{t("app.loading")}</p> : <>
      {link.description && <p>{link.description}</p>}
      {link.requested || asked ? <p className="bc-teams-status" role="status">{t("teams.codeRequested", { name: link.name })}</p>
        : <>
          <p className="bc-teams-status">{t(isPrivate ? "teams.linkPrivate" : "teams.linkPublic")}</p>
          <button type="button" className="bc-people-primary" disabled={busy}
            onClick={() => void run(async () => { if (!(await onJoin())) setAsked(true); })}>{t(isPrivate ? "teams.linkRequest" : "teams.linkJoin")}</button>
        </>}
    </>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </Panel>;
}

export function JoinTeamPanel({ search, onJoin, onRequest, onJoinWithCode, onClose }: {
  search: (query: string) => Promise<PublicTeam[]>;
  onJoin: (teamId: string) => Promise<void>;
  /** A private team found with "Discover private teams" (T-812): "they can request to join"; the team's name once asked. */
  onRequest?: (teamId: string) => Promise<string | void>;
  /** Joins the team that has the code an owner shared; for a private team, gives the name of the team whose owners now approve (T-056). */
  onJoinWithCode?: (code: string) => Promise<string | void>;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const [code, setCode] = useState("");
  const [requested, setRequested] = useState<string | null>(null);
  const [found, setFound] = useState<PublicTeam[] | null>(null);
  const { error, busy, run } = useAction();
  useEffect(() => {
    let live = true;
    const timer = window.setTimeout(() => {
      void search(query.trim()).then((teams) => { if (live) setFound(teams); }).catch(() => { if (live) setFound([]); });
    }, 250);
    return () => { live = false; window.clearTimeout(timer); };
  }, [query, search]);
  return <Panel title={t("teams.join")} onClose={onClose}>
    {onJoinWithCode && <form className="bc-team-code-join" onSubmit={(event) => { event.preventDefault(); void run(async () => {
      const pending = await onJoinWithCode(code.trim());
      if (typeof pending === "string") { setRequested(pending); setCode(""); }
    }); }}>
      <input aria-label={t("teams.codeInput")} placeholder={t("teams.codeInput")} value={code} maxLength={16} autoComplete="off" onChange={(event) => setCode(event.target.value)} />
      <button type="submit" className="bc-people-primary" disabled={busy || code.trim().length < 8}>{t("teams.joinWithCode")}</button>
    </form>}
    {requested !== null && <p className="bc-teams-status" role="status">{t("teams.codeRequested", { name: requested })}</p>}
    <input aria-label={t("teams.findPublic")} placeholder={t("teams.findPublic")} value={query} onChange={(event) => setQuery(event.target.value)} />
    {found === null ? <p className="bc-teams-status">{t("app.loading")}</p> : found.length === 0 ? <p className="bc-teams-status">{t("teams.noPublic")}</p>
      : <ul className="bc-team-public">{found.map((team) => <li key={team.id}>
        <div><strong>{team.name}</strong>{team.description && <span>{team.description}</span>}<small>{t("teams.memberCount", { count: team.memberCount })}{team.private ? ` · ${t("teams.privateTeam")}` : ""}</small></div>
        {team.private
          ? onRequest && <button type="button" className="bc-people-primary" disabled={busy} aria-label={t("teams.requestTeam", { name: team.name })}
            onClick={() => void run(async () => { const pending = await onRequest(team.id); if (typeof pending === "string") setRequested(pending); })}>{t("teams.requestAction")}</button>
          : <button type="button" className="bc-people-primary" disabled={busy} aria-label={t("teams.joinTeam", { name: team.name })} onClick={() => void run(() => onJoin(team.id))}>{t("teams.joinAction")}</button>}
      </li>)}</ul>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </Panel>;
}

/** A channel's name and description: adding a new one or changing one. */
/** A channel's name and description: adding a new one (standard or private, with its first people) or changing one. */
export function ChannelPanel({ title, initial, onSave, onClose, allowStandard = true, allowPrivate = false, allowShared = false, search, teamMembers = [] }: {
  title: string;
  /** For changing a channel: its name, description and layout (0 posts, 1 threads). */
  initial?: { name: string; description: string | null; layout?: number };
  onSave: (name: string, description: string | null, type: number, memberIds: string[], layout: number | null) => Promise<void>;
  onClose: () => void;
  /** For a new channel: which kinds the user may create, and the team's people a private channel can start with. */
  allowStandard?: boolean;
  allowPrivate?: boolean;
  /** Team owners: a shared channel (T-072) with people from anywhere in the organisation, found with `search`. */
  allowShared?: boolean;
  search?: (query: string) => Promise<Person[]>;
  teamMembers?: TeamMember[];
}) {
  const { t } = useTranslation();
  const [name, setName] = useState(initial?.name ?? "");
  const [description, setDescription] = useState(initial?.description ?? "");
  const [type, setType] = useState<number>(allowStandard ? ChannelType.Standard : ChannelType.Private);
  const [chosen, setChosen] = useState<Set<string>>(() => new Set());
  const [layout, setLayout] = useState<number>(initial?.layout ?? 0);
  const [orgPeople, setOrgPeople] = useState<Person[]>([]);
  const { error, busy, run } = useAction();
  return <Panel title={title} onClose={onClose}>
    <input aria-label={t("teams.channelName")} placeholder={t("teams.channelName")} value={name} maxLength={50} onChange={(event) => setName(event.target.value)} />
    <p className="bc-teams-status">{t("teams.channelNameRules")}</p>
    <textarea className="bc-team-textarea" aria-label={t("teams.description")} placeholder={t("teams.description")} value={description} maxLength={1024} onChange={(event) => setDescription(event.target.value)} />
    {initial && <fieldset className="bc-team-choice"><legend>{t("teams.layout")}</legend>
      <label><input type="radio" name="bc-channel-layout" checked={layout === 0} onChange={() => setLayout(0)} />{t("teams.layoutPosts")}<small>{t("teams.layoutPostsHint")}</small></label>
      <label><input type="radio" name="bc-channel-layout" checked={layout === 1} onChange={() => setLayout(1)} />{t("teams.layoutThreads")}<small>{t("teams.layoutThreadsHint")}</small></label>
    </fieldset>}
    {!initial && (allowPrivate || allowShared) && <fieldset className="bc-team-choice"><legend>{t("teams.channelKind")}</legend>
      {allowStandard && <label><input type="radio" name="bc-channel-type" checked={type === ChannelType.Standard} onChange={() => setType(ChannelType.Standard)} />{t("teams.standardChannel")}<small>{t("teams.standardHint")}</small></label>}
      {allowPrivate && <label><input type="radio" name="bc-channel-type" checked={type === ChannelType.Private} onChange={() => setType(ChannelType.Private)} />{t("teams.privateChannel")}<small>{t("teams.privateChannelHint")}</small></label>}
      {allowShared && <label><input type="radio" name="bc-channel-type" checked={type === ChannelType.Shared} onChange={() => setType(ChannelType.Shared)} />{t("teams.sharedChannel")}<small>{t("teams.sharedChannelHint")}</small></label>}
    </fieldset>}
    {!initial && type === ChannelType.Shared && search && <><h3>{t("teams.sharedChannelPeople")}</h3><PeoplePicker search={search} chosen={orgPeople} onChange={setOrgPeople} /></>}
    {!initial && type === ChannelType.Private && teamMembers.length > 0 && <fieldset className="bc-team-choice"><legend>{t("teams.privateChannelPeople")}</legend>
      {teamMembers.map((member) => <label key={member.userId}><input type="checkbox" checked={chosen.has(member.userId)}
        onChange={(event) => setChosen((current) => { const next = new Set(current); if (event.target.checked) next.add(member.userId); else next.delete(member.userId); return next; })} />{member.displayName}</label>)}
    </fieldset>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
    <button type="button" className="bc-people-primary" disabled={busy || !name.trim()} onClick={() => void run(() => onSave(name.trim(), description.trim() || null, type,
      type === ChannelType.Shared ? orgPeople.map((person) => person.userId) : [...chosen], initial ? layout : null))}>{t("teams.save")}</button>
  </Panel>;
}

/** A tag's name and people, for adding or changing it. */
function TagEditor({ initial, members, onSave, onCancel }: {
  initial?: TeamTag;
  members: TeamMember[];
  onSave: (name: string, userIds: string[], description: string | null) => Promise<void>;
  onCancel: () => void;
}) {
  const { t } = useTranslation();
  const { error, busy, run } = useAction();
  const [name, setName] = useState(initial?.name ?? "");
  const [description, setDescription] = useState(initial?.description ?? "");
  const [chosen, setChosen] = useState<Set<string>>(() => new Set(initial?.members.map((member) => member.userId) ?? []));
  return <fieldset className="bc-team-choice"><legend>{t(initial ? "teams.editTag" : "teams.newTag")}</legend>
    <input aria-label={t("teams.tagName")} placeholder={t("teams.tagName")} value={name} maxLength={50} onChange={(event) => setName(event.target.value)} />
    <input aria-label={t("teams.tagDescription")} placeholder={t("teams.tagDescription")} value={description} maxLength={200} onChange={(event) => setDescription(event.target.value)} />
    {members.map((member) => <label key={member.userId}><input type="checkbox" checked={chosen.has(member.userId)}
      onChange={(event) => setChosen((current) => { const next = new Set(current); if (event.target.checked) next.add(member.userId); else next.delete(member.userId); return next; })} />{member.displayName}</label>)}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
    <div className="bc-team-danger">
      <button type="button" className="bc-people-primary" disabled={busy || !name.trim() || chosen.size === 0} onClick={() => void run(() => onSave(name.trim(), [...chosen], description.trim() || null))}>{t("teams.save")}</button>
      <button type="button" className="bc-chat-action" onClick={onCancel}>{t("posts.cancel")}</button>
    </div>
  </fieldset>;
}

/** The tags of a team: who has which, and adding, changing or deleting them when allowed. */
export function TagsSection({ tags, members, canManage, onCreate, onUpdate, onDelete }: {
  tags: TeamTag[];
  members: TeamMember[];
  canManage: boolean;
  onCreate: (name: string, userIds: string[], description: string | null) => Promise<void>;
  onUpdate: (tagId: string, name: string, userIds: string[], description: string | null) => Promise<void>;
  onDelete: (tagId: string) => Promise<void>;
}) {
  const { t } = useTranslation();
  const { error, busy, run } = useAction();
  const [editing, setEditing] = useState<string | "new" | null>(null);
  return <>
    <h3>{t("teams.tags")}</h3>
    {tags.length === 0 && <p className="bc-teams-status">{t("teams.noTags")}</p>}
    <ul className="bc-people-members">{tags.map((tag) => <li key={tag.id} className="bc-team-member">
      {editing === tag.id ? <TagEditor initial={tag} members={members} onCancel={() => setEditing(null)}
        onSave={async (name, userIds, description) => { await onUpdate(tag.id, name, userIds, description); setEditing(null); }} /> : <>
        <span><strong>@{tag.name}</strong> {tag.description && <>{tag.description} </>}<small>{tag.members.map((member) => member.displayName).join(", ") || t("teams.tagEmpty")}</small></span>
        {canManage && <>
          <button type="button" className="bc-chat-action" aria-label={t("teams.editTagNamed", { name: tag.name })} onClick={() => setEditing(tag.id)}>{t("posts.edit")}</button>
          <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.deleteTag", { name: tag.name })} onClick={() => void run(() => onDelete(tag.id))}>{t("posts.delete")}</button>
        </>}
      </>}
    </li>)}</ul>
    {canManage && (editing === "new" ? <TagEditor members={members} onCancel={() => setEditing(null)} onSave={async (name, userIds, description) => { await onCreate(name, userIds, description); setEditing(null); }} />
      : <button type="button" className="bc-chat-action" onClick={() => setEditing("new")}>{t("teams.newTag")}</button>)}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
  </>;
}

/** Moderation of a standard channel, for team owners: on or off, who starts posts, whether others reply, moderators. */
export function ModerationPanel({ channelName, moderation, teamMembers, onSave, onClose }: {
  channelName: string;
  moderation: ChannelModeration;
  teamMembers: TeamMember[];
  onSave: (moderation: Omit<ChannelModeration, "youModerate">) => Promise<void>;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { error, busy, run } = useAction();
  const [enabled, setEnabled] = useState(moderation.enabled);
  const [everyone, setEveryone] = useState(moderation.everyoneExceptGuestsCanPost);
  const [reply, setReply] = useState(moderation.membersCanReply);
  const [bots, setBots] = useState(moderation.botsCanPost ?? true);
  const [connectors, setConnectors] = useState(moderation.connectorsCanPost ?? true);
  const [pin, setPin] = useState(moderation.membersCanPin ?? false);
  const [moderators, setModerators] = useState<Set<string>>(() => new Set(moderation.moderators));
  return <Panel title={t("teams.moderation", { name: channelName })} onClose={onClose}>
    <p className="bc-teams-status">{t("teams.moderationHint")}</p>
    <label className="bc-team-toggle"><input type="checkbox" checked={enabled} onChange={(event) => setEnabled(event.target.checked)} />{t("teams.moderationOn")}</label>
    {enabled && <>
      <fieldset className="bc-team-choice"><legend>{t("teams.whoStartsPosts")}</legend>
        <label><input type="radio" name="bc-moderation-post" checked={!everyone} onChange={() => setEveryone(false)} />{t("teams.onlyModerators")}</label>
        <label><input type="radio" name="bc-moderation-post" checked={everyone} onChange={() => setEveryone(true)} />{t("teams.everyoneButGuests")}</label>
      </fieldset>
      <label className="bc-team-toggle"><input type="checkbox" checked={reply} onChange={(event) => setReply(event.target.checked)} />{t("teams.membersCanReply")}</label>
      <label className="bc-team-toggle"><input type="checkbox" checked={bots} onChange={(event) => setBots(event.target.checked)} />{t("teams.botsCanPost")}</label>
      <label className="bc-team-toggle"><input type="checkbox" checked={connectors} onChange={(event) => setConnectors(event.target.checked)} />{t("teams.connectorsCanPost")}</label>
      <label className="bc-team-toggle"><input type="checkbox" checked={pin} onChange={(event) => setPin(event.target.checked)} />{t("teams.membersCanPin")}</label>
      <fieldset className="bc-team-choice"><legend>{t("teams.moderators")}</legend>
        {teamMembers.filter((member) => member.role !== TeamRole.Owner).map((member) => <label key={member.userId}><input type="checkbox" checked={moderators.has(member.userId)}
          onChange={(event) => setModerators((current) => { const next = new Set(current); if (event.target.checked) next.add(member.userId); else next.delete(member.userId); return next; })} />{member.displayName}</label>)}
        <small>{t("teams.ownersModerate")}</small>
      </fieldset>
    </>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
    <button type="button" className="bc-people-primary" disabled={busy}
      onClick={() => void run(() => onSave({ enabled, everyoneExceptGuestsCanPost: everyone, membersCanReply: reply, moderators: [...moderators], botsCanPost: bots, connectorsCanPost: connectors, membersCanPin: pin }))}>{t("teams.save")}</button>
  </Panel>;
}

/** The people of a private channel: its owners add team members, change roles and remove people; anyone leaves. */
export function ChannelMembersPanel({ channelName, members, teamMembers, currentUserId, onAdd, onRole, onRemove, onClose, search, shares, ownedTeams = [], onShare, onUnshare, onApprove, onFindTeams, onAddExternal, externalTeams, autoAdd }: {
  channelName: string;
  /** Shared channels: their teams of other organisations, for owners (T-073). */
  externalTeams?: React.ReactNode;
  /** Shared channels: someone of another organisation, by e-mail address (direct connect, D92). */
  onAddExternal?: (address: string) => Promise<void>;
  /** Shared channels: people come from the whole organisation, and the channel can be shared with teams the user owns. */
  search?: (query: string) => Promise<Person[]>;
  shares?: ChannelShare[];
  ownedTeams?: { id: string; name: string }[];
  onShare?: (teamId: string) => Promise<void>;
  onUnshare?: (teamId: string) => Promise<void>;
  /** A channel owner approves (true) or rejects an invite the other team accepted. */
  onApprove?: (teamId: string, approve: boolean) => Promise<void>;
  /** Who comes in by themselves (T-1033), for the channel's owners. */
  autoAdd?: ReactNode;
  /** Teams another person owns, to invite one of them. */
  onFindTeams?: (ownerId: string) => Promise<{ id: string; name: string }[]>;
  members: PrivateChannelMember[];
  teamMembers: TeamMember[];
  currentUserId: string | null;
  onAdd: (userIds: string[]) => Promise<void>;
  onRole: (userId: string, role: number) => Promise<void>;
  onRemove: (userId: string) => Promise<void>;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { error, busy, run } = useAction();
  const [chosen, setChosen] = useState<Set<string>>(() => new Set());
  const owner = members.some((member) => member.userId === currentUserId && member.role === ChannelRole.Owner);
  const candidates = teamMembers.filter((member) => !members.some((item) => item.userId === member.userId));
  const [orgPeople, setOrgPeople] = useState<Person[]>([]);
  const [target, setTarget] = useState("");
  const [address, setAddress] = useState("");
  const shareable = ownedTeams.filter((team) => !(shares ?? []).some((share) => share.teamId === team.id));
  const [teamOwner, setTeamOwner] = useState<Person[]>([]);
  const [ownerTeams, setOwnerTeams] = useState<{ id: string; name: string }[] | null>(null);
  const { i18n } = useTranslation();
  const day = (iso: string) => dateFormat(i18n.language, { dateStyle: "medium" }).format(new Date(iso));
  const pickOwner = (people: Person[]) => {
    const last = people.slice(-1);
    setTeamOwner(last);
    setOwnerTeams(null);
    if (last[0] && onFindTeams) void run(async () => setOwnerTeams((await onFindTeams(last[0]!.userId))
      .filter((team) => !(shares ?? []).some((share) => share.teamId === team.id))));
  };
  return <Panel title={t("teams.channelPeople", { name: channelName })} onClose={onClose}>
    <ul className="bc-people-members">{members.map((member) => <li key={member.userId} className="bc-team-member">
      <span><PersonFace userId={member.userId} name={member.displayName} /><strong>{member.displayName}</strong> <small>{t(member.role === ChannelRole.Owner ? "teams.channelOwner" : "teams.roleMember")}</small>
        {member.external && <small> · {t("people.external")}</small>}</span>
      {owner && member.userId !== currentUserId && <>
        {!member.external && <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(() => onRole(member.userId, member.role === ChannelRole.Owner ? ChannelRole.Member : ChannelRole.Owner))}>
          {t(member.role === ChannelRole.Owner ? "teams.makeMember" : "teams.makeChannelOwner")}</button>}
        <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.removeFromChannel", { name: member.displayName })} onClick={() => void run(() => onRemove(member.userId))}>{t("teams.outOfChannel")}</button>
      </>}
    </li>)}</ul>
    {owner && search && <>
      <h3>{t("teams.addFromOrganisation")}</h3>
      <PeoplePicker search={search} chosen={orgPeople} onChange={setOrgPeople} exclude={members.map((member) => member.userId)} />
      <button type="button" className="bc-people-primary" disabled={busy || orgPeople.length === 0} onClick={() => void run(async () => { await onAdd(orgPeople.map((person) => person.userId)); setOrgPeople([]); })}>{t("teams.addMembers")}</button>
    </>}
    {owner && onAddExternal && <form onSubmit={(event) => { event.preventDefault(); void run(async () => { await onAddExternal(address.trim()); setAddress(""); }); }}>
      <h3>{t("teams.addExternal")}</h3>
      <p className="bc-teams-status">{t("teams.addExternalHint")}</p>
      <input type="email" aria-label={t("teams.addExternalAddress")} placeholder={t("teams.addExternalAddress")} value={address} onChange={(event) => setAddress(event.target.value)} />
      <button type="submit" className="bc-people-primary" disabled={busy || !address.includes("@")}>{t("teams.addMembers")}</button>
    </form>}
    {owner && externalTeams}
    {shares && <>
      <h3>{t("teams.sharedWithTeams")}</h3>
      {shares.length === 0 && <p className="bc-teams-status">{t("teams.notSharedYet")}</p>}
      <ul className="bc-people-members">{shares.map((share) => <li key={share.teamId} className="bc-team-member">
        <span><strong>{share.teamName}</strong> <small>{t("teams.memberCount", { count: share.memberCount })}</small>
          {share.status === ChannelShareStatus.Invited && share.expiresAt && <small> · {t("teams.shareInvited", { date: day(share.expiresAt) })}</small>}
          {share.status === ChannelShareStatus.Accepted && share.expiresAt && <small> · {t("teams.shareAccepted", { date: day(share.expiresAt) })}</small>}</span>
        {owner && onApprove && share.status === ChannelShareStatus.Accepted && <>
          <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.approveShare", { name: share.teamName })}
            onClick={() => void run(() => onApprove(share.teamId, true))}>{t("teams.approve")}</button>
          <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.rejectShare", { name: share.teamName })}
            onClick={() => void run(() => onApprove(share.teamId, false))}>{t("teams.reject")}</button>
        </>}
        {onUnshare && (owner || ownedTeams.some((team) => team.id === share.teamId)) && <button type="button" className="bc-chat-action" disabled={busy}
          aria-label={t("teams.unshareWith", { name: share.teamName })} onClick={() => void run(() => onUnshare(share.teamId))}>{t("teams.outOfChannel")}</button>}
      </li>)}</ul>
      {owner && onShare && shareable.length > 0 && <div className="bc-team-danger">
        <select aria-label={t("teams.shareWithTeam")} value={target} onChange={(event) => setTarget(event.target.value)}>
          <option value="">{t("teams.shareWithTeam")}</option>
          {shareable.map((team) => <option key={team.id} value={team.id}>{team.name}</option>)}
        </select>
        <button type="button" className="bc-people-primary" disabled={busy || !target} onClick={() => void run(async () => { await onShare(target); setTarget(""); })}>{t("teams.share")}</button>
      </div>}
      {owner && onShare && search && onFindTeams && <>
        <h3>{t("teams.inviteTeam")}</h3>
        <p className="bc-teams-status">{t("teams.inviteTeamHint")}</p>
        <PeoplePicker search={search} chosen={teamOwner} onChange={pickOwner} />
        {ownerTeams && ownerTeams.length === 0 && <p className="bc-teams-status">{t("teams.noTeamsToInvite")}</p>}
        {ownerTeams && ownerTeams.length > 0 && <ul className="bc-people-members">{ownerTeams.map((team) => <li key={team.id} className="bc-team-member">
          <span><strong>{team.name}</strong></span>
          <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.inviteTeamNamed", { name: team.name })}
            onClick={() => void run(async () => { await onShare(team.id); setTeamOwner([]); setOwnerTeams(null); })}>{t("teams.invite")}</button>
        </li>)}</ul>}
      </>}
    </>}
    {owner && !search && candidates.length > 0 && <fieldset className="bc-team-choice"><legend>{t("teams.addToChannel")}</legend>
      {candidates.map((member) => <label key={member.userId}><input type="checkbox" checked={chosen.has(member.userId)}
        onChange={(event) => setChosen((current) => { const next = new Set(current); if (event.target.checked) next.add(member.userId); else next.delete(member.userId); return next; })} />{member.displayName}</label>)}
      <button type="button" className="bc-people-primary" disabled={busy || chosen.size === 0} onClick={() => void run(async () => { await onAdd([...chosen]); setChosen(new Set()); })}>{t("teams.addMembers")}</button>
    </fieldset>}
    {owner && autoAdd}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
    {currentUserId && <button type="button" className="bc-chat-action bc-team-leave" disabled={busy} onClick={() => void run(() => onRemove(currentUserId))}>{t("teams.leaveChannel")}</button>}
  </Panel>;
}

/** Team management: name and description, member permissions, members and roles, deleted channels, leaving. */
export function TeamManagePanel({ team, members, currentUserId, deleted, search, onRename, onSettings, onAdd, onInviteGuest, onRole, onRemove, onRestore, onUnarchive, onLeave, onArchive, onRenew, onDelete, onCode, requests = [], onRequest, onAnswer, privateChannels = [], onDeletePrivate, tagsSection, appsSection, onImage, onAvatar, channelInvites = [], onAnswerInvite, onAnalytics, onClose, labels = [] }: {
  team: Team;
  members: TeamMember[];
  currentUserId: string | null;
  deleted: DeletedChannel[];
  search: (query: string) => Promise<Person[]>;
  onRename: (name: string, description: string | null, visibility: number, labelId?: string) => Promise<void>;
  /** The organisation's sensitivity labels (T-918). */
  labels?: TeamLabel[];
  onSettings: (settings: TeamSettings) => Promise<void>;
  onAdd: (userIds: string[]) => Promise<void>;
  /** Adds someone outside the organisation by e-mail as a guest (T-240). */
  onInviteGuest?: (email: string, displayName: string | null) => Promise<void>;
  onRole: (userId: string, role: number) => Promise<void>;
  onRemove: (userId: string) => Promise<void>;
  onRestore: (channelId: string) => Promise<void>;
  /** Restores an archived channel (T-738: "Manage team > Channels", "Archived"). */
  onUnarchive?: (channelId: string) => Promise<void>;
  onLeave: () => Promise<void>;
  onArchive?: (archived: boolean) => Promise<void>;
  /** "Settings > Team Expiration": "Renew now" (T-741). */
  onRenew?: () => Promise<void>;
  onDelete?: () => Promise<void>;
  /** Makes (or replaces) the team code when true, removes it when false. */
  onCode?: (generate: boolean) => Promise<void>;
  /** Open requests: all of them for owners, the user's own for members. */
  requests?: TeamJoinRequest[];
  /** A member asks the owners to add people. */
  onRequest?: (userIds: string[]) => Promise<void>;
  /** Owners: upload a new team image (a file) or remove it (null). */
  onImage?: (file: File | null) => Promise<void>;
  /** Owners: pick one of BlueChat's own avatars (T-064). */
  onAvatar?: (avatar: number) => Promise<void>;
  /** The team's tags; shown when given. */
  tagsSection?: ReactNode;
  /** The team's outgoing webhooks (T-211). */
  appsSection?: ReactNode;
  /** Team owners: every private channel of the team, and deleting one they are not in. */
  privateChannels?: PrivateChannelSummary[];
  onDeletePrivate?: (channelId: string) => Promise<void>;
  onAnswer?: (userId: string, accept: boolean) => Promise<void>;
  /** Team owners: invites for this team to join shared channels of other teams. */
  channelInvites?: ChannelInvite[];
  onAnswerInvite?: (channelId: string, accept: boolean) => Promise<void>;
  /** Opens the team's analytics (T-593). */
  onAnalytics?: () => void;
  onClose: () => void;
}) {
  const { t, i18n } = useTranslation();
  const owner = team.myRole === TeamRole.Owner;
  const [name, setName] = useState(team.name);
  const [linkCopied, setLinkCopied] = useState(false);
  const [description, setDescription] = useState(team.description ?? "");
  const [asked, setVisibility] = useState<number>(team.visibility);
  const [labelId, setLabelId] = useState<string | null>(team.label?.id ?? null);
  const label = labels.find((item) => item.id === labelId) ?? (labelId !== null && labelId === team.label?.id ? team.label : null);
  const visibility = label?.privacy ?? asked;
  const relabelled = labelId !== (team.label?.id ?? null);
  const [people, setPeople] = useState<Person[]>([]);
  const { error, busy, run } = useAction();
  const canRestore = !team.archived && (owner || (team.myRole === TeamRole.Member && team.settings.membersCanDeleteRestoreChannels));
  const editable = owner && !team.archived;
  // A directory group's team (D156): people are added and removed in the group.
  const managed = team.managedByGroup === true;
  const ownsPeople = owner && !managed;
  const day = (iso: string) => dateFormat(i18n.language, { dateStyle: "medium" }).format(new Date(iso));
  return <Panel title={t("teams.manage", { name: team.name })} onClose={onClose}>
    {team.archived && <p className="bc-teams-archived" role="status">{t("teams.archivedNotice")}</p>}
    {managed && <p className="bc-teams-archived" role="note">{t("teams.managedByGroup")}</p>}
    {onAnalytics && <button type="button" className="bc-chat-action" onClick={onAnalytics}>{t("teams.analytics.open")}</button>}
    {editable && <>
      <h3>{t("teams.about")}</h3>
      <input aria-label={t("teams.name")} value={name} maxLength={256} readOnly={managed} onChange={(event) => setName(event.target.value)} />
      <textarea className="bc-team-textarea" aria-label={t("teams.description")} placeholder={t("teams.description")} value={description} maxLength={1024} onChange={(event) => setDescription(event.target.value)} />
      <TeamLabelSelect labels={team.visibility === TeamVisibility.OrgWide ? labels.filter((item) => item.privacy === null) : labels} value={labelId} onChange={setLabelId}
        fixed={!!team.label && team.channels.some((channel) => channel.type === ChannelType.Shared)} />
      {team.visibility !== TeamVisibility.OrgWide && <label>{t("teams.visibility")}{" "}
        <select value={visibility} disabled={managed || label?.privacy != null} onChange={(event) => setVisibility(Number(event.target.value))}>
          <option value={TeamVisibility.Private}>{t("teams.private")}</option>
          <option value={TeamVisibility.Public}>{t("teams.public")}</option>
        </select>{label?.privacy != null && <small> {t("teams.labels.privacyLocked")}</small>}</label>}
      <button type="button" className="bc-people-primary" disabled={busy || !name.trim()} onClick={() => void run(() => onRename(name.trim(), description.trim() || null, visibility, ...(relabelled ? [labelId ?? NO_LABEL] : [])))}>{t("teams.save")}</button>
      {onImage && <div className="bc-team-danger">
        <label className="bc-chat-action bc-post-attach">{t(team.imageKey ? "teams.changeImage" : "teams.addImage")}
          <input type="file" accept="image/png,image/jpeg,image/gif,image/webp" className="bc-teams-sr" disabled={busy}
            onChange={(event) => { const file = event.target.files?.[0]; event.target.value = ""; if (file) void run(() => onImage(file)); }} /></label>
        {team.imageKey && <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(() => onImage(null))}>{t("teams.removeImage")}</button>}
      </div>}
      {onAvatar && <div className="bc-team-avatar-choices" role="group" aria-label={t("teams.avatars")}>
        {TEAM_AVATARS.map((_, index) => <button key={index} type="button" disabled={busy} aria-pressed={avatarOf(team.imageKey) === index + 1}
          aria-label={t("teams.avatar", { number: index + 1 })} onClick={() => void run(() => onAvatar(index + 1))}><BuiltInAvatar number={index + 1} /></button>)}
      </div>}
      <h3>{t("teams.permissions")}</h3>
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.membersCanCreateUpdateChannels} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, membersCanCreateUpdateChannels: event.target.checked }))} />{t("teams.membersCanCreate")}</label>
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.membersCanDeleteRestoreChannels} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, membersCanDeleteRestoreChannels: event.target.checked }))} />{t("teams.membersCanDelete")}</label>
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.membersCanCreatePrivateChannels} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, membersCanCreatePrivateChannels: event.target.checked }))} />{t("teams.membersCanCreatePrivate")}</label>
      {team.tagsEnabled !== false && <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.membersCanManageTags} disabled={busy || team.tagsLocked}
        title={team.tagsLocked ? t("teams.tagsLocked") : undefined}
        onChange={(event) => void run(() => onSettings({ ...team.settings, membersCanManageTags: event.target.checked }))} />{t("teams.membersCanManageTags")}</label>}
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.membersCanManageTabs ?? true} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, membersCanManageTabs: event.target.checked }))} />{t("teams.membersCanManageTabs")}</label>
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.membersCanAddRemoveApps ?? true} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, membersCanAddRemoveApps: event.target.checked }))} />{t("teams.membersCanAddRemoveApps")}</label>
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.membersCanEditMessages ?? true} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, membersCanEditMessages: event.target.checked }))} />{t("teams.membersCanEditMessages")}</label>
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.membersCanDeleteMessages ?? true} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, membersCanDeleteMessages: event.target.checked }))} />{t("teams.membersCanDeleteMessages")}</label>
      <h3>{t("teams.guestPermissions")}</h3>
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.guestsCanCreateUpdateChannels ?? false} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, guestsCanCreateUpdateChannels: event.target.checked }))} />{t("teams.guestsCanCreate")}</label>
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.guestsCanDeleteChannels ?? false} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, guestsCanDeleteChannels: event.target.checked }))} />{t("teams.guestsCanDelete")}</label>
      {team.tagsEnabled !== false && <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.guestsCanManageTags ?? false} disabled={busy || team.tagsLocked}
        title={team.tagsLocked ? t("teams.tagsLocked") : undefined}
        onChange={(event) => void run(() => onSettings({ ...team.settings, guestsCanManageTags: event.target.checked }))} />{t("teams.guestsCanManageTags")}</label>}
      <h3>{t("teams.mentionsSettings")}</h3>
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.membersCanMentionTeam ?? false} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, membersCanMentionTeam: event.target.checked }))} />{t("teams.membersCanMentionTeam")}</label>
      <label className="bc-team-toggle"><input type="checkbox" checked={team.settings.membersCanMentionChannel ?? false} disabled={busy}
        onChange={(event) => void run(() => onSettings({ ...team.settings, membersCanMentionChannel: event.target.checked }))} />{t("teams.membersCanMentionChannel")}</label>
    </>}
    <div className="bc-team-code">
      <button type="button" className="bc-chat-action" onClick={() => void navigator.clipboard?.writeText(`${window.location.origin}/teams?team=${team.id}`)
        .then(() => setLinkCopied(true))}>{t("teams.copyLink")}</button>
      {linkCopied && <span role="status">{t("teams.linkCopied")}</span>}
    </div>
    {editable && !managed && onCode && <>
      <h3>{t("teams.code")}</h3>
      <p className="bc-teams-status">{t("teams.codeHint")}</p>
      {team.joinCode ? <div className="bc-team-code">
        <code aria-label={t("teams.code")}>{team.joinCode}</code>
        <button type="button" className="bc-chat-action" onClick={() => void navigator.clipboard?.writeText(team.joinCode!)}>{t("teams.copyCode")}</button>
        <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(() => onCode(true))}>{t("teams.resetCode")}</button>
        <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(() => onCode(false))}>{t("teams.removeCode")}</button>
      </div> : <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(() => onCode(true))}>{t("teams.generateCode")}</button>}
    </>}
    <h3>{t("teams.members", { count: members.length })}</h3>
    <ul className="bc-people-members">{members.map((member) => <li key={member.userId} className="bc-team-member">
      <span><PersonFace userId={member.userId} name={member.displayName} /><strong>{member.displayName}</strong> <small>{t(member.role === TeamRole.Owner ? "teams.roleOwner" : member.role === TeamRole.Guest ? "teams.roleGuest" : "teams.roleMember")}</small></span>
      {ownsPeople && member.userId !== currentUserId && member.role !== TeamRole.Guest && <>
        <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(() => onRole(member.userId, member.role === TeamRole.Owner ? TeamRole.Member : TeamRole.Owner))}>
          {t(member.role === TeamRole.Owner ? "teams.makeMember" : "teams.makeOwner")}</button>
        <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.removeMember", { name: member.displayName })} onClick={() => void run(() => onRemove(member.userId))}>{t("teams.remove")}</button>
      </>}
    </li>)}</ul>
    {requests.length > 0 && <>
      <h3>{t(owner ? "teams.pendingRequests" : "teams.yourRequests")}</h3>
      <ul className="bc-people-members">{requests.map((item) => <li key={item.userId} className="bc-team-member">
        <span><strong>{item.displayName}</strong> <small>{t("teams.requestedBy", { name: item.requestedByName })}</small></span>
        {owner && onAnswer && <>
          <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.acceptRequest", { name: item.displayName })} onClick={() => void run(() => onAnswer(item.userId, true))}>{t("teams.accept")}</button>
          <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.denyRequest", { name: item.displayName })} onClick={() => void run(() => onAnswer(item.userId, false))}>{t("teams.deny")}</button>
        </>}
      </li>)}</ul>
    </>}
    {!owner && !managed && team.myRole === TeamRole.Member && onRequest && <>
      <h3>{t("teams.askToAdd")}</h3>
      <PeoplePicker search={search} chosen={people} onChange={setPeople} exclude={[...members.map((member) => member.userId), ...requests.map((item) => item.userId)]} />
      <button type="button" className="bc-people-primary" disabled={busy || people.length === 0} onClick={() => void run(async () => { await onRequest(people.map((person) => person.userId)); setPeople([]); })}>{t("teams.sendRequest")}</button>
    </>}
    {ownsPeople && <>
      <PeoplePicker search={search} chosen={people} onChange={setPeople} exclude={members.map((member) => member.userId)} />
      <button type="button" className="bc-people-primary" disabled={busy || people.length === 0} onClick={() => void run(async () => { await onAdd(people.map((person) => person.userId)); setPeople([]); })}>{t("teams.addMembers")}</button>
      {onInviteGuest && team.visibility !== TeamVisibility.OrgWide && !team.archived && <GuestInvite busy={busy} run={run} onInvite={onInviteGuest} />}
    </>}
    {tagsSection}
    {appsSection}
    {owner && channelInvites.length > 0 && <>
      <h3>{t("teams.channelInvites")}</h3>
      <ul className="bc-people-members">{channelInvites.map((invite) => <li key={invite.channelId} className="bc-team-member">
        <span><strong>{invite.channelName}</strong> <small>{t("teams.channelInviteFrom", { team: invite.teamName, name: invite.invitedByName ?? "", date: day(invite.expiresAt) })}</small></span>
        {onAnswerInvite && !team.archived && <>
          <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.acceptInvite", { name: invite.channelName })}
            onClick={() => void run(() => onAnswerInvite(invite.channelId, true))}>{t("teams.acceptInviteShort")}</button>
          <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.declineInvite", { name: invite.channelName })}
            onClick={() => void run(() => onAnswerInvite(invite.channelId, false))}>{t("teams.declineInviteShort")}</button>
        </>}
      </li>)}</ul>
    </>}
    {owner && privateChannels.length > 0 && <>
      <h3>{t("teams.privateChannels")}</h3>
      <ul className="bc-people-members">{privateChannels.map((channel) => <li key={channel.id} className="bc-team-member">
        <span><strong>{channel.name}</strong> <small>{t("teams.memberCount", { count: channel.memberCount })}</small></span>
        {onDeletePrivate && !team.archived && <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.deleteChannel", { name: channel.name })}
          onClick={() => { if (window.confirm(t("teams.deleteConfirm", { name: channel.name }))) void run(() => onDeletePrivate(channel.id)); }}>{t("posts.delete")}</button>}
      </li>)}</ul>
    </>}
    {owner && !team.archived && team.channels.some((channel) => channel.archived) && <>
      <h3>{t("teams.archivedChannels")}</h3>
      <ul className="bc-people-members">{team.channels.filter((channel) => channel.archived).map((channel) => <li key={channel.id} className="bc-team-member">
        <span><strong>{channel.name}</strong> <small>{t("teams.archivedChannel")}</small></span>
        {onUnarchive && <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.unarchiveChannel", { name: channel.name })}
          onClick={() => void run(() => onUnarchive(channel.id))}>{t("teams.restore")}</button>}
      </li>)}</ul>
    </>}
    {canRestore && deleted.length > 0 && <>
      <h3>{t("teams.deletedChannels")}</h3>
      <ul className="bc-people-members">{deleted.map((channel) => <li key={channel.id} className="bc-team-member">
        <span><strong>{channel.name}</strong> <small>{t("teams.restoreUntil", { date: day(channel.restoreUntil) })}</small></span>
        <button type="button" className="bc-chat-action" disabled={busy} aria-label={t("teams.restoreChannel", { name: channel.name })} onClick={() => void run(() => onRestore(channel.id))}>{t("teams.restore")}</button>
      </li>)}</ul>
    </>}
    {owner && team.expiresAt && <section aria-label={t("teams.expiration")}>
      <h3>{t("teams.expiration")}</h3>
      <p>{t("teams.expiresOn", { date: day(team.expiresAt) })}</p>
      {onRenew && <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(onRenew)}>{t("teams.renewNow")}</button>}
    </section>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
    <div className="bc-team-danger">
      {owner && onArchive && <button type="button" className="bc-chat-action" disabled={busy} onClick={() => void run(() => onArchive(!team.archived))}>
        {t(team.archived ? "teams.unarchive" : "teams.archive")}</button>}
      {ownsPeople && onDelete && <button type="button" className="bc-chat-action bc-team-leave" disabled={busy}
        onClick={() => { if (window.confirm(t("teams.deleteTeamConfirm", { name: team.name }))) void run(onDelete); }}>{t("teams.deleteTeam")}</button>}
      {!managed && team.visibility !== TeamVisibility.OrgWide && <button type="button" className="bc-chat-action bc-team-leave" disabled={busy} onClick={() => void run(onLeave)}>{t("teams.leave")}</button>}
    </div>
  </Panel>;
}

/** An owner adds someone outside the organisation by e-mail; they join as a guest (T-240). */
function GuestInvite({ busy, run, onInvite }: { busy: boolean; run: (action: () => Promise<void>) => Promise<void>; onInvite: (email: string, displayName: string | null) => Promise<void> }) {
  const { t } = useTranslation();
  const [email, setEmail] = useState("");
  const [name, setName] = useState("");
  return <form className="bc-team-guest" onSubmit={(event) => {
    event.preventDefault();
    void run(async () => { await onInvite(email.trim(), name.trim() || null); setEmail(""); setName(""); });
  }}>
    <h3>{t("teams.addGuest")}</h3>
    <label>{t("teams.guestEmail")}<input type="email" required maxLength={254} value={email} onChange={(event) => setEmail(event.target.value)} /></label>
    <label>{t("teams.guestName")}<input maxLength={200} value={name} onChange={(event) => setName(event.target.value)} /></label>
    <p className="bc-hint">{t("teams.guestHint")}</p>
    <button type="submit" className="bc-people-primary" disabled={busy || email.trim().length === 0}>{t("teams.addGuestButton")}</button>
  </form>;
}
