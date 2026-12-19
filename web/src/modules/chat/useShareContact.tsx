import { lazy, Suspense, useState, type ReactNode, type RefObject } from "react";
import { useTranslation } from "react-i18next";
import type { Person } from "../../api/types";
import type { RichEditorHandle } from "./RichEditor";

// Loaded when first opened: the people picker brings the rest of the people module with it (T-750).
const ShareContactDialog = lazy(() => import("./ShareContactDialog").then((module) => ({ default: module.ShareContactDialog })));

/**
 * "Share someone's contact info" for a compose box (T-750): the props for the editor's @ list and the dialog to render next to it.
 * Without a people search nothing is offered.
 */
export function useShareContact(editor: RefObject<RichEditorHandle | null>, search?: (query: string) => Promise<Person[]>):
  { editorProps: { onShareContact?: () => void; shareContactLabel: string }; dialog: ReactNode } {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  return {
    editorProps: { onShareContact: search ? () => setOpen(true) : undefined, shareContactLabel: t("composer.shareContact") },
    dialog: open && search ? <Suspense fallback={null}><ShareContactDialog search={search}
      onClose={() => { setOpen(false); editor.current?.focus(); }}
      onShare={(people) => { setOpen(false); editor.current?.insertContacts?.(people.map((person) => ({ id: person.userId, label: person.displayName }))); }} /></Suspense> : null,
  };
}
