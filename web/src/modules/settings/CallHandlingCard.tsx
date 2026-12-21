import { useQueries, useQuery } from "@tanstack/react-query";
import { Card, Form, Select, Switch } from "antd";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../../api/client";
import type { UserSettings } from "../../api/types";
import { usePeopleSearch } from "../calls/peopleSearch";
import { useSession } from "../../store/session";
import "./SignLanguageCard.css";

/** As many people as a call group holds (UserSettingsDto.MaxCallGroup): "A call group can contain up to 25 people." */
export const MAX_CALL_GROUP = 25;
/** UserSettingsDto.MaxInOrderCallGroup. */
export const MAX_IN_ORDER = 5;

/**
 * Call handling (T-528). Microsoft Support "Call forwarding, call groups, and simultaneous ring in Microsoft Teams" (read 2026-12-14):
 * one-on-one calls to me ring only me, are forwarded to a contact or my call group, or also ring them ("simultaneous ring"); "Call
 * group members can receive calls on your behalf"; "call group notifications are off by default" for the members.
 */
export function CallHandlingCard({ settings, apply, own = true }: { settings: UserSettings; apply: (values: Partial<UserSettings>) => void;
  /** False: someone else's, changed by a delegate they let manage them (T-540) — only their call and delegate settings show. */
  own?: boolean }) {
  const { t } = useTranslation();
  const handling = settings.callHandling ?? "ring";
  const target = settings.callTarget ?? "person";
  const group = settings.callGroup ?? [];
  const order = settings.callGroupOrder ?? "everyone";
  const unanswered = settings.unansweredTarget ?? "voicemail";
  const contact = settings.callTargetUserId ?? null;
  const delegates = settings.delegates ?? [];
  const managers = settings.delegatesWhoManage ?? [];
  const noPickUp = settings.delegatesWithoutHeldPickUp ?? [];
  const delegators = useQuery({ queryKey: ["me", "delegators"], queryFn: api.delegators, enabled: own });
  const memberships = useQuery({ queryKey: ["me", "callGroupMemberships"], queryFn: api.callGroupMemberships,
    enabled: own && settings.callGroupCalls === true });
  const notifications = settings.callGroupNotifications ?? {};
  // What my calling policy lets me set up (T-636); someone else's settings are checked by the server when calls come.
  const me = useSession((s) => s.me);
  const allows = { person: !own || me?.callForwarding !== false, callGroup: !own || me?.callGroups !== false, delegates: !own || me?.delegation !== false };
  const targets: { value: "person" | "callGroup" | "delegates" | "voicemail"; label: string }[] =
    ([["person", "settings.aContact"], ["callGroup", "settings.myCallGroup"], ["delegates", "settings.myDelegates"]] as const)
      .filter(([value]) => allows[value]).map(([value, label]) => ({ value, label: t(label) }));
  // "Forward to voicemail: All calls are being forwarded to voicemail." (T-763): forwarding only, unless my policy turns voicemail off.
  const toVoicemail = own && me?.voicemailAllowed !== false;
  const forwardTargets = toVoicemail ? [...targets, { value: "voicemail" as const, label: t("settings.toVoicemail") }] : targets;
  const shown = handling === "forward" ? forwardTargets : targets;
  return <Card title={<h2 className="bc-card-title">{t("settings.callHandling")}</h2>}>
    <Form.Item label={t("settings.whenCalled")} htmlFor="bc-call-handling">
      <Select id="bc-call-handling" value={handling} onChange={(value: "ring" | "forward" | "alsoRing") => apply({ callHandling: value })}
        options={[{ value: "ring", label: t("settings.ringMe") }, ...(forwardTargets.length > 0 ? [{ value: "forward", label: t("settings.forwardTo") }] : []),
          ...(targets.length > 0 ? [{ value: "alsoRing", label: t("settings.alsoRing") }] : [])]} />
    </Form.Item>
    {handling !== "ring" && shown.length > 0 && <Form.Item label={t("settings.ringWhom")} htmlFor="bc-call-target">
      <Select id="bc-call-target" value={handling === "alsoRing" && target === "voicemail" ? undefined : target}
        onChange={(value: "person" | "callGroup" | "delegates" | "voicemail") => apply({ callTarget: value })} options={shown} />
    </Form.Item>}
    {/* "Select the number of seconds you'd like to delay the call … up to 20 seconds"; "defaults to No delay" (T-764). */}
    {handling === "alsoRing" && <Form.Item label={t("settings.alsoRingDelay")} htmlFor="bc-also-ring-delay">
      <Select id="bc-also-ring-delay" value={settings.alsoRingDelaySeconds ?? 0} onChange={(value: number) => apply({ alsoRingDelaySeconds: value })}
        options={[0, 5, 10, 15, 20].map((s) => ({ value: s, label: s === 0 ? t("settings.noDelay") : t("settings.ringSecondsValue", { seconds: s }) }))} />
    </Form.Item>}
    {/* "If unanswered" (T-766): Set-CsUserCallingSettings' UnansweredTargetType "Voicemail, SingleTarget, MyDelegates, and Group". */}
    {handling !== "forward" && targets.length > 0 && <Form.Item label={t("settings.ifUnanswered")} htmlFor="bc-unanswered">
      <Select id="bc-unanswered" value={unanswered} onChange={(value: "voicemail" | "person" | "callGroup" | "delegates") => apply({ unansweredTarget: value })}
        options={[{ value: "voicemail", label: t("settings.unansweredUsual") }, ...targets.filter((o) => o.value !== "voicemail")]} />
    </Form.Item>}
    {handling !== "forward" && unanswered === "person" && allows.person && <People legend={t("settings.unansweredContact")}
      chosen={settings.unansweredTargetUserId ? [settings.unansweredTargetUserId] : []} max={1}
      onChange={(ids) => apply({ unansweredTargetUserId: ids[0] ?? null })} />}
    {handling !== "ring" && target === "person" && allows.person && <People legend={t("settings.contact")} chosen={contact ? [contact] : []} max={1}
      onChange={(ids) => apply({ callTargetUserId: ids[0] ?? null })} />}
    {/* Ring order (T-765): "Everyone at once" or "In the order below", the members moved into the order wanted. */}
    {allows.callGroup && group.length > 1 && <Form.Item label={t("settings.ringOrder")} htmlFor="bc-ring-order">
      <Select id="bc-ring-order" value={order} onChange={(value: "everyone" | "inOrder") => apply({ callGroupOrder: value })}
        options={[{ value: "everyone", label: t("settings.everyoneAtOnce") },
          // "You can only use InOrder, if the call group has 5 or less members." (T-767)
          { value: "inOrder", label: t("settings.inOrderBelow"), disabled: group.length > MAX_IN_ORDER }]} />
    </Form.Item>}
    {allows.callGroup && <People legend={t("settings.callGroup", { count: group.length, max: MAX_CALL_GROUP })} chosen={group} max={MAX_CALL_GROUP}
      onChange={(ids) => apply({ callGroup: ids })}
      extra={order === "inOrder" ? (id, name) => {
        const at = group.indexOf(id);
        const move = (by: -1 | 1) => {
          const next = [...group];
          [next[at], next[at + by]] = [next[at + by]!, next[at]!];
          apply({ callGroup: next });
        };
        return <>
          {at > 0 && <button type="button" aria-label={t("admin.policies.moveUp", { name })} onClick={() => move(-1)}>↑</button>}
          {at < group.length - 1 && <button type="button" aria-label={t("admin.policies.moveDown", { name })} onClick={() => move(1)}>↓</button>}
        </>;
      } : undefined} />}
    {/* Delegates (T-529): "people who make and receive calls on someone else's behalf"; here, who forwarding can ring. */}
    {allows.delegates && <People legend={t("settings.delegates", { count: delegates.length, max: MAX_CALL_GROUP })} chosen={delegates} max={MAX_CALL_GROUP}
      onChange={(ids) => apply({ delegates: ids, delegatesWhoManage: managers.filter((id) => ids.includes(id)),
        delegatesWithoutHeldPickUp: noPickUp.filter((id) => ids.includes(id)) })}
      // "Change call and delegate settings" (T-540), for each delegate.
      extra={(id, name) => <label className="bc-settings-permission"><input type="checkbox" checked={managers.includes(id)}
        aria-label={t("settings.delegateManages", { name })}
        onChange={(event) => apply({ delegatesWhoManage: event.target.checked ? [...managers, id] : managers.filter((other) => other !== id) })} />
        {t("settings.delegateManagesShort")}</label>}
      // "Pick up held calls" (T-545), on unless taken away.
      extraPickUp={(id, name) => <label className="bc-settings-permission"><input type="checkbox" checked={!noPickUp.includes(id)}
        aria-label={t("settings.delegatePicksUp", { name })}
        onChange={(event) => apply({ delegatesWithoutHeldPickUp: event.target.checked ? noPickUp.filter((other) => other !== id) : [...noPickUp, id] })} />
        {t("settings.delegatePicksUpShort")}</label>} />}
    {/* T-530: whose calls reach me as their delegate. */}
    {own && (delegators.data ?? []).length > 0 && <p>{t("settings.delegateFor", { names: delegators.data!.map((d) => d.displayName).join(", ") })}</p>}
    {delegates.length > 0 && <Form.Item label={t("settings.announceDelegateJoins")} htmlFor="bc-announce-delegates">
      <Switch id="bc-announce-delegates" checked={settings.announceDelegateJoins === true} onChange={(value) => apply({ announceDelegateJoins: value })} />
    </Form.Item>}
    {own && <Form.Item label={t("settings.callGroupCalls")} extra={t("settings.callGroupCallsHelp")} htmlFor="bc-call-group-calls">
      <Switch id="bc-call-group-calls" checked={settings.callGroupCalls === true} onChange={(value) => apply({ callGroupCalls: value })} />
    </Form.Item>}
    {/* T-767: each call group I am in notifies me with Ring, Banner or Mute, set on me. */}
    {own && settings.callGroupCalls === true && (memberships.data ?? []).length > 0 && <fieldset className="bc-settings-signers">
      <legend>{t("settings.inCallGroups", { count: memberships.data!.length })}</legend>
      {memberships.data!.map((owner) => <Form.Item key={owner.userId} label={owner.displayName} htmlFor={`bc-group-notify-${owner.userId}`}>
        <Select id={`bc-group-notify-${owner.userId}`} value={notifications[owner.userId] ?? "ring"}
          onChange={(value: "ring" | "banner" | "mute") => apply({ callGroupNotifications: { ...notifications, [owner.userId]: value } })}
          options={[{ value: "ring", label: t("settings.groupRing") }, { value: "banner", label: t("settings.groupBanner") },
            { value: "mute", label: t("settings.groupMute") }]} />
      </Form.Item>)}
    </fieldset>}
    <p><small>{t("settings.callHandlingHint")}</small></p>
  </Card>;
}

