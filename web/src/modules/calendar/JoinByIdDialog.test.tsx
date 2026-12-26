import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "../../api/errors";
import "../../i18n";

const checkCode = vi.hoisted(() => vi.fn());
vi.mock("../../api/meetings", () => ({ meetingsApi: { checkCode: (code: string, passcode: string | null) => checkCode(code, passcode) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { JoinByIdDialog, meetingIdIn } = await import("./JoinByIdDialog");

function Landed() {
  const { pathname, state } = useLocation();
  return <p>{pathname} {JSON.stringify(state)}</p>;
}
const show = () => {
  const onClose = vi.fn();
  render(<MemoryRouter initialEntries={["/calendar"]}><Routes>
    <Route path="/calendar" element={<JoinByIdDialog onClose={onClose} />} /><Route path="/meet/:code" element={<Landed />} /></Routes></MemoryRouter>);
  return onClose;
};
const join = (id: string, passcode: string) => {
  fireEvent.change(screen.getByLabelText("Meeting ID or link"), { target: { value: id } });
  fireEvent.change(screen.getByLabelText("Passcode"), { target: { value: passcode } });
  fireEvent.click(screen.getByRole("button", { name: "Continue" }));
};

describe("Join with an ID (T-999)", () => {
  it("finds the ID however it is typed or pasted", () => {
    for (const text of ["123456789012", " 123 456 789 012 ", "123-456-789-012", "https://chat.example:8443/meet/123456789012?x=1", "Meeting ID: 123 456 789 012\nPasscode: Ab3dEf"]) {
      expect(meetingIdIn(text)).toBe("123456789012");
    }
    for (const text of ["", "12345678901", "1234567890123", "https://chat.example/meet/abc"]) expect(meetingIdIn(text)).toBeNull();
  });

  it("goes to the join page with the passcode, which is in no address", async () => {
    checkCode.mockResolvedValue(true);
    const onClose = show();
    join("https://chat.example/meet/123456789012", " Ab3dEf ");
    expect(await screen.findByText('/meet/123456789012 {"passcode":"Ab3dEf"}')).toBeTruthy();
    expect(checkCode).toHaveBeenCalledWith("123456789012", "Ab3dEf");
    expect(onClose).toHaveBeenCalled();
  });

  it("says the same for a wrong ID and a wrong passcode, and lets one try again", async () => {
    checkCode.mockRejectedValue(new ApiError(404, "meeting_not_found", "The meeting was not found."));
    show();
    join("123456789012", "wrong1");
    expect((await screen.findByRole("alert")).textContent).toBe("No meeting matches this ID and passcode. Check both in the invitation.");
    checkCode.mockRejectedValue(new ApiError(429, "rate_limited", "Too many tries."));
    join("123456789012", "wrong2");
    await waitFor(() => expect(screen.getByRole("alert").textContent).toBe("Too many tries."));
    join("12345", "x");
    expect(screen.getByRole("alert").textContent).toBe("A meeting ID has 12 digits.");
    expect(checkCode).toHaveBeenCalledTimes(2);
  });
});
