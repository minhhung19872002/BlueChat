import { expect, test, type Locator, type Page } from "@playwright/test";

/** The buttons of a message show while the pointer is on it, or after a tap on a phone. */
const reach = async (message: Locator, mobile: boolean) => { if (mobile) await message.tap({ position: { x: 12, y: 12 } }); else await message.hover(); };
/** A team's own buttons show while the pointer is on its row. */
const onTeam = async (page: Page, team: string, button: string) => {
  await page.locator(".bc-team-heading", { hasText: team }).hover();
  await page.getByRole("button", { name: button }).click();
};

// The teams screens in a real browser, on the local preview page (sample data only, nothing is sent anywhere).
test("a team is created, gets a channel that is renamed, deleted and restored", async ({ page }, testInfo) => {
  // On a phone the channel or form covers the list; the back button shows it again.
  const toList = async () => {
    if (testInfo.project.name !== "mobile") return;
    const back = page.getByRole("button", { name: "Trở lại danh sách nhóm" }).filter({ visible: true });
    if (await back.count() > 0) await back.first().click();
  };
  await page.goto("/preview.html");
  await page.getByRole("link", { name: "Nhóm" }).click();
  await page.getByRole("button", { name: "Tạo nhóm" }).click();
  const form = page.getByRole("region", { name: "Tạo nhóm" });
  await form.getByRole("textbox", { name: "Tên nhóm" }).fill("Kế hoạch 2027");
  await expect(form.getByRole("radio", { name: /Riêng tư/ })).toBeChecked();
  await expect(form.getByRole("textbox", { name: "Tên kênh đầu tiên" })).toHaveValue("Chung");
  await form.getByRole("textbox", { name: "Tìm người" }).fill("Mi");
  await form.getByRole("option", { name: /Minh/ }).click();
  await form.getByRole("button", { name: "Tạo nhóm" }).click();
  await expect(page.getByRole("heading", { name: "Chung" })).toBeVisible();

  await toList();
  await onTeam(page, "Kế hoạch 2027", "Thêm kênh vào Kế hoạch 2027");
  await page.getByRole("textbox", { name: "Tên kênh" }).fill("Ngân sách");
  await page.getByRole("button", { name: "Lưu" }).click();
  await expect(page.getByRole("heading", { name: "Ngân sách" })).toBeVisible();

  await page.getByRole("button", { name: "Sửa kênh Ngân sách" }).click();
  await page.getByRole("textbox", { name: "Tên kênh" }).fill("Ngân sách quý");
  await page.getByRole("button", { name: "Lưu" }).click();
  await expect(page.getByRole("heading", { name: "Ngân sách quý" })).toBeVisible();
  // The first channel has no delete button.
  await toList();
  await page.getByRole("button", { name: "Chung" }).last().click();
  await expect(page.getByRole("button", { name: "Xoá kênh Chung" })).toHaveCount(0);

  await toList();
  await page.getByRole("button", { name: "Ngân sách quý" }).click();
  await page.getByRole("button", { name: "Xoá kênh Ngân sách quý" }).click();
  await expect(page.getByRole("button", { name: "Ngân sách quý" })).toHaveCount(0);
  await toList();
  await onTeam(page, "Kế hoạch 2027", "Quản lý Kế hoạch 2027");
  await page.getByRole("button", { name: "Khôi phục Ngân sách quý" }).click();
  await toList();
  await expect(page.getByRole("button", { name: "Ngân sách quý" })).toBeVisible();
  await page.screenshot({ path: testInfo.outputPath("teams-manage.png"), fullPage: true });
});

