import { dateFormat } from "../../format";
import { useSession } from "../../store/session";
import { PersonCardProvider, PersonName } from "../../presence/PersonCard";
import { PersonFace } from "../../presence/PersonPhoto";
import { usePersonActions } from "../../presence/usePersonActions";
import { CloseOutlined, StarOutlined, DeleteOutlined, EyeInvisibleOutlined, EyeOutlined, PhoneOutlined, PlayCircleOutlined, UsergroupAddOutlined, VideoCameraOutlined } from "@ant-design/icons";
import { voicemailApi } from "../../api/voicemail";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { callsApi, CallResponse, type CallHistoryEntry, type ContactGroup } from "../../api/calls";
import { EmptyModule } from "../../layout/EmptyModule";
import { Dropdown, Modal } from "antd";
import { api } from "../../api/client";
import type { UserSettings } from "../../api/types";
import { CallHandlingCard } from "../settings/CallHandlingCard";
import { CallSettingsQuick } from "./CallSettingsQuick";
import { useCalls } from "../../media/CallProvider";
import { callDuration } from "../../media/duration";
import { onEvent } from "../../realtime/gateway";
import { usePeopleSearch } from "./peopleSearch";
import "./CallsPage.css";

const historyKey = ["calls", "history"] as const;
const speedDialKey = ["calls", "speedDial"] as const;

const contactGroupsKey = ["calls", "contactGroups"] as const;
const MAX_GROUPS = 64;
const MAX_GROUP_PEOPLE = 100;

/**
 * Contact groups (T-489). Microsoft Support "Create, edit, or delete a contact group in Teams" (read 2026-12-14): "Create a new contact
 * group", "Add a contact to this group", rename and delete it, up to 64 groups; they follow me to every device (kept on the server).
 */
function ContactGroups() {
  const { t } = useTranslation();
  const calls = useCalls();
  const queryClient = useQueryClient();
  const list = useQuery({ queryKey: contactGroupsKey, queryFn: callsApi.contactGroups });
  const save = useMutation({
    mutationFn: (groups: { name: string; userIds: string[] }[]) => callsApi.setContactGroups(groups),
    onSuccess: (saved) => queryClient.setQueryData(contactGroupsKey, saved),
  });
  const groups = list.data ?? [];
  const plain = groups.map((group) => ({ name: group.name, userIds: group.people.map((p) => p.userId) }));
  const change = (index: number, update: (group: { name: string; userIds: string[] }) => { name: string; userIds: string[] } | null) =>
    save.mutate(plain.flatMap((group, i) => i === index ? [update(group)].filter((g): g is { name: string; userIds: string[] } => g !== null) : [group]));
  const [name, setName] = useState("");
  const taken = (candidate: string, except = -1) => groups.some((group, i) => i !== except && group.name.toLowerCase() === candidate.trim().toLowerCase());
  const call = (userId: string, video: boolean) => void callsApi.direct(userId).then((chat) => calls.start(chat.id, video)).catch(() => undefined);
  return (
    <section className="bc-calls-speed" aria-labelledby="bc-calls-groups-title">
      <h2 id="bc-calls-groups-title">{t("calls.contactGroups")}</h2>
      {groups.length === 0 && list.isSuccess && <p className="bc-calls-hint">{t("calls.contactGroupsEmpty")}</p>}
      {groups.map((group, index) => <ContactGroupItem key={group.name} group={group} canCall onCall={call}
        nameTaken={(candidate) => taken(candidate, index)}
        onRename={(renamed) => change(index, (g) => ({ ...g, name: renamed }))}
        onDelete={() => change(index, () => null)}
        onAdd={(userId) => change(index, (g) => ({ ...g, userIds: [...g.userIds, userId] }))}
        onRemove={(userId) => change(index, (g) => ({ ...g, userIds: g.userIds.filter((id) => id !== userId) }))} />)}
      {groups.length < MAX_GROUPS && list.isSuccess && <form className="bc-calls-add" onSubmit={(event) => {
        event.preventDefault();
        if (!name.trim() || taken(name)) return;
        save.mutate([...plain, { name: name.trim(), userIds: [] }]);
        setName("");
      }}>
        <input aria-label={t("calls.contactGroupNew")} placeholder={t("calls.contactGroupNew")} maxLength={64} value={name} onChange={(event) => setName(event.target.value)} />
        <button type="submit" disabled={!name.trim() || taken(name)}>{t("calls.contactGroupCreate")}</button>
        {name.trim() && taken(name) && <span role="alert">{t("calls.contactGroupTaken")}</span>}
      </form>}
    </section>
  );
}

