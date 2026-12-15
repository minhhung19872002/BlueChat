import { act, cleanup, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { useSession } from "../../store/session";
import { pastedInternetImage, RichEditor } from "./RichEditor";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

const png = new File([new Uint8Array([1, 2, 3])], "image.png", { type: "image/png" });

/** A paste event as ProseMirror reads it: files and the HTML of the clipboard. */
function paste(target: Element, files: File[], html: string) {
  const event = new Event("paste", { bubbles: true, cancelable: true }) as Event & { clipboardData: unknown };
  event.clipboardData = { files, types: html ? ["text/html", "Files"] : ["Files"], getData: (type: string) => (type === "text/html" ? html : "") };
  target.dispatchEvent(event);
}

describe("spelling (T-688)", () => {
  it("lets the browser underline spelling errors and suggest corrections, in the person's language", async () => {
    render(<RichEditor label="Message" onChange={vi.fn()} />);
    const box = await screen.findByRole("textbox", { name: "Message" });
    expect(box.getAttribute("spellcheck")).toBe("true");
    expect(box.getAttribute("lang")).toBe("en");
  });
});

describe("pasting images copied from web pages (T-643)", () => {
  it("tells an image copied from a web page from a screenshot", () => {
    expect(pastedInternetImage([png], '<meta charset="utf-8"><img src="https://example.com/cat.png" alt="cat">')).toBe(true);
    expect(pastedInternetImage([png], "<IMG class=x SRC=http://example.com/a.gif>")).toBe(true);
    expect(pastedInternetImage([png], "")).toBe(false);
    expect(pastedInternetImage([png], '<img src="data:image/png;base64,AAAA">')).toBe(false);
    expect(pastedInternetImage([], '<img src="https://example.com/cat.png">')).toBe(false);
  });

  it("keeps such an image out of the message when the messaging policy forbids it, and takes a screenshot as before", async () => {
    const before = useSession.getState().me;
    try {
      useSession.setState({ me: { ...(before ?? {}), pasteInternetImage: false } as NonNullable<typeof before> });
      const onFiles = vi.fn();
      render(<RichEditor label="Message" onChange={vi.fn()} onFiles={onFiles} />);
      const box = await screen.findByRole("textbox", { name: "Message" });
      paste(box, [png], '<img src="https://example.com/cat.png">');
      expect((await screen.findByRole("alert")).textContent).toBe("composer.internetImageBlocked");
      expect(onFiles).not.toHaveBeenCalled();
      paste(box, [png], "");
      await waitFor(() => expect(onFiles).toHaveBeenCalledWith([png]));
      expect(screen.queryByRole("alert")).toBeNull();

      await act(async () => { useSession.setState({ me: { ...(before ?? {}), pasteInternetImage: true } as NonNullable<typeof before> }); });
      paste(box, [png], '<img src="https://example.com/cat.png">');
      await waitFor(() => expect(onFiles).toHaveBeenCalledTimes(2));
    } finally {
      useSession.setState({ me: before });
    }
  });
});
