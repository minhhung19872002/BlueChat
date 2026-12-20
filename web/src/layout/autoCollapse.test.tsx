import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it } from "vitest";
import { useAutoCollapse } from "./autoCollapse";

function Bar({ enabled }: { enabled: boolean }) {
  const { collapsed, onClick, onMouseEnter } = useAutoCollapse(enabled);
  return <nav aria-label="bar" data-collapsed={collapsed} onClick={onClick} onMouseEnter={onMouseEnter}>
    <a href="#chat" onClick={(event) => event.preventDefault()}>Chat</a><span>gap</span>
  </nav>;
}

afterEach(cleanup);

describe("auto collapse app bar (T-775)", () => {
  it("folds after an app is selected and opens again when pointed at; does nothing when off", () => {
    render(<Bar enabled />);
    const bar = screen.getByRole("navigation");
    fireEvent.click(screen.getByText("gap"));
    expect(bar.dataset.collapsed).toBe("false");
    fireEvent.click(screen.getByText("Chat"));
    expect(bar.dataset.collapsed).toBe("true");
    fireEvent.mouseEnter(bar);
    expect(bar.dataset.collapsed).toBe("false");
    cleanup();
    render(<Bar enabled={false} />);
    fireEvent.click(screen.getByText("Chat"));
    expect(screen.getByRole("navigation").dataset.collapsed).toBe("false");
  });
});
