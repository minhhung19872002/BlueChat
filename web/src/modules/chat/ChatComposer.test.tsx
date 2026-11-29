import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChatComposer } from "./ChatComposer";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
afterEach(cleanup);

describe("chat composer", () => {
  it("preserves the draft when sending fails and clears it after a retry succeeds", async () => {
    const send = vi.fn().mockRejectedValueOnce(new Error("offline")).mockResolvedValueOnce(undefined);
    render(<ChatComposer onSend={send} />);
    const input = screen.getByRole("textbox") as HTMLTextAreaElement;
    fireEvent.change(input, { target: { value: "hello" } });
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    await screen.findByRole("alert");
    expect(input.value).toBe("hello");
    fireEvent.click(screen.getByRole("button", { name: "composer.send" }));
    await waitFor(() => expect(input.value).toBe(""));
    expect(send).toHaveBeenCalledTimes(2);
    expect(send).toHaveBeenLastCalledWith({ text: "hello", files: [] });
  });

  it("passes attached files to the caller and avoids duplicate sends while pending", async () => {
    let finish!: () => void;
    const send = vi.fn(() => new Promise<void>((resolve) => { finish = resolve; }));
    render(<ChatComposer onSend={send} />);
    const file = new File(["content"], "notes.txt", { type: "text/plain" });
    fireEvent.change(screen.getByLabelText("composer.files"), { target: { files: [file] } });
    const button = screen.getByRole("button", { name: "composer.send" }) as HTMLButtonElement;
    fireEvent.click(button);
    fireEvent.submit(screen.getByRole("form"));
    expect(send).toHaveBeenCalledTimes(1);
    expect(send).toHaveBeenCalledWith({ text: "", files: [file] });
    expect(button.disabled).toBe(true);
    finish();
    await waitFor(() => expect(screen.queryByText("notes.txt")).toBeNull());
  });

  it("does not expose file controls when the delivery path does not support attachments", () => {
    render(<ChatComposer attachmentsEnabled={false} onSend={vi.fn()} />);
    expect(screen.queryByLabelText("composer.files")).toBeNull();
    expect(screen.queryByRole("button", { name: "composer.chooseFile" })).toBeNull();
    expect((screen.getByRole("button", { name: "composer.send" }) as HTMLButtonElement).disabled).toBe(true);
  });
});
