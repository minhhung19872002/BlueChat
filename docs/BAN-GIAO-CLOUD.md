# Bàn giao từ phiên cloud (2026-12-26)

Viết cho phiên Chat trên máy của Hung. Không có mật khẩu, khoá hay token trong tệp này. Bản bàn giao trước (máy Windows → cloud) nằm trong
lịch sử git của tệp này; các điểm còn hiệu lực đã chép xuống cuối.

## Đang ở đâu
| Nhánh | Commit | Nội dung |
|---|---|---|
| `main` | `164a8d2` + tệp này | Chỉ web và media, không cần API mới. Chưa triển khai |
| `wip/cloud-server` | xem đầu nhánh | Tất cả việc của phiên cloud, gồm phần máy chủ và phần web cần API mới. Đã chứa trọn `main`, nên gộp vào `main` không xung đột |
| `wip/cloud-handoff` | (cũ) | T-975, T-976 của máy Windows, đã làm xong và đưa vào `main` bằng commit khác (`e4edcc9`, `86324a8`). Không tự xoá: hỏi Hung |

## Đã làm (chi tiết: `docs/doi-chieu-teams.md`, `docs/08-so-loi.md`, `docs/00-quyet-dinh-ky-thuat.md`)
**Đã trên `main`:** lưới 49 người (T-978), cửa sổ riêng cho nội dung chia sẻ (T-984), chỉnh hình camera và lọc ồn trong cuộc họp (T-989, T-990),
vào họp không cần micro (BUG-335), chat mới một bước, tên nút, màn hình trống, cài và chia sẻ từ điện thoại (T-993 đến T-996).

**Chỉ trên `wip/cloud-server`:**
- Lịch, họp: lặp tuỳ chọn và trả lời lời mời bằng thư (T-977, T-979 đến T-983), chương trình họp trong lời mời, giờ kết thúc, vào bằng mã (T-991, T-998,
  T-999), liên kết họp không cần gõ mật mã và đổi mới được (T-1000, D154).
- Kênh: hẹn giờ đăng bài (T-986, D148), giới hạn người trả lời (T-987, D149), bài quan trọng (T-997), thông báo nhiều kênh (T-1003), chuyển, chép, tải lên
  nhiều tệp (T-988, T-1002, D150).
- Tuân thủ, tìm kiếm: BUG-301 đến BUG-303, BUG-340, BUG-341.
- Câu chữ Anh, Việt theo một bảng từ (T-992; bảng từ ở cuối `docs/00`), test tự chặn từ lệch.
- Lỗi thấy khi chạy thật nhiều người: BUG-312 đến BUG-325, BUG-344.

## Thứ tự migration (chỉ có trên `wip/cloud-server`)
1. `20261226035215_InvitationReplies`
2. `20261226043840_FollowNewPosts`
3. `20261226053337_TeamLabelForwarding`
4. `20261226072717_ScheduledPosts`
5. `20261226085039_MeetingLinkSecrets`
6. `20261226090214_RepliesLimited`

Tất cả chỉ thêm bảng hoặc cột. Sao lưu cơ sở dữ liệu trước khi triển khai.

## Kết quả kiểm
- `main` ở `164a8d2`: tsc sạch, vitest 1527/1527, CodeScan 16/16.
- `wip/cloud-server` ở `35acdf5` (sau đó chỉ đổi tệp này): toàn bộ test máy chủ và media đạt: tích hợp 873/873, 12 bộ còn lại 611/611. Bỏ qua 2 test đo tải, chỉ
  chạy khi `BC_LOAD=1`.
- `wip/cloud-server` ở `0bc169c` (sau đó chỉ đổi tài liệu): vitest 1669/1669.
- Không có test đỏ. Tất cả chạy với bản giả của gói BlueID.

## Chưa kiểm được trên cloud
- **BlueID thật**: cả build lẫn chạy ở đây dùng bản giả của gói `BlueID.AspNetCore` (máy cloud không có `GITHUB_PACKAGES_TOKEN`). `main` thì workflow `images`
  trên GitHub build bằng gói thật; `wip/cloud-server` chưa bao giờ build bằng gói thật.
- Kịch bản `tests/phase0/accept`: chạy với máy phát token thử thì chat-a, chat-b, channels, teams, calendar đạt; activity đạt 15/16 (T-100 trên điện thoại hết giờ
  một lần, chạy riêng thì đạt); chat-c chỉ kết luận được trên máy tính. Chưa chạy: search, shell, files, calls, meeting-a đến meeting-d, channel-meet, apps, bots, org-apps.
- `web/e2e`: 15 kịch bản đỏ từ trước đợt này (đỏ cả ở `7a4d3b2`), có vẻ đã cũ so với giao diện. Cần cập nhật.
- Outlook, Gmail và máy chủ thư thật; camera, micro thật; 49 camera cùng lúc; mạng xấu; Firefox, Safari; app Windows; cài và chia sẻ trên điện thoại
  thật; trình đọc màn hình; ghi hình.

