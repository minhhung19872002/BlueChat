import { cleanup, render } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { initials, toneOf } from "../../initials";

vi.mock("../../api/tus", () => ({ conversationImageUrl: vi.fn() }));
const { ChatAvatar } = await import("./ChatAvatar");
afterEach(cleanup);

it("stands for the person, the group or the meeting, and for muting first (T-950)", () => {
  const shown = (node: React.ReactElement) => { cleanup(); return render(node).container.querySelector(".bc-chat-avatar")!; };
  const person = { id: "u1", name: "Nguyễn Thị Lan" };
  const named = shown(<ChatAvatar conversationId="c" person={person} />);
  expect(named.textContent).toBe("NL");
  expect(named.getAttribute("data-tone")).toBe(String(toneOf("u1")));
  expect(shown(<ChatAvatar conversationId="c" kind="group" />).querySelector(".anticon-team")).toBeTruthy();
  expect(shown(<ChatAvatar conversationId="c" kind="meeting" />).querySelector(".anticon-calendar")).toBeTruthy();
  expect(shown(<ChatAvatar conversationId="c" />).querySelector(".anticon-message")).toBeTruthy();
  const muted = shown(<ChatAvatar conversationId="c" person={person} muted />);
  expect(muted.textContent).toBe("");
  expect(muted.getAttribute("data-tone")).toBeNull();
  expect(muted.querySelector(".anticon-muted")).toBeTruthy();
});

it("takes the letters of the first and last word", () => {
  expect([initials("Lan"), initials(" ánh  Đặng "), initials(""), initials("😀 Vui")]).toEqual(["L", "ÁĐ", "?", "😀V"]);
});
