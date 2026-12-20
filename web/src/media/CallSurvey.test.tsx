import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { rate } = vi.hoisted(() => ({ rate: vi.fn(() => Promise.resolve(true)) }));
vi.mock("../api/calls", () => ({ callsApi: { rate } }));
afterEach(() => { cleanup(); rate.mockClear(); });
const { CallSurvey, surveysOn } = await import("./CallSurvey");

describe("Rate My Call (T-803)", () => {
  it("sends thumbs down as 1 with the feedback, after a choice only", () => {
    const done = vi.fn();
    render(<CallSurvey callId="c1" onDone={done} />);
    const send = screen.getByRole("button", { name: "call.surveySend" }) as HTMLButtonElement;
    expect(send.disabled).toBe(true);
    expect(screen.queryByRole("textbox")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "call.surveyPoor" }));
    fireEvent.change(screen.getByRole("textbox"), { target: { value: "  Echo all along  " } });
    fireEvent.click(send);
    expect(rate).toHaveBeenCalledWith("c1", 1, "Echo all along");
    expect(done).toHaveBeenCalled();
  });

  it("sends nothing when dismissed, and thumbs up without feedback as 5", () => {
    const done = vi.fn();
    const { unmount } = render(<CallSurvey callId="c1" onDone={done} />);
    fireEvent.click(screen.getByRole("button", { name: "call.surveyDismiss" }));
    expect(rate).not.toHaveBeenCalled();
    expect(done).toHaveBeenCalledTimes(1);
    unmount();
    render(<CallSurvey callId="c2" onDone={done} />);
    fireEvent.click(screen.getByRole("button", { name: "call.surveyGood" }));
    fireEvent.click(screen.getByRole("button", { name: "call.surveySend" }));
    expect(rate).toHaveBeenCalledWith("c2", 5, null);
  });

  it("follows ReceiveSurveysMode and the person's own choice", () => {
    expect(surveysOn(undefined, undefined)).toBe(true);
    expect(surveysOn("Enabled", false)).toBe(true);
    expect(surveysOn("EnabledUserOverride", false)).toBe(false);
    expect(surveysOn("EnabledUserOverride", undefined)).toBe(true);
    expect(surveysOn("Disabled", true)).toBe(false);
  });
});
