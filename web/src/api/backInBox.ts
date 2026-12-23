/** Text that could not be sent goes back into its box, before anything written there since (BUG-175). */
export const backInBox = (unsent: string, typedSince: string): string => typedSince.trim() ? `${unsent} ${typedSince}` : unsent;
