import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChannelFolders, MoveToFolder } from "./ChannelFolders";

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

  it("renames a folder and moves a file to another folder or the top", async () => {
    const onRename = vi.fn().mockResolvedValue(undefined);
    render(<ChannelFolders folders={folders} current={null} onOpen={vi.fn()} onRename={onRename} />);
    fireEvent.click(screen.getAllByRole("button", { name: "files.renameFolder" })[0]!);
    fireEvent.change(screen.getByRole("textbox", { name: "files.folderName" }), { target: { value: "Plans 2027" } });
    fireEvent.click(screen.getByRole("button", { name: "posts.saveTab" }));
    await waitFor(() => expect(onRename).toHaveBeenCalledWith("a", "Plans 2027"));
    cleanup();

    const onMove = vi.fn().mockResolvedValue(undefined);
    render(<MoveToFolder fileName="plan.pdf" folders={folders} current="a" onMove={onMove} />);
    const select = screen.getByRole("combobox", { name: "files.moveTo" });
    expect(Array.from(select.querySelectorAll("option")).map((option) => option.textContent)).toEqual(["files.top", "Notes", "Plans", "Plans / Q1"]);
    fireEvent.change(select, { target: { value: "b" } });
    expect(onMove).toHaveBeenCalledWith("b");
    fireEvent.change(select, { target: { value: "" } });
    expect(onMove).toHaveBeenLastCalledWith(null);
  });
});
