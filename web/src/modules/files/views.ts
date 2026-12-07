/** The three ways the Files screen lists files (T-123); each has a label at files.view.<name>. */
export const FILE_VIEWS = ["recent", "sharedByMe", "inTeams"] as const;
export type FileView = (typeof FILE_VIEWS)[number];
