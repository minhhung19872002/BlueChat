import { useQueryClient } from "@tanstack/react-query";
import { App as AntApp } from "antd";
import { useEffect, useRef, useState, type DragEvent, type ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { ClashAnswer, MAX_UPLOAD_FILES, TooManyFiles, UploadState, chosenFiles, clashesOf, droppedFiles, uploadAll,
  type MadeFolders, type TabContent, type UploadChoice, type UploadRow, type UploadTop } from "../../api/channelUpload";
import { api } from "../../api/client";
import type { ChannelPlace } from "../../api/fileTransfer";
import { askDlpReason } from "../files/askDlpReason";
import "./ChannelUpload.css";

/** Result rows shown at most; past it the rest is counted, so a thousand files don't make a thousand lines. */
const SHOWN_ROWS = 100;

type Step = { name: "idle" } | { name: "clash"; choice: UploadChoice; tab: TabContent; clashes: UploadTop[]; into: string | null }
  | { name: "running"; rows: UploadRow[] } | { name: "finished"; rows: UploadRow[]; again: (() => void) | null };

/** Around a channel's Files tab: puts files in, several at once or a whole folder, from the picker or dropped anywhere on the tab
 * (T-083, T-1002). What is going up keeps going when the person looks at something else. */
export function ChannelUpload({ place, folder, disabled, children }: { place: ChannelPlace; folder: string | null; disabled: boolean; children: ReactNode }) {
  const { t } = useTranslation();
  const { message } = AntApp.useApp();
  const queryClient = useQueryClient();
  const shown = useRef(true);
  useEffect(() => { shown.current = true; return () => { shown.current = false; }; }, []);
  const [step, setStep] = useState<Step>({ name: "idle" });
  const [error, setError] = useState<string | null>(null);
  const [over, setOver] = useState(false);
  // Reading what was chosen, or sending it: one choice at a time.
  const busy = useRef({ reading: false, sending: false });
  const stop = useRef<AbortController | null>(null);
  const answers = useRef<HTMLDivElement | null>(null);
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ["teams", place.teamId, "channel", place.channelId] });
  useEffect(() => { if (step.name === "clash") answers.current?.querySelector("button")?.focus(); }, [step.name]);

  const run = async (choice: UploadChoice, tab: TabContent, answer: number, into: string | null, made: MadeFolders) => {
    busy.current.sending = true;
    stop.current = new AbortController();
    const ask = (event: BeforeUnloadEvent) => event.preventDefault();
    window.addEventListener("beforeunload", ask);
    let stored = 0;
    const result = await uploadAll({ place, into, choice, tab, answer, made, fallback: t("files.uploadFailed"), stop: stop.current.signal,
      askReason: (names) => askDlpReason(t, names),
      onRows: (rows) => setStep({ name: "running", rows }), onStored: () => { if (++stored % 10 === 0) refresh(); } });
    window.removeEventListener("beforeunload", ask);
    busy.current.sending = false;
    refresh();
    // The person is in another channel by now: said in passing, as the list of results is gone with this tab.
    if (!shown.current) {
      const done = result.rows.filter((row) => row.state === UploadState.Done).length;
      const missing = result.failed.entries.length + result.failed.empty.length;
      void message.info?.([t("files.uploadDone", { count: done }), missing > 0 ? t("files.uploadNot", { count: missing }) : ""].join(" ").trim());
      return;
    }
    // One file that went up as it is: the list shows it.
    if (result.rows.length === 1 && result.rows[0]!.state === UploadState.Done && !result.rows[0]!.savedAs) setStep({ name: "idle" });
    else setStep({ name: "finished", rows: result.rows, again: result.failed.entries.length + result.failed.empty.length === 0 ? null
      : () => void load(into).then((now) => { if (now) void run(result.failed, now, answer, into, made); }) });
  };

  /** What the folder holds now, not what the screen last heard. */
  const load = async (into: string | null): Promise<TabContent | null> => {
    try {
      const [files, folders] = await Promise.all([api.channelFiles(place.teamId, place.channelId, into), api.channelFolders(place.teamId, place.channelId)]);
      // A file sent in a post belongs to the post: its name takes nothing here.
      return { files: files.filter((file) => file.messageId === null), folders: folders.filter((entry) => entry.parentId === into) };
    } catch {
      setError(t("files.uploadFailed"));
      return null;
    }
  };

  const start = async (reading: UploadChoice | Promise<UploadChoice>) => {
    if (busy.current.reading || busy.current.sending || step.name === "clash") {
      setError(t("files.uploadWait"));
      return;
    }
    busy.current.reading = true;
    setError(null);
    const into = folder;
    try {
      const choice = await reading;
      if (choice.entries.length > MAX_UPLOAD_FILES) throw new TooManyFiles();
      const tab = choice.entries.length + choice.empty.length > 0 ? await load(into) : null;
      if (!tab) return;
      const clashes = clashesOf(choice, tab);
      if (clashes.length > 0) setStep({ name: "clash", choice, tab, clashes, into });
      else void run(choice, tab, ClashAnswer.KeepBoth, into, new Map());
    } catch (reason) {
      setError(reason instanceof TooManyFiles ? t("files.uploadTooMany", { max: MAX_UPLOAD_FILES }) : t("files.uploadUnread"));
    } finally {
      busy.current.reading = false;
    }
  };

  const closed = step.name === "running" || step.name === "clash";
  const files = (event: DragEvent) => !disabled && event.dataTransfer.types.includes("Files");
  const picker = (label: string, whole: boolean) => <label className="bc-chat-action">{label}
    <input type="file" multiple className="bc-visually-hidden" disabled={closed} ref={(input) => { if (input && whole) input.webkitdirectory = true; }} onChange={(event) => {
      const chosen = chosenFiles(event.currentTarget.files ?? []);
      event.currentTarget.value = "";
      if (chosen.entries.length > 0) void start(chosen);
    }} /></label>;
  const answer = (step: Extract<Step, { name: "clash" }>, value: number) => () => void run(step.choice, step.tab, value, step.into, new Map());
  return <div className={`bc-channel-upload${over ? " is-over" : ""}`} role="group" aria-label={t("files.uploadArea")}
    onDragOver={(event) => {
      if (!files(event)) return;
      event.preventDefault();
      event.dataTransfer.dropEffect = closed ? "none" : "copy";
      if (!closed) setOver(true);
    }}
    onDragLeave={(event) => { if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setOver(false); }}
    onDrop={(event) => {
      if (!files(event)) return;
      event.preventDefault();
      setOver(false);
      void start(droppedFiles(event.dataTransfer));
    }}>
    {!disabled && <div className="bc-files-upload">
      {picker(t("files.uploadFiles"), false)}
      {"webkitdirectory" in HTMLInputElement.prototype && picker(t("files.uploadFolder"), true)}
      <span className="bc-chat-status bc-upload-hint">{t("files.uploadDrop")}</span>
    </div>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
    {step.name === "clash" && <div ref={answers} className="bc-upload-panel" role="group" aria-label={t("files.uploadFiles")}>
      <p role="status">{t("files.uploadClash", { count: step.clashes.length })}</p>
      <ul className="bc-upload-rows">{step.clashes.slice(0, SHOWN_ROWS).map((item, index) => <li key={index}>{item.name}</li>)}</ul>
      <div className="bc-upload-actions">
        <button type="button" className="bc-chat-action" onClick={answer(step, ClashAnswer.KeepBoth)}>{t("files.transferKeepBoth")}</button>
        {/* A folder has no versions, nor has a second file of the same choice: offered when each of them has a file to go on from. */}
        {step.clashes.every((item) => item.existing !== null)
          && <button type="button" className="bc-chat-action" onClick={answer(step, ClashAnswer.NewVersion)}>{t("files.uploadNewVersion", { count: step.clashes.length })}</button>}
        <button type="button" className="bc-chat-action" onClick={answer(step, ClashAnswer.LeaveOut)}>{t("files.transferSkip")}</button>
      </div>
    </div>}
    {(step.name === "running" || step.name === "finished") && <UploadRows rows={step.rows} running={step.name === "running"} onStop={() => stop.current?.abort()}
      onAgain={step.name === "finished" ? step.again : null} onClose={() => setStep({ name: "idle" })} />}
    {children}
  </div>;
}

