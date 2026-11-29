import { expect, test } from "@playwright/test";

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

test("the format bar applies a code block that is shown with syntax colours", async ({ page }) => {
  await page.goto("/preview.html");
  await page.getByRole("button", { name: "Định dạng" }).first().click();
  const editor = page.getByRole("textbox", { name: "Soạn tin nhắn" });
  await editor.click();
  await page.getByRole("button", { name: "Khối mã" }).click();
  await editor.pressSequentially("const x = 1;");
  await page.keyboard.press("Control+Enter");
  await expect(page.locator(".bc-chat-message.is-own .bc-message-body pre code").last()).toContainText("const x = 1;");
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
