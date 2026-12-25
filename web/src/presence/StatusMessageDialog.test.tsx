import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../i18n";

const api = { me: vi.fn(), setMessage: vi.fn() };
vi.mock("../api/presence", () => ({ presenceApi: api }));
vi.mock("./presenceStore", () => ({ rememberPresence: vi.fn() }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });
const { StatusMessageDialog } = await import("./StatusMessageDialog");
const mine = (message: string | null, messageUntil: string | null) => ({ presence: { message, showMessageWhenMessaging: true }, messageUntil });

describe("status message dialog", () => {
  it("opens with the message that is set and keeps its time when only the words change (BUG-242)", async () => {
    const end = new Date(Date.now() + 5 * 3_600_000).toISOString();
    api.me.mockResolvedValue(mine("On site", end));
    api.setMessage.mockResolvedValue({ presence: {} });
    const onClose = vi.fn();
    render(<StatusMessageDialog open onClose={onClose} />);
    const text = screen.getByRole("textbox") as HTMLTextAreaElement;
    await waitFor(() => expect(text.value).toBe("On site"));
    fireEvent.change(text, { target: { value: "On site in Hue" } });
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(api.setMessage).toHaveBeenCalledWith("On site in Hue", end, true);
  });

  it("does not replace what is being typed, and stays open when it cannot be saved", async () => {
    let answer: (value: unknown) => void = () => undefined;
    api.me.mockReturnValue(new Promise((resolve) => { answer = resolve; }));
    api.setMessage.mockRejectedValue(new Error("http_503"));
    const onClose = vi.fn();
    render(<StatusMessageDialog open onClose={onClose} />);
    const text = screen.getByRole("textbox") as HTMLTextAreaElement;
    fireEvent.change(text, { target: { value: "New words" } });
    answer(mine("Old words", null));
    await Promise.resolve();
    expect(text.value).toBe("New words");
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    expect(await screen.findByRole("alert")).toBeTruthy();
    expect(onClose).not.toHaveBeenCalled();
  });
});