function UploadRows({ rows, running, onStop, onAgain, onClose }: { rows: UploadRow[]; running: boolean; onStop: () => void; onAgain: (() => void) | null; onClose: () => void }) {
  const { t } = useTranslation();
  const count = (...states: number[]) => rows.filter((row) => states.includes(row.state)).length;
  const settled = rows.length - count(UploadState.Waiting, UploadState.Sending);
  const missing = count(UploadState.Failed, UploadState.Stopped);
  // What needs a look comes first once all is done; while it runs, what is going up now is on top.
  const first: number[] = running ? [UploadState.Sending, UploadState.Failed] : [UploadState.Failed, UploadState.Stopped];
  const shown = [...rows].sort((a, b) => Number(first.includes(b.state)) - Number(first.includes(a.state))).slice(0, SHOWN_ROWS);
  const word = (row: UploadRow) => {
    switch (row.state) {
      case UploadState.Sending: return `${row.percent}%`;
      case UploadState.Done: return row.savedAs ? t("files.uploadOneAs", { name: row.savedAs }) : t(row.newVersion ? "files.uploadOneVersion" : "files.uploadOne");
      case UploadState.Failed: return row.message ?? "";
      case UploadState.Stopped: return t("files.uploadStopped");
      case UploadState.LeftOut: return t("files.uploadLeftOut");
      default: return t("files.uploadWaiting");
    }
  };
  return <div className="bc-upload-panel">
    <p role="status">{running ? t("files.uploadRun", { done: settled, total: rows.length })
      : `${t("files.uploadDone", { count: count(UploadState.Done) })}${missing > 0 ? ` ${t("files.uploadNot", { count: missing })}` : ""}`}</p>
    {running && <progress aria-label={t("files.uploadRun", { done: settled, total: rows.length })} max={rows.length}
      value={settled + rows.reduce((sum, row) => row.state === UploadState.Sending ? sum + row.percent / 100 : sum, 0)} />}
    <ul className="bc-upload-rows" aria-label={t("files.uploadResults")}>{shown.map((row, index) => <li key={index}><span>{row.path}</span>{" "}
      <span className={row.state === UploadState.Failed ? "bc-upload-failed" : "bc-upload-state"}>{word(row)}</span></li>)}
      {rows.length > shown.length && <li>… +{rows.length - shown.length}</li>}</ul>
    <div className="bc-upload-actions">
      {running ? <button type="button" className="bc-chat-action" onClick={onStop}>{t("files.transferStop")}</button> : <>
        {onAgain && <button type="button" className="bc-chat-action" onClick={onAgain}>{t("files.uploadRetry")}</button>}
        <button type="button" className="bc-chat-action" onClick={onClose}>{t("files.transferClose")}</button></>}
    </div>
  </div>;
}
