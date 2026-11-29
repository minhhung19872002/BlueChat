import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChatWorkspace } from "./ChatWorkspace";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

describe("chat workspace", () => {
  it("explains when conversations are unavailable instead of showing an empty data set", () => {
    render(<ChatWorkspace conversations={[]} selectedId={null} messages={[]} unavailable />);
    expect(screen.getByRole("heading", { name: "chat.unavailableTitle" })).toBeTruthy();
    expect(screen.queryByRole("textbox")).toBeNull();
    expect(screen.queryByRole("button", { name: "composer.send" })).toBeNull();
  });

  it("filters the list and reports the chosen conversation", () => {
    const onSelect = vi.fn();
    render(<ChatWorkspace conversations={[{ id: "a", title: "Alpha" }, { id: "b", title: "Beta" }]} selectedId={null} messages={[]} onSelect={onSelect} />);
    fireEvent.change(screen.getByRole("textbox", { name: "chat.search" }), { target: { value: "bet" } });
    expect(screen.queryByRole("button", { name: "Alpha" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Beta" }));
    expect(onSelect).toHaveBeenCalledWith("b");
    fireEvent.change(screen.getByRole("textbox", { name: "chat.search" }), { target: { value: "missing" } });
    expect(screen.getByText("chat.noResults")).toBeTruthy();
  });
});
