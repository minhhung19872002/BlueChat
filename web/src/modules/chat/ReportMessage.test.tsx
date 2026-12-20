import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { useSession } from "../../store/session";
import { ReportMessage } from "./ReportMessage";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

describe("report a message (T-324)", () => {
  it("sends the chosen reason and note, then says it was sent; a failure says so", async () => {
    const onReport = vi.fn().mockRejectedValueOnce(new Error("x")).mockResolvedValueOnce({});
    render(<ReportMessage onReport={onReport} />);
    fireEvent.click(screen.getByRole("button", { name: "report.open" }));
    fireEvent.change(screen.getByRole("combobox", { name: "report.reason" }), { target: { value: "phishing" } });
    fireEvent.change(screen.getByRole("textbox", { name: "report.note" }), { target: { value: "asks for a password" } });
    fireEvent.click(screen.getByRole("button", { name: "report.send" }));
    expect(await screen.findByRole("alert")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "report.send" }));
    await waitFor(() => expect(screen.getByRole("status").textContent).toBe("report.sent"));
    expect(onReport).toHaveBeenLastCalledWith("phishing", "asks for a password", []);
  });
});

describe("reporting as the messaging policy allows (T-641)", () => {
  it("names the meeting's participants chosen in Report participants (T-820)", async () => {
    const onReport = vi.fn().mockResolvedValue({});
    render(<ReportMessage call onReport={onReport} people={[{ userId: "b", displayName: "Bob" }, { userId: "c", displayName: "Cat" }]} />);
    fireEvent.click(screen.getByRole("button", { name: "report.openCall" }));
    expect(screen.getByRole("group", { name: "report.people" })).toBeTruthy();
    fireEvent.click(screen.getByRole("checkbox", { name: "Cat" }));
    fireEvent.click(screen.getByRole("button", { name: "report.send" }));
    await waitFor(() => expect(onReport).toHaveBeenCalledWith("spam", "", ["c"]));
  });

  it("offers only the reasons the policy allows, nothing when it allows none, and every reason for a call", () => {
    const before = useSession.getState().me;
    try {
      useSession.setState({ me: { ...(before ?? {}), reportSecurity: false } as NonNullable<typeof before> });
      const { rerender } = render(<ReportMessage onReport={vi.fn()} />);
      fireEvent.click(screen.getByRole("button", { name: "report.open" }));
      const options = () => [...screen.getByRole("combobox", { name: "report.reason" }).querySelectorAll("option")].map((o) => o.value);
      expect(options()).toEqual(["harmful", "other"]);
      rerender(<ReportMessage onReport={vi.fn()} call />);
      expect(options()).toHaveLength(4);
      useSession.setState({ me: { ...(before ?? {}), reportSecurity: false, reportCompliance: false } as NonNullable<typeof before> });
      rerender(<ReportMessage onReport={vi.fn()} />);
      expect(screen.queryByRole("button", { name: "report.open" })).toBeNull();
      rerender(<ReportMessage onReport={vi.fn()} call />);
      // Still open from before: a call is reported for any reason.
      expect(options()).toEqual(["spam", "phishing", "harmful", "other"]);
    } finally {
      useSession.setState({ me: before });
    }
  });
});
