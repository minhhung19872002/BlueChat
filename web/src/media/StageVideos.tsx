import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { api } from "../api/client";
import type { FileHit } from "../api/types";
import { fileObjectUrl } from "../api/tus";

/** "OneDrive video sharing only supports MP4 videos"; BlueChat loads the whole file in the page first, so it keeps them smaller. */
export const STAGE_VIDEO_MAX_BYTES = 2 * 1024 * 1024 * 1024;

export const isStageVideo = (file: Pick<FileHit, "name" | "size" | "contentType">) =>
  (file.contentType === "video/mp4" || (!file.contentType && file.name.toLowerCase().endsWith(".mp4"))) && file.size <= STAGE_VIDEO_MAX_BYTES;

interface Loaded { fileId: string; name: string; url: string | null; failed: boolean }

/**
 * Videos on a town hall's stage (T-821; Microsoft Support "Manage what attendees see in Microsoft Teams": "In the Manage what attendees see
 * pane, select Add one or more video files", "Preview the video before sharing it", "Select Send live", "use the playback controls to play,
 * pause, seek, mute, or unmute the video", "turn the video toggle off … to take it off the event stage"). Videos come from the person's files
 * and are loaded ahead, so sending one live starts at once.
 */
export function StageVideos({ live, onSend, onStop, onSound }: {
  /** A video of mine is on stage now. */
  live: boolean;
  onSend: (video: HTMLVideoElement) => Promise<void>;
  onStop: () => Promise<void>;
  onSound: (on: boolean) => void;
}) {
  const { t } = useTranslation();
  const [choices, setChoices] = useState<FileHit[] | null>(null);
  const [videos, setVideos] = useState<Loaded[]>([]);
  const [chosen, setChosen] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const [sound, setSound] = useState(true);
  const player = useRef<HTMLVideoElement | null>(null);
  const urls = useRef<string[]>([]);
  useEffect(() => () => urls.current.forEach((url) => URL.revokeObjectURL(url)), []);
  const add = (file: FileHit) => {
    setChoices(null);
    if (videos.some((v) => v.fileId === file.fileId)) { setChosen(file.fileId); return; }
    setVideos((list) => [...list, { fileId: file.fileId, name: file.name, url: null, failed: false }]);
    setChosen(file.fileId);
    void fileObjectUrl(file.fileId).then((url) => {
      urls.current.push(url);
      setVideos((list) => list.map((v) => v.fileId === file.fileId ? { ...v, url } : v));
    }, () => setVideos((list) => list.map((v) => v.fileId === file.fileId ? { ...v, failed: true } : v)));
  };
  const current = videos.find((v) => v.fileId === chosen) ?? null;
  return <fieldset className="bc-stage-videos"><legend>{t("stageVideo.title")}</legend>
    <button type="button" onClick={() => {
      setFailed(false);
      void api.filesOverview("recent").then((files) => setChoices(files.filter(isStageVideo)), () => setFailed(true));
    }}>{t("stageVideo.add")}</button>
    {choices && <ul className="bc-stage-videos-choices" aria-label={t("stageVideo.choose")}>
      {choices.length === 0 && <li>{t("stageVideo.none")}</li>}
      {choices.map((file) => <li key={file.fileId}><button type="button" onClick={() => add(file)}>{file.name}</button></li>)}
    </ul>}
    {videos.length > 0 && <ul className="bc-stage-videos-list" aria-label={t("stageVideo.added")}>
      {videos.map((v) => <li key={v.fileId}><label><input type="radio" name="bc-stage-video" checked={v.fileId === chosen} disabled={live}
        onChange={() => setChosen(v.fileId)} />{" "}{v.name}{v.failed ? ` — ${t("stageVideo.loadFailed")}` : !v.url ? ` — ${t("stageVideo.loading")}` : ""}</label></li>)}
    </ul>}
    {current?.url && <>
      <video ref={player} className="bc-stage-video-player" src={current.url} controls playsInline aria-label={t("stageVideo.player", { name: current.name })} />
      <label><input type="checkbox" checked={sound} onChange={(event) => { setSound(event.target.checked); onSound(event.target.checked); }} />
        {" "}{t("stageVideo.sound")}</label>
      <label><input type="checkbox" role="switch" checked={live} onChange={(event) => {
        setFailed(false);
        const video = player.current;
        if (!event.target.checked) { void onStop(); return; }
        if (!video) return;
        void video.play().then(() => onSend(video)).then(() => onSound(sound)).catch(() => setFailed(true));
      }} />{" "}{t("stageVideo.live")}</label>
    </>}
    {failed && <p role="alert">{t("stageVideo.failed")}</p>}
  </fieldset>;
}
