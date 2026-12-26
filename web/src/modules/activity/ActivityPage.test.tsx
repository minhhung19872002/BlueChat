import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { activityTarget } from "../../api/activityTarget";
import ActivityPage from "./ActivityPage";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: Record<string, string>) => values?.name ? `${key}:${values.name}` : key, i18n: { language: "en" } }) }));
vi.mock("../../store/session", () => ({ useSession: (pick: (state: { settings: { timeZone: null; hourCycle: null } }) => unknown) => pick({ settings: { timeZone: null, hourCycle: null } }) }));
vi.mock("../../realtime/gateway", () => ({ onEvent: () => () => undefined }));
const { api } = vi.hoisted(() => ({ api: {
  activity: vi.fn(), activitySeen: vi.fn().mockResolvedValue({}), activityRead: vi.fn().mockResolvedValue({}), activityReadAll: vi.fn().mockResolvedValue({}),
  person: vi.fn().mockResolvedValue({ userId: "u1", displayName: "Ann Le", email: null, isGuest: false, department: null, jobTitle: null, managers: [], directReports: [] }),
} }));
vi.mock("../../api/client", () => ({ api }));
afterEach(cleanup);

const entry = { id: "a1", kind: 0, actorId: "u1", actorName: "Ann", conversationId: "c1", messageId: "m1", teamId: null, channelId: null, postId: null,
  preview: "xem giúp", place: "On call", detail: null, createdAt: "2026-11-30T08:00:00Z", read: false, sequence: 7 };

function Where() { return <p>at {useLocation().pathname + useLocation().search}</p>; }

describe("activity page", () => {
  it("marks the feed seen, reads an entry when chosen and opens it in context", async () => {
    api.activity.mockResolvedValue([entry]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/activity"]}><Routes>
      <Route path="/activity" element={<ActivityPage />} /><Route path="/chat" element={<Where />} /></Routes></MemoryRouter></QueryClientProvider>);
    await waitFor(() => expect(api.activitySeen).toHaveBeenCalled());
    fireEvent.click(await screen.findByRole("button", { name: /activity.text.mention:Ann/ }));
    await waitFor(() => expect(api.activityRead).toHaveBeenCalledWith("a1", true));
    // Who did it opens their profile card (T-344).
    fireEvent.click(screen.getByRole("button", { name: "person.open:Ann" }));
    expect(await screen.findByRole("dialog", { name: "person.card:Ann Le" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "person.close" }));
    fireEvent.click(screen.getByRole("button", { name: "activity.open" }));
    expect(await screen.findByText("at /chat?c=c1&s=7&m=m1")).toBeTruthy();
  });

  it("leads channel entries to the post and team entries to the team", () => {
    expect(activityTarget({ ...entry, conversationId: "p1", teamId: "t1", channelId: "ch1", postId: "p1" })).toBe("/teams?team=t1&channel=ch1&post=p1");
    expect(activityTarget({ ...entry, kind: 7, conversationId: null, messageId: null, sequence: null, teamId: "t1" })).toBe("/teams?team=t1");
    // Made someone's delegate (T-530): to the settings that list whose calls I take.
    expect(activityTarget({ ...entry, kind: 17, conversationId: null, messageId: null, sequence: null })).toBe("/settings");
    // A recap shared with me (T-881): that recap.
    expect(activityTarget({ ...entry, kind: 23, conversationId: null, messageId: null, sequence: null, meetingId: "m9" })).toBe("/calendar?recap=m9");
    // A recording shared with me (T-883): its player.
    expect(activityTarget({ ...entry, kind: 25, conversationId: null, messageId: null, sequence: null, recordingId: "r7" })).toBe("/recordings/r7");
    // Someone asked for my recap (T-882): the recap, where I answer.
    // Mentioned in a meeting's notes (T-982).
    expect(activityTarget({ ...entry, kind: 0, conversationId: "c1", messageId: null, sequence: null, meetingId: "m9" })).toBe("/calendar?notes=m9");
    expect(activityTarget({ ...entry, kind: 24, conversationId: null, messageId: null, sequence: null, meetingId: "m9" })).toBe("/calendar?recap=m9");
  });

  it("shows an app's notification with its name, reason and preview, and opens the chat it is about (T-090)", async () => {
    const app = { ...entry, id: "a2", kind: 14, actorName: "HelpBot", messageId: null, sequence: null, place: null, detail: "Ticket assigned", preview: "Printer on floor 3" };
    expect(activityTarget(app)).toBe("/chat?c=c1");
    api.activity.mockResolvedValue([app]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/activity"]}><Routes>
      <Route path="/activity" element={<ActivityPage />} /></Routes></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByRole("button", { name: /activity.text.appNotification:HelpBot/ })).toBeTruthy();
    expect(screen.getAllByText(/Printer on floor 3/).length).toBeGreaterThan(0);
  });

  it("tells the organiser how an invitee answered, with their note, and opens the calendar (T-549)", async () => {
    const answered = { ...entry, id: "a3", kind: 18, messageId: null, sequence: null, place: null, detail: "3|Planning", preview: "Away that day" };
    expect(activityTarget(answered)).toBe("/calendar");
    api.activity.mockResolvedValue([answered]);
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/activity"]}><Routes>
      <Route path="/activity" element={<ActivityPage />} /></Routes></MemoryRouter></QueryClientProvider>);
    expect(await screen.findByRole("button", { name: /activity.text.meetingDeclined:Ann/ })).toBeTruthy();
    expect(screen.getAllByText(/Away that day/).length).toBeGreaterThan(0);
  });
});
