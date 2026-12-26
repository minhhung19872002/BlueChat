import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const audit = { list: vi.fn(), verify: vi.fn(), exportUrl: (f: Record<string, string>) => `/api/v1/admin/audit/export?${new URLSearchParams(f).toString()}` };
vi.mock("../../api/audit", () => ({ auditApi: audit }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { AuditAdmin } = await import("./AuditAdmin");
const row = (id: number, action: string) => ({ id, occurredAt: "2026-12-06T08:00:00Z", action, result: 0, userId: "u1", actor: "admin@acme.test", ip: null,
  entity: "policy", entityId: "p1", oldValue: null, newValue: null });

describe("audit log admin", () => {
  it("tells what one row changed, from which value, and from which address (T-962)", async () => {
    audit.list.mockResolvedValue([{ ...row(2, "policy.update"), ip: "10.0.0.7", oldValue: '{"guestAccess":true,"name":"All"}', newValue: '{"guestAccess":false,"name":"All"}' },
      { ...row(1, "team.create"), newValue: '{"owners":["a"]}' }]);
    render(<QueryClientProvider client={new QueryClient()}><AuditAdmin /></QueryClientProvider>);
    const [first, second] = await screen.findAllByRole("button", { name: "Details" });
    fireEvent.click(first!);
    expect(screen.getByText("IP address: 10.0.0.7")).toBeTruthy();
    expect(screen.getByText("guestAccess").closest("tr")!.textContent).toBe("guestAccesstruefalse");
    fireEvent.click(second!);
    expect(screen.queryByText("guestAccess")).toBeNull();
    expect(screen.getByText("IP address: not recorded")).toBeTruthy();
    expect(screen.getByText("owners").closest("tr")!.textContent).toBe('owners["a"]');
  });

  it("filters by action, loads older pages, offers the CSV and checks for tampering", async () => {
    audit.list.mockImplementation((_f: unknown, before?: number) => Promise.resolve(before ? [row(1, "policy.create")]
      : Array.from({ length: 100 }, (_, i) => row(200 - i, "policy.update"))));
    audit.verify.mockResolvedValue({ valid: true, checked: 1234, firstBrokenId: null });
    render(<QueryClientProvider client={new QueryClient()}><AuditAdmin /></QueryClientProvider>);
    expect((await screen.findAllByText("policy.update")).length).toBe(100);
    expect(screen.queryByRole("cell", { name: "guestAccess" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Load more" }));
    expect(await screen.findByText("policy.create")).toBeTruthy();
    expect(audit.list).toHaveBeenLastCalledWith({}, 101);
    fireEvent.change(screen.getByLabelText("Action"), { target: { value: " policy. " } });
    fireEvent.click(screen.getByRole("button", { name: "Show" }));
    await waitFor(() => expect(audit.list).toHaveBeenLastCalledWith({ action: "policy.", keyword: undefined, from: undefined, to: undefined }, undefined));
    // A keyword anywhere in the row (T-733).
    fireEvent.change(screen.getByLabelText("Keyword"), { target: { value: " 10.0.0.7 " } });
    fireEvent.click(screen.getByRole("button", { name: "Show" }));
    await waitFor(() => expect(audit.list).toHaveBeenLastCalledWith({ action: "policy.", keyword: "10.0.0.7", from: undefined, to: undefined }, undefined));
    expect(screen.getByRole("link", { name: "Download CSV" }).getAttribute("href")).toContain("action=policy.");
    fireEvent.click(screen.getByRole("button", { name: "Check for tampering" }));
    expect(await screen.findByText("The chain is intact (1234 rows checked).")).toBeTruthy();
  });
});
