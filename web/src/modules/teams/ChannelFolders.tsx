import { useState } from "react";
import { useTranslation } from "react-i18next";
import { DeleteOutlined, EditOutlined, FolderOutlined } from "@ant-design/icons";
import type { ChannelFolder } from "../../api/types";

/**
 * Folders of a channel's Files tab (T-083: "New → Folder"): where the person is (a path back to the top), the folders here, a new
 * folder, and removing an empty one. The files of the open folder are listed below by the Files panel.
 */
export function ChannelFolders({ folders, current, onOpen, onCreate, onDelete, onRename, picked, onPick }: {
  folders: ChannelFolder[];
  current: string | null;
  onOpen: (folderId: string | null) => void;
  /** Makes a folder in the open one; absent when the person cannot change the channel's files. */
  onCreate?: (name: string) => Promise<void>;
  onDelete?: (folderId: string) => Promise<void>;
  onRename?: (folderId: string, name: string) => Promise<void>;
  /** Folders chosen to move or copy (T-988), and choosing one or taking it back. */
  picked?: ReadonlySet<string>;
  onPick?: (folder: ChannelFolder) => void;
}) {
  const { t } = useTranslation();
  const [adding, setAdding] = useState(false);
  const [name, setName] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [renaming, setRenaming] = useState<{ id: string; name: string } | null>(null);
  const byId = new Map(folders.map((folder) => [folder.id, folder]));
  const path: ChannelFolder[] = [];
  for (let at = current ? byId.get(current) : undefined; at && path.length < 64; at = at.parentId ? byId.get(at.parentId) : undefined) path.unshift(at);
  const here = folders.filter((folder) => folder.parentId === current);
  const fail = (failure: unknown) => setError(failure instanceof Error ? failure.message : t("people.failed"));
  return <div className="bc-channel-folders">
    <nav aria-label={t("files.folderPath")} className="bc-channel-folder-path">
      {current === null ? <strong>{t("files.top")}</strong> : <button type="button" className="bc-chat-action" onClick={() => onOpen(null)}>{t("files.top")}</button>}
      {path.map((folder, index) => <span key={folder.id}> / {index === path.length - 1 ? <strong>{folder.name}</strong>
        : <button type="button" className="bc-chat-action" onClick={() => onOpen(folder.id)}>{folder.name}</button>}</span>)}
      {onCreate && <button type="button" className="bc-chat-action" aria-expanded={adding} onClick={() => { setAdding((open) => !open); setError(null); }}>{t("files.newFolder")}</button>}
    </nav>
    {adding && onCreate && <form className="bc-channel-addtab" aria-label={t("files.newFolder")} onSubmit={(event) => {
      event.preventDefault();
      setError(null);
      void onCreate(name.trim()).then(() => { setAdding(false); setName(""); }).catch(fail);
    }}>
      <input aria-label={t("files.folderName")} placeholder={t("files.folderName")} value={name} maxLength={100} autoFocus onChange={(event) => setName(event.target.value)} />
      <button type="submit" className="bc-people-primary" disabled={!name.trim()}>{t("files.createFolder")}</button>
    </form>}
    {renaming && onRename && <form className="bc-channel-addtab" aria-label={t("files.renameFolderTitle")} onSubmit={(event) => {
      event.preventDefault();
      setError(null);
      void onRename(renaming.id, renaming.name.trim()).then(() => setRenaming(null)).catch(fail);
    }}>
      <input aria-label={t("files.folderName")} value={renaming.name} maxLength={100} autoFocus onChange={(event) => setRenaming({ ...renaming, name: event.target.value })} />
      <button type="submit" className="bc-people-primary" disabled={!renaming.name.trim()}>{t("posts.saveTab")}</button>
      <button type="button" className="bc-chat-action" onClick={() => setRenaming(null)}>{t("posts.cancel")}</button>
    </form>}
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
    {here.length > 0 && <ul className="bc-files-list" aria-label={t("files.folders")}>{here.map((folder) => <li key={folder.id} className="bc-channel-folder">
      {onPick && <input type="checkbox" className="bc-file-pick" aria-label={t("files.pick", { name: folder.name })} checked={picked?.has(folder.id) ?? false}
        onChange={() => onPick(folder)} />}
      <button type="button" className="bc-chat-action" onClick={() => onOpen(folder.id)}><FolderOutlined aria-hidden="true" /> {folder.name}</button>
      {onRename && <button type="button" className="bc-chat-action" aria-label={t("files.renameFolder", { name: folder.name })}
        onClick={() => { setError(null); setRenaming({ id: folder.id, name: folder.name }); }}><EditOutlined aria-hidden="true" /></button>}
      {onDelete && <button type="button" className="bc-chat-action" aria-label={t("files.deleteFolder", { name: folder.name })}
        onClick={() => { setError(null); void onDelete(folder.id).catch(fail); }}><DeleteOutlined aria-hidden="true" /></button>}
    </li>)}</ul>}
  </div>;
}

/** Every folder with its path from the top ("Plans / Q1"), in path order. */
export function folderPaths(folders: ChannelFolder[]): [ChannelFolder, string][] {
  const byId = new Map(folders.map((folder) => [folder.id, folder]));
  const pathOf = (folder: ChannelFolder) => {
    const names: string[] = [];
    for (let at: ChannelFolder | undefined = folder; at && names.length < 64; at = at.parentId ? byId.get(at.parentId) : undefined) names.unshift(at.name);
    return names.join(" / ");
  };
  return folders.map((folder): [ChannelFolder, string] => [folder, pathOf(folder)]).sort((a, b) => a[1].localeCompare(b[1]));
}

/** Where a file put straight into the Files tab is: pick another folder, or the top, to move it there. */
export function MoveToFolder({ fileName, folders, current, onMove }: {
  fileName: string; folders: ChannelFolder[]; current: string | null; onMove: (folderId: string | null) => Promise<void>;
}) {
  const { t } = useTranslation();
  const [failed, setFailed] = useState(false);
  return <>
    <select aria-label={t("files.moveTo", { name: fileName })} value={current ?? ""} onChange={(event) => {
      setFailed(false);
      void onMove(event.target.value || null).catch(() => setFailed(true));
    }}>
      <option value="">{t("files.top")}</option>
      {folderPaths(folders).map(([folder, path]) => <option key={folder.id} value={folder.id}>{path}</option>)}
    </select>
    {failed && <span className="bc-composer-error" role="alert">{t("files.moveFailed")}</span>}
  </>;
}
