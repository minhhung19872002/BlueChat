import { expect, test, type Locator, type Page } from "@playwright/test";

/** The buttons of a message show while the pointer is on it, or after a tap on a phone. */
const reach = async (message: Locator, mobile: boolean) => { if (mobile) await message.tap({ position: { x: 12, y: 12 } }); else await message.hover(); };
/** On a phone the less used composer tools are behind one button. */
const moreTools = async (page: Page, mobile: boolean) => { if (mobile) await page.getByRole("button", { name: "Thêm công cụ" }).click(); };

// The real TipTap editor in a real browser, on the local preview page (sample data only, nothing is sent anywhere).
test("markdown shortcuts format text and @ offers people to mention", async ({ page }) => {
  await page.goto("/preview.html");
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  await editor.click();
  await editor.pressSequentially("**đậm** và ");
  await editor.pressSequentially("@Mi");
  await expect(page.getByRole("option", { name: "Minh" })).toBeVisible();
  await page.keyboard.press("Enter");
  await expect(editor.locator("strong")).toHaveText("đậm");
  await expect(editor.locator('span[data-type="mention"]')).toHaveText("@Minh");

  await page.keyboard.press("Control+Enter");
  const sent = page.locator(".bc-chat-message.is-own .bc-message-body").last();
  await expect(sent.locator("strong")).toHaveText("đậm");
  await expect(sent.locator('span[data-type="mention"]')).toHaveText("@Minh");
});

test("Teams-style markdown: *bold*, _italic_ and ~struck~ (T-582)", async ({ page }) => {
  await page.goto("/preview.html");
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  await editor.click();
  await editor.pressSequentially("*đậm* _nghiêng_ ~gạch~ ");
  await expect(editor.locator("strong")).toHaveText("đậm");
  await expect(editor.locator("em")).toHaveText("nghiêng");
  await expect(editor.locator("s")).toHaveText("gạch");
});

test("a code block remembers the last language chosen (T-582)", async ({ page }) => {
  await page.goto("/preview.html");
  await page.evaluate(() => window.localStorage.setItem("bc.codeLanguage", "python"));
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  await editor.click();
  await page.keyboard.press("Control+Shift+Alt+B");
  await editor.pressSequentially("x = 1");
  await expect(editor.locator("pre code")).toHaveClass(/language-python/);
});

test("the format bar applies a code block that is shown with syntax colours", async ({ page }, testInfo) => {
  await page.goto("/preview.html");
  await moreTools(page, testInfo.project.name === "mobile");
  await page.getByRole("button", { name: "Định dạng" }).first().click();
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  await editor.click();
  await page.getByRole("button", { name: "Khối mã" }).click();
  await page.getByRole("combobox", { name: "Ngôn ngữ của mã" }).selectOption("python");
  // The picker hands focus back to the editor, caret still in the code block.
  await editor.pressSequentially("def x(): return 1");
  await page.keyboard.press("Control+Enter");
  const code = page.locator(".bc-chat-message.is-own .bc-message-body pre code").last();
  await expect(code).toContainText("def x(): return 1");
  await expect(code).toHaveClass(/language-python/);
});

test("a file dropped into the editor becomes an attachment, not text", async ({ page }) => {
  await page.goto("/preview.html");
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  await editor.click();
  await editor.evaluate((element) => {
    const transfer = new DataTransfer();
    transfer.items.add(new File(["png"], "screenshot.png", { type: "image/png" }));
    element.dispatchEvent(new DragEvent("drop", { dataTransfer: transfer, bubbles: true, cancelable: true }));
  });
  await expect(page.getByText("screenshot.png")).toBeVisible();
  await expect(editor).not.toContainText("screenshot.png");
});

test("a pinned chat dragged onto another takes its place", async ({ page }, testInfo) => {
  // Drag and drop needs a mouse; on a phone the chat menu's Move up / Move down does the same (next test).
  test.skip(testInfo.project.name === "mobile", "no HTML drag and drop on touch screens");
  await page.goto("/preview.html");
  const titles = page.locator(".bc-chat-conversation-row strong");
  await expect(titles.nth(0)).toHaveText("Ghi chú cá nhân");
  await expect(titles.nth(1)).toHaveText("Nhóm ra mắt");
  await page.locator(".bc-chat-conversation-row", { hasText: "Nhóm ra mắt" }).dragTo(page.locator(".bc-chat-conversation-row", { hasText: "Ghi chú cá nhân" }));
  await expect(titles.nth(0)).toHaveText("Nhóm ra mắt");
  await expect(titles.nth(1)).toHaveText("Ghi chú cá nhân");
});

test("on a narrow screen a pinned chat moves up from its menu", async ({ page }, testInfo) => {
  test.skip(testInfo.project.name !== "mobile", "the narrow layout only");
  await page.goto("/preview.html");
  await page.getByRole("button", { name: "Trở lại danh sách chat" }).click();
  const titles = page.locator(".bc-chat-conversation-row strong");
  await expect(titles.nth(1)).toHaveText("Nhóm ra mắt");
  await page.getByRole("button", { name: "Tuỳ chọn khác cho Nhóm ra mắt" }).click();
  await page.getByRole("menuitem", { name: "Đưa lên" }).click();
  await expect(titles.nth(0)).toHaveText("Nhóm ra mắt");
});

