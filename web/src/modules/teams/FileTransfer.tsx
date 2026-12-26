import { useQuery, useQueryClient } from "@tanstack/react-query";
import { App as AntApp } from "antd";
import { useEffect, useMemo, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { ApiError, api } from "../../api/client";
import { NameClash, TransferKind, transferFiles, type ChannelPlace, type TransferChoice, type TransferOutcome, type TransferProgress } from "../../api/fileTransfer";
import type { ChannelFolder, SharedFile, Team } from "../../api/types";
import { downloadZip } from "../../store/downloads";
import { askDlpReason } from "../files/askDlpReason";
import { folderPaths } from "./ChannelFolders";
import "../calendar/CalendarWorkspace.css";
import "./FileTransfer.css";

/** What is chosen in the open folder of a channel's Files tab (T-988). */
export interface FilePick {
  ids: ReadonlySet<string>;
  chosen: TransferChoice[];
  /** Files sent in posts among them: they can be copied, not moved. */
  posted: number;
  all: boolean;
  any: boolean;
  toggleFile: (file: { fileId: string }) => void;
  toggleFolder: (folder: { id: string }) => void;
  toggleAll: () => void;
  clear: () => void;
}

/** Keeps the choice while the person stays in one folder (`place`); what is no longer listed is no longer chosen. */
export function useFilePick(place: string, folders: ChannelFolder[] | undefined, files: SharedFile[] | undefined): FilePick {
  const [picked, setPicked] = useState<{ place: string; ids: ReadonlySet<string> }>({ place, ids: new Set() });
  const here = useMemo(() => [
    ...(folders ?? []).map((folder) => ({ kind: TransferKind.Folder as number, id: folder.id, name: folder.name, posted: false })),
    // One file may have been sent in several posts: it is one file.
    ...[...new Map((files ?? []).map((file) => [file.fileId, file])).values()]
      .map((file) => ({ kind: TransferKind.File as number, id: file.fileId, name: file.name, posted: file.messageId !== null })),
  ], [folders, files]);
  // Another folder or channel: chosen anew there, and on coming back.
  if (picked.place !== place) setPicked({ place, ids: new Set() });
  const chosen = picked.place === place ? here.filter((item) => picked.ids.has(item.id)) : [];
  const ids = new Set(chosen.map((item) => item.id));
  const set = (next: Set<string>) => setPicked({ place, ids: next });
  const toggle = (id: string) => {
    const next = new Set(ids);
    if (!next.delete(id)) next.add(id);
    set(next);
  };
  const all = here.length > 0 && chosen.length === here.length;
  return {
    ids, all, any: here.length > 0, posted: chosen.filter((item) => item.posted).length,
    chosen: chosen.map(({ kind, id, name }) => ({ kind, id, name })),
    toggleFile: (file) => toggle(file.fileId), toggleFolder: (folder) => toggle(folder.id),
    toggleAll: () => set(all ? new Set() : new Set(here.map((item) => item.id))), clear: () => set(new Set()),
  };
}

/** Above the tab's folders and files: choose all, and move or copy what is chosen. */
export function FileTransferBar({ pick, from, folder, teams, canMove }: { pick: FilePick; from: ChannelPlace; folder: string | null; teams: Team[];
  /** False where the channel is read only: its files can still be copied elsewhere. */
  canMove: boolean }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState<{ copy: boolean; items: TransferChoice[]; posted: number } | null>(null);
  const opener = useRef<HTMLElement | null>(null);
  const all = useRef<HTMLInputElement | null>(null);
  const count = pick.chosen.length;
  // One ZIP of what is chosen (T-1004).
  const [download, setDownload] = useState<"none" | "running" | { failed: string }>("none");
  const save = () => {
    const ids = (kind: number) => pick.chosen.filter((item) => item.kind === kind).map((item) => item.id);
    setDownload("running");
    // The server names it the same way.
    const [only] = pick.chosen;
    const name = pick.chosen.length === 1 && only?.kind === TransferKind.Folder ? only.name
      : teams.find((team) => team.id === from.teamId)?.channels.find((channel) => channel.id === from.channelId)?.name ?? t("chat.tab.files");
    void downloadZip({ teamId: from.teamId, channelId: from.channelId, fileIds: ids(TransferKind.File), folderIds: ids(TransferKind.Folder) }, `${name}.zip`).then(() => setDownload("none"),
      (error: unknown) => setDownload({ failed: error instanceof ApiError ? error.message : t("files.downloadFailed") }));
  };
  useEffect(() => { if (all.current) all.current.indeterminate = count > 0 && !pick.all; }, [count, pick.all]);
  if (!pick.any && !open) return null;
  const start = (copy: boolean) => (event: React.MouseEvent<HTMLElement>) => {
    opener.current = event.currentTarget;
    setOpen({ copy, items: pick.chosen, posted: pick.posted });
  };
  return <>
    <div className="bc-file-pickbar" role="group" aria-label={t("files.pickBar")}>
      <label><input ref={all} type="checkbox" className="bc-file-pick" checked={pick.all} onChange={pick.toggleAll} /> {t("files.pickAll")}</label>
      {count > 0 && <>
        <span role="status">{t("files.picked", { count })}</span>
        {canMove && <button type="button" className="bc-chat-action" onClick={start(false)}>{t("files.moveSelected")}</button>}
        <button type="button" className="bc-chat-action" onClick={start(true)}>{t("files.copySelected")}</button>
        <button type="button" className="bc-chat-action" disabled={download === "running"} onClick={save}>{t("files.downloadSelected")}</button>
        <button type="button" className="bc-chat-action" onClick={pick.clear}>{t("files.pickClear")}</button>
      </>}
      {download === "running" && <span role="status">{t("files.downloading")}</span>}
      {typeof download === "object" && <span role="alert">{download.failed}</span>}
    </div>
    {open && <FileTransferDialog {...open} from={from} folder={folder} teams={teams} onClose={(moved) => {
      setOpen(null);
      if (moved) pick.clear();
      // Back to the button that opened it, or to "Select all" when the button went with the choice.
      window.setTimeout(() => (opener.current?.isConnected ? opener.current : all.current)?.focus(), 0);
    }} />}
  </>;
}

const placeKey = (place: ChannelPlace) => `${place.teamId}|${place.channelId}`;

type Step = { name: "choose" } | { name: "running"; progress: TransferProgress } | { name: "clash"; outcome: TransferOutcome } | { name: "finished"; outcome: TransferOutcome };

/** Where the chosen files and folders go, how far they are, and what could not go. */
export function FileTransferDialog({ copy, items, posted, from, folder, teams, onClose }: { copy: boolean; items: TransferChoice[]; posted: number;
  from: ChannelPlace; folder: string | null; teams: Team[];
  /** True when something was sent. */
  onClose: (sent: boolean) => void }) {
  const { t } = useTranslation();
  const { message } = AntApp.useApp();
  const queryClient = useQueryClient();
  const [target, setTarget] = useState(placeKey(from));
  const [into, setInto] = useState("");
  const [step, setStep] = useState<Step>({ name: "choose" });
  const stop = useRef<AbortController | null>(null);
  const frame = useRef<HTMLDivElement | null>(null);
  // A shared channel is reached through the team it lives in, and listed once.
  const places = useMemo(() => {
    const seen = new Set<string>();
    return teams.map((team) => ({ id: team.id, name: team.name, channels: team.channels
      .filter((channel) => !team.archived && !channel.archived)
      .map((channel) => ({ teamId: channel.hostTeamId ?? team.id, channelId: channel.id, name: channel.name }))
      .filter((place) => !seen.has(place.channelId) && !!seen.add(place.channelId)) })).filter((team) => team.channels.length > 0);
  }, [teams]);
  const channels = places.flatMap((team) => team.channels.map((channel) => ({ ...channel, title: `${channel.name} · ${team.name}` })));
  const chosen = channels.find((channel) => placeKey(channel) === target) ?? channels[0];
  const same = chosen?.channelId === from.channelId;
  const folders = useQuery({ queryKey: ["teams", chosen?.teamId ?? "none", "channel", chosen?.channelId ?? "none", "folders"],
    queryFn: () => api.channelFolders(chosen!.teamId, chosen!.channelId), enabled: chosen !== undefined });
  // A folder goes neither into itself nor into one inside it.
  const closed = new Set(same ? items.filter((item) => item.kind === TransferKind.Folder).map((item) => item.id) : []);
  for (let grew = closed.size > 0; grew;) {
    grew = false;
    for (const entry of folders.data ?? []) if (entry.parentId && closed.has(entry.parentId) && !closed.has(entry.id)) { closed.add(entry.id); grew = true; }
  }
  const running = step.name === "running";
  useEffect(() => { frame.current?.querySelector<HTMLElement>("[data-first]")?.focus(); }, [step.name]);
  useEffect(() => {
    if (!running) return;
    const ask = (event: BeforeUnloadEvent) => event.preventDefault();
    window.addEventListener("beforeunload", ask);
    return () => window.removeEventListener("beforeunload", ask);
  }, [running]);
  useEffect(() => () => stop.current?.abort(), []);

  const summary = (outcome: TransferOutcome) => t(copy ? "files.transferCopied" : "files.transferMoved", { count: outcome.done });
  const run = async (what: TransferChoice[], onClash: number, before: TransferOutcome | null) => {
    if (!chosen) return;
    stop.current = new AbortController();
    setStep({ name: "running", progress: { done: 0, total: what.length } });
    const now = await transferFiles({ from, to: { teamId: chosen.teamId, channelId: chosen.channelId, folderId: into || null }, copy, onClash, items: what,
      stop: stop.current.signal, fallback: t("files.transferError"), askReason: (names) => askDlpReason(t, names), onProgress: (progress) => setStep({ name: "running", progress }) });
    const outcome: TransferOutcome = before === null ? now : { ...now, done: before.done + now.done, failed: [...before.failed, ...now.failed],
      renamed: [...before.renamed, ...now.renamed], stopped: before.stopped || now.stopped };
    for (const place of same ? [from] : [from, chosen]) void queryClient.invalidateQueries({ queryKey: ["teams", place.teamId, "channel", place.channelId] });
    if (outcome.clashes.length > 0) setStep({ name: "clash", outcome });
    else finish(outcome);
  };
  const finish = (outcome: TransferOutcome) => {
    if (outcome.failed.length === 0 && outcome.renamed.length === 0 && !outcome.stopped) {
      if (outcome.done > 0) void message.success(summary(outcome));
      onClose(true);
    } else setStep({ name: "finished", outcome });
  };
  const leave = () => { if (!running) onClose(step.name !== "choose"); };
  const title = t(copy ? "files.transferCopyTitle" : "files.transferMoveTitle", { count: items.length });
  const fromTitle = channels.find((channel) => channel.channelId === from.channelId)?.title
    ?? teams.flatMap((team) => team.channels).find((channel) => channel.id === from.channelId)?.name ?? "";
  const nothing = !chosen || folders.isLoading || folders.isError || (!copy && ((same && (into || null) === folder) || posted === items.length));
  return <div ref={frame} className="bc-meeting-dialog bc-file-transfer" role="dialog" aria-modal="true" aria-label={title} onKeyDown={(event) => {
    if (event.key === "Escape") { event.stopPropagation(); leave(); }
    if (event.key !== "Tab") return;
    // The keyboard stays in the dialog while it is open.
    const stops = [...event.currentTarget.querySelectorAll<HTMLElement>("button:not(:disabled), select:not(:disabled)")];
    const [first, last] = [stops[0], stops[stops.length - 1]];
    if (event.shiftKey ? document.activeElement === first : document.activeElement === last) { event.preventDefault(); (event.shiftKey ? last : first)?.focus(); }
  }}>
    <h2>{title}</h2>
    {step.name === "choose" && <form onSubmit={(event) => { event.preventDefault(); if (!nothing) void run(items, NameClash.Ask, null); }}>
      <label>{t("files.transferChannel")}
        <select data-first value={chosen ? placeKey(chosen) : ""} onChange={(event) => { setTarget(event.target.value); setInto(""); }}>
          {places.map((team) => <optgroup key={team.id} label={team.name}>
            {team.channels.map((channel) => <option key={channel.channelId} value={placeKey(channel)}>{channel.name}</option>)}
          </optgroup>)}
        </select></label>
      <label>{t("files.transferFolder")}
        <select value={into} disabled={!folders.data} onChange={(event) => setInto(event.target.value)}>
          <option value="">{t("files.top")}</option>
          {folderPaths(folders.data ?? []).filter(([entry]) => !closed.has(entry.id)).map(([entry, path]) => <option key={entry.id} value={entry.id}>{path}</option>)}
        </select></label>
      {folders.isError && <p className="bc-composer-error" role="alert">{t("files.transferFoldersFailed")}</p>}
      {!same && chosen && <p className="bc-meeting-hint">{t(copy ? "files.transferCopyReaders" : "files.transferMoveReaders",
        { to: channels.find((channel) => channel.channelId === chosen.channelId)?.title ?? chosen.name, from: fromTitle })}</p>}
      {!copy && posted > 0 && <p className="bc-meeting-hint">{t("files.transferPosted", { count: posted })}</p>}
      {copy && <p className="bc-meeting-hint">{t("files.transferLatest")}</p>}
      <div className="bc-meeting-dialog-actions">
        <button type="submit" className="bc-primary" disabled={nothing}>{t(copy ? "files.transferCopy" : "files.transferMove")}</button>
        <button type="button" onClick={leave}>{t("files.transferCancel")}</button>
      </div>
    </form>}
    {step.name === "running" && <>
      <p role="status">{t(copy ? "files.transferCopying" : "files.transferMoving", { done: step.progress.done, total: step.progress.total })}</p>
      <progress aria-label={title} max={Math.max(step.progress.total, 1)} value={step.progress.done} />
      <div className="bc-meeting-dialog-actions"><button type="button" data-first onClick={() => stop.current?.abort()}>{t("files.transferStop")}</button></div>
    </>}
    {step.name === "clash" && <>
      <p role="status">{t("files.transferClash", { count: step.outcome.clashes.length })}</p>
      <ul className="bc-file-transfer-list">{step.outcome.clashes.map((item) => <li key={item.id}>{item.name}</li>)}</ul>
      <div className="bc-meeting-dialog-actions">
        <button type="button" data-first className="bc-primary" onClick={() => void run(step.outcome.clashes, NameClash.KeepBoth, step.outcome)}>{t("files.transferKeepBoth")}</button>
        <button type="button" onClick={() => finish({ ...step.outcome, clashes: [] })}>{t("files.transferSkip")}</button>
      </div>
    </>}
    {step.name === "finished" && <>
      <p role="status">{summary(step.outcome)}{step.outcome.stopped && ` ${t("files.transferStopped")}`}</p>
      {step.outcome.failed.length > 0 && <section>
        <h3>{t(copy ? "files.transferCopyFailed" : "files.transferFailed", { count: step.outcome.failed.length })}</h3>
        <ul className="bc-file-transfer-list">{step.outcome.failed.map((item, index) => <li key={index}><strong>{item.name}</strong> <span>{item.message}</span></li>)}</ul>
      </section>}
      {step.outcome.renamed.length > 0 && <section>
        <h3>{t("files.transferRenamed")}</h3>
        <ul className="bc-file-transfer-list">{step.outcome.renamed.map((item, index) => <li key={index}>{t("files.transferRenamedAs", item)}</li>)}</ul>
      </section>}
      <div className="bc-meeting-dialog-actions"><button type="button" data-first className="bc-primary" onClick={leave}>{t("files.transferClose")}</button></div>
    </>}
  </div>;
}
