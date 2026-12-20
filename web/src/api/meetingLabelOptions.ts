import type { MeetingLabel } from "./meetingLabels";
import type { MeetingOptions } from "./meetings";

/** The options a label decides, so the options dialog locks them. */
export function lockedBy(label: MeetingLabel | undefined): Set<keyof MeetingOptions> {
  const locked = new Set<keyof MeetingOptions>();
  if (!label) return locked;
  const s = label.settings;
  if (s.lobbyBypass != null) locked.add("lobbyBypass");
  if (s.presenters != null) locked.add("presenters");
  if (s.recorders != null) locked.add("recorders");
  if (s.recordAutomatically != null) locked.add("recordAutomatically");
  if (s.preventCopying != null) locked.add("preventCopying");
  if (s.preventCopying === true) locked.add("allowForwarding");
  if (s.watermark != null) { locked.add("watermarkVideo"); locked.add("watermarkSharedContent"); }
  if (s.endToEndEncryption != null) locked.add("endToEndEncryption");
  return locked;
}

/** The options with a label's settings over them (the server does the same when saving). */
export function withLabel(options: MeetingOptions, label: MeetingLabel): MeetingOptions {
  const s = label.settings;
  return {
    ...options, labelId: label.id,
    lobbyBypass: s.lobbyBypass ?? options.lobbyBypass,
    presenters: s.presenters ?? options.presenters,
    recorders: s.recorders ?? options.recorders,
    recordAutomatically: s.recordAutomatically ?? options.recordAutomatically,
    preventCopying: s.preventCopying ?? options.preventCopying,
    allowForwarding: s.preventCopying === true ? false : options.allowForwarding,
    watermarkVideo: s.watermark ?? options.watermarkVideo,
    watermarkSharedContent: s.watermark ?? options.watermarkSharedContent,
    endToEndEncryption: s.endToEndEncryption ?? options.endToEndEncryption,
  };
}
