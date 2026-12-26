# Bàn giao từ phiên cloud và kết quả nhận trên máy của Hung (2026-12-27)

Không có mật khẩu, khoá hay token trong tệp này. Bản bàn giao gốc của phiên cloud nằm trong lịch sử git của tệp.

## Đang ở đâu
- `main` đã gồm trọn `wip/cloud-server`. **Chưa triển khai**: máy chủ thật vẫn chạy bản cũ (`022cf823`). Triển khai là quyết định của Hung.
- `wip/cloud-handoff` (cũ): việc trong đó đã vào `main` bằng commit khác. Không tự xoá: hỏi Hung.

## Migration
Sáu migration của phiên cloud, chỉ thêm bảng hoặc cột: `InvitationReplies`, `FollowNewPosts`, `TeamLabelForwarding`, `ScheduledPosts`,
`MeetingLinkSecrets`, `RepliesLimited`. Sau đó có thêm `MeetingLocation` (T-1006, một cột cho phép trống). Đã chạy trên CSDL dev có dữ liệu:
sáu migration đầu không làm đổi số dòng của 155 bảng có sẵn; `MeetingLocation` chạy sau, 264 cuộc họp còn nguyên.

## Kết quả kiểm trên máy của Hung, với gói BlueID.AspNetCore 1.26.0 thật
- Trọn bộ test tích hợp chạy trước T-1006: 876 đạt, 1 bỏ qua, 1 đỏ do máy quá tải (chạy riêng thì đạt). Sau đó, với T-1006 và BUG-353…357, mới chạy
  lại khoảng 185 test liên quan, đều đạt; **chưa chạy lại trọn bộ**.
- Các bộ test khác (media, gateway, app máy tính…) đạt, chạy trước T-1006. Web trên mã hiện tại: 1684/1684.
- Trình duyệt thật (`web/e2e`): Chromium khổ máy tính và điện thoại đạt; Firefox chưa chạy được.
- Nghiệm thu qua BlueID dev (`tests/phase0/accept`, khổ máy tính và điện thoại): mọi nhóm đạt, trong đó có `meeting-link` mới. Các hàng từng đỏ
  đều do kịch bản cũ hơn giao diện, đã sửa. Chuỗi nhật ký kiểm toán trên dev kiểm nguyên vẹn (T-243).
- Lỗi tìm ra trong lúc kiểm và đã sửa: BUG-350…357 (xem `docs/08-so-loi.md`).

## Trước khi triển khai
1. Sao lưu CSDL thật (máy chủ chưa có sao lưu tự động hằng đêm).
2. Triển khai xong thì bấm "Kiểm tra có bị sửa không" ở Quản trị › Nhật ký kiểm toán. Nếu từng có tổ chức bị xoá trước BUG-350, chuỗi báo hỏng từ
   chỗ đó và không tự lành.
3. App máy tính: `src/BlueChat.Desktop.Core` đã đổi (T-1000), cần phát hành 1.11.0; khoá ký chỉ có trên máy Windows.

## Chưa kiểm được
Outlook, Gmail và máy chủ thư thật; camera, micro thật; 49 camera cùng lúc; mạng xấu; Firefox, Safari (Firefox của Playwright không khởi động được trên
máy này); cài và chia sẻ trên điện thoại thật; trình đọc màn hình.

## Còn dở
- Thăm dò và lời khen chưa hẹn giờ, đánh dấu quan trọng hay giới hạn trả lời được; bài nhiều kênh chưa hẹn giờ được và chưa kèm tệp.
- Từ cần người Việt xem: "họp toàn thể", "phòng chuẩn bị", "chỗ chờ", "thông báo bật lên", "Tin chưa xem", "giao diện cuộc họp".

## Còn khác Teams, đã có thiết kế nhưng chưa làm
- **Chat cho khách không tài khoản (T-1001)**: thêm `messages.guest_name` và số thứ tự lúc được cho vào trên `call_participants`; hai đường riêng cho khách, chỉ đọc
  tin từ lúc vào tới lúc ra, chỉ chữ; `StoreGuestAsync` riêng dùng chung DLP và thông báo; thêm giá trị chính sách "mọi người trừ khách"; giữ, xoá, eDiscovery và
  báo cáo phải hiện tên khách kèm dấu "không có tài khoản". Làm máy chủ trước, web sau.
- **Sự kiện cả ngày, nhiều ngày**: cờ `all_day`, ngày thay cho giờ, iCalendar `VALUE=DATE`. Lớn nhất trong nhóm.
- **Nhắc trước họp (T-1005)**: chưa tìm thấy trang Microsoft nào mô tả, chờ xem trên Teams hoặc Hung quyết. Dự tính: chọn số phút cho từng cuộc, mặc định 15, tác vụ nền chạy mỗi phút.
- **Đề nghị giờ khác**: bảng đề nghị, người tổ chức nhận thì cập nhật cuộc họp; sau đó iTIP COUNTER.
- **Sửa "lần này và các lần sau"**: tách chuỗi, giữ `split_from_id`.
- Địa điểm riêng cho một buổi của chuỗi (T-1006 mới có cho cả chuỗi); tải nhiều tệp thành một ZIP (T-1004).
- Hiện lịch Outlook hoặc Google trong BlueChat: chờ Hung quyết.

## Mã còn trống
T-1007, BUG-358, D156. Các số nhỏ hơn không thấy trong sổ là bỏ trống; T-1001, T-1004 và T-1005 dành cho việc dở ở trên.

## Còn hiệu lực từ trước
- `BlueID.AspNetCore` đang dùng 1.26.0, đã có bản mới hơn, chưa nâng.
- Trên máy chủ: chưa có sao lưu tự động hằng đêm, đã hỏi Hung, chưa có trả lời; ghi hình đang tắt.
- Tải gói BlueID cần token GitHub Packages (quyền `read:packages`) trong biến môi trường `GITHUB_PACKAGES_TOKEN`.
