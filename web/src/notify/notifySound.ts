import { windowsQuiet } from "../desktop/windowsQuiet";
import { speaks } from "../layout/voice";
import { playChime, type ChimeName } from "./chime";

/** The sound of a notification: none while Windows' "Do not disturb" is on (T-909), and from one window only (BUG-236). Sounds tried in Settings use playChime itself. */
export function notifySound(name?: ChimeName): void {
  if (speaks() && !windowsQuiet()) playChime(name);
}