test("the chat list works from the keyboard alone", async ({ page }, testInfo) => {
  test.skip(testInfo.project.name === "mobile", "keyboard use is checked on the desktop layouts");
  // Dozens of Tab presses with a focus check after each are slow in Firefox when the suite runs in parallel.
  test.setTimeout(120_000);
  await page.goto("/preview.html");
  const target = page.getByRole("button", { name: "Tuỳ chọn khác cho Nhóm ra mắt" });
  // Tab through the page until the chat's options button has focus, as a keyboard user would.
  for (let step = 0; step < 60 && !(await target.evaluate((element) => element === document.activeElement)); step++) await page.keyboard.press("Tab");
  await expect(target).toBeFocused();
  await page.keyboard.press("Enter");
  const moveUp = page.getByRole("menuitem", { name: "Đưa lên" });
  for (let step = 0; step < 10 && !(await moveUp.evaluate((element) => element === document.activeElement)); step++) await page.keyboard.press("Tab");
  await expect(moveUp).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(page.locator(".bc-chat-conversation-row strong").nth(0)).toHaveText("Nhóm ra mắt");
});

test("messages are picked and forwarded with a note", async ({ page }, testInfo) => {
  await page.goto("/preview.html");
  await reach(page.locator(".bc-chat-message").first(), testInfo.project.name === "mobile");
  await page.getByRole("button", { name: "Chuyển tiếp" }).first().click();
  await expect(page.getByText("Đã chọn 1/5")).toBeVisible();
  await page.getByRole("checkbox", { name: "Chuyển tiếp" }).nth(1).check();
  await expect(page.getByText("Đã chọn 2/5")).toBeVisible();
  await page.getByRole("textbox", { name: "Thêm ghi chú (không bắt buộc)" }).fill("Xem giúp nhé");
  await page.getByRole("group", { name: "Chuyển tiếp" }).getByRole("button", { name: "Chuyển tiếp" }).click();
  const sent = page.locator(".bc-chat-message.is-own").last();
  await expect(sent).toContainText("Xem giúp nhé");
  await expect(sent.locator(".bc-chat-forwarded")).toHaveCount(2);
});

test("a message is scheduled, changed and cancelled", async ({ page }, testInfo) => {
  await page.goto("/preview.html");
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  await editor.click();
  await editor.pressSequentially("Nhắc họp");
  await moreTools(page, testInfo.project.name === "mobile");
  await page.getByRole("button", { name: "Gửi sau" }).click();
  const tomorrow = new Date(Date.now() + 86_400_000);
  const pad = (value: number) => String(value).padStart(2, "0");
  const local = `${tomorrow.getFullYear()}-${pad(tomorrow.getMonth() + 1)}-${pad(tomorrow.getDate())}T09:00`;
  await page.getByLabel("Gửi lúc").first().fill(local);
  // Ctrl+Enter from the time field schedules too.
  await page.getByLabel("Gửi lúc").first().press("Control+Enter");
  const list = page.getByRole("list", { name: "Tin nhắn hẹn giờ" });
  await expect(list).toContainText("Nhắc họp");

  await list.getByRole("button", { name: "Sửa" }).click();
  await list.getByRole("textbox", { name: "Nội dung tin" }).fill("Nhắc họp lúc 9 giờ");
  await list.getByRole("button", { name: "Lưu" }).click();
  await expect(list).toContainText("Nhắc họp lúc 9 giờ");

  await list.getByRole("button", { name: "Huỷ" }).click();
  await expect(page.getByRole("list", { name: "Tin nhắn hẹn giờ" })).toHaveCount(0);
});

test("a reaction is chosen from the full emoji picker by its Vietnamese name", async ({ page }, testInfo) => {
  await page.goto("/preview.html");
  await reach(page.locator(".bc-chat-message").first(), testInfo.project.name === "mobile");
  await page.getByRole("button", { name: "Thả cảm xúc" }).first().click();
  await page.getByRole("button", { name: "Thêm…" }).click();
  await page.getByRole("searchbox", { name: "Tìm emoji" }).fill("ten lua");
  await page.getByRole("button", { name: "tên lửa" }).click();
  await expect(page.getByRole("button", { name: /^🚀 1/ })).toBeVisible();
});

test("the chat tabs switch with the arrow keys and keep the typed text", async ({ page }) => {
  await page.goto("/preview.html");
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  await editor.click();
  await editor.pressSequentially("chưa gửi");
  await page.getByRole("tab", { name: "Trò chuyện" }).focus();
  await page.keyboard.press("ArrowRight");
  await expect(page.getByRole("tab", { name: "Tệp" })).toHaveAttribute("aria-selected", "true");
  await expect(page.getByRole("tabpanel")).toContainText("ke-hoach-quy.pdf");
  await page.keyboard.press("ArrowRight");
  await expect(page.getByRole("tabpanel")).toContainText("Chưa có ảnh");
  await page.keyboard.press("ArrowRight");
  await expect(page.getByRole("tab", { name: "Liên kết" })).toHaveAttribute("aria-selected", "true");
  await page.keyboard.press("ArrowRight");
  await expect(page.getByRole("tab", { name: "Trò chuyện" })).toHaveAttribute("aria-selected", "true");
  await expect(editor).toContainText("chưa gửi");
});

