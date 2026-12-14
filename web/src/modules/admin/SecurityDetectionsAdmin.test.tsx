import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const { list } = vi.hoisted(() => ({ list: vi.fn() }));
vi.mock("../../api/securityDetections", async (original) => ({ ...(await original<object>()), securityDetectionsApi: { list } }));
vi.mock("../../api/client", () => ({ ApiError: class extends Error { title = ""; } }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });
const { SecurityDetectionsAdmin } = await import("./SecurityDetectionsAdmin");
const { detectionsCsv } = await import("../../api/securityDetections");

const items = [
  { id: "d1", kind: 3, at: "2026-12-14T08:00:00Z", userId: null, userName: null, subject: "Scraper", detail: "python-requests/2.32", conversationId: null, callId: "c1" },
  { id: "d2", kind: 0, at: "2026-12-13T08:00:00Z", userId: "u1", userName: "Alice", subject: "=run.exe", detail: null, conversationId: "k1", callId: null },
];

describe("security detections (T-525)", () => {
  it("counts by kind, lists newest first, filters by kind and downloads CSV", async () => {
    list.mockResolvedValue({ counts: [{ kind: 0, count: 1 }, { kind: 1, count: 0 }, { kind: 2, count: 0 }, { kind: 3, count: 1 }], items, truncated: false });
    const created = vi.fn(() => "blob:x");
    Object.assign(URL, { createObjectURL: created, revokeObjectURL: vi.fn() });
    render(<QueryClientProvider client={new QueryClient()}><SecurityDetectionsAdmin /></QueryClientProvider>);
    expect(await screen.findByText("Scraper")).toBeTruthy();
    expect(screen.getByText("python-requests/2.32")).toBeTruthy();
    expect(screen.getAllByRole("row")[1]!.textContent).toContain("admin.detections.kinds.blockedBot");
    // The period ends after the chosen last day.
    const [, from, to] = list.mock.calls[0]!;
    expect(new Date(to).getTime() - new Date(from).getTime()).toBe(31 * 86_400_000);
    fireEvent.change(screen.getByLabelText("admin.detections.kind"), { target: { value: "0" } });
    await waitFor(() => expect(list).toHaveBeenLastCalledWith(0, from, to));
    await screen.findByText("Scraper");
    fireEvent.click(screen.getByRole("button", { name: "admin.detections.download" }));
    expect(created).toHaveBeenCalled();
  });

  it("writes CSV that a spreadsheet will not run", () => {
    const csv = detectionsCsv(items, (kind) => `k${kind}`);
    expect(csv.split("\r\n")[0]).toBe("time,kind,person,subject,detail,chat,call");
    expect(csv).toContain("2026-12-13T08:00:00Z,k0,Alice,'=run.exe,,k1,");
    expect(detectionsCsv([{ ...items[0]!, subject: 'Say "hi", bot' }], String)).toContain('"Say ""hi"", bot"');
  });
});
