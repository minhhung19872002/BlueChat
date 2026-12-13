import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const { list, review } = vi.hoisted(() => ({ list: vi.fn(), review: vi.fn() }));
vi.mock("../../api/messageReports", async (original) => ({ ...(await original<object>()), messageReportsApi: { list, review } }));
vi.mock("../../api/client", () => ({ ApiError: class extends Error { title = ""; } }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);
const { MessageReportsAdmin } = await import("./MessageReportsAdmin");

const report = { id: "r1", conversationId: "c", messageId: "m", reporterId: "u1", reporterName: "Ann", senderId: "u2", senderName: "Bob", reason: 1,
  note: "asks for a password", text: "Verify your password", status: 0, createdAt: "2026-12-13T05:00:00Z", reviewedBy: null, reviewedAt: null, reviewNote: null };

describe("reported messages (T-324)", () => {
  it("lists open reports and lets a compliance officer close one with a note", async () => {
    list.mockResolvedValue([report]);
    review.mockResolvedValue({ ...report, status: 2 });
    render(<QueryClientProvider client={new QueryClient()}><MessageReportsAdmin canEdit /></QueryClientProvider>);
    expect(await screen.findByText("Verify your password")).toBeTruthy();
    expect(list).toHaveBeenCalledWith(0);
    fireEvent.change(screen.getByRole("textbox", { name: "admin.reports.reviewNote" }), { target: { value: "sender warned" } });
    fireEvent.click(screen.getByRole("button", { name: "admin.reports.actioned" }));
    await waitFor(() => expect(review).toHaveBeenCalledWith("r1", 2, "sender warned"));
  });

  it("shows the list without review buttons to administrators", async () => {
    list.mockResolvedValue([report]);
    render(<QueryClientProvider client={new QueryClient()}><MessageReportsAdmin canEdit={false} /></QueryClientProvider>);
    expect(await screen.findByText("Verify your password")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "admin.reports.dismiss" })).toBeNull();
  });
});
