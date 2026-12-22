import { useTranslation } from "react-i18next";
import type { TFunction } from "i18next";
import { Availability } from "../../api/presence";
import { chooseStatus } from "../../presence/StatusMenu";
import "./ChatComposer.css";

/** One command of the "/" menu: its name, what it does, and doing it. */
export interface ComposerCommand { name: string; label: string; run: () => void }

/** The window event that opens the keyboard shortcuts (the /shortcuts command). */
export const OPEN_SHORTCUTS = "bc:open-shortcuts";
/** Opens the workflows of the channel on screen (T-911). */
export const OPEN_WORKFLOWS = "bc:open-workflows";

const STATUS_COMMANDS = [
  { name: "available", status: Availability.Available }, { name: "away", status: Availability.Away }, { name: "brb", status: Availability.BeRightBack },
  { name: "busy", status: Availability.Busy }, { name: "dnd", status: Availability.DoNotDisturb }, { name: "offline", status: Availability.Offline },
] as const;

/** The status commands and /reset, the same in every compose box (T-114). */
export function statusCommands(t: TFunction): ComposerCommand[] {
  return [
    ...STATUS_COMMANDS.map(({ name, status }) => ({ name, label: t(`search.command.${name}`), run: () => void chooseStatus(status).catch(() => undefined) })),
    { name: "reset", label: t("composer.command.reset"), run: () => void chooseStatus(null).catch(() => undefined) },
  ];
}

/** /shortcuts and /goto, the same in every compose box. */
export function windowCommands(t: TFunction): ComposerCommand[] {
  return [
    { name: "shortcuts", label: t("composer.command.shortcuts"), run: () => window.dispatchEvent(new Event(OPEN_SHORTCUTS)) },
    { name: "goto", label: t("search.command.goto"), run: () => window.dispatchEvent(new Event("bc:goto")) },
  ];
}

/** The commands a box's text calls up: "/" and the start of a name, nothing else in the box. */
export function matchingCommands(text: string, all: ComposerCommand[]): ComposerCommand[] {
  const typed = /^\/(\w*)$/.exec(text.trim())?.[1]?.toLowerCase();
  return typed === undefined ? [] : all.filter((command) => command.name.startsWith(typed));
}

/** The command whose whole name is the box's text: sending it runs the command instead. */
export function exactCommand(text: string, all: ComposerCommand[]): ComposerCommand | undefined {
  return all.find((command) => `/${command.name}` === text.trim().toLowerCase());
}

export function CommandList({ commands, onRun }: { commands: ComposerCommand[]; onRun: (command: ComposerCommand) => void }) {
  const { t } = useTranslation();
  if (commands.length === 0) return null;
  return <ul className="bc-composer-commands" role="listbox" aria-label={t("composer.commands")}>
    {commands.map((command) => <li key={command.name} role="option" aria-selected="false">
      <button type="button" onMouseDown={(event) => event.preventDefault()} onClick={() => onRun(command)}><strong>/{command.name}</strong><span>{command.label}</span></button>
    </li>)}
  </ul>;
}
