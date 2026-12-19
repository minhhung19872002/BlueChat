import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
const opened = vi.fn();
vi.mock("../../presence/PersonCard", () => ({ usePersonCardOpener: () => opened }));
vi.mock("./ChatPeople", () => ({
  PeoplePicker: ({ onChange }: { onChange: (people: { userId: string; displayName: string }[]) => void }) =>
    <button type="button" onClick={() => onChange([{ userId: "00000000-0000-7000-8000-000000000002", displayName: "Binh" }])}>pick</button>,
}));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { SafeHtml, sanitizeMessageHtml } = await import("./SafeHtml");
const { ShareContactDialog } = await import("./ShareContactDialog");
const BINH = "00000000-0000-7000-8000-000000000002";

describe("sharing a contact (T-750)", () => {
  it("keeps a contact card link with a person's id only, and opens the card from it", () => {
    const html = sanitizeMessageHtml(`<p><span data-type="contact" data-id="${BINH}">Binh</span> <span data-type="contact" data-id="everyone">x</span></p>`);
    expect(html).toContain(`data-type="contact" data-id="${BINH}"`);
    expect(html).not.toContain('data-id="everyone"');
    render(<SafeHtml html={html} />);
    fireEvent.click(screen.getByRole("button", { name: "Binh" }));
    expect(opened).toHaveBeenCalledWith(BINH, "Binh");
  });

  it("shares the chosen people on OK", () => {
    const onShare = vi.fn();
    render(<ShareContactDialog search={vi.fn()} onShare={onShare} onClose={vi.fn()} />);
    expect((screen.getByRole("button", { name: "composer.ok" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.click(screen.getByRole("button", { name: "pick" }));
    fireEvent.click(screen.getByRole("button", { name: "composer.ok" }));
    expect(onShare).toHaveBeenCalledWith([{ userId: BINH, displayName: "Binh" }]);
  });
});
void waitFor;
