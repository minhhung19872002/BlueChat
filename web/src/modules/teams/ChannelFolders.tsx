import { useState } from "react";
import { useTranslation } from "react-i18next";
import { DeleteOutlined, FolderOutlined } from "@ant-design/icons";
import type { ChannelFolder } from "../../api/types";

/**
 * Folders of a channel's Files tab (T-083: "New → Folder"): where the person is (a path back to the top), the folders here, a new
 * folder, and removing an empty one. The files of the open folder are listed below by the Files panel.
 */
export function ChannelFolders({ folders, current, onOpen, onCreate, onDelete }: {
  folders: ChannelFolder[];
  current: string | null;
  onOpen: (folderId: string | null) => void;
  /** Makes a folder in the open one; absent when the person cannot change the channel's files. */
  onCreate?: (name: string) => Promise<void>;
  onDelete?: (folderId: string) => Promise<void>;
}) {
  const { t } = useTranslation();
  const [adding, setAdding] = useState(false);
  const [name, setName] = useState("");
  const [error, setError] = useState<string | null>(null);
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
    {error && <p className="bc-composer-error" role="alert">{error}</p>}
    {here.length > 0 && <ul className="bc-files-list" aria-label={t("files.folders")}>{here.map((folder) => <li key={folder.id} className="bc-channel-folder">
      <button type="button" className="bc-chat-action" onClick={() => onOpen(folder.id)}><FolderOutlined aria-hidden="true" /> {folder.name}</button>
      {onDelete && <button type="button" className="bc-chat-action" aria-label={t("files.deleteFolder", { name: folder.name })}
        onClick={() => { setError(null); void onDelete(folder.id).catch(fail); }}><DeleteOutlined aria-hidden="true" /></button>}
    </li>)}</ul>}
  </div>;
}