function ContactGroupItem({ group, canCall, onCall, nameTaken, onRename, onDelete, onAdd, onRemove }: {
  group: ContactGroup; canCall: boolean; onCall: (userId: string, video: boolean) => void; nameTaken: (name: string) => boolean;
  onRename: (name: string) => void; onDelete: () => void; onAdd: (userId: string) => void; onRemove: (userId: string) => void;
}) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const [renaming, setRenaming] = useState<string | null>(null);
  const found = usePeopleSearch(query).filter((p) => !group.people.some((member) => member.userId === p.userId));
  return <details className="bc-calls-group" open>
    <summary>{group.name} <span className="bc-calls-hint">({group.people.length})</span></summary>
    <div className="bc-calls-group-tools">
      {renaming === null
        ? <button type="button" onClick={() => setRenaming(group.name)}>{t("calls.contactGroupRename")}</button>
        : <form onSubmit={(event) => { event.preventDefault(); if (renaming.trim() && !nameTaken(renaming)) { onRename(renaming.trim()); setRenaming(null); } }}>
          <input aria-label={t("calls.contactGroupName")} maxLength={64} value={renaming} onChange={(event) => setRenaming(event.target.value)} autoFocus />
          <button type="submit" disabled={!renaming.trim() || nameTaken(renaming)}>{t("calls.contactGroupSave")}</button>
        </form>}
      <button type="button" onClick={() => { if (window.confirm(t("calls.contactGroupDeleteConfirm", { name: group.name }))) onDelete(); }}>
        {t("calls.contactGroupDelete")}</button>
    </div>
    <ul className="bc-calls-list">
      {group.people.map((p) => <li key={p.userId}>
        <div className="bc-calls-who"><PersonFace userId={p.userId} name={p.displayName} /><PersonName userId={p.userId} name={p.displayName} /></div>
        <div className="bc-calls-actions">
          {canCall && <>
            <button type="button" aria-label={t("calls.callBackAudio", { name: p.displayName })} onClick={() => onCall(p.userId, false)}><PhoneOutlined aria-hidden="true" /></button>
            <button type="button" aria-label={t("calls.callBackVideo", { name: p.displayName })} onClick={() => onCall(p.userId, true)}><VideoCameraOutlined aria-hidden="true" /></button>
          </>}
          <button type="button" aria-label={t("calls.contactGroupRemove", { name: p.displayName, group: group.name })} onClick={() => onRemove(p.userId)}>
            <CloseOutlined aria-hidden="true" /></button>
        </div>
      </li>)}
    </ul>
    {group.people.length < MAX_GROUP_PEOPLE && <div className="bc-calls-add">
      <input aria-label={t("calls.contactGroupAdd", { group: group.name })} placeholder={t("calls.contactGroupAdd", { group: group.name })} value={query}
        onChange={(event) => setQuery(event.target.value)} />
      {found.length > 0 && <ul>{found.map((p) => <li key={p.userId}><button type="button" onClick={() => { onAdd(p.userId); setQuery(""); }}><PersonFace userId={p.userId} name={p.displayName} />{p.displayName}</button></li>)}</ul>}
    </div>}
  </details>;
}

/** Everyone on a chat call, me included (CallRules.MaxChatCallPeople). */
const MAX_CALL_PEOPLE = 20;

/**
 * Make a call by name (T-782; Microsoft Support "Get to know the calling experience in Microsoft Teams", read 2026-12-20: "go to Calls and
 * enter their name in the "Type a name" field"; "To make group calls, enter multiple names ... and select Call"): one person is called in
 * our one-on-one chat; several in a new group chat named after them (at most 20 on the call).
 */
