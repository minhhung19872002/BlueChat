import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactNode } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";

const api = vi.hoisted(() => ({ joinLink: vi.fn(), setJoinLink: vi.fn(), joinPreview: vi.fn(), joinByLink: vi.fn() }));
vi.mock("../../api/client", () => ({ api, ApiError: class ApiError extends Error { title = "problem"; } }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
import { JoinChatDialog, JoinLinkSetting, joinLinkUrl } from "./ChatJoinLink";

afterEach(() => { cleanup(); vi.clearAllMocks(); });
const wrap = (node: ReactNode) => render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{node}</QueryClientProvider>);

describe("group chat join links (T-642)", () => {
  it("turns the link on and shows its address to copy; a member whose policy does not allow it only sees a link already on", async () => {
    api.joinLink.mockResolvedValue({ on: false, token: null });
    api.setJoinLink.mockResolvedValue({ on: true, token: "a".repeat(32) });
    wrap(<JoinLinkSetting conversationId="c1" canChange />);
    fireEvent.click(await screen.findByRole("checkbox", { name: "joinLink.allow" }));
    await waitFor(() => expect(api.setJoinLink).toHaveBeenCalledWith("c1", true));
    expect((await screen.findByRole("textbox", { name: "joinLink.address" }) as HTMLInputElement).value).toBe(joinLinkUrl("a".repeat(32)));
    expect(joinLinkUrl("x")).toBe(`${window.location.origin}/chat?join=x`);
    // T-644: the same link as a QR code to scan.
    expect(screen.queryByRole("img", { name: "joinLink.qrLabel" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "joinLink.qr" }));
    expect(screen.getByRole("img", { name: "joinLink.qrLabel" }).querySelector("path")?.getAttribute("d")).toMatch(/^M4 4h1v1h-1z/);
    cleanup();

    api.joinLink.mockResolvedValue({ on: false, token: null });
    const { container } = wrap(<JoinLinkSetting conversationId="c2" canChange={false} />);
    await waitFor(() => expect(api.joinLink).toHaveBeenCalledWith("c2"));
    expect(container.querySelector(".bc-join-link")).toBeNull();
    cleanup();

    api.joinLink.mockResolvedValue({ on: true, token: "b".repeat(32) });
    wrap(<JoinLinkSetting conversationId="c3" canChange={false} />);
    expect(((await screen.findByRole("checkbox", { name: "joinLink.allow" })) as HTMLInputElement).disabled).toBe(true);
  });

  it("opening a link shows the chat and joins it; someone already in it opens it; a dead link says so", async () => {
    api.joinPreview.mockResolvedValue({ conversationId: "c1", title: "Lunch", people: ["Ann", "Bob"], count: 5, member: false });
    api.joinByLink.mockResolvedValue({ conversationId: "c1" });
    const onOpen = vi.fn();
    wrap(<JoinChatDialog token="t1" onOpen={onOpen} onClose={vi.fn()} />);
    expect(await screen.findByText("Lunch")).toBeTruthy();
    expect(screen.getByText("joinLink.peopleMore")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "joinLink.join" }));
    await waitFor(() => expect(onOpen).toHaveBeenCalledWith("c1"));
    expect(api.joinByLink).toHaveBeenCalledWith("t1");
    cleanup();

    api.joinPreview.mockResolvedValue({ conversationId: "c1", title: "Lunch", people: ["Ann"], count: 1, member: true });
    const open = vi.fn();
    wrap(<JoinChatDialog token="t1" onOpen={open} onClose={vi.fn()} />);
    fireEvent.click(await screen.findByRole("button", { name: "joinLink.open" }));
    expect(open).toHaveBeenCalledWith("c1");
    cleanup();

    api.joinPreview.mockRejectedValue(new Error("gone"));
    wrap(<JoinChatDialog token="t2" onOpen={vi.fn()} onClose={vi.fn()} />);
    expect((await screen.findByRole("alert")).textContent).toBe("joinLink.gone");
    expect(screen.queryByRole("button", { name: "joinLink.join" })).toBeNull();
  });
});
