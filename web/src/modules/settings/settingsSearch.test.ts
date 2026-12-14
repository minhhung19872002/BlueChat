import { describe, expect, it } from "vitest";
import { filterSettings } from "./settingsSearch";

function page(): HTMLElement {
  const root = document.createElement("div");
  root.innerHTML = `<form><div class="ant-card"><div class="ant-card-head">Giao diện</div><div class="ant-form-item">Chủ đề</div><div class="ant-form-item">Cỡ chữ</div></div>
    <div class="ant-card"><div class="ant-card-head">Thông báo</div><div class="ant-form-item">Âm thanh tin nhắn</div><div class="ant-form-item">Vị trí thông báo</div></div>
    <div class="ant-card"><div class="ant-card-head">Thanh ứng dụng</div><ul><li>Lịch</li></ul></div></form>`;
  return root;
}
const shown = (el: Element) => (el as HTMLElement).style.display !== "none";

describe("settings search (T-584)", () => {
  it("shows a card whole when its title matches, otherwise only the settings that match, ignoring case and accents", () => {
    const root = page();
    const [look, notify, bar] = [...root.querySelectorAll(".ant-card")];
    expect(filterSettings(root, "GIAO dien")).toBe(1);
    expect(shown(look!) && [...look!.querySelectorAll(".ant-form-item")].every(shown)).toBe(true);
    expect(shown(notify!)).toBe(false);
    expect(filterSettings(root, "am thanh")).toBe(1);
    const items = [...notify!.querySelectorAll(".ant-form-item")];
    expect([shown(items[0]!), shown(items[1]!)]).toEqual([true, false]);
    expect(filterSettings(root, "lich")).toBe(1);
    expect(shown(bar!)).toBe(true);
    expect(filterSettings(root, "zzz")).toBe(0);
    expect(filterSettings(root, "")).toBe(3);
    expect([...root.querySelectorAll(".ant-form-item")].every(shown)).toBe(true);
  });
});
