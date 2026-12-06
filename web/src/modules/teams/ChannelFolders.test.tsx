import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChannelFolders } from "./ChannelFolders";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

const folders = [{ id: "a", name: "Plans", parentId: null }, { id: "b", name: "Q1", parentId: "a" }, { id: "c", name: "Notes", parentId: null }];

describe("channel folders (T-083)", () => {
  it("lists the folders here, opens one and shows the way back to the top", () => {
    const onOpen = vi.fn();
    const { rerender } = render(<ChannelFolders folders={folders} current={null} onOpen={onOpen} />);
    expect(screen.getAllByRole("listitem").map((item) => item.textContent?.trim())).toEqual(["Plans", "Notes"]);
    fireEvent.click(screen.getByRole("button", { name: "Plans" }));
    expect(onOpen).toHaveBeenCalledWith("a");
    rerender(<ChannelFolders folders={folders} current="b" onOpen={onOpen} />);
    expect(screen.getByRole("navigation").textContent).toBe("files.top / Plans / Q1");
    expect(screen.queryByRole("listitem")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "files.top" }));
    expect(onOpen).toHaveBeenLastCalledWith(null);
    expect(screen.queryByRole("button", { name: "files.newFolder" })).toBeNull();
  });

  it("makes a folder and says why one could not be removed", async () => {
    const onCreate = vi.fn().mockResolvedValue(undefined);
    const onDelete = vi.fn().mockRejectedValue(new Error("Empty the folder first."));
    render(<ChannelFolders folders={folders} current={null} onOpen={vi.fn()} onCreate={onCreate} onDelete={onDelete} />);
    fireEvent.click(screen.getByRole("button", { name: "files.newFolder" }));
    fireEvent.change(screen.getByRole("textbox", { name: "files.folderName" }), { target: { value: " Budget " } });
    fireEvent.click(screen.getByRole("button", { name: "files.createFolder" }));
    await waitFor(() => expect(onCreate).toHaveBeenCalledWith("Budget"));
    await waitFor(() => expect(screen.queryByRole("textbox", { name: "files.folderName" })).toBeNull());
    fireEvent.click(screen.getAllByRole("button", { name: "files.deleteFolder" })[0]!);
    expect(onDelete).toHaveBeenCalledWith("a");
    expect((await screen.findByRole("alert")).textContent).toBe("Empty the folder first.");
  });
});