## Việc cho phiên Chat trên máy của Hung
1. Lấy `wip/cloud-server`, tải gói BlueID thật, build và chạy lại toàn bộ test.
2. Chạy E2E với BlueID dev: các nhóm ở `tests/phase0/accept`, nhất là những nhóm ghi "chưa chạy" ở trên.
3. Thử tay: mở liên kết họp từ thư bằng tài khoản khác và bằng khách; đổi mới liên kết rồi mở liên kết cũ; trả lời lời mời từ Outlook và Gmail.
4. Đạt thì gộp `wip/cloud-server` vào `main`. Triển khai là quyết định của Hung.

## Dở dang và lỗi đã biết
- **BUG-342, BUG-343** (quy tắc tự xoá theo nhóm bỏ sót tệp đưa thẳng vào tab Tệp; tệp đó chưa qua DLP): `docs/do-dang/BUG-342-343.patch` (chỉ có trên `wip/cloud-server`). Phần máy chủ **chưa
  biên dịch**, test chưa chạy. Áp bằng `git apply -3`, xung đột nhỏ ở các tệp ngôn ngữ; xong thì xoá tệp này.
- eDiscovery chưa tìm được tệp đưa thẳng vào tab Tệp; bản ghi cuộc họp vẫn hết hạn dù đang giữ pháp lý.
- Đang có người chia sẻ mà mở Chat thì khung chat che bên phải hình (`media/calls.css`); ở 375 px nút phóng to che tên người chia sẻ; mất nút media thì biểu tượng
  mạng vẫn báo tốt; tin chat trong cuộc họp không hiện giờ (`media/CallChat.tsx`).
- Bấm Trả lời một bài, con trỏ chưa vào ô gõ; ảnh trong tab Tệp của kênh không có tên; thư mời họp lặp không ghi quy tắc lặp trong phần chữ.
- Người khác thấy "đang tắt tiếng" thay vì "không có micro"; Cài đặt › Thiết bị chưa có hai nút chỉnh hình.
- Thăm dò và lời khen chưa hẹn giờ, đánh dấu quan trọng hay giới hạn trả lời được; bài nhiều kênh chưa hẹn giờ được và chưa kèm tệp.
- Từ cần người Việt xem: "họp toàn thể", "phòng chuẩn bị", "chỗ chờ", "thông báo bật lên", "Tin chưa xem", "giao diện cuộc họp".

## Còn khác Teams, đã có thiết kế nhưng chưa làm
- **Chat cho khách không tài khoản (T-1001)**: thêm `messages.guest_name` và số thứ tự lúc được cho vào trên `call_participants`; hai đường riêng cho khách, chỉ đọc
  tin từ lúc vào tới lúc ra, chỉ chữ; `StoreGuestAsync` riêng dùng chung DLP và thông báo; thêm giá trị chính sách "mọi người trừ khách"; giữ, xoá, eDiscovery và
  báo cáo phải hiện tên khách kèm dấu "không có tài khoản". Làm máy chủ trước, web sau.
- **Sự kiện cả ngày, nhiều ngày**: cờ `all_day`, ngày thay cho giờ, iCalendar `VALUE=DATE`. Lớn nhất trong nhóm.
- **Nhắc trước họp**: chọn số phút cho từng cuộc, mặc định 15, tác vụ nền chạy mỗi phút.
- **Đề nghị giờ khác**: bảng đề nghị, người tổ chức nhận thì cập nhật cuộc họp; sau đó iTIP COUNTER.
- **Sửa "lần này và các lần sau"**: tách chuỗi, giữ `split_from_id`.
- Địa điểm của cuộc họp; tải nhiều tệp thành một ZIP (T-1004).
- Hiện lịch Outlook hoặc Google trong BlueChat: chờ Hung quyết.

## Mã còn trống
T-1005, BUG-345, D156. Các số nhỏ hơn không thấy trong sổ là bỏ trống; BUG-342, BUG-343, T-1001 và T-1004 dành cho việc dở ở trên.

## Còn hiệu lực từ bản bàn giao trước
- App máy tính đã phát hành 1.10.0. `src/BlueChat.Desktop.Core` đã đổi (T-1000, liên kết họp), nên cần bản 1.11.0; khoá ký chỉ có trên máy Windows.
- `BlueID.AspNetCore` đang dùng 1.26.0, đã có bản mới hơn, chưa nâng.
- Trên máy chủ: chưa có sao lưu tự động hằng đêm, đã hỏi Hung, chưa có trả lời; ghi hình đang tắt.
- Tải gói BlueID cần token GitHub Packages (quyền `read:packages`) trong biến môi trường `GITHUB_PACKAGES_TOKEN`.