test("a post is started with a subject and answered", async ({ page }, testInfo) => {
  await page.goto("/preview.html");
  await page.getByRole("link", { name: "Nhóm" }).click();
  await page.getByRole("button", { name: "Chung" }).first().click();
  await expect(page.getByRole("article", { name: "Chào mừng" })).toContainText("Chào cả nhóm!");

  await page.getByRole("button", { name: "Bắt đầu bài đăng" }).click();
  await page.getByRole("textbox", { name: "Tiêu đề (không bắt buộc)" }).fill("Lịch họp tuần");
  await page.getByRole("textbox", { name: "Viết nội dung bài" }).fill("Họp thứ Hai lúc 9 giờ.");
  await page.getByRole("button", { name: "Đăng", exact: true }).click();
  const post = page.getByRole("article", { name: "Lịch họp tuần" });
  await expect(post).toContainText("Họp thứ Hai lúc 9 giờ.");
  await expect(page.getByRole("article").first()).toHaveAttribute("aria-label", "Lịch họp tuần");

  await post.getByRole("button", { name: "Trả lời" }).click();
  await post.getByRole("textbox", { name: "Viết trả lời" }).fill("Tôi sẽ có mặt");
  await post.getByRole("textbox", { name: "Viết trả lời" }).press("Control+Enter");
  await expect(post.getByRole("list", { name: "Trả lời" })).toContainText("Tôi sẽ có mặt");

  // Own messages can be edited, deleted and restored; any message can be liked.
  const reply = post.getByRole("list", { name: "Trả lời" }).getByRole("listitem").last();
  const mobile = testInfo.project.name === "mobile";
  await reach(reply.locator(".bc-post-message").first(), mobile);
  await reply.getByRole("button", { name: "Sửa" }).click();
  await reply.getByRole("textbox", { name: "Sửa tin" }).fill("Tôi sẽ đến sớm");
  await reply.getByRole("button", { name: "Lưu" }).click();
  await expect(reply).toContainText("Tôi sẽ đến sớm");
  await expect(reply).toContainText("Đã sửa");
  await reply.getByRole("button", { name: "Xoá" }).click();
  await expect(reply).toContainText("Tin này đã bị xoá.");
  await reply.getByRole("button", { name: "Hoàn tác xoá" }).click();
  await expect(reply).toContainText("Tôi sẽ đến sớm");
  const welcome = page.getByRole("article", { name: "Chào mừng" });
  await reach(welcome.locator(".bc-post-message").first(), mobile);
  await welcome.getByRole("button", { name: "Thích" }).first().click();
  await expect(welcome.getByRole("button", { name: "Thích" }).first()).toHaveAttribute("aria-pressed", "true");
  await expect(welcome.getByRole("button", { name: "Sửa" })).toHaveCount(0);
  await page.screenshot({ path: testInfo.outputPath("channel-posts.png"), fullPage: true });
});

