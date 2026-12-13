/** The ways the Files screen lists files (T-123; shared with me T-362); each has a label at files.view.<name>. */
export const FILE_VIEWS = ["recent", "sharedWithMe", "sharedByMe", "inTeams"] as const;
export type FileView = (typeof FILE_VIEWS)[number];
