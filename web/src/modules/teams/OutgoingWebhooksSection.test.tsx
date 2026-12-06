import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { list: vi.fn(), create: vi.fn(), remove: vi.fn() };
vi.mock("../../api/webhooks", () => ({ outgoingWebhooksApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { OutgoingWebhooksSection } = await import("./OutgoingWebhooksSection");
const show = (canManage: boolean) => render(<QueryClientProvider client={new QueryClient()}>
  <OutgoingWebhooksSection teamId="t1" canManage={canManage} /></QueryClientProvider>);

describe("outgoing webhooks section", () => {
  it("lets owners add one over HTTPS and shows its key once", async () => {
    api.list.mockResolvedValue([{ id: "w1", teamId: "t1", name: "Echo", description: "Says pong", callbackUrl: "https://x", createdAt: "" }]);
    api.create.mockResolvedValue({ id: "w2", teamId: "t1", name: "Deploy", description: null, callbackUrl: "https://ci.test/hook", createdAt: "", key: "c2VjcmV0" });
    show(true);
    expect(await screen.findByText("@Echo")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Name (what people @mention)"), { target: { value: "Deploy" } });
    fireEvent.change(screen.getByLabelText("Service address (HTTPS)"), { target: { value: "http://ci.test/hook" } });
    expect((screen.getByRole("button", { name: "Add outgoing webhook" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(screen.getByLabelText("Service address (HTTPS)"), { target: { value: "https://ci.test/hook" } });
    fireEvent.click(screen.getByRole("button", { name: "Add outgoing webhook" }));
    expect(((await screen.findByRole("textbox", { name: "Key" })) as HTMLInputElement).value).toBe("c2VjcmV0");
    expect(api.create).toHaveBeenCalledWith("t1", "Deploy", null, "https://ci.test/hook");
  });

  it("only lists them for members", async () => {
    api.list.mockResolvedValue([{ id: "w1", teamId: "t1", name: "Echo", description: null, callbackUrl: "https://x", createdAt: "" }]);
    show(false);
    expect(await screen.findByText("@Echo")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Add outgoing webhook" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Delete" })).toBeNull();
  });
});