test("Ctrl+Enter picks a person while the @ list is open instead of sending", async ({ page }) => {
  await page.goto("/preview.html");
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  const before = await page.locator(".bc-chat-message.is-own").count();
  await editor.click();
  await editor.pressSequentially("@Mi");
  await expect(page.getByRole("option", { name: "Minh" })).toBeVisible();
  await page.keyboard.press("Control+Enter");
  await expect(editor.locator('span[data-type="mention"]')).toHaveText("@Minh");
  await expect(page.locator(".bc-chat-message.is-own")).toHaveCount(before);
  await page.keyboard.press("Control+Enter");
  await expect(page.locator(".bc-chat-message.is-own")).toHaveCount(before + 1);
});

test("Ctrl+F finds messages without accents, marks the match and keeps only messages with files", async ({ page }) => {
  await page.goto("/preview.html");
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  await editor.click();
  await editor.evaluate((element) => {
    const transfer = new DataTransfer();
    transfer.items.add(new File(["x"], "bao-cao-tuan.txt", { type: "text/plain" }));
    element.dispatchEvent(new DragEvent("drop", { dataTransfer: transfer, bubbles: true, cancelable: true }));
  });
  await editor.pressSequentially("Gửi báo cáo");
  await page.keyboard.press("Control+Enter");

  await page.getByRole("heading").first().click();
  await page.keyboard.press("Control+f");
  const box = page.getByRole("textbox", { name: "Tìm trong chat này" });
  await expect(box).toBeFocused();
  await box.fill("ke hoach");
  const results = page.locator(".bc-chat-search-results");
  await expect(results.locator("mark")).toHaveText(["kế hoạch"]);
  await expect(results).toContainText("Minh");

  await box.fill("");
  await page.getByRole("button", { name: "Có tệp" }).click();
  await expect(page.getByRole("button", { name: "Có tệp" })).toHaveAttribute("aria-pressed", "true");
  await expect(results.getByRole("button")).toHaveCount(1);
  await expect(results).toContainText("bao-cao-tuan.txt");
  await box.fill("bao cao");
  await expect(results.locator("mark").first()).toHaveText("báo cáo");
  await box.press("Escape");
  await expect(box).toBeHidden();
});

// BUG-095: as Teams ("Start new line: Shift+Enter"; "Send (expanded compose box): Ctrl+Enter"), Enter sends from the normal box and
// Shift+Enter starts a new line; in the expanded box Enter starts a new line and Ctrl+Enter sends.
test("Enter sends from the normal box, Shift+Enter starts a new line; the expanded box keeps Enter for new lines", async ({ page }, testInfo) => {
  await page.goto("/preview.html");
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  const own = page.locator(".bc-chat-message.is-own .bc-message-body");
  await editor.click();
  await editor.pressSequentially("dòng một");
  await page.keyboard.press("Shift+Enter");
  await editor.pressSequentially("dòng hai");
  await page.keyboard.press("Enter");
  await expect(own.last()).toContainText("dòng một");
  await expect(own.last()).toContainText("dòng hai");
  await expect(editor).toHaveText("");

  await moreTools(page, testInfo.project.name === "mobile");
  await page.getByRole("button", { name: "Định dạng" }).first().click();
  await editor.click();
  await editor.pressSequentially("đoạn một");
  await page.keyboard.press("Enter");
  await editor.pressSequentially("đoạn hai");
  await expect(editor.locator("p")).toHaveCount(2);
  await page.keyboard.press("Control+Enter");
  await expect(own.last()).toContainText("đoạn hai");
});

test("with \"Enter starts a new line\" Enter adds a line and Ctrl+Enter sends (T-339)", async ({ page }) => {
  await page.goto("/preview.html");
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  await editor.click();
  // The setting as Settings saves it, in the page's own session store.
  await page.evaluate(async (path) => {
    type Store = { setState: (change: (state: { settings: object | null }) => object) => void };
    const { useSession } = await import(/* @vite-ignore */ path) as { useSession: Store };
    useSession.setState((state) => ({ settings: { ...state.settings, enterKey: "newline" } }));
  }, "/src/store/session.ts");
  const before = await page.locator(".bc-chat-message.is-own").count();
  await editor.pressSequentially("dòng một");
  await page.keyboard.press("Enter");
  await editor.pressSequentially("dòng hai");
  await expect(editor.locator("p")).toHaveCount(2);
  await expect(page.locator(".bc-chat-message.is-own")).toHaveCount(before);
  await page.keyboard.press("Control+Enter");
  await expect(page.locator(".bc-chat-message.is-own")).toHaveCount(before + 1);
});