/** A short list of people of the organisation, found by name. */
export function People({ legend, chosen, max, onChange, extra, extraPickUp }: { legend: string; chosen: string[]; max: number; onChange: (ids: string[]) => void;
  extra?: (id: string, name: string) => React.ReactNode; extraPickUp?: (id: string, name: string) => React.ReactNode }) {
  const { t } = useTranslation();
  const [query, setQuery] = useState("");
  const found = usePeopleSearch(query).filter((p) => !chosen.includes(p.userId));
  const names = useQueries({ queries: chosen.map((id) => ({ queryKey: ["people", id], queryFn: () => api.person(id), staleTime: 300_000 })) });
  const nameOf = (index: number) => names[index]?.data?.displayName ?? t("app.loading");
  return <fieldset className="bc-settings-signers">
    <legend>{legend}</legend>
    {chosen.length > 0 && <ul>{chosen.map((id, index) => <li key={id}>{nameOf(index)}
      {extra?.(id, nameOf(index))}
      {extraPickUp?.(id, nameOf(index))}
      <button type="button" aria-label={t("settings.removeSigner", { name: nameOf(index) })}
        onClick={() => onChange(chosen.filter((other) => other !== id))}>{t("settings.remove")}</button></li>)}</ul>}
    {(chosen.length < max || max === 1) && <>
      <label>{t("settings.findPerson")}<input value={query} onChange={(event) => setQuery(event.target.value)} /></label>
      {found.length > 0 && <ul>{found.slice(0, 8).map((p) => <li key={p.userId}>
        <button type="button" onClick={() => { onChange(max === 1 ? [p.userId] : [...chosen, p.userId]); setQuery(""); }}>
          {t("settings.addSignerNamed", { name: p.displayName })}</button></li>)}</ul>}
    </>}
  </fieldset>;
}
