import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { Link } from "react-router-dom";
import { useQuery } from "@tanstack/react-query";
import { api } from "../../api/client";
import type { UserSettings } from "../../api/types";
import { canChooseSpeaker, readDevicePrefs, saveDevicePrefs } from "../../media/devicePrefs";
import { useSession } from "../../store/session";

type Forwarding = "none" | "alsoRing" | "voicemail" | "person" | "callGroup" | "delegates";

/**
 * Call settings where the calls are (T-1031; Microsoft Support "Get to know the calling experience in Microsoft Teams", read 2026-12-28):
 * "Manage your call settings directly within the Calls experience."; "To change your audio device, select the device dropdown menu";
 * "To manage call forwarding, select the forwarding dropdown menu."; "Select More Settings to access additional calling options."
 * Forwarding offers what is set up already; whom to forward to, the group and the delegates are chosen in Settings.
 */
export function CallSettingsQuick() {
  const { t } = useTranslation();
  const me = useSession((s) => s.me);
  const settings = useSession((s) => s.settings);
  const setSettings = useSession((s) => s.setSettings);
  const [prefs, setPrefs] = useState(readDevicePrefs);
  const [devices, setDevices] = useState<MediaDeviceInfo[]>([]);
  const [saving, setSaving] = useState(false);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    const media = navigator.mediaDevices;
    if (!media?.enumerateDevices) return;
    let live = true;
    const list = () => void media.enumerateDevices().then((all) => { if (live) setDevices(all); }, () => undefined);
    list();
    media.addEventListener?.("devicechange", list);
    return () => { live = false; media.removeEventListener?.("devicechange", list); };
  }, []);

  const contact = settings.callTargetUserId ?? null;
  const named = useQuery({ queryKey: ["people", contact], queryFn: () => api.person(contact!), enabled: contact !== null, staleTime: 300_000 });
  const handling = settings.callHandling ?? "ring";
  const now: Forwarding = handling === "ring" ? "none" : handling === "alsoRing" ? "alsoRing" : settings.callTarget ?? "person";
  // What my calling policy allows (T-636) and is ready to be used; what is on now is always there, to be turned off.
  const offered: { value: Forwarding; label: string; ready: boolean }[] = [
    { value: "none", label: t("calls.quick.noForwarding"), ready: true },
    { value: "alsoRing", label: t("settings.alsoRing"), ready: false },
    { value: "voicemail", label: t("calls.quick.forwardTo", { who: t("settings.toVoicemail") }), ready: me?.voicemailAllowed !== false },
    { value: "person", label: t("calls.quick.forwardTo", { who: named.data?.displayName ?? t("settings.aContact") }), ready: me?.callForwarding !== false && contact !== null },
    { value: "callGroup", label: t("calls.quick.forwardTo", { who: t("settings.myCallGroup") }), ready: me?.callGroups !== false && (settings.callGroup ?? []).length > 0 },
    { value: "delegates", label: t("calls.quick.forwardTo", { who: t("settings.myDelegates") }), ready: me?.delegation !== false && (settings.delegates ?? []).length > 0 },
  ];
  const forward = (value: Forwarding) => {
    if (value === "alsoRing") return;
    const before = settings;
    const next: UserSettings = value === "none" ? { ...settings, callHandling: "ring" } : { ...settings, callHandling: "forward", callTarget: value };
    setFailed(false);
    setSaving(true);
    setSettings(next);
    void api.saveSettings(next).then(setSettings, () => { setSettings(before); setFailed(true); }).finally(() => setSaving(false));
  };

  const device = (kind: MediaDeviceKind, key: "speaker" | "microphone", numbered: string) => <label>
    <span>{t(`devices.${key}`)}</span>
    <select value={prefs[key]} onChange={(event) => setPrefs(saveDevicePrefs({ [key]: event.target.value }))}>
      <option value="">{t("devices.systemDefault")}</option>
      {devices.filter((d) => d.kind === kind && d.deviceId && d.deviceId !== "default")
        .map((d, index) => <option key={d.deviceId} value={d.deviceId}>{d.label || t(numbered, { n: index + 1 })}</option>)}
    </select>
  </label>;

  return <section className="bc-calls-quick" aria-labelledby="bc-calls-quick-title">
    <h2 id="bc-calls-quick-title">{t("calls.quick.title")}</h2>
    {canChooseSpeaker && device("audiooutput", "speaker", "call.speakerN")}
    {device("audioinput", "microphone", "call.microphoneN")}
    <label>
      <span>{t("calls.quick.forwarding")}</span>
      <select value={now} disabled={saving} onChange={(event) => forward(event.target.value as Forwarding)}>
        {offered.filter((o) => o.ready || o.value === now).map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
      </select>
    </label>
    {failed && <p role="alert">{t("calls.quick.failed")}</p>}
    <Link to="/settings#calls">{t("calls.quick.more")}</Link>
  </section>;
}
