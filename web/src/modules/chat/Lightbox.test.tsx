import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const { fileObjectUrl } = vi.hoisted(() => ({ fileObjectUrl: vi.fn((id: string) => Promise.resolve(`blob:${id}`)) }));
vi.mock("../../api/tus", () => ({ fileObjectUrl, uploadFile: vi.fn() }));
vi.mock("../../api/client", () => ({ api: {}, ApiError: class ApiError extends Error {} }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);
const { ChatWorkspace } = await import("./ChatWorkspace");

const picture = (fileId: string, name: string) => ({ fileId, name, size: 10, contentType: "image/png", inline: true });

describe("image viewer (T-317)", () => {
  it("opens an image of the chat, walks to the others, shows the message and closes with Escape", async () => {
    window.URL.revokeObjectURL = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "c", title: "Chat" }]} selectedId="c" messages={[
      { id: "m1", author: "Ann", text: "", files: [], own: false, attachments: [picture("f1", "one.png")] },
      { id: "m2", author: "Bob", text: "notes", files: [], own: true, attachments: [picture("f2", "two.png"), { ...picture("f3", "doc.pdf"), contentType: "application/pdf" }] },
    ]} />);
    fireEvent.click((await screen.findAllByRole("button", { name: "files.viewImage" }))[0]!);
    const viewer = await screen.findByRole("dialog", { name: "files.viewer" });
    await waitFor(() => expect(viewer.querySelector("img")?.getAttribute("src")).toBe("blob:f1"));
    expect(screen.getByRole("button", { name: "files.viewerPrevious" })).toHaveProperty("disabled", true);
    fireEvent.keyDown(window, { key: "ArrowRight" });
    await waitFor(() => expect(viewer.querySelector("img")?.getAttribute("src")).toBe("blob:f2"));
    expect(screen.getByRole("button", { name: "files.viewerNext" })).toHaveProperty("disabled", true);

    const scrolled = vi.fn();
    document.getElementById("bc-msg-m2")!.scrollIntoView = scrolled;
    fireEvent.click(screen.getByRole("button", { name: "files.showMessage" }));
    expect(scrolled).toHaveBeenCalled();
    expect(screen.queryByRole("dialog")).toBeNull();

    fireEvent.click((await screen.findAllByRole("button", { name: "files.viewImage" }))[1]!);
    await screen.findByRole("dialog");
    fireEvent.keyDown(window, { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
  });
});
