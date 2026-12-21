import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import type { Me } from "../../api/types";
import { useSession } from "../../store/session";

const mails = vi.fn();
const saveMails = vi.fn();
vi.mock("../../api/webinars", async (original) => ({
  ...(await original<typeof import("../../api/webinars")>()),
  webinarsApi: { mails: (...a: unknown[]) => mails(...a), saveMails: (...a: unknown[]) => saveMails(...a) },
}));
const { WebinarMails } = await import("./WebinarMails");
afterEach(() => { cleanup(); vi.clearAllMocks(); act(() => useSession.setState({ me: null })); });

const show = () => render(<QueryClientProvider client={new QueryClient()}><WebinarMails meetingId="m1" title="Launch" /></QueryClientProvider>);

describe("wording a webinar's registrant mails (T-655)", () => {
  it("words one kind, previews it with the usual subject until changed, and saves every kind together", async () => {
    act(() => useSession.setState({ me: { eventEmailEditing: true } as Me }));
    mails.mockResolvedValue({ pending: { subject: "We got it", body: null } });
    saveMails.mockImplementation((_: string, all: object) => Promise.resolve(all));
    show();
    const preview = () => screen.getByRole("region", { name: "Preview" }).textContent;
    await waitFor(() => expect(preview()).toBe("From: BlueChatInvitation: Launch"));
    fireEvent.change(screen.getByRole("combobox", { name: "Email type" }), { target: { value: "reminder" } });
    fireEvent.change(screen.getByRole("textbox", { name: "Subject" }), { target: { value: "See you soon" } });
    fireEvent.change(screen.getByRole("textbox", { name: "Message" }), { target: { value: "Bring questions" } });
    // T-875: the sender's name.
    fireEvent.change(screen.getByRole("textbox", { name: "Sender name" }), { target: { value: "Acme Events" } });
    expect(preview()).toBe("From: Acme EventsSee you soonBring questions");
    fireEvent.click(screen.getByRole("button", { name: "Save emails" }));
    await waitFor(() => expect(saveMails).toHaveBeenCalledWith("m1", {
      pending: { subject: "We got it", body: null }, reminder: { subject: "See you soon", body: "Bring questions", senderName: "Acme Events" },
    }));
    expect(await screen.findByRole("status")).toBeTruthy();
  });

  it("keeps the fields shut when the events policy takes editing away", async () => {
    act(() => useSession.setState({ me: { eventEmailEditing: false } as Me }));
    mails.mockResolvedValue({});
    show();
    expect(await screen.findByText(/policy doesn't allow editing event emails/)).toBeTruthy();
    expect((screen.getByRole("textbox", { name: "Subject" }) as HTMLInputElement).disabled).toBe(true);
    expect(screen.queryByRole("button", { name: "Save emails" })).toBeNull();
  });
});
