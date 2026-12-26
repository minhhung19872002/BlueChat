import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const request = vi.fn();
vi.mock("../../api/client", () => ({ request: (...args: unknown[]) => request(...args), ApiError: class extends Error { title = ""; } }));
vi.mock("../../config", () => ({ config: () => ({ apiUrl: "" }) }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { default: RecordingPage } = await import("./RecordingPage");

const show = () => render(<QueryClientProvider client={new QueryClient()}><MemoryRouter initialEntries={["/recordings/r1"]}>
  <Routes><Route path="/recordings/:id" element={<RecordingPage />} /></Routes></MemoryRouter></QueryClientProvider>);
const expiresAt = new Date(Date.now() + 10 * 86_400_000).toISOString();
const recording = (extra: object) => ({ id: "r1", callId: "c1", conversationId: "m1", status: 2, startedAt: "2026-12-15T08:00:00Z", endedAt: null,
  durationMs: 60000, expiresAt, manifest: { version: 1, durationMs: 60000, streams: [], events: [] }, ...extra });

describe("a recording's expiration (T-871)", () => {
  it("lets whoever manages it extend it by 30 days from its expiry, or remove the expiration", async () => {
    request.mockImplementation((method: string, _url: string, body?: { expiresAt: string | null }) =>
      Promise.resolve(method === "GET" ? recording({ managesExpiry: true }) : recording({ managesExpiry: true, expiresAt: body!.expiresAt })));
    show();
    const box = await screen.findByRole("group", { name: "Expiration" });
    fireEvent.change(within(box).getByLabelText("Extend by"), { target: { value: "30" } });
    await waitFor(() => expect(request).toHaveBeenCalledWith("PUT", "/api/v1/recordings/r1/expiry", expect.anything()));
    const sent = new Date((request.mock.calls.find((c) => c[0] === "PUT")![2] as { expiresAt: string }).expiresAt).getTime();
    expect(Math.round((sent - new Date(expiresAt).getTime()) / 86_400_000)).toBe(30);
    fireEvent.click(await within(box).findByRole("button", { name: "Remove expiration" }));
    await waitFor(() => expect(request).toHaveBeenLastCalledWith("PUT", "/api/v1/recordings/r1/expiry", { expiresAt: null }));
    expect(await screen.findByText(/Doesn't expire/)).toBeTruthy();
  });

  it("shows no controls to someone who only watches it", async () => {
    request.mockResolvedValue(recording({ managesExpiry: false }));
    show();
    await screen.findByRole("heading", { level: 1 });
    expect(screen.queryByRole("group", { name: "Expiration" })).toBeNull();
  });

  it("lets whoever manages it share it with people (T-883)", async () => {
    request.mockImplementation((method: string, url: string) =>
      Promise.resolve(url.startsWith("/api/v1/people") ? [{ userId: "u-cat", displayName: "Cat Tran", email: "cat@x.test" }]
        : url.endsWith("/shares") && method === "GET" ? []
        : method === "GET" ? recording({ managesExpiry: true }) : 1));
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Share" }));
    const box = screen.getByRole("group", { name: "Share" });
    fireEvent.change(within(box).getByRole("textbox"), { target: { value: "cat" } });
    fireEvent.click(await within(box).findByText("Cat Tran"));
    fireEvent.click(within(box).getByRole("button", { name: "Share" }));
    expect(await screen.findByText("Shared. 1 new person can watch the recording.")).toBeTruthy();
    expect(request).toHaveBeenCalledWith("POST", "/api/v1/recordings/r1/shares", { userIds: ["u-cat"] });
  });

  it("lists who it is shared with and stops sharing with one of them or all (T-921)", async () => {
    let shared = [{ userId: "u-ben", displayName: "Ben" }, { userId: "u-cat", displayName: "Cat" }, { userId: "u-dan", displayName: "Dan" }];
    request.mockImplementation((method: string, url: string) => {
      if (method === "DELETE") shared = url.endsWith("/shares") ? [] : shared.filter((p) => !url.endsWith(p.userId));
      return Promise.resolve(url.includes("/shares") ? shared : recording({ managesExpiry: true }));
    });
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Share" }));
    fireEvent.click(await screen.findByRole("button", { name: "Stop sharing with Cat" }));
    await waitFor(() => expect(screen.queryByText("Cat")).toBeNull());
    expect(request).toHaveBeenCalledWith("DELETE", "/api/v1/recordings/r1/shares/u-cat");
    expect(confirm).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Stop sharing with everyone" }));
    await waitFor(() => expect(screen.queryByRole("region", { name: "Shared with" })).toBeNull());
    expect(request).toHaveBeenCalledWith("DELETE", "/api/v1/recordings/r1/shares");
    confirm.mockRestore();
  });

  it("deletes it to the recycle bin after confirming, and restores it from there (T-884)", async () => {
    let status = 2;
    request.mockImplementation((method: string) => {
      if (method === "DELETE") status = 6;
      if (method === "POST") status = 2;
      return Promise.resolve(recording({ managesExpiry: true, status, trashedAt: status === 6 ? "2026-12-21T00:00:00Z" : null }));
    });
    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    show();
    fireEvent.click(await screen.findByRole("button", { name: "Delete" }));
    expect(confirm).toHaveBeenCalled();
    expect(await screen.findByText(/This recording is in the recycle bin\. Restore it before January 20, 2027/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Restore" }));
    expect(await screen.findByRole("button", { name: "Delete" })).toBeTruthy();
    expect(request).toHaveBeenCalledWith("DELETE", "/api/v1/recordings/r1");
    expect(request).toHaveBeenCalledWith("POST", "/api/v1/recordings/r1/restore");
    confirm.mockRestore();
  });

  it("recovers an expired recording within 90 days, for those who manage it (T-886)", async () => {
    let status = 4;
    request.mockImplementation((method: string) => {
      if (method === "POST") status = 2;
      return Promise.resolve(recording({ managesExpiry: true, status, trashedAt: status === 4 ? "2026-12-21T00:00:00Z" : null }));
    });
    show();
    expect(await screen.findByText(/This recording has expired\. Recover it before March 21, 2027/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Restore" }));
    expect(await screen.findByRole("button", { name: "Delete" })).toBeTruthy();
    expect(request).toHaveBeenCalledWith("POST", "/api/v1/recordings/r1/restore");
  });
  it("tells a guest it has to be shared with them (T-888)", async () => {
    const { ApiError } = await import("../../api/client");
    const refused = Object.assign(new ApiError(403, "recording_guest_not_shared", "Forbidden"), { code: "recording_guest_not_shared",
      title: "Guests and people from other organisations can watch a recording only when it's shared with them." });
    request.mockRejectedValue(refused);
    show();
    expect(await screen.findByRole("heading", { name: /only when it's shared with them/ }, { timeout: 5000 })).toBeTruthy();
  });
});
