import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
vi.mock("../../presence/PresenceDot", () => ({ PresenceDot: () => null }));
vi.mock("../../presence/PersonCard", () => ({ PersonName: ({ name }: { name: string }) => <span>{name}</span> }));
const { api } = vi.hoisted(() => ({ api: { pinnedMessage: vi.fn(), chatFiles: vi.fn(), chatLinks: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
const { tus } = vi.hoisted(() => ({ tus: { fileObjectUrl: vi.fn().mockResolvedValue("blob:file") } }));
vi.mock("../../api/tus", () => tus);
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { ChatDetailsPane } = await import("./ChatDetailsPane");
const person = (i: number) => ({ userId: `u${i}`, displayName: `Person ${i}`, email: null, role: 0, isGuest: false });

describe("chat details pane (T-749)", () => {
  it("shows seven people, the pinned message and what was shared, newest first", async () => {
    api.pinnedMessage.mockResolvedValue({ message: { id: "m1", sequence: 4, senderId: "u1", bodyText: "Agenda here" }, pinnedBy: "u1", pinnedAt: "" });
    api.chatFiles.mockResolvedValue([{ fileId: "f1", name: "plan.docx", size: 1, contentType: "", inline: false, messageId: "m2", sequence: 5, sentBy: "u2", sentAt: "2026-12-01T00:00:00Z" }]);
    api.chatLinks.mockResolvedValue([{ url: "https://example.test", messageId: "m3", sequence: 6, conversationId: "c", sentBy: "u2", sentAt: "2026-12-02T00:00:00Z" }]);
    const onJump = vi.fn(); const onSeeAllPeople = vi.fn(); const onSeeShared = vi.fn(); const onClose = vi.fn();
    render(<QueryClientProvider client={new QueryClient()}>
      <ChatDetailsPane conversationId="c" members={[1, 2, 3, 4, 5, 6, 7, 8, 9].map(person)} onClose={onClose} onSeeAllPeople={onSeeAllPeople}
        onSeeShared={onSeeShared} onJump={onJump} /></QueryClientProvider>);
    expect(screen.getByText("Person 7")).toBeTruthy();
    expect(screen.queryByText("Person 8")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "chat.details.seeAll" }));
    expect(onSeeAllPeople).toHaveBeenCalled();
    fireEvent.click(await screen.findByRole("button", { name: /Agenda here/ }));
    expect(onJump).toHaveBeenCalledWith(4, "m1");
    const items = await screen.findAllByRole("button", { name: /plan.docx|example.test/ });
    expect(items[0]!.textContent).toContain("example.test");
    fireEvent.click(screen.getByRole("button", { name: "chat.details.allFiles" }));
    expect(onSeeShared).toHaveBeenCalledWith("files");
    // "More options … to copy, download or view files and links".
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    fireEvent.click(screen.getAllByRole("button", { name: "chat.details.moreOptions" })[0]!);
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.details.copyLink" }));
    expect(writeText).toHaveBeenCalledWith("https://example.test");
    const open = vi.spyOn(window, "open").mockReturnValue(null);
    fireEvent.click(screen.getAllByRole("button", { name: "chat.details.moreOptions" })[1]!);
    fireEvent.click(screen.getByRole("menuitem", { name: "chat.details.view" }));
    await vi.waitFor(() => expect(open).toHaveBeenCalledWith("blob:file", "_blank", "noopener"));
    expect(tus.fileObjectUrl).toHaveBeenCalledWith("f1");
    fireEvent.keyDown(screen.getByRole("complementary"), { key: "Escape" });
    expect(onClose).toHaveBeenCalled();
  });
});
