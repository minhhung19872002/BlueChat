import { windowsQuiet } from "../desktop/windowsQuiet";
import { playChime, type ChimeName } from "./chime";

/** The sound of a notification: none while Windows' "Do not disturb" is on (T-909). Sounds tried in Settings use playChime itself. */
export function notifySound(name?: ChimeName): void {
  if (!windowsQuiet()) playChime(name);
}
