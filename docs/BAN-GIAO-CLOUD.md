# Bàn giao để làm tiếp trên máy khác (2026-12-26)

Viết lúc máy đang dùng sắp tắt. Không có mật khẩu, khoá hay token trong tệp này.

## Đang ở đâu
- `main` tới `022cf823` (T-974): đã qua cổng kiểm (tsc, toàn bộ vitest, CodeScan và phép thử quyền của endpoint) và đã chạy trên
  chat.bluestar.com.vn. Toàn bộ phép thử tích hợp chưa được chạy trọn một lượt gần đây; mỗi việc chỉ chạy các lớp liên quan.
- Trong đợt này: ảnh hồ sơ từ BlueID (T-968) và hình người ở tin, danh sách, tìm kiếm, lịch (T-969, T-970); chat giữ tệp ghi "Nháp" (T-971);
  thao tác ngay trong "Bài đang theo dõi" (T-972); bỏ tên chat nhóm (T-973); lưu đè mẫu sự kiện (T-974); BUG-246.
- Ảnh hồ sơ mới thử với máy phát token thử và ảnh mẫu, chưa thử với BlueID thật.

## Nhánh `wip/cloud-handoff` (chưa kiểm xong, chưa lên máy chủ)
| Commit | Việc | Đã kiểm | Còn phải làm |
|---|---|---|---|
| T-975 | Hình người ở Cuộc gọi, liên hệ, thẻ cảm xúc, xếp giờ, điểm danh | tsc; vitest của các phần đã sửa; xem bằng mắt trang Cuộc gọi và thẻ cảm xúc | Toàn bộ vitest, CodeScan; xem lại dấu phẩy giữa các tên ở lịch sử cuộc gọi (sửa sau lần xem cuối); xem bảng xếp giờ và điểm danh |
| T-976 | Chọn người quản lý phòng nhóm trước giờ họp | Chưa kiểm gì, chưa biên dịch | Biên dịch, tsc, `BreakoutRoomTests`, `BreakoutPanel.test.tsx`, xem bằng mắt |

Hai dòng T-975 và T-976 trong `docs/doi-chieu-teams.md` của nhánh ghi "Xong" theo dự định: chỉ đúng khi đã kiểm. Kiểm đạt thì đưa từng commit
vào `main` rồi xoá nhánh.

## Làm tiếp
- Mục tiêu không đổi: làm giống Teams, chat chạy trên cả web và app máy tính. Danh sách việc và khoảng trống: `docs/doi-chieu-teams.md`; lỗi:
  `docs/08-so-loi.md`; quyết định: `docs/00-quyet-dinh-ky-thuat.md`; quy tắc: `CLAUDE.md`.
- Mã còn trống: T-977, BUG-247, D141.
- App máy tính đã phát hành bản 1.10.0; bản sau là 1.11.0, chỉ cần khi `src/BlueChat.Desktop.*` đổi.
- Gói BlueID.AspNetCore đang dùng 1.26.0; đã có 1.80.0, chưa nâng.
- Trên máy chủ: chưa có sao lưu tự động hằng đêm, đã hỏi Hung và chưa có trả lời; ghi hình đang tắt.

## Chỉ có trên máy Windows này
- Script kiểm, phát hành và phiên xem thử không cần mật khẩu nằm ở `D:\tmp-bluechat`, không có trong repo. Nơi khác thì chạy tay: tsc và vitest trong
  `web`, `dotnet test` cho phần đã đổi, đẩy `main`, chờ workflow tạo image, rồi chạy script triển khai trên máy chủ.
- Khoá ký bản phát hành app máy tính nằm ngoài repo trên máy này, nên máy khác không phát hành app máy tính được.
- Tải gói BlueID cần token GitHub Packages trong biến môi trường `GITHUB_PACKAGES_TOKEN`.
