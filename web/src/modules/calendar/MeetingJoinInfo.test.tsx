import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const joinInfo = vi.fn();
const renewJoinInfo = vi.fn();
vi.mock("../../api/meetings", () => ({ meetingsApi: { joinInfo: (id: string) => joinInfo(id), renewJoinInfo: (id: string) => renewJoinInfo(id) } }));
const writeText = vi.fn((_text: string) => Promise.resolve());
beforeEach(() => Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); window.history.replaceState(null, "", "/"); sessionStorage.clear(); });

const { CopyMeetingLink } = await import("./CopyMeetingLink");
const { MeetingJoinInfoButton } = await import("./MeetingJoinInfo");
const { takeMeetingSecret } = await import("./meetingSecret");
const secret = "Ab3".repeat(10);
const link = `https://chat.test/meet/123456789012#k=${secret}`;
const open = () => {
  render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><MeetingJoinInfoButton meetingId="m1" title="Plan" /></QueryClientProvider>);
  fireEvent.click(screen.getByRole("button", { name: "Joining information" }));
};

describe("sharing a meeting (T-1000)", () => {
  it("copies the link the server gives, asked for on the click", async () => {
    joinInfo.mockResolvedValue({ joinCode: "123456789012", link, passcode: null, canRenew: false });
    render(<CopyMeetingLink meetingId="m1" />);
    expect(joinInfo).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Copy link" }));
    expect((await screen.findByRole("status")).textContent).toBe("Meeting link copied");
    expect(writeText).toHaveBeenCalledWith(link);
  });

  it("says so when the link could not be copied", async () => {
    joinInfo.mockRejectedValue(new Error("offline"));
    render(<CopyMeetingLink meetingId="m1" />);
    fireEvent.click(screen.getByRole("button", { name: "Copy link" }));
    expect((await screen.findByRole("status")).textContent).toBe("The link could not be copied. Try again.");
  });

  it("shows an organiser the ID and passcode again, and renews them only once they agree", async () => {
    joinInfo.mockResolvedValue({ joinCode: "123456789012", link, passcode: "Ab3dEf", canRenew: true });
    renewJoinInfo.mockResolvedValue({ joinCode: "987654321098", link: "https://chat.test/meet/987654321098#k=New", passcode: "Zz9yYx", canRenew: true });
    open();
    expect(await screen.findByText("Ab3dEf")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Renew ID, passcode and link" }));
    expect(renewJoinInfo).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Renew and send" }));
    expect(await screen.findByText("Zz9yYx")).toBeTruthy();
    expect(screen.getByText("987 654 321 098")).toBeTruthy();
    expect(screen.queryByText("Ab3dEf")).toBeNull();
  });

  it("offers no passcode and no renewal to the others", async () => {
    joinInfo.mockResolvedValue({ joinCode: "123456789012", link: "https://chat.test/meet/123456789012", passcode: null, canRenew: false });
    open();
    expect(await screen.findByText(/asks people who were not invited for the passcode/)).toBeTruthy();
    expect(screen.queryByText("Passcode")).toBeNull();
    expect(screen.queryByRole("button", { name: "Renew ID, passcode and link" })).toBeNull();
  });

  it("takes the secret out of the address bar before the app starts", async () => {
    window.history.replaceState(null, "", `/meet/123456789012#k=${secret}`);
    takeMeetingSecret();
    expect(window.location.href).not.toContain(secret);
    expect(window.location.pathname).toBe("/meet/123456789012");
    expect(sessionStorage.getItem("bc.meet.123456789012")).toBe(secret);
    window.history.replaceState(null, "", "/settings#theme");
    takeMeetingSecret();
    await waitFor(() => expect(window.location.hash).toBe("#theme"));
  });
});