function MakeCall() {
  const { t } = useTranslation();
  const calls = useCalls();
  const [query, setQuery] = useState("");
  const [chosen, setChosen] = useState<{ userId: string; displayName: string }[]>([]);
  const [failed, setFailed] = useState(false);
  const found = usePeopleSearch(query).filter((p) => !chosen.some((c) => c.userId === p.userId));
  const call = (video: boolean) => {
    setFailed(false);
    const chat = chosen.length === 1 ? callsApi.direct(chosen[0]!.userId)
      : api.groupConversation(chosen.map((p) => p.displayName).join(", ").slice(0, 200), chosen.map((p) => p.userId));
    void chat.then((c) => { setChosen([]); return calls.start(c.id, video); }).catch(() => setFailed(true));
  };
  return (
    <section className="bc-calls-make" aria-labelledby="bc-calls-make-title">
      <h2 id="bc-calls-make-title">{t("calls.makeCall")}</h2>
      {chosen.length > 0 && <ul className="bc-calls-chosen" aria-label={t("calls.toCall")}>
        {chosen.map((p) => <li key={p.userId}>{p.displayName}
          <button type="button" aria-label={t("calls.unchoose", { name: p.displayName })} onClick={() => setChosen((c) => c.filter((o) => o.userId !== p.userId))}>
            <CloseOutlined aria-hidden="true" /></button></li>)}
      </ul>}
      {chosen.length < MAX_CALL_PEOPLE - 1 && <div className="bc-calls-add">
        <input aria-label={t("calls.typeName")} placeholder={t("calls.typeName")} value={query} onChange={(event) => setQuery(event.target.value)} />
        {found.length > 0 && <ul>{found.map((p) => <li key={p.userId}>
          <button type="button" onClick={() => { setChosen((c) => [...c, { userId: p.userId, displayName: p.displayName }]); setQuery(""); }}><PersonFace userId={p.userId} name={p.displayName} />{p.displayName}</button>
        </li>)}</ul>}
      </div>}
      <div className="bc-calls-actions">
        <button type="button" disabled={chosen.length === 0} onClick={() => call(false)}><PhoneOutlined aria-hidden="true" /> {t("calls.audioCall")}</button>
        <button type="button" disabled={chosen.length === 0} onClick={() => call(true)}><VideoCameraOutlined aria-hidden="true" /> {t("calls.videoCall")}</button>
      </div>
      {failed && <p role="alert">{t("calls.makeCallFailed")}</p>}
    </section>
  );
}

/** Speed dial (T-138): my people to call in one click; add from the organisation, remove, call by voice or video. */
function SpeedDial() {
  const { t } = useTranslation();
  const calls = useCalls();
  const queryClient = useQueryClient();
  const list = useQuery({ queryKey: speedDialKey, queryFn: callsApi.speedDial });
  const save = useMutation({
    mutationFn: (ids: string[]) => callsApi.setSpeedDial(ids),
    onSuccess: (saved) => queryClient.setQueryData(speedDialKey, saved),
  });
  const [query, setQuery] = useState("");
  const found = usePeopleSearch(query);
  const people = list.data ?? [];
  const ids = people.map((p) => p.userId);
  const call = (userId: string, video: boolean) => void callsApi.direct(userId).then((chat) => calls.start(chat.id, video)).catch(() => undefined);
  return (
    <section className="bc-calls-speed" aria-labelledby="bc-calls-speed-title">
      <h2 id="bc-calls-speed-title">{t("calls.speedDial")}</h2>
      {people.length === 0 && list.isSuccess && <p className="bc-calls-hint">{t("calls.speedDialEmpty")}</p>}
      <ul className="bc-calls-list">
        {people.map((p) => (
          <li key={p.userId}>
            <div className="bc-calls-who"><PersonFace userId={p.userId} name={p.displayName} /><PersonName userId={p.userId} name={p.displayName} /></div>
            <div className="bc-calls-actions">
              {<>
                <button type="button" aria-label={t("calls.callBackAudio", { name: p.displayName })} onClick={() => call(p.userId, false)}><PhoneOutlined aria-hidden="true" /></button>
                <button type="button" aria-label={t("calls.callBackVideo", { name: p.displayName })} onClick={() => call(p.userId, true)}><VideoCameraOutlined aria-hidden="true" /></button>
              </>}
              <button type="button" aria-label={t("calls.speedDialRemove", { name: p.displayName })}
                onClick={() => save.mutate(ids.filter((id) => id !== p.userId))}><CloseOutlined aria-hidden="true" /></button>
            </div>
          </li>
        ))}
      </ul>
      {people.length < 20 && <div className="bc-calls-add">
        <input aria-label={t("calls.speedDialAdd")} placeholder={t("calls.speedDialAdd")} value={query} onChange={(event) => setQuery(event.target.value)} />
        {found.filter((p) => !ids.includes(p.userId)).length > 0 && <ul>
          {found.filter((p) => !ids.includes(p.userId)).map((p) => (
            <li key={p.userId}><button type="button" onClick={() => { save.mutate([...ids, p.userId]); setQuery(""); }}><PersonFace userId={p.userId} name={p.displayName} />{p.displayName}</button></li>
          ))}
        </ul>}
      </div>}
    </section>
  );
}

