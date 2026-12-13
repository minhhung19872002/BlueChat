import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { list: vi.fn(), add: vi.fn(), remove: vi.fn(), image: vi.fn() };
vi.mock("../../api/brandedReactions", async (original) => ({ ...(await original<typeof import("../../api/brandedReactions")>()), brandedReactionsApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { BrandedReactionsAdmin } = await import("./BrandedReactionsAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><BrandedReactionsAdmin canEdit={canEdit} /></QueryClientProvider>);

describe("branded meeting reactions admin (T-341)", () => {
  it("adds an image under a name and deletes one after confirming", async () => {
    api.list.mockResolvedValue([{ id: "r1", name: "rocket", key: "r1" }]);
    api.image.mockResolvedValue("blob:r1");
    api.add.mockResolvedValue({ id: "r2", name: "cheer", key: "r2" });
    api.remove.mockResolvedValue(undefined);
    show();
    expect(await screen.findByText("rocket")).toBeTruthy();
    const file = new File([new Uint8Array([0x89, 0x50])], "cheer.png", { type: "image/png" });
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: " cheer " } });
    fireEvent.change(screen.getByLabelText("Image"), { target: { files: [file] } });
    fireEvent.click(screen.getByRole("button", { name: "Add reaction" }));
    await waitFor(() => expect(api.add).toHaveBeenCalledWith("cheer", file));

    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(api.remove).toHaveBeenCalledWith("r1"));
    confirm.mockRestore();
  });

  it("only shows them to those who cannot edit", async () => {
    api.list.mockResolvedValue([{ id: "r1", name: "rocket", key: "r1" }]);
    api.image.mockResolvedValue("blob:r1");
    show(false);
    expect(await screen.findByText("rocket")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Add reaction" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Delete" })).toBeNull();
  });
});
