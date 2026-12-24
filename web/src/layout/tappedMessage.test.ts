import { afterEach, describe, expect, it } from "vitest";
import { readFileSync } from "node:fs";
import { markTappedMessage } from "./tappedMessage";

afterEach(() => { document.body.innerHTML = ""; });

describe("the message a finger tapped (BUG-217)", () => {
  it("is marked with the click, not with the focus, one at a time, also when its button takes itself away", () => {
    document.body.innerHTML = `<div class="bc-chat-message" id="a" tabindex="0"><button id="play">Play</button></div>
      <div class="bc-post-message" id="b" tabindex="0"><div class="bc-post-message" id="reply" tabindex="0">Reply</div></div><input id="box" />`;
    const at = (id: string) => document.getElementById(id)!;
    const marked = () => [...document.querySelectorAll("[data-tapped]")].map((e) => e.id);
    const stop = markTappedMessage(document);
    at("play").focus();
    expect(marked()).toEqual([]);
    at("play").addEventListener("click", () => at("play").remove());
    at("play").click();
    expect(marked()).toEqual(["a"]);
    at("reply").click();
    expect(marked()).toEqual(["reply"]);
    at("box").focus();
    expect(marked()).toEqual(["reply"]);
    at("box").click();
    expect(marked()).toEqual([]);
    stop();
  });

  it("is what the touch styles go by: focus alone moves nothing under the finger", () => {
    for (const file of ["src/modules/chat/ChatWorkspace.css", "src/modules/teams/ChannelPosts.css"]) {
      for (const rule of readFileSync(file, "utf8").match(/@media \(hover: none\)[\s\S]*?\} \}/g) ?? []) expect(rule).not.toContain("focus-within");
    }
  });
});
