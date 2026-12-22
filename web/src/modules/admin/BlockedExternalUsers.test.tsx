import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const policies = { blockedExternalUsers: vi.fn(), setBlockedExternalUsers: vi.fn((value: unknown) => Promise.resolve(value)) };
vi.mock("../../api/policies", async (original) => ({ ...(await original<typeof import("../../api/policies")>()), policiesApi: policies }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { BlockedExternalUsers } = await import("./BlockedExternalUsers");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><BlockedExternalUsers canEdit={canEdit} /></QueryClientProvider>);

describe("blocked external users (T-899)", () => {
  it("is off at first; turned on, people are blocked and unblocked by address", async () => {
    policies.blockedExternalUsers.mockResolvedValue({ enabled: false, addresses: [] });
    show();
    const toggle = await screen.findByRole("checkbox");
    expect((toggle as HTMLInputElement).checked).toBe(false);
    expect(screen.queryByLabelText("E-mail address")).toBeNull();
    fireEvent.click(toggle);
    fireEvent.change(await screen.findByLabelText("E-mail address"), { target: { value: "spam@other.test" } });
    fireEvent.click(screen.getByRole("button", { name: "Block" }));
    await waitFor(() => expect(policies.setBlockedExternalUsers).toHaveBeenLastCalledWith({ enabled: true, addresses: ["spam@other.test"] }));
    fireEvent.click(await screen.findByRole("button", { name: "Unblock spam@other.test" }));
    await waitFor(() => expect(policies.setBlockedExternalUsers).toHaveBeenLastCalledWith({ enabled: true, addresses: [] }));
  });

  it("only shows the list to those who cannot change it", async () => {
    policies.blockedExternalUsers.mockResolvedValue({ enabled: true, addresses: ["spam@other.test"] });
    show(false);
    expect(await screen.findByText("spam@other.test")).toBeTruthy();
    expect(screen.queryByRole("button")).toBeNull();
  });
});