/** "Unpark" (T-535): enter the park code and pick the call up. */
function PickUpParked() {
  const { t } = useTranslation();
  const calls = useCalls();
  const [code, setCode] = useState("");
  const [failed, setFailed] = useState(false);
  const pickUp = () => {
    setFailed(false);
    void callsApi.pickUp(code.trim()).then((call) => { setCode(""); return calls.joinCall(call); }).catch(() => setFailed(true));
  };
  return (
    <form className="bc-calls-park" onSubmit={(event) => { event.preventDefault(); pickUp(); }}>
      <label htmlFor="bc-park-code">{t("calls.parkCode")}</label>
      <input id="bc-park-code" inputMode="numeric" maxLength={6} value={code} onChange={(event) => setCode(event.target.value.replace(/\D/g, ""))} />
      <button type="submit" disabled={code.length !== 6 || calls.inCall}>{t("calls.pickUp")}</button>
      {failed && <span role="alert">{t("calls.pickUpFailed")}</span>}
    </form>
  );
}

/** People I take calls for (T-532): "Delegates can see when you're on a call and who it's with". Calls of others reach me
 * through no event of mine, so the list refreshes itself. */
function Delegators() {
  const { t } = useTranslation();
  const calls = useCalls();
  const [failed, setFailed] = useState(false);
  const [managing, setManaging] = useState<{ userId: string; displayName: string } | null>(null);
  const list = useQuery({ queryKey: ["calls", "delegators"], queryFn: () => callsApi.delegators(), refetchInterval: 15_000 });
  if (!list.data?.length) return null;
  return (
    <>
      <h2>{t("calls.delegators")}</h2>
      <ul className="bc-calls-delegators">
        {list.data.map((person) => (
          <li key={person.userId}>
            <PersonFace userId={person.userId} name={person.displayName} /><PersonName userId={person.userId} name={person.displayName} />
            <span>{person.onCallWith
              ? person.onCallWith.length ? t("calls.onCallWith", { names: person.onCallWith.map((p) => p.displayName).join(", ") }) : t("calls.onCall")
              : t("calls.notOnCall")}</span>
            {person.canManage && <button type="button" onClick={() => setManaging(person)}>{t("calls.manageFor", { name: person.displayName })}</button>}
            {/* Joining makes it a conference call (T-533); "a delegator has locked a call": no joining then. */}
            {/* Held (T-541): resuming takes the call over for them. */}
            {person.callId && person.onHold && !person.callLocked && person.canPickUpHeld !== false && !calls.inCall && <button type="button"
              onClick={() => { setFailed(false); void callsApi.delegateResume(person.callId!).then(calls.joinCall).catch(() => setFailed(true)); }}>
              {t("calls.resumeFor", { name: person.displayName })}</button>}
            {person.callId && (person.callLocked ? <span>{t("calls.callLocked")}</span>
              : !calls.inCall && <button type="button" onClick={() => { setFailed(false); void callsApi.delegateJoin(person.callId!).then(calls.joinCall).catch(() => setFailed(true)); }}>
                {t("calls.joinFor", { name: person.displayName })}</button>)}
          </li>
        ))}
      </ul>
      {failed && <p role="alert">{t("calls.joinForFailed")}</p>}
      {!calls.inCall && <CallFor delegators={list.data} />}
      {managing && <DelegatorSettings delegator={managing} onClose={() => setManaging(null)} />}
    </>
  );
}

