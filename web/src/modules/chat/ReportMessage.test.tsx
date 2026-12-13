import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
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
    expect(onReport).toHaveBeenLastCalledWith("phishing", "asks for a password");
  });
});