test("an archived team can be read but not posted to, and is restored", async ({ page }, testInfo) => {
  test.skip(testInfo.project.name === "mobile", "the list and detail flow on phones is covered by the first test");
  await page.goto("/preview.html");
  await page.getByRole("link", { name: "Nhóm" }).click();
  await onTeam(page, "Dự án mẫu", "Quản lý Dự án mẫu");
  await page.getByRole("button", { name: "Lưu trữ nhóm" }).click();
  await page.getByRole("button", { name: "Chung" }).first().click();
  await expect(page.getByRole("status")).toContainText("Nhóm đã lưu trữ");
  await expect(page.getByRole("article", { name: "Chào mừng" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Bắt đầu bài đăng" })).toHaveCount(0);
  await expect(page.getByText("NHÓM ĐÃ LƯU TRỮ", { exact: true })).toBeVisible();
  await onTeam(page, "Dự án mẫu", "Quản lý Dự án mẫu");
  await page.getByRole("button", { name: "Khôi phục nhóm" }).click();
  await page.getByRole("button", { name: "Chung" }).first().click();
  await expect(page.getByRole("button", { name: "Bắt đầu bài đăng" })).toBeVisible();
});

test("a channel is pinned, hidden and shown again, and teams are reordered", async ({ page }, testInfo) => {
  test.skip(testInfo.project.name === "mobile", "the list and detail flow on phones is covered by the first test");
  await page.goto("/preview.html");
  await page.getByRole("link", { name: "Nhóm" }).click();
  await page.getByRole("button", { name: "Ý tưởng" }).click();
  await page.getByRole("button", { name: "Ghim kênh Ý tưởng" }).click();
  await expect(page.getByRole("list", { name: "ĐÃ GHIM" })).toContainText("Ý tưởng · Dự án mẫu");
  await page.getByRole("button", { name: "Ẩn kênh Ý tưởng khỏi danh sách của tôi" }).click();
  await page.getByRole("button", { name: "Chung" }).first().click();
  await expect(page.getByRole("button", { name: "Hiện 1 kênh đã ẩn" })).toBeVisible();
  await page.getByRole("button", { name: "Hiện 1 kênh đã ẩn" }).click();
  await page.getByRole("button", { name: /^Ý tưởng .*\(đã ẩn\)$/ }).click();
  await page.getByRole("button", { name: "Hiện kênh Ý tưởng trong danh sách của tôi" }).click();
  await expect(page.getByRole("button", { name: /kênh đã ẩn/ })).toHaveCount(0);

  await onTeam(page, "Cộng đồng mẫu", "Đưa Cộng đồng mẫu lên");
  const headings = page.locator(".bc-team-heading strong");
  await expect(headings.first()).toHaveText("Cộng đồng mẫu");
});

test("a private channel is created and shows its lock", async ({ page }, testInfo) => {
  test.skip(testInfo.project.name === "mobile", "the list and detail flow on phones is covered by the first test");
  await page.goto("/preview.html");
  await page.getByRole("link", { name: "Nhóm" }).click();
  await onTeam(page, "Dự án mẫu", "Thêm kênh vào Dự án mẫu");
  await page.getByRole("textbox", { name: "Tên kênh" }).fill("Ban điều hành");
  await page.getByRole("radio", { name: /Riêng tư/ }).check();
  await page.getByRole("button", { name: "Lưu" }).click();
  await expect(page.getByRole("heading", { name: "Ban điều hành" })).toBeVisible();
  await expect(page.getByRole("button", { name: /Ban điều hành/ }).getByRole("img", { name: "Riêng tư" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Người trong kênh Ban điều hành" })).toBeVisible();
});

test("an announcement is posted with a headline on a coloured banner", async ({ page }, testInfo) => {
  test.skip(testInfo.project.name === "mobile", "the list and detail flow on phones is covered by the first test");
  await page.goto("/preview.html");
  await page.getByRole("link", { name: "Nhóm" }).click();
  await page.getByRole("button", { name: "Chung" }).first().click();
  await page.getByRole("button", { name: "Bắt đầu bài đăng" }).click();
  await page.getByRole("checkbox", { name: "Thông báo" }).check();
  await page.getByRole("radio", { name: "Xanh mòng két" }).check();
  await page.getByRole("textbox", { name: "Dòng tiêu đề" }).fill("Nghỉ Tết");
  await page.getByRole("textbox", { name: "Viết nội dung bài" }).fill("Văn phòng nghỉ từ 28 tháng Chạp.");
  await page.getByRole("button", { name: "Đăng", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Thông báo Nghỉ Tết" })).toBeVisible();
  await page.screenshot({ path: testInfo.outputPath("announcement.png") });
});

test("a post is cross-posted to another channel", async ({ page }, testInfo) => {
  test.skip(testInfo.project.name === "mobile", "the list and detail flow on phones is covered by the first test");
  await page.goto("/preview.html");
  await page.getByRole("link", { name: "Nhóm" }).click();
  await page.getByRole("button", { name: "Chung" }).first().click();
  await page.getByRole("button", { name: "Bắt đầu bài đăng" }).click();
  await page.getByRole("textbox", { name: "Viết nội dung bài" }).fill("Gửi cả hai kênh");
  await page.getByRole("checkbox", { name: "Đăng ở nhiều kênh" }).check();
  await page.getByRole("checkbox", { name: "Thông báo · Cộng đồng mẫu" }).check();
  await page.getByRole("button", { name: "Đăng", exact: true }).click();
  await expect(page.getByText("Gửi cả hai kênh")).toBeVisible();
  await page.getByRole("button", { name: "Thông báo", exact: true }).click();
  await expect(page.getByText("Gửi cả hai kênh")).toBeVisible();
});

test("a channel in the threads layout sends like a chat and opens replies beside", async ({ page }, testInfo) => {
  test.skip(testInfo.project.name === "mobile", "the list and detail flow on phones is covered by the first test");
  await page.goto("/preview.html");
  await page.getByRole("link", { name: "Nhóm" }).click();
  await page.getByRole("button", { name: "Ý tưởng" }).click();
  await page.getByRole("button", { name: "Sửa kênh Ý tưởng" }).click();
  await page.getByRole("radio", { name: /Luồng/ }).check();
  await page.getByRole("button", { name: "Lưu" }).click();
  await page.getByRole("textbox", { name: "Viết nội dung bài" }).fill("Ý tưởng mới đây");
  await page.getByRole("textbox", { name: "Viết nội dung bài" }).press("Control+Enter");
  await expect(page.getByRole("article").last()).toContainText("Ý tưởng mới đây");
  await page.getByRole("button", { name: "Trả lời trong luồng" }).click();
  const thread = page.getByRole("complementary", { name: "Luồng" });
  await thread.getByRole("textbox", { name: "Viết trả lời" }).fill("Hay đấy");
  await thread.getByRole("textbox", { name: "Viết trả lời" }).press("Control+Enter");
  await expect(thread.getByRole("list", { name: "Trả lời" })).toContainText("Hay đấy");
  await page.screenshot({ path: testInfo.outputPath("threads.png") });
});

test("a public team is found and joined", async ({ page }) => {
  await page.goto("/preview.html");
  await page.getByRole("link", { name: "Nhóm" }).click();
  await page.getByRole("button", { name: "Tham gia nhóm" }).click();
  await page.getByRole("button", { name: "Tham gia Câu lạc bộ đọc sách" }).click();
  await expect(page.getByRole("button", { name: "Câu lạc bộ đọc sách", exact: true })).toBeVisible();
});
