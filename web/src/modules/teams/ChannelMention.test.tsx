import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import { SafeHtml } from "../chat/SafeHtml";
import { ChannelCardContext, ChannelMention } from "./ChannelMention";

const html = '<p>Hello <span data-type="mention" data-id="channel">@Plans</span> and <span data-type="mention" data-id="team">@Project</span></p>';
const show = (card: React.ReactNode) => render(<ChannelCardContext.Provider value={card}><ChannelMention><SafeHtml html={html} /></ChannelMention></ChannelCardContext.Provider>);
afterEach(() => { cleanup(); vi.useRealTimers(); });

describe("the channel card on a mention of the channel (T-739)", () => {
  it("opens under the pointer, stays while the pointer is on it, and closes after", () => {
    vi.useFakeTimers();
    show(<div role="dialog">card</div>);
    fireEvent.mouseOver(screen.getByText("@Project"));
    expect(screen.queryByRole("dialog")).toBeNull();
    fireEvent.mouseOver(screen.getByText("@Plans"));
    const card = screen.getByRole("dialog").parentElement!;
    fireEvent.mouseOut(screen.getByText("@Plans"));
    fireEvent.mouseEnter(card);
    act(() => { vi.advanceTimersByTime(1000); });
    expect(screen.getByRole("dialog")).toBeTruthy();
    fireEvent.mouseLeave(card);
    act(() => { vi.advanceTimersByTime(1000); });
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("opens from the keyboard, lets it into the card, and closes with Escape", () => {
    show(<div role="dialog"><button type="button">Get link</button></div>);
    const mention = screen.getByRole("button", { name: "@Plans" });
    act(() => { mention.focus(); });
    act(() => { screen.getByRole("button", { name: "Get link" }).focus(); });
    expect(screen.getByRole("dialog")).toBeTruthy();
    fireEvent.keyDown(screen.getByRole("button", { name: "Get link" }), { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("leaves the text alone where the page has no card", () => {
    show(null);
    fireEvent.mouseOver(screen.getByText("@Plans"));
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(screen.queryByRole("button")).toBeNull();
  });
});
