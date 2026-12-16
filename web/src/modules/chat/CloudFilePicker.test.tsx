import { cleanup, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { FileHit } from "../../api/types";
import { CloudFilePicker } from "./CloudFilePicker";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
afterEach(cleanup);

const hit = (fileId: string, name: string, extra: Partial<FileHit> = {}): FileHit => ({ fileId, name, size: 10, messageId: `m-${fileId}`, conversationId: "c1",
  sequence: 1, teamId: null, channelId: null, sentAt: "2026-12-16T00:00:00Z", place: "Ann", ...extra });

describe("attaching files already in BlueChat", () => {
  it("lists the files I opened lately first, each once, then the others (T-708)", async () => {
    const load = () => Promise.resolve([hit("b", "budget.pdf", { recentlyOpened: true }), hit("p", "plan.pdf", { recentlyOpened: true }),
      hit("p", "plan.pdf"), hit("o", "other.pdf"), hit("b", "budget.pdf", { messageId: "m2" })]);
    const onPick = vi.fn();
    render(<CloudFilePicker load={load} max={10} onPick={onPick} onClose={() => undefined} />);
    const opened = await screen.findByRole("list", { name: "composer.cloudRecentlyOpened" });
    expect(within(opened).getAllByRole("checkbox").map((box) => box.parentElement!.textContent)).toEqual(["budget.pdfAnn", "plan.pdfAnn"]);
    expect(within(screen.getByRole("list", { name: "composer.cloudOther" })).getAllByRole("checkbox")).toHaveLength(1);
    fireEvent.click(within(opened).getAllByRole("checkbox")[1]!);
    fireEvent.click(screen.getByRole("button", { name: "composer.cloudAttach" }));
    expect(onPick).toHaveBeenCalledWith([{ fileId: "p", name: "plan.pdf", size: 10 }]);
  });

  it("shows one plain list when I opened nothing lately", async () => {
    render(<CloudFilePicker load={() => Promise.resolve([hit("o", "other.pdf")])} max={10} onPick={vi.fn()} onClose={() => undefined} />);
    expect(await screen.findByText("other.pdf")).toBeTruthy();
    expect(screen.queryByRole("heading", { name: "composer.cloudRecentlyOpened" })).toBeNull();
    expect(screen.queryByRole("heading", { name: "composer.cloudOther" })).toBeNull();
  });
});
