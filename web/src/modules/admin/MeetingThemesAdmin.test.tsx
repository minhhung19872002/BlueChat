import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const api = { list: vi.fn(), create: vi.fn(), remove: vi.fn(), setImage: vi.fn(), image: vi.fn(), applied: vi.fn() };
vi.mock("../../api/meetingThemes", async (original) => ({ ...(await original<typeof import("../../api/meetingThemes")>()), meetingThemesApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { MeetingThemesAdmin } = await import("./MeetingThemesAdmin");
const show = (canEdit = true) => render(<QueryClientProvider client={new QueryClient()}><MeetingThemesAdmin canEdit={canEdit} /></QueryClientProvider>);

describe("meeting themes admin (T-606)", () => {
  it("adds a theme with a colour, sets its logo and deletes it after confirming; the first applies by default", async () => {
    api.list.mockResolvedValue([{ id: "t1", name: "Blue", color: "#1d4ed8", logo: false, image: false }]);
    api.create.mockResolvedValue({ id: "t2", name: "Green", color: "#14532d", logo: false, image: false });
    api.setImage.mockResolvedValue({ id: "t1", name: "Blue", color: "#1d4ed8", logo: true, image: false });
    api.remove.mockResolvedValue(undefined);
    show();
    const blue = await screen.findByRole("listitem", { name: "Blue" });
    expect(within(blue).getByText(/Applied by default/)).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: " Green " } });
    fireEvent.change(screen.getByLabelText("Colour"), { target: { value: "#14532d" } });
    fireEvent.click(screen.getByRole("button", { name: "Add theme" }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith("Green", "#14532d"));

    const file = new File([new Uint8Array([0x89, 0x50])], "logo.png", { type: "image/png" });
    fireEvent.change(within(blue).getByLabelText("Logo"), { target: { files: [file] } });
    await waitFor(() => expect(api.setImage).toHaveBeenCalledWith("t1", "logo", file));

    const confirm = vi.spyOn(window, "confirm").mockReturnValue(true);
    fireEvent.click(within(blue).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(api.remove).toHaveBeenCalledWith("t1"));
    confirm.mockRestore();
  });

  it("only shows them to those who cannot edit, and stops adding at five", async () => {
    api.list.mockResolvedValue([1, 2, 3, 4, 5].map((n) => ({ id: `t${n}`, name: `Theme ${n}`, color: "#1d4ed8", logo: false, image: false })));
    show(false);
    expect(await screen.findByText("Theme 5")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Add theme" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Delete" })).toBeNull();
  });
});
