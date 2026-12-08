import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import i18n from "../i18n";
import { ApiError } from "../api/errors";
import { FeedbackDialog } from "./FeedbackDialog";

const sendFeedback = vi.fn();
vi.mock("../api/client", () => ({ api: { sendFeedback: (body: unknown) => sendFeedback(body) } }));
Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(cleanup);
beforeEach(() => { sendFeedback.mockReset(); void i18n.changeLanguage("en"); });

describe("feedback for the administrators (P-CHAT-14)", () => {
  it("sends the kind, rating, area and text, and the sender only with consent", async () => {
    sendFeedback.mockResolvedValue({ id: "f1" });
    render(<FeedbackDialog onClose={() => undefined} />);
    expect((screen.getByRole("button", { name: "Send" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.click(screen.getByLabelText("Suggestion"));
    fireEvent.change(screen.getByLabelText("Your feedback"), { target: { value: "  A dark theme please " } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    await waitFor(() => expect(sendFeedback).toHaveBeenCalledTimes(1));
    expect(sendFeedback.mock.calls[0]![0]).toMatchObject({ kind: 2, rating: null, text: "A dark theme please", area: "chat", platform: "web", contactAllowed: false });
    expect(typeof (sendFeedback.mock.calls[0]![0] as { appVersion: unknown }).appVersion).toBe("string");
    expect(await screen.findByRole("status")).toBeTruthy();
  });

  it("says so when the hourly limit is reached", async () => {
    sendFeedback.mockRejectedValue(new ApiError(429, "feedback_too_many", "Too many"));
    render(<FeedbackDialog onClose={() => undefined} />);
    fireEvent.click(screen.getByLabelText(/My administrators may contact me/));
    fireEvent.change(screen.getByLabelText("Your feedback"), { target: { value: "Calls drop" } });
    fireEvent.click(screen.getByRole("button", { name: "Send" }));
    expect((await screen.findByRole("alert")).textContent).toMatch(/a lot of feedback/);
    expect(sendFeedback.mock.calls[0]![0]).toMatchObject({ kind: 1, contactAllowed: true });
  });
});
