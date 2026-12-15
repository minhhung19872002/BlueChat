import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { cleanComment, MAX_COMMENT } from "./callConnection";
import { CommentsPanel } from "./CommentsPanel";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: { count?: number }) => (values?.count !== undefined ? `${key}:${values.count}` : key) }) }));
afterEach(cleanup);

describe("a town hall's attendee chat (T-647)", () => {
  it("takes one line of up to 200 characters, emojis counted as one", () => {
    expect(cleanComment("  Great talk\nthanks 👏  ")).toBe("Great talk thanks 👏");
    expect(cleanComment(" \n ")).toBeNull();
    expect(cleanComment("👏".repeat(MAX_COMMENT))).toBe("👏".repeat(MAX_COMMENT));
    expect(cleanComment("x".repeat(MAX_COMMENT + 1))).toBeNull();
  });

  it("shows the comments with names (mine as mine, hidden ones as attendee) and sends what I write, counting what is left", () => {
    const onSend = vi.fn(() => true);
    render(<CommentsPanel selfId="me" canWrite onSend={onSend} onClose={vi.fn()} comments={[
      { id: 1, participant: "a", name: "Ann", text: "Hello", at: 0 },
      { id: 2, participant: "b", name: "", text: "Hi", at: 0 },
      { id: 3, participant: "me", name: "Me", text: "Welcome", at: 0 },
    ]} />);
    expect(screen.getAllByRole("listitem").map((item) => item.textContent)).toEqual(["Ann Hello", "call.commentsAttendee Hi", "call.rttYou Welcome"]);
    const box = screen.getByRole("textbox", { name: "call.commentsWrite" });
    expect((screen.getByRole("button", { name: "call.commentsSend" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(box, { target: { value: "x".repeat(250) } });
    expect((box as HTMLInputElement).value).toHaveLength(MAX_COMMENT);
    expect(screen.getByText("call.commentsLeft:0")).toBeTruthy();
    fireEvent.change(box, { target: { value: "Thanks" } });
    fireEvent.click(screen.getByRole("button", { name: "call.commentsSend" }));
    expect(onSend).toHaveBeenCalledWith("Thanks");
    expect((box as HTMLInputElement).value).toBe("");
  });
});
