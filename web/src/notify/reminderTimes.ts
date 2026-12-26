/** Never, or how many minutes before a meeting starts (T-1005); the same as the server's MeetingReminders.Choices. */
export const REMINDERS = [-1, 10, 15, 30, 60, 120, 1440, 10080] as const;
export const DEFAULT_REMINDER = 15;