/** A delegator's call and delegate settings, changed for them (T-540): "Delegates can manage call handling and forwarding, call group
 * and call delegation settings" once given "Change call and delegate settings". */
function DelegatorSettings({ delegator, onClose }: { delegator: { userId: string; displayName: string }; onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const key = ["calls", "delegator-settings", delegator.userId];
  const settings = useQuery({ queryKey: key, queryFn: () => api.delegatorCallSettings(delegator.userId) });
  const [failed, setFailed] = useState(false);
  const apply = (values: Partial<UserSettings>) => {
    if (!settings.data) return;
    setFailed(false);
    void api.saveDelegatorCallSettings(delegator.userId, { ...settings.data, ...values })
      .then((saved) => queryClient.setQueryData(key, saved)).catch(() => setFailed(true));
  };
  return (
    <Modal open title={t("calls.manageFor", { name: delegator.displayName })} onCancel={onClose} footer={null} destroyOnHidden>
      {settings.data ? <CallHandlingCard settings={settings.data} apply={apply} own={false} /> : <p>{t("app.loading")}</p>}
      {failed && <p role="alert">{t("calls.manageFailed")}</p>}
    </Modal>
  );
}

/** Calls a delegate holds for me (T-546): "you or your delegator can continue the call by selecting Resume". */
function HeldForMe() {
  const { t } = useTranslation();
  const calls = useCalls();
  const [failed, setFailed] = useState(false);
  const held = useQuery({ queryKey: ["calls", "held-for-me"], queryFn: callsApi.heldForMe, refetchInterval: 15_000 });
  if (!held.data?.length) return null;
  return (
    <>
      <h2>{t("calls.heldForMe")}</h2>
      <ul className="bc-calls-delegators">
        {held.data.map((item) => <li key={item.callId}>
          <span>{t("calls.heldBy", { name: item.delegateName, names: item.others.map((p) => p.displayName).join(", ") })}</span>
          {!calls.inCall && <button type="button" onClick={() => { setFailed(false); void callsApi.delegateResume(item.callId).then(calls.joinCall).catch(() => setFailed(true)); }}>
            {t("calls.resume")}</button>}
        </li>)}
      </ul>
      {failed && <p role="alert">{t("calls.joinForFailed")}</p>}
    </>
  );
}

/** Calling someone on a delegator's behalf (T-539): whose line, then the person, found by name. */
function CallFor({ delegators }: { delegators: { userId: string; displayName: string }[] }) {
  const { t } = useTranslation();
  const calls = useCalls();
  const [delegator, setDelegator] = useState(delegators[0]!.userId);
  const [query, setQuery] = useState("");
  const [failed, setFailed] = useState(false);
  const found = usePeopleSearch(query).filter((person) => person.userId !== delegator);
  const forName = delegators.find((d) => d.userId === delegator)?.displayName ?? "";
  return (
    <div className="bc-calls-for">
      {delegators.length > 1 && <label>{t("calls.callForWhose")}
        <select value={delegator} onChange={(event) => setDelegator(event.target.value)}>
          {delegators.map((d) => <option key={d.userId} value={d.userId}>{d.displayName}</option>)}
        </select></label>}
      <input aria-label={t("calls.callForSearch", { name: forName })} placeholder={t("calls.callForSearch", { name: forName })} value={query}
        onChange={(event) => setQuery(event.target.value)} />
      <ul>
        {found.map((person) => <li key={person.userId}>
          <button type="button" onClick={() => { setFailed(false); void callsApi.callOnBehalf(delegator, person.userId, false)
            .then((call) => { setQuery(""); return calls.joinCall(call); }).catch(() => setFailed(true)); }}>
            <PhoneOutlined aria-hidden="true" /> {t("calls.callFor", { name: person.displayName, delegator: forName })}</button>
        </li>)}
      </ul>
      {failed && <p role="alert">{t("calls.callForFailed")}</p>}
    </div>
  );
}

/** Calls (T-138): speed dial, then the history of calls I was in or rung for, newest first, with "call back". */
/**
 * Voicemail (T-760; Microsoft Support "Check your voicemail in Microsoft Teams", read 2026-12-20): "The voicemail table lists the caller,
 * duration, date, and time of each voicemail message"; "Listen to your voicemails by using the playback controls"; "Call someone back".
 * New ones are marked until played; each can be marked unread again or deleted.
 */
export function Voicemails({ canCall }: { canCall: boolean }) {
  const { t, i18n } = useTranslation();
  const calls = useCalls();
  const queryClient = useQueryClient();
  const list = useQuery({ queryKey: voicemailsKey, queryFn: voicemailApi.mine });
  const [playing, setPlaying] = useState<{ id: string; url: string } | null>(null);
  const { refetch } = list;
  useEffect(() => onEvent((event) => { if (event.type === "voicemail.received") void refetch(); }), [refetch]);
  useEffect(() => () => { if (playing) URL.revokeObjectURL(playing.url); }, [playing]);
  const refresh = () => void queryClient.invalidateQueries({ queryKey: voicemailsKey });
  const time = dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  const items = list.data ?? [];
  if (items.length === 0) return null;
  const unread = items.filter((v) => !v.read).length;
  const play = async (id: string, read: boolean) => {
    setPlaying({ id, url: await voicemailApi.audioUrl(id) });
    if (!read) { await voicemailApi.mark(id, true).catch(() => undefined); refresh(); }
  };
  return <section id="bc-calls-voicemail" aria-labelledby="bc-voicemail-title">
    <h2 id="bc-voicemail-title">{t("voicemail.title")}{unread > 0 && <span className="bc-voicemail-count"> {t("voicemail.unread", { count: unread })}</span>}</h2>
    <ul className="bc-calls-list bc-voicemail-list">
      {items.map((v) => <li key={v.id} className={v.read ? undefined : "bc-voicemail-new"}>
        <div className="bc-calls-who">
          <strong><PersonName userId={v.callerId} name={v.callerName} /></strong>
          <span>{callDuration(v.durationSeconds)}</span>
          <time dateTime={v.receivedAt}>{time.format(new Date(v.receivedAt))}</time>
          {playing?.id === v.id && <audio src={playing.url} controls autoPlay aria-label={t("voicemail.player", { name: v.callerName })} />}
        </div>
        <div className="bc-calls-actions">
          <button type="button" aria-label={t("voicemail.play", { name: v.callerName })} onClick={() => void play(v.id, v.read)}><PlayCircleOutlined aria-hidden="true" /></button>
          {canCall && <button type="button" aria-label={t("voicemail.callBack", { name: v.callerName })}
            onClick={() => void calls.start(v.conversationId, false)}><PhoneOutlined aria-hidden="true" /></button>}
          <button type="button" aria-label={t(v.read ? "voicemail.markUnread" : "voicemail.markRead", { name: v.callerName })}
            onClick={() => void voicemailApi.mark(v.id, !v.read).then(refresh)}>{v.read ? <EyeInvisibleOutlined aria-hidden="true" /> : <EyeOutlined aria-hidden="true" />}</button>
          <button type="button" aria-label={t("voicemail.delete", { name: v.callerName })}
            onClick={() => void voicemailApi.remove(v.id).then(() => { if (playing?.id === v.id) setPlaying(null); refresh(); })}><DeleteOutlined aria-hidden="true" /></button>
        </div>
      </li>)}
    </ul>
  </section>;
}

const voicemailsKey = ["calls", "voicemails"] as const;

export default function CallsPage() {
  const { t, i18n } = useTranslation();
  const calls = useCalls();
  // The calling policy can turn calling off (BUG-134): then nothing offers a call.
  const canCall = useSession((state) => state.me?.privateCalling) !== false;
  const history = useQuery({ queryKey: historyKey, queryFn: () => callsApi.history() });
  // The shared line's calls on their own (T-544): taken or placed for someone, or answered by a delegate for me.
  // Filters at the top of the history (T-783; Microsoft Support "Get to know the calling experience in Microsoft Teams", read 2026-12-20: "To
  // review past calls, missed calls, and your voicemail, select the appropriate filters at the top of the call history list").
  const [filter, setFilter] = useState<"all" | "missed" | "shared">("all");
  const shared = filter === "shared";
  const delegated = (entry: { onBehalfOf?: unknown; answeredBy?: unknown }) => Boolean(entry.onBehalfOf || entry.answeredBy);
  const hasShared = (history.data ?? []).some(delegated);
  const [all, setAll] = useState(false);
  const shown = (history.data ?? []).filter((entry) => filter === "all" || (shared ? delegated(entry) : entry.myResponse === CallResponse.Missed));
  // "More actions > ... add to speed dial" from the history (T-783).
  const queryClient = useQueryClient();
  const speed = useQuery({ queryKey: speedDialKey, queryFn: callsApi.speedDial, enabled: canCall });
  const speedIds = (speed.data ?? []).map((p) => p.userId);
  const addSpeed = (userId: string) => void callsApi.setSpeedDial([...speedIds, userId]).then((saved) => queryClient.setQueryData(speedDialKey, saved))
    .catch(() => undefined);
  // "Add to contacts" there: into one of my contact groups (T-934). The list is saved whole, so it starts from the newest one.
  const contacts = useQuery({ queryKey: contactGroupsKey, queryFn: callsApi.contactGroups, enabled: canCall });
  const groupsWithout = (userId: string) => (contacts.data ?? []).filter((group) => group.people.length < MAX_GROUP_PEOPLE && !group.people.some((p) => p.userId === userId));
  const addContact = (name: string, userId: string) => void callsApi.contactGroups()
    .then((now) => callsApi.setContactGroups(now.map((group) => ({ name: group.name,
      userIds: [...new Set([...group.people.map((p) => p.userId), ...(group.name === name ? [userId] : [])])] }))))
    .then((saved) => queryClient.setQueryData(contactGroupsKey, saved)).catch(() => undefined);
  const { refetch } = history;
  useEffect(() => onEvent((event) => {
    if (event.type === "call.ended" || event.type === "call.ringing" || event.type === "call.history.changed") void refetch();
  }), [refetch]);

  const time = dateFormat(i18n.language, { dateStyle: "medium", timeStyle: "short" });
  // Profile cards from people's names (T-344).
  const personActions = usePersonActions();
  return (
    <PersonCardProvider actions={personActions}>
    <section className="bc-calls" aria-labelledby="bc-calls-title">
      <h1 id="bc-calls-title">{t("nav.calls")}</h1>
      {/* Calling and the calls that were, then the rest beside them, or below on a narrow window (T-952). */}
      <div className="bc-calls-columns"><div>
      {canCall && <MakeCall />}
      <HeldForMe />
      <h2>{t("calls.history")}</h2>
      <div className="bc-calls-filter" role="group" aria-label={t("calls.historyFilter")}>
        <button type="button" aria-pressed={filter === "all"} onClick={() => setFilter("all")}>{t("calls.historyAll")}</button>
        <button type="button" aria-pressed={filter === "missed"} onClick={() => setFilter("missed")}>{t("calls.historyMissed")}</button>
        {(hasShared || shared) && <button type="button" aria-pressed={shared} onClick={() => setFilter("shared")}>{t("calls.historyShared")}</button>}
        <a href="#bc-calls-voicemail">{t("calls.historyVoicemail")}</a>
      </div>
      {history.isSuccess && history.data.length === 0 && <EmptyModule module="calls" />}
      <ul className="bc-calls-list">
        {shown.slice(0, all ? undefined : HISTORY_FIRST).map((entry) => (
          <li key={entry.callId} className={entry.myResponse === CallResponse.Missed ? "bc-calls-missed" : undefined}>
            <div className="bc-calls-who">
              {entry.others.length === 0 ? <strong>{t("calls.nobody")}</strong>
                : <span className="bc-calls-names">{entry.others.map((p, index) => <span key={p.userId}><PersonFace userId={p.userId} name={p.displayName} /><PersonName userId={p.userId} name={p.displayName} />{index < entry.others.length - 1 && ","}&nbsp;</span>)}</span>}
              <span>{t(describe(entry), { duration: entry.durationSeconds !== null ? callDuration(entry.durationSeconds) : "" })}</span>
              {entry.onBehalfOf && <span className="bc-calls-behalf">{t("calls.forWhom", { name: entry.onBehalfOf.displayName })}</span>}
              {entry.answeredBy && <span className="bc-calls-behalf">{t("calls.answeredBy", { name: entry.answeredBy.displayName })}</span>}
              <time dateTime={entry.startedAt}>{time.format(new Date(entry.startedAt))}</time>
            </div>
            {/* A call taken for someone else (T-531) was in their chat, not mine: nothing to call back from here. */}
            {canCall && !entry.onBehalfOf && <div className="bc-calls-actions">
              <button type="button" aria-label={t("calls.callBackAudio", { name: entry.others.map((p) => p.displayName).join(", ") })}
                onClick={() => void calls.start(entry.conversationId, false)}><PhoneOutlined aria-hidden="true" /></button>
              <button type="button" aria-label={t("calls.callBackVideo", { name: entry.others.map((p) => p.displayName).join(", ") })}
                onClick={() => void calls.start(entry.conversationId, true)}><VideoCameraOutlined aria-hidden="true" /></button>
              {entry.others.length === 1 && speed.isSuccess && !speedIds.includes(entry.others[0]!.userId) && speedIds.length < 20 &&
                <button type="button" aria-label={t("calls.addToSpeedDial", { name: entry.others[0]!.displayName })}
                  onClick={() => addSpeed(entry.others[0]!.userId)}><StarOutlined aria-hidden="true" /></button>}
              {entry.others.length === 1 && groupsWithout(entry.others[0]!.userId).length > 0 &&
                <Dropdown trigger={["click"]} menu={{ items: groupsWithout(entry.others[0]!.userId).map((group) => ({ key: group.name, label: group.name })),
                  onClick: ({ key }) => addContact(key, entry.others[0]!.userId) }}>
                  <button type="button" aria-haspopup="menu" aria-label={t("calls.addToContacts", { name: entry.others[0]!.displayName })}
                    title={t("calls.addToContacts", { name: entry.others[0]!.displayName })}><UsergroupAddOutlined aria-hidden="true" /></button>
                </Dropdown>}
            </div>}
            {/* "More actions > Remove from view" (T-788). */}
            <div className="bc-calls-actions">
              <button type="button" aria-label={t("calls.removeFromView")} onClick={() => void callsApi.removeFromHistory(entry.callId).then(() => refetch(), () => undefined)}>
                <DeleteOutlined aria-hidden="true" /></button>
            </div>
          </li>
        ))}
      </ul>
      {!all && shown.length > HISTORY_FIRST && <button type="button" className="bc-calls-more" onClick={() => setAll(true)}>{t("calls.historyMore", { count: shown.length - HISTORY_FIRST })}</button>}
      </div><div>
      {canCall && <SpeedDial />}
      {canCall && <PickUpParked />}
      <Voicemails canCall={canCall} />
      <ContactGroups />
      <Delegators />
      {canCall && <CallSettingsQuick />}
      </div></div>
    </section>
    </PersonCardProvider>
  );
}

/** Calls shown before "Show more". */
const HISTORY_FIRST = 15;

/** Which line describes the call for me: missed, declined, outgoing/incoming with or without a length. */
export function describe(entry: CallHistoryEntry): string {
  if (entry.myResponse === CallResponse.Missed) return "calls.missed";
  if (entry.myResponse === CallResponse.Declined) return "calls.declined";
  if (entry.durationSeconds === null) return entry.outgoing ? "calls.outgoingUnanswered" : "calls.incomingUnanswered";
  return entry.outgoing ? "calls.outgoing" : "calls.incoming";
}
