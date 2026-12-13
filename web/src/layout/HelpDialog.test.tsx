import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { HELP_TOPICS, HelpDialog, matchTopics } from "./HelpDialog";
import en from "../i18n/locales/en.json";
import vi_ from "../i18n/locales/vi.json";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
afterEach(cleanup);

describe("help (T-422)", () => {
  it("has a title and text for every topic in both languages", () => {
    for (const locale of [en, vi_] as unknown as { help: { topics: Record<string, { title: string; body: string }> } }[])
      for (const topic of HELP_TOPICS) expect(locale.help.topics[topic]?.title && locale.help.topics[topic]?.body).toBeTruthy();
  });

  it("finds topics by every word, ignoring case and accents", () => {
    const text = (topic: string) => (vi_ as unknown as { help: { topics: Record<string, { title: string; body: string }> } }).help.topics[topic]!.title
      + " " + (vi_ as unknown as { help: { topics: Record<string, { title: string; body: string }> } }).help.topics[topic]!.body;
    expect(matchTopics("", text)).toEqual([...HELP_TOPICS]);
    expect(matchTopics("CUOC GOI man hinh", text)).toEqual(["calls"]);
    expect(matchTopics("khong co tu nay", text)).toEqual([]);
  });

  it("leads to the shortcuts and the feedback form", () => {
    const onClose = vi.fn(); const onShortcuts = vi.fn(); const onFeedback = vi.fn();
    render(<HelpDialog onClose={onClose} onShortcuts={onShortcuts} onFeedback={onFeedback} />);
    expect(screen.getAllByRole("term")).toHaveLength(HELP_TOPICS.length);
    fireEvent.click(screen.getByRole("button", { name: "shell.shortcuts" }));
    expect(onShortcuts).toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "shell.feedback" }));
    expect(onFeedback).toHaveBeenCalled();
    expect(onClose).toHaveBeenCalledTimes(2);
  });
});
