# Đối chiếu BlueChat với Microsoft Teams

Quy trình: đặc tả mục 3. Mỗi chức năng làm xong: đọc tài liệu chính thức của Microsoft (ghi URL + ngày đọc), liệt kê
hành vi, so từng dòng, dùng thử Teams thật nếu có tài khoản thử nghiệm, viết phép thử chấp nhận, rồi mới đánh `Xong`.

Trạng thái: `Chưa làm` / `Đang làm` / `Xong` / `Khác có chủ ý` (ghi lý do) / `Ngoài phạm vi` (đặc tả mục 11).

**Cách đối chiếu (docs/00 Z9, quyết định 2026-11-25):** đối chiếu tay trên **Teams desktop**, tài khoản do chủ sản phẩm
cấp, chỉ thao tác trong chat **"Just me"**. Dòng đã xem trên Teams thật ghi "đối chiếu tay trên Teams desktop, tài
khoản do chủ sản phẩm cấp, chat Just me, ngày …"; dòng chưa xem được ghi "chỉ đối chiếu theo tài liệu". Chức năng cần
nhiều người: ghi kịch bản, chủ sản phẩm đóng vai người thứ hai.

---

## Giới hạn (Z6)

Nguồn: <https://learn.microsoft.com/en-us/microsoftteams/limits-specifications-teams>. Trang cập nhật 2026-11-09,
đọc ngày 2026-11-25. Mục tiêu BlueChat: **bằng hoặc hơn** Teams. Cột "Đo được" điền ở Phase 12.

### Nhóm và kênh

| Hạng mục | Teams | Mục tiêu BlueChat | Đo được |
|---|---|---|---|
| Nhóm một người tạo được | theo giới hạn 250 đối tượng thư mục (trừ quản trị viên toàn cục) | 250 (cấu hình được theo tenant) | |
| Nhóm một người là thành viên (gồm nhóm lưu trữ) | 1 000 | 1 000 | |
| Thành viên một nhóm | 25 000 (gồm thành viên kênh chia sẻ từ ngoài) | 25 000 | |
| Chặn @nhóm/@kênh khi nhóm lớn hơn | 10 000 thành viên | 10 000 | |
| Chủ nhóm mỗi nhóm | 100 | 100 | |
| Nhóm toàn tổ chức mỗi tenant (gồm lưu trữ) | 5 | 5 | |
| Thành viên nhóm toàn tổ chức | 10 000 | 10 000 | |
| Kênh mỗi nhóm (gồm kênh đã xoá; chuẩn + riêng tư + chia sẻ) | 1 000 | 1 000 | |
| Thành viên kênh riêng tư | 5 000 | 5 000 | |
| Kênh chia sẻ mỗi nhóm | 1 000 (trong tổng 1 000) | 1 000 | |
| Số nhóm một kênh chia sẻ được chia sẻ tới (trừ nhóm cha) | 50 | 50 | |
| Thành viên trực tiếp kênh chia sẻ | 5 000, gồm tối đa 50 nhóm (mỗi nhóm tính 1) | 5 000 | |
| Kênh đã xoá khôi phục được trong | 30 ngày (vẫn tính vào giới hạn) | 30 ngày | |
| Nhập nhóm người dùng vào nhóm | 3 500 | 3 500 | |
| Cỡ bài đăng kênh | ≈ 100 KB (không tính ảnh base64) | 100 KB | |
| Nhãn (tag) mỗi nhóm | 200 | 200 | |
| Thành viên gán cho một nhãn | 200 | 200 | |
| Nhãn gán cho một người mỗi nhóm | 25 | 25 | |
| Nhãn mặc định gợi ý mỗi nhóm | 25 | 25 | |
| Tên kênh: ký tự cấm | `~ # % & * { } + / \ : < > ? \| ' " , ..`, mã 0x00–0x1F, 0x80–0x9F | **Khác có chủ ý** (chủ sản phẩm chấp nhận 2026-11-25): cho phép ký tự đặc biệt vì BlueChat không lưu kênh thành thư mục; **vẫn chặn** ký tự điều khiển (C0, C1, DEL), ký tự hướng ẩn (bidi), ký tự độ rộng 0, khoảng trắng đầu/cuối, và tên có ký tự đồng hình dễ giả dạng (trộn chữ viết theo Unicode TR39, ví dụ chữ Kirin trông như Latin) | |
| Tên kênh: từ dành riêng | forms, CON, CONIN$, CONOUT$, PRN, AUX, NUL, COM1–9, LPT1–9, desktop.ini, _vti_; không bắt đầu bằng `_` hay `.`, không kết thúc bằng `.` | Khác có chủ ý: không cần (lý do như trên) | |

### Chat và tin nhắn

| Hạng mục | Teams | Mục tiêu BlueChat | Đo được |
|---|---|---|---|
| Người trong một chat (nhóm) | 250 | 250 | |
| Thêm vào chat nhóm cùng lúc | 200 | 200 | |
| Chat > 20 người thì tắt | trả lời tự động Outlook, lời nhắn trạng thái, đang gõ, gọi thoại/video, chia sẻ, đã xem, "Set Delivery Options" | **Khác có chủ ý** (chủ sản phẩm chấp nhận 2026-11-25): "đang gõ" và "đã xem" giữ tới **ngưỡng cấu hình được, mặc định 50 người**; nhiều người thì gộp hiển thị ("5 người đang gõ"); chốt mặc định sau phép thử tải Phase 12. Gọi từ chat như Teams (20) | |
| Người trong cuộc gọi thoại/video từ chat | 20 | 20 (lớn hơn → chuyển thành cuộc họp) | |
| Tệp đính kèm mỗi tin | 10 | 10 | |
| Cỡ tệp trong chat | 100 MB | 100 MB (chính sách tenant đặt được cao hơn) | |
| Cỡ tin | ≈ 100 KB (khuyến nghị ≤ 80 KB) | 100 KB | |
| Tên miền tin cậy cho truy cập bên ngoài | 4 000 | 4 000 | |
| Email vào kênh | 24 KB thư, 20 tệp < 10 MB, 50 ảnh, giới hạn tần suất | Ngoài phạm vi (đặc tả 8.3, 11) | |

### Họp và cuộc gọi

| Hạng mục | Teams | Mục tiêu BlueChat | Đo được |
|---|---|---|---|
| Người trong cuộc họp (chat + gọi vào) | 300 (Business Basic/Standard/Premium, Essentials, A1); tới 1 000 (E3/E5/A3/A5/G3/G5…) | 300 trên một nút SFU; 1 000 bằng ghép tầng (Phase 12) | |
| Thời lượng cuộc họp/sự kiện | 30 giờ | 30 giờ | |
| Bản ghi tối đa | 4 giờ hoặc 1,5 GB, rồi tự ghi tiếp tệp mới | **Khác có chủ ý** (chủ sản phẩm chấp nhận 2026-11-25): ghi từng luồng, cắt đoạn mỗi 4 giờ; dung lượng **tính vào hạn mức lưu trữ của tenant** và theo **chính sách lưu giữ**; hết hạn mức thì dừng ghi và báo người tổ chức | |
| Bản ghi không tải lên Stream giữ để tải về | 20 ngày | Theo chính sách lưu giữ của tenant (mặc định ≥ 20 ngày) | |
| Phòng nhóm (breakout) | chỉ khi cuộc họp ≤ 1 000 người | ≤ 1 000 người | |
| Hết hạn cuộc họp (bản xem trước) | một lần: 60 ngày sau giờ họp; Họp ngay: 60 ngày sau khi tạo liên kết; lặp có ngày kết thúc: 60 ngày sau lần cuối; lặp không kết thúc: 1 năm sau lần dùng cuối; vào/sửa trước hạn cộng 60 ngày (trừ Họp ngay) | Như Teams | |
| Cỡ tệp PowerPoint | 2 GB | Ngoài phạm vi (PowerPoint Live, đặc tả 11) | |
| Trình duyệt: luồng video vào trong họp | Teams web chỉ 1 luồng (video hoặc màn hình) | Khác có chủ ý: BlueChat là ứng dụng web, hiển thị lưới nhiều luồng trên trình duyệt | |

### Webinar, town hall, sự kiện trực tiếp

| Hạng mục | Teams | Mục tiêu BlueChat | Đo được |
|---|---|---|---|
| Webinar | trang không nêu số riêng; dùng giới hạn cuộc họp (30 giờ) | Như cuộc họp; người dự đo ở Phase 12 | |
| Town hall | trang không nêu số riêng | Ghép tầng SFU, mục tiêu ≥ 10 000 người xem; đo ở Phase 12 | |
| Sự kiện trực tiếp (live events) | ngừng 2026-06-30 (sự kiện đã lên lịch trước đó chạy tới 2027-02-28): 10 000 người xem, 4 giờ, 15 sự kiện đồng thời mỗi tổ chức | Không làm riêng; town hall thay thế | |

### Lưu trữ

| Hạng mục | Teams | Mục tiêu BlueChat | Đo được |
|---|---|---|---|
| Dung lượng mỗi tổ chức | 1 TB + 10 GB mỗi giấy phép (F1: 1 TB) | Theo gói tenant (`tenant.tenants.limits`) | |
| Tệp của một nhóm | 25 TB mỗi site/nhóm | 25 TB | |
| Cỡ một tệp tải lên | 250 GB | 250 GB (tus, tải tiếp khi đứt) | |

---

## Bảng chức năng (Z8)

Cột: Mã · Chức năng · Mục đặc tả · Hành vi của Teams (tóm tắt) · Nguồn (URL + ngày đọc) · BlueChat · Khác biệt · Bằng chứng.
Cột "Hành vi" và "Nguồn" điền khi làm chức năng đó (không ghi theo trí nhớ, đặc tả 3 bước 1).

### 8.1 Chat

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-001 | Bắt đầu chat 1-1 | 8.1 | | | Đang làm — API tạo/lấy chat 1-1 duy nhất, có kiểm đồng thời | Web có "Chat mới" tìm trong người đã đăng nhập (danh bạ đầy đủ chờ BlueID B3) | `ChatCoreTests.Direct_chat_is_unique…`; chưa đối chiếu Teams |
| T-002 | Chat nhóm nhiều người | 8.1 | Tối đa 250 người trong chat nhóm | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/chat-with-others-in-microsoft-teams) | Đang làm — API tạo chat nhóm (2–249 người được mời + người tạo), chỉ người đang hoạt động cùng tenant | Web "Chat mới" tìm trong người đã đăng nhập; danh bạ đầy đủ chờ BlueID B3 | `ChatCoreTests.A_named_group_chat…`, Vitest `ChatPeople.test.tsx` |
| T-003 | Đặt tên chat nhóm | 8.1 | Đặt tên khi tạo ("Type a group name") hoặc sau đó; trang không ghi ai được đổi tên và giới hạn độ dài | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/chat-with-others-in-microsoft-teams) | Đang làm — mọi thành viên đổi tên được, 1–200 ký tự, có tin hệ thống | Web có đổi tên trong bảng người; chưa đối chiếu thao tác trên Teams (cần chat nhóm, ngoài "Just me") | `ChatMembershipTests.Renaming…` |
| T-004 | Ảnh của chat nhóm | 8.1 | Chỉ chat nhóm (không 1-1, không chat họp); tải ảnh lên tối đa 4 MB hoặc chọn hình minh hoạ/emoji; chat đã tắt tiếng hiện biểu tượng tắt tiếng thay ảnh | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/personalize-your-group-chat-image-in-microsoft-teams) | Đang làm — API + web: thành viên đổi/bỏ ảnh (PNG/JPEG/GIF/WebP ≤ 4 MB), tin hệ thống, ảnh ở danh sách và đầu chat; chọn emoji làm ảnh (vẽ thành PNG 256×256 trên nền theme, tải lên như ảnh); chat đã tắt tiếng hiện dấu tắt tiếng thay ảnh | Chưa có thư viện hình minh hoạ riêng của BlueChat (cần thiết kế) | `FileUploadTests.A_group_chat_image…` |
| T-005 | Thêm người, chọn chia sẻ lịch sử (không / N ngày / toàn bộ) | 8.1 | "View and add participants" > "Add people", "choose how much of the chat history to include"; chỉ cho chat nhóm, không cho 1-1 | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/chat-with-others-in-microsoft-teams) | Đang làm — API: mọi thành viên thêm tối đa 200 người/lần, tổng ≤ 250, không / 1–365 ngày / toàn bộ; tin hệ thống | Nhãn chính xác và giới hạn số ngày của Teams chưa có trong tài liệu — cần chủ sản phẩm đóng vai người thứ hai để quan sát; web có bảng thêm người | `ChatMembershipTests.Any_member_adds…`, `…Parallel_additions…` |
| T-006 | Xoá người khỏi chat | 8.1 | Chỉ khi admin bật cài đặt; chat nhóm từ 3 người; người bị xoá "can see past messages but can't send new ones or see future content"; có tin báo trong chat | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/leave-or-remove-someone-from-a-group-chat-in-microsoft-teams) | Đang làm — API theo đúng các điều kiện trên, chính sách nhắn tin mặc định tắt | Chưa có UI quản trị chính sách (Phase 11); web có bảng người trong chat | `ChatMembershipTests.Removal_needs…` |
| T-007 | Rời chat | 8.1 | "More options" > "Leave"; tin của người rời vẫn trong lịch sử; "You can rejoin only if someone invites you again" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/leave-or-remove-someone-from-a-group-chat-in-microsoft-teams) | Đang làm — API rời chat nhóm, có tin hệ thống, đọc lại được tin cũ, vào lại chỉ khi được thêm | Trang không nói về chat 1-1; BlueChat không cho rời 1-1/chat cá nhân. Web có nút "Rời chat" | `ChatMembershipTests.Leaving_works…` |
| T-008 | Chat với chính mình | 8.1 | Có mục “Just me” trong danh sách và khung soạn tin | Quan sát Teams desktop, chat Just me, 2026-11-27 | Đang làm — web tạo chat cá nhân, đồng bộ theo sequence, gửi và đánh dấu đã đọc qua API | Chưa nghiệm thu với BlueID/Teams thật (tệp, định dạng giàu dùng chung khung soạn với mọi chat) | `ChatCoreTests`; kiểm UI Vitest, chưa E2E đăng nhập |
| T-009 | Ghim chat | 8.1 | Đưa chat lên danh sách riêng ở đầu (kéo hoặc "Move to"), "You choose the order" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/hide-unhide-mute-add-a-chat-to-favorites-or-mark-a-chat-as-unread-in-microsoft-teams) | Đang làm — API + web: ghim/bỏ ghim, mục "Đã ghim", sắp lại qua API | Web sắp lại bằng kéo thả hoặc menu "Đưa lên/xuống" (bàn phím); Teams không nêu số tối đa (BlueChat 100) | `ChatListStateTests.Pinned_chats…`, Vitest |
| T-010 | Ẩn chat | 8.1 | "hidden until someone posts a new message to it"; bỏ ẩn qua tìm kiếm > Unhide | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/hide-unhide-mute-add-a-chat-to-favorites-or-mark-a-chat-as-unread-in-microsoft-teams) | Đang làm — API + web: ẩn, hiện lại khi có tin, `includeHidden` để bỏ ẩn | Web: gõ vào ô tìm danh sách hiện chat đã ẩn khớp tên, nút "Bỏ ẩn"; tìm theo tên người cần danh bạ B3 | `ChatListStateTests.A_hidden_chat…` |
| T-011 | Tắt thông báo một chat | 8.1 | Chỉ báo @nhắc tên; vẫn in đậm khi chưa đọc nhưng không cộng huy hiệu; mục "Muted" riêng | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/hide-unhide-mute-add-a-chat-to-favorites-or-mark-a-chat-as-unread-in-microsoft-teams) | Đang làm — API + web: tắt/bật, có hạn tuỳ chọn, biểu tượng trên danh sách, bộ lọc | Chặn thông báo và huy hiệu làm ở Phase 4; chưa có mục riêng cho chat đã tắt | `ChatListStateTests.Muting…` |
| T-012 | Đánh dấu chưa đọc | 8.1 | "The next time you open the chat, it'll appear unread" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/hide-unhide-mute-add-a-chat-to-favorites-or-mark-a-chat-as-unread-in-microsoft-teams) | Đang làm — API + web: cờ chưa đọc, xoá khi đọc lại, đồng bộ các phiên | | `ChatListStateTests.Mark_as_unread…` |
| T-013 | Lọc danh sách (chưa đọc, chat, cuộc họp, đã tắt tiếng) | 8.1 | Trang Microsoft đã đọc không liệt kê bộ lọc | — | Đang làm — web: Tất cả / Chưa đọc / Chat / Cuộc họp / Đã tắt thông báo | Cần quan sát bộ lọc trên Teams desktop (chat "Just me") | Vitest `ChatWorkspace.test.tsx` |
| T-014 | Mục tự tạo (sections) cho chat và kênh | 8.1 | Tối đa 50 mục, 50 cuộc trò chuyện mỗi mục; "Move to"; kéo thả chat và mục; mục chứa cả chat và kênh | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/teams-channels/reorder-chats-and-channels-in-microsoft-teams) | Đang làm — API + web cho chat: tạo, đổi tên, xoá, sắp thứ tự, chuyển chat | Kéo thả chat vào mục / ra khỏi mục; sắp lại chat trong mục và sắp lại mục bằng kéo thả (menu cho bàn phím); kênh ở Phase 3 | `ChatSectionsTests`, Vitest |
| T-015 | Xem chat và kênh gộp chung hoặc tách riêng | 8.1 | | | Chưa làm | | |
| T-016 | Định dạng chữ đầy đủ (đậm, nghiêng, gạch, màu, cỡ, tiêu đề, danh sách, trích dẫn, bảng, liên kết) | 8.1 | Có nút định dạng trong khung soạn (quan sát nút ở T-019) | Quan sát Teams desktop, chat Just me, 2026-11-27 | Đang làm — web TipTap + máy chủ HtmlSanitizer, đủ các kiểu trong spec | Chưa đối chiếu từng thao tác với Teams (chưa có trang Microsoft liệt kê) | `MessageContentTests`, Playwright `rich-editor.spec.ts` |
| T-017 | Khối mã có tô màu cú pháp | 8.1 | | | Đang làm — khối mã lowlight khi soạn, highlight.js khi hiển thị theo `language-xxx` | Chưa đối chiếu với Teams (web: ô chọn ngôn ngữ khi con trỏ trong khối mã, hoặc gõ ```` ```js ````) | `MessageContentTests.Formatting…`, `SafeHtml.test.tsx` |
| T-018 | Phím tắt kiểu Markdown khi gõ | 8.1 | | | Đang làm — quy tắc nhập của TipTap StarterKit (`**`, `*`, `#`, `-`, `1.`, `>`, ```` ``` ````) | Chưa đối chiếu tập phím tắt với Teams | Playwright `rich-editor.spec.ts` |
| T-019 | Emoji; chèn ảnh bằng dán và kéo thả | 8.1 | Có nút “Emoji, GIFs and Stickers” và “Attach media” trong khung soạn | Quan sát Teams desktop, chat Just me, 2026-11-27 | Đang làm — dán (ảnh chụp màn hình) hoặc thả tệp vào khung soạn thành tệp đính kèm; emoji có sẵn | Chưa có GIF/sticker; chưa đối chiếu thao tác dán/kéo thả với Teams | Vitest `ChatComposer.test.tsx`, Playwright `rich-editor.spec.ts` |
| T-020 | Đính kèm tệp | 8.1 | Có nút “Attach files” trong khung soạn | Quan sát Teams desktop, chat Just me, 2026-11-27 | Đang làm — API + web: tải lên tus tiếp tục được, kiểm byte, chặn chương trình, 100 MB/tệp, 10 tệp/tin, tải xuống theo quyền | Web: nút đính kèm, tải lên tiếp tục được, ảnh hiện trong tin, tệp khác tải xuống; có thanh tiến độ, dán và kéo thả; chưa đối chiếu với Teams | `FileUploadTests`, Vitest `tus.test.ts` |
| T-021 | Sửa tin nhắn ("Đã sửa", lịch sử phiên bản cho tuân thủ) | 8.1 | "You can edit any message that you have sent"; "no limit to how many times"; admin có thể chặn | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/edit-or-delete-a-sent-message-in-microsoft-teams) | Đang làm — API + web: sửa tại chỗ, nhãn "Đã sửa", bản cũ lưu `message_versions`, chính sách `allowEditSentMessages` | Trang không nói về nhãn "Edited" — cần quan sát trên Teams trong "Just me" | `ChatMessageChangeTests.Only_the_sender_edits…`, Vitest |
| T-022 | Xoá tin, hoàn tác trong khoảng ngắn | 8.1 | "More options > Delete"; "Go to the deleted message and select Undo"; không nêu thời hạn | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/edit-or-delete-a-sent-message-in-microsoft-teams) | Đang làm — API + web: chỗ giữ "Tin nhắn này đã bị xoá", nút Hoàn tác cho người gửi, không thời hạn, chính sách `allowDeleteSentMessages` | Spec nói "khoảng ngắn", Microsoft không nêu thời hạn (docs/00 D3); chữ chỗ giữ của Teams chưa quan sát | `ChatMessageChangeTests.A_deleted_message…`, Vitest |
| T-023 | Trả lời trích dẫn một tin | 8.1 | Chưa có trang Microsoft hiện hành cho chat; hỏi đáp cộng đồng mâu thuẫn | — | Đang làm — API + web: nút Trả lời, thanh "Đang trả lời", trích dẫn sống (sửa/xoá gốc phản ánh) | Cần quan sát trên Teams desktop (chat "Just me") cách trả lời và nhấn vào trích dẫn | `ChatReplyForwardPinSaveTests.A_reply…` |
| T-024 | Chuyển tiếp tin sang chat khác | 8.1 | Tới người, chat nhóm hoặc kênh; "up to five messages at a time", gộp một tin theo thứ tự gốc, thêm ghi chú phía trên | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/forward-messages-in-microsoft-teams) | Đang làm — API + web: chọn tối đa 5 tin bằng ô đánh dấu, chọn chat đích, ghi chú tuỳ chọn; gửi theo thứ tự trong chat | Chưa tới kênh (Phase 3); chưa chặn theo nhãn nhạy cảm (Phase 11) | `ChatReplyForwardPinSaveTests.Forwarding…`, Vitest `forwards several picked messages…` |
| T-025 | Thả cảm xúc bằng mọi emoji | 8.1 | Chọn nhanh tối đa 5 emoji, thư viện đầy đủ; "add up to 20 reactions per message"; chạm lại để gỡ | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/like-or-react-to-messages-834681bf-ad45-4c12-a384-82db7208d5c8) | Đang làm — API nhận mọi emoji đơn (màu da, ZWJ, cờ, keycap), ≤ 20/người/tin; web: 6 emoji chọn nhanh riêng của BlueChat + bảng chọn đầy đủ (1906 emoji Unicode 16.0, theo nhóm, tìm theo tên, chọn màu da), chip bật/tắt | Chưa có emoji tuỳ biến của tổ chức (tìm được bằng tên tiếng Việt CLDR, bỏ dấu, hoặc tiếng Anh) | `ChatMessageChangeTests.Reactions…`, Vitest |
| T-026 | Ghim tin trong chat | 8.1 | "Only one message can be pinned at a time", mọi người trong chat thấy; "Anyone in a chat, except guests, can unpin … or replace" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-gb/teams/chat/pin-a-chat-message-to-the-top-of-a-chat-in-microsoft-teams) | Đang làm — API + web: ghim/thay/bỏ ghim, thanh tin đã ghim ở đầu chat (bấm để nhảy tới tin), sự kiện `chat.pin.changed` | Chưa quan sát cách Teams hiển thị thanh ghim | `ChatReplyForwardPinSaveTests.One_message…`, `…Parallel_pins…` |
| T-027 | Lưu tin | 8.1 | Mục "Saved" ở đầu danh sách; phản ánh bản sửa; tin bị xoá ghi "Message has been deleted by author" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/save-a-chat-or-channel-message-in-microsoft-teams) | Đang làm — API + web: lưu/bỏ lưu, mục "Đã lưu" ở đầu danh sách, mới nhất trước | Chưa có bộ lọc chat/kênh trong mục Đã lưu (kênh ở Phase 3) | `ChatReplyForwardPinSaveTests.Saved_messages…` |
| T-028 | Khung soạn mở rộng | 8.1 | | | Đang làm — nút "Định dạng" mở thanh công cụ và khung soạn cao hơn | Chưa đối chiếu với Teams | Playwright `rich-editor.spec.ts` |
| T-029 | Lưu nháp tự động theo từng chat | 8.1 | Trang Microsoft đã đọc không mô tả nháp | — | Đang làm — API + web: nháp theo chat lưu trên máy chủ, đồng bộ mọi thiết bị, gửi thì xoá | Web hiện "Nháp: …" trong danh sách; chưa quan sát nhãn nháp của Teams | `ChatDraftsAndPriorityTests.A_draft…`, Vitest |
| T-030 | Hẹn giờ gửi | 8.1 | Chọn ngày giờ, "sent automatically at the time you set"; sửa, đổi giờ, xoá; phải đang ở trong chat | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/schedule-chat-messages-in-microsoft-teams) | Đang làm — API + worker + web: hẹn giờ, danh sách hẹn giờ, sửa nội dung và giờ, huỷ, báo lỗi khi không gửi được | Chưa quan sát cách Teams hiển thị tin hẹn giờ | `ChatScheduledTests`, Vitest |
| T-031 | Đánh dấu tin quan trọng | 8.1 | Tin hiện chữ "IMPORTANT!"; đặt trước khi gửi hoặc sửa sau; chọn Standard để bỏ | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/chat/mark-a-message-as-important-in-microsoft-teams) | Đang làm — API + web: chọn mức khi soạn, đổi thường/quan trọng khi sửa, nhãn "QUAN TRỌNG!" | Tin khẩn giữ nguyên mức khi sửa (nhắc lại chỉ bắt đầu lúc gửi) | `ChatDraftsAndPriorityTests.Importance…` |
| T-032 | Tin khẩn: nhắc lại người nhận theo chu kỳ tới khi đọc | 8.1 | "every 2 minutes for 20 minutes or until" đọc; chính sách Priority notifications, mặc định bật | [learn.microsoft.com](https://learn.microsoft.com/en-us/microsoftteams/teams-add-on-licensing/pri-message), [learn.microsoft.com](https://learn.microsoft.com/en-us/microsoft-365/frontline/messaging-policies-hc), đọc 2026-11-29 | Đang làm — API + worker + web: 10 lần nhắc mỗi 2 phút, dừng khi đọc/rời/xoá, chính sách `allowUrgentMessages`, thanh cảnh báo | Thông báo đẩy/âm thanh ở Phase 4 | `ChatDraftsAndPriorityTests.Urgent…`, `…Two_workers…` |
| T-033 | Nhắc tên @người, gợi ý khi gõ, thông báo ưu tiên | 8.1 | | | Đang làm — gợi ý khi gõ @, máy chủ chỉ ghi người đang ở trong chat (`mentions`) | Thông báo ưu tiên ở Phase 4 | `MessageContentTests.Mentions…`, `RichMessageApiTests`, Playwright |
| T-034 | @mọi người trong chat | 8.1 | | | Đang làm — mục "Mọi người" trong gợi ý, ghi `everyone` | Thông báo ở Phase 4 | `MessageContentTests.Mentions…` |
| T-035 | @kênh, @nhóm | 8.1 | "@<team name> to notify everyone on that team", "@<channel name> to notify everyone in that channel"; trong chat dùng @everyone | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/teams/notifications-settings/use-mentions-to-get-someone-s-attention-in-microsoft-teams) | Đang làm — trình soạn bài, luồng và trả lời của kênh là trình soạn giàu định dạng có gợi ý sau "@": người đọc kênh, @kênh, @nhóm (chỉ kênh chuẩn), nhãn; máy chủ chỉ giữ nhắc tên hợp lệ và luôn hiện tên hiện tại; nhắc được cả người chưa có trong luồng (docs/00 D22) | Thông báo cho người được nhắc thuộc Phase 4; sửa tin vẫn là chữ thường; đăng chéo không mang nhắc tên; chưa đối chiếu trên Teams desktop | `ChannelMentionsTests`, `ChannelPosts.test.tsx` |
| T-036 | @nhãn (tag) | 8.1 | Nhãn có người thì "can be used in @mentions by anyone on the team"; dùng được trong kênh riêng tư và chia sẻ; người được gắn nhãn nhận thông báo | [learn.microsoft.com, cập nhật 2026-10-07, đọc 2026-11-30](https://learn.microsoft.com/en-us/microsoftteams/manage-tags) | Đang làm — thành viên nhóm nhắc được mọi nhãn có người, ở mọi kênh của nhóm; nhắc lưu `kind=tag` kèm mã nhãn | Thông báo cho người trong nhãn thuộc Phase 4; nhãn tự động (chức danh, phòng ban) chờ danh bạ BlueID; dùng nhãn để mở chat chưa làm | `ChannelMentionsTests` |
| T-037 | Đã gửi / đã xem (theo người dùng và chính sách) | 8.1 | "Seen" khi người nhận đọc trong cửa sổ chat; nhóm: khi mọi người đã đọc, "Read by" khi ≤ 20 người; cần mọi người bật; mặc định bật; chính sách User controlled / On / Off for everyone | [support.microsoft.com](https://support.microsoft.com/en-us/teams/chat/use-read-receipts-for-messages-in-microsoft-teams), [learn.microsoft.com](https://learn.microsoft.com/microsoftteams/messaging-policies-in-teams), đọc 2026-11-29 | Đang làm — API + web: "Đã gửi"/"Đã xem" trên tin của mình, `read-by`, cài đặt cá nhân, chính sách, giới hạn 20; bấm "Đã xem" hiện danh sách người đã đọc | Biểu tượng của Teams không chép, BlueChat dùng chữ | `ChatReadReceiptsTests`, Vitest |
| T-038 | Đang gõ | 8.1 | | | Đang làm — sự kiện `chat.typing` (tối đa 1 lần/2 giây khi gõ), web hiện "<tên> đang gõ…" 4 giây | Chưa đối chiếu cách Teams hiển thị | `ChatComposer.test.tsx` |
| T-039 | Xem trước liên kết (chặn SSRF, tắt được theo chính sách) | 8.1 | Chính sách "URL previews", mặc định bật | [learn.microsoft.com, đọc 2026-11-29](https://learn.microsoft.com/en-us/microsoftteams/settings-policies-reference) | Đang làm — API + web: thẻ (trang, tiêu đề, mô tả, ảnh qua kho BlueChat), chặn SSRF, cache 24 giờ, chính sách `allowUrlPreviews` | Gỡ thẻ xem trước từng tin: tài liệu Microsoft (support/learn, tìm 2026-11-29) không mô tả, chỉ có hỏi đáp cộng đồng — cần quan sát trên Teams trước khi làm; chưa đối chiếu giao diện với Teams | `LinkPreview*Tests`, Vitest |
| T-040 | Xem trước ảnh, video, PDF ngay trong chat | 8.1 | | | Đang làm — ảnh hiện trong tin; video/âm thanh phát tại chỗ khi bấm (chỉ tải lúc đó); PDF xem ngay trong tin (khung, trình xem có sẵn của trình duyệt, chỉ tải khi bấm) hoặc mở tab mới | Không dùng pdf.js (trình duyệt đã có trình xem PDF, không thêm thư viện); chưa có ảnh thu nhỏ phía máy chủ; chưa đối chiếu với Teams | Vitest `Attachments.test.tsx` |
| T-041 | Thăm dò trong chat (một/nhiều lựa chọn, ẩn danh, hạn chót, kết quả) | 8.1 | Câu hỏi và ít nhất 2 câu trả lời (tối đa 10); "Multiple selections"; "Record names of respondents" (chỉ người tạo thấy tên); "Share aggregated results with respondents" | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/teams/apps-service/create-a-poll-in-microsoft-teams) | Đang làm — tạo trong chat (nút trong khung soạn) và trong kênh (bài thăm dò); chọn một/nhiều; ghi tên (chỉ người tạo thấy ai chọn gì); chia sẻ kết quả (người trả lời thấy sau khi chọn); đổi lựa chọn tới khi đóng; người tạo đóng; quyền theo quyền đọc tin; cập nhật tức thời (docs/00 D30) | Chưa có hạn chót tự đóng, xuất kết quả; đổi phiếu/đóng là quyết định của BlueChat (Microsoft không ghi); chưa đối chiếu trên Teams desktop | `PollsTests`, `PollCard.test.tsx` |
| T-042 | Thẻ ứng dụng (lược đồ Adaptive Cards), nút hành động | 8.1 | | | Chưa làm | | |
| T-043 | Tab trong chat: Tệp, Ảnh | 8.1 | | | Đang làm — API `GET /chats/{id}/files` (tất cả / chỉ ảnh, theo cửa sổ đọc) + web: tab "Trò chuyện / Tệp / Ảnh" dưới đầu chat (phím mũi tên chuyển tab, khung soạn giữ nguyên khi chuyển) | Chưa đối chiếu với Teams; chưa có tab tự thêm (Phase 9) | `FileUploadTests.The_files_tab…`, Vitest |
| T-044 | Tìm trong chat hiện tại (`Ctrl+F`), nhảy tới tin cũ | 8.1 | Nút "Find in chat" ở đầu chat mở khung tìm bên cạnh; ô "Enter a search keyword...", chỉ tìm khi bấm Enter/nút tìm (không tìm khi đang gõ), nút "Clear"; bộ lọc "Has attachment"; kết quả mới nhất trước, nhóm theo tháng, mỗi dòng: ảnh đại diện, người gửi, ngày, đoạn trích có tô từ khoá; không phân biệt hoa thường | Đối chiếu tay trên Teams desktop, tài khoản do chủ sản phẩm cấp, chat Just me, 2026-11-29 | Đang làm — API tìm bỏ dấu có chỉ mục trigram, tìm cả tên tệp đính kèm, lọc `hasAttachment` (để trống từ khoá thì liệt kê mọi tin có tệp); web Ctrl+F, tìm khi đang gõ (chờ 300 ms), nút lọc "Có tệp", mỗi kết quả có người gửi, ngày giờ, đoạn trích tô từ khoá (bỏ dấu như máy chủ) và tên tệp; nhảy tới và tô sáng | Khác có chủ ý: tìm khi đang gõ thay vì phải bấm Enter, khung tìm nằm trên luồng tin chứ không phải khung bên; không nhóm theo tháng (ngày ghi ở từng dòng). Chưa thử phím Ctrl+F trên Teams desktop | `ChatPagingAndSearchTests`, Vitest `searchHighlight.test.ts`, `ChatWorkspace.test.tsx` |
| T-045 | Nhảy tới tin chưa đọc đầu tiên | 8.1 | | | Đang làm — nút "Tới tin nhắn chưa đọc đầu tiên" khi tin đó chưa hiển thị | Chưa đối chiếu với Teams | Vitest `ChatWorkspace.test.tsx` |

### 8.2 Nhóm

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-050 | Tạo nhóm từ đầu | 8.2 | Phải đặt tên nhóm, mô tả tuỳ chọn; "As the creator of the team, you're the owner"; tối đa 250 nhóm làm chủ; tổ chức có thể giới hạn ai được tạo nhóm; kênh đầu tiên phải có tên | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/create-a-team-from-scratch-174adf5f-846b-4780-b765-de1a0a737e2b) | Đang làm — API tạo nhóm với tên, mô tả, kênh đầu tiên, thành viên ban đầu; người tạo là chủ nhóm; giới hạn 250; chính sách `allowCreateTeams`; web: "Tạo nhóm" (tên, mô tả, riêng tư/công khai, tên kênh đầu tiên, thêm người) | chưa đối chiếu trên Teams desktop | `TeamsTests.A_new_team_has_its_creator…`, `TeamsTests.Creating_checks…`, `TeamPanels.test.tsx`, `teams.spec.ts` |
| T-051 | Tạo nhóm từ mẫu | 8.2 | Mẫu gồm tên, mô tả, riêng tư/công khai, cài đặt, tối đa 15 kênh chuẩn (cùng ứng dụng/tab); không mang thành viên, ảnh, tệp, cài đặt kênh, kênh riêng tư; quản trị viên tạo mẫu từ đầu, từ nhóm có sẵn, từ mẫu khác và gán bằng chính sách | [learn.microsoft.com, cập nhật 2026-02-04, đọc 2026-11-30](https://learn.microsoft.com/en-us/microsoftteams/get-started-with-teams-templates-in-the-admin-console) | Đang làm — tạo nhóm chọn "Một mẫu": thấy mô tả và các kênh, riêng tư/công khai lấy theo mẫu (đổi được), nhóm mới có cài đặt và kênh của mẫu; bốn mẫu riêng của BlueChat theo ngôn ngữ người dùng (docs/00 D21); quản trị viên tạo/sửa/xoá mẫu của tổ chức và tạo mẫu từ nhóm có sẵn qua API có kiểm quyền, có nhật ký kiểm tra | Chưa có giao diện quản trị mẫu và chính sách mẫu (Phase 11), ứng dụng/tab trong mẫu (Phase 9–10), tạo mẫu từ mẫu khác; chưa đối chiếu trên Teams desktop | `TeamTemplatesTests`, `TeamPanels.test.tsx` |
| T-052 | Tạo nhóm từ nhóm khác (chọn sao chép kênh, cài đặt, thành viên) | 8.2 | Phần chép được: "apps, tabs, settings, channels, members"; kênh chép "the channel structure (but not the messages in the channel)"; members chép "members and owners"; quyền riêng tư không chọn thì "copied from the original team"; không dùng cho nhóm toàn tổ chức | [learn.microsoft.com (Graph team: clone), cập nhật 2026-05-19, đọc 2026-11-29](https://learn.microsoft.com/en-us/graph/api/team-clone?view=graph-rest-1.0) | Đang làm — chủ nhóm gốc chọn tên, mô tả, riêng tư/công khai (mặc định theo nhóm gốc), chép kênh chuẩn (tên, mô tả), cài đặt, thành viên và chủ nhóm; người tạo là chủ nhóm mới; không chép bài; web: "Bắt đầu từ: Nhóm bạn làm chủ" khi tạo nhóm | Trang hỗ trợ của Microsoft về chức năng này không đọc được, chỉ có tài liệu Graph; ứng dụng và tab chờ Phase 10; không chép kênh riêng tư (Microsoft không nói); chỉ chủ nhóm gốc mới chép được là lựa chọn của BlueChat; chưa đối chiếu trên Teams desktop | `TeamsTests.A_team_is_made_from_another…`, `TeamPanels.test.tsx` |
| T-053 | Công khai / riêng tư / toàn tổ chức | 8.2 | Mặc định riêng tư ("Teams are automatically private"); công khai: "anyone in the org can join"; toàn tổ chức tự thêm mọi người, tối đa 5 mỗi tenant | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/create-a-team-from-scratch-174adf5f-846b-4780-b765-de1a0a737e2b) | Đang làm — riêng tư (mặc định) và công khai | Toàn tổ chức chưa làm: cần danh bạ BlueID (docs/00 D18) | `TeamsTests.Public_teams_are_found…` |
| T-054 | Vai trò chủ nhóm / thành viên / khách | 8.2 | "A team can have multiple owners", tối đa 100 chủ nhóm | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/add-members-to-a-team-in-microsoft-teams-aff2249d-b456-4bc3-81e7-52327b6b38e9) | Đang làm — chủ nhóm/thành viên, đổi vai trò, tối đa 100 chủ nhóm; nhóm luôn còn ít nhất một chủ nhóm | Khách chờ BlueID (R1); quy tắc chủ nhóm cuối là lựa chọn của BlueChat, chưa đối chiếu | `TeamsTests.Owners_manage_members…` |
| T-055 | Thêm, xoá thành viên | 8.2 | Chủ nhóm thêm qua "Add member"; người khác chỉ gửi yêu cầu | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/add-members-to-a-team-in-microsoft-teams-aff2249d-b456-4bc3-81e7-52327b6b38e9) | Đang làm — chủ nhóm thêm (tối đa 200 người mỗi lần), xoá; thành viên rời nhóm; người bị xoá mất quyền ngay; web: quản lý nhóm — thêm người, đặt chủ nhóm/thành viên, xoá, rời nhóm | — | `TeamsTests.Owners_manage_members…`, `TeamPanels.test.tsx`, `teams.spec.ts` |
| T-056 | Yêu cầu tham gia nhóm riêng tư, chủ nhóm duyệt | 8.2 | Người không phải chủ nhóm "submit a request and the team owner can then accept or deny it" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/add-members-to-a-team-in-microsoft-teams-aff2249d-b456-4bc3-81e7-52327b6b38e9) | Đang làm — thành viên đề nghị thêm người (đề nghị lặp không tạo bản mới), chủ nhóm xem danh sách chờ, thêm hoặc từ chối; đề nghị không cho ai vào trước khi duyệt; web: trong Quản lý nhóm | Trang Microsoft về duyệt yêu cầu ("Manage requests to join") không đọc được; chưa có thông báo cho chủ nhóm (Phase 4, hoạt động); người ngoài nhóm tự xin vào nhóm riêng tư chưa làm; chưa đối chiếu trên Teams desktop | `TeamsTests.Members_ask_owners…`, `TeamPanels.test.tsx` |
| T-057 | Mã tham gia nhóm | 8.2 | Chủ nhóm: Settings → Team code → Generate → Copy, "Reset" tạo mã mới; "use the code as many times as you want"; người có mã "can join directly—you won't receive a join request"; "guests can't join a team by using a code" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/create-a-link-or-a-code-for-joining-a-team-11b0de3b-9288-4cb4-bc49-795e7028296f) | Đang làm — chủ nhóm tạo, sao chép, đổi mã mới, bỏ mã; chỉ chủ nhóm thấy mã; ai trong tổ chức (không phải khách) nhập mã thì vào nhóm ngay, kể cả nhóm riêng tư; nhập chữ thường, có dấu cách/gạch vẫn được; nhóm đã lưu trữ không vào được | Mã 8 ký tự không có chữ dễ nhầm (0/O, 1/I/L) là lựa chọn của BlueChat (Microsoft không ghi dạng mã); "Bỏ mã" là thêm của BlueChat; chưa đối chiếu trên Teams desktop | `TeamsTests.Owners_make_a_team_code…`, `TeamPanels.test.tsx` |
| T-058 | Tìm và tham gia nhóm công khai | 8.2 | Nhóm công khai: "anyone in the org can join" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/create-a-team-from-scratch-174adf5f-846b-4780-b765-de1a0a737e2b) | Đang làm — tìm nhóm công khai chưa tham gia (bỏ dấu, không phân biệt hoa thường), tham gia làm thành viên; người tenant khác không thấy; web: "Tham gia nhóm" tìm khi gõ và tham gia | — | `TeamsTests.Public_teams_are_found…`, `TeamPanels.test.tsx`, `teams.spec.ts` |
| T-059 | Quyền thành viên (kênh, ứng dụng, sửa/xoá tin) | 8.2 | Chủ nhóm bật/tắt quyền tạo kênh của thành viên; "Team owners decide which team members can delete channels" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/create-a-standard-or-private-channel-in-microsoft-teams-fda0b75e-5b90-4fb8-8857-7e102b014525) | Đang làm — hai quyền: tạo/sửa kênh, xoá/khôi phục kênh (mặc định bật), chỉ chủ nhóm đổi; web: chủ nhóm bật/tắt hai quyền trong quản lý nhóm | Quyền ứng dụng, sửa/xoá tin chưa làm | `TeamsTests.Owners_decide_whether…`, `TeamPanels.test.tsx`, `teams.spec.ts` |
| T-060 | Quyền khách | 8.2 | | | Chưa làm | | |
| T-061 | Cài đặt nhắc tên @nhóm/@kênh | 8.2 | "A team owner must first enable these features"; chủ nhóm chọn ai được dùng nhắc nhóm, kênh | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/teams/notifications-settings/use-mentions-to-get-someone-s-attention-in-microsoft-teams) | Đang làm — hai cài đặt trong Quản lý nhóm: thành viên được nhắc @cả nhóm, thành viên được nhắc @kênh (mặc định tắt; chủ nhóm luôn được, docs/00 D22) | Giá trị mặc định và quyền của chủ nhóm khi tắt là suy luận (Microsoft không ghi); chưa đối chiếu trên Teams desktop | `ChannelMentionsTests` |
| T-062 | Mục vui: emoji, sticker tenant tự tải lên | 8.2 | Emoji riêng "visible to all users in the tenant", tối đa 5 000 mỗi tenant; mặc định mọi người tải lên, quản trị viên xoá; công tắc tenant và chính sách tải lên/xoá; hiện trong nhóm "Custom" của bảng emoji và cảm xúc | [learn.microsoft.com, cập nhật 2026-10-07, đọc 2026-11-30](https://learn.microsoft.com/en-us/microsoftteams/teams-custom-emojis) | Đang làm — thư viện emoji riêng của tổ chức: tải lên (tên, ảnh nhận theo byte, tối đa 256 KB, tối đa 5 000), xoá theo chính sách hoặc quyền quản trị (có nhật ký); nhóm "Của tổ chức" trong bảng cảm xúc chat; cảm xúc bằng emoji riêng hiện ảnh ở chat và kênh; chính sách tắt/bật dùng và tải lên (docs/00 D23) | Chưa chèn emoji riêng vào nội dung tin; chưa có sticker/meme; công tắc trong trang quản trị ở Phase 11; chưa đối chiếu trên Teams desktop | `CustomEmojisTests`, `EmojiPickerCustom.test.tsx` |
| T-063 | GIF từ dịch vụ ngoài | 8.2 | | | Ngoài phạm vi | Đặc tả 11 | |
| T-064 | Ảnh và mô tả nhóm | 8.2 | Mô tả tuỳ chọn khi tạo | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/create-a-team-from-scratch-174adf5f-846b-4780-b765-de1a0a737e2b) | Đang làm — mô tả (tối đa 1 024 ký tự), chủ nhóm sửa tên và mô tả; web: chủ nhóm sửa tên, mô tả; ảnh nhóm: chủ nhóm tải ảnh (tối đa 4 MB) lên, đổi, bỏ; thành viên xem; ảnh không bị dọn như tệp chưa gửi; web: ảnh ở danh sách nhóm và đầu kênh, đổi/bỏ trong Quản lý nhóm | Chưa đọc tài liệu Microsoft về ảnh nhóm (giới hạn 4 MB theo ảnh chat nhóm, T-004); chưa có hình minh hoạ/emoji làm ảnh | `TeamsTests.Owners_manage_members…`, `TeamPanels.test.tsx`, `teams.spec.ts`, `TeamsTests.Owners_set_a_team_image…`, `TeamsWorkspace.test.tsx` |
| T-065 | Nhãn (tags) trong nhóm | 8.2 | Chủ nhóm và thành viên (mặc định) tạo, gán nhãn; tối đa 200 nhãn mỗi nhóm, 200 người mỗi nhãn, 25 nhãn mỗi người; gán cho "people on a team"; @nhãn báo cho người mang nhãn trong kênh, dùng nhãn ở ô "To" để mở chat | [learn.microsoft.com, cập nhật 2026-10-07, đọc 2026-11-29](https://learn.microsoft.com/en-us/microsoftteams/manage-tags) | Đang làm — tạo, đổi tên, đặt người, xoá nhãn; chủ nhóm bật/tắt quyền thành viên quản lý nhãn; đủ các giới hạn; tên duy nhất trong nhóm không phân biệt hoa thường (chỉ mục CSDL); rời nhóm thì mất nhãn; web: mục "Nhãn" trong Quản lý nhóm | @nhãn trong bài và mở chat bằng nhãn chưa làm (T-036, cùng thông báo Phase 4); độ dài tên 50 là của BlueChat; chưa đối chiếu trên Teams desktop | `TeamsTests.Tags_group_team_members…`, `TeamPanels.test.tsx` |
| T-066 | Lưu trữ nhóm (chỉ đọc), khôi phục | 8.2 | "Team owners can archive a team"; "All of the team activity is frozen": không bắt đầu bài, không trả lời, không thêm/xoá kênh, không sửa cài đặt; vẫn xem và tìm được; chủ nhóm vẫn "add or remove members, update roles" và khôi phục; nhóm lưu trữ nằm ở mục riêng | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/archive-or-restore-a-team-in-microsoft-teams-dc161cfd-b328-440f-974b-5da5bd98b5a7) | Đang làm — chủ nhóm lưu trữ/khôi phục; bài, trả lời, cảm xúc, kênh, tên/mô tả, cài đặt bị chặn (`team_archived`); vẫn đọc; chủ nhóm vẫn quản lý người; nhóm công khai đã lưu trữ không hiện khi tìm, không tham gia được; web: mục "Nhóm đã lưu trữ", thông báo chỉ đọc, ẩn ô soạn | Chưa có tuỳ chọn "SharePoint chỉ đọc" (BlueChat không có SharePoint; tệp kênh làm sau); chưa đối chiếu trên Teams desktop | `TeamsTests.An_archived_team_is_read_only…`, `TeamPanels.test.tsx`, `teams.spec.ts` |
| T-067 | Xoá nhóm (xoá mềm), khôi phục trong thời hạn | 8.2 | Xoá có hỏi lại; xoá cả kênh, tệp, chat của nhóm; nhóm (Microsoft 365 group) xoá mềm 30 ngày, quản trị viên khôi phục | [learn.microsoft.com, cập nhật 2026-10-07, đọc 2026-11-29](https://learn.microsoft.com/en-us/microsoftteams/archive-or-delete-a-team) | Đang làm — chủ nhóm xoá (xoá mềm, có hỏi lại trên web); nhóm, kênh, bài biến mất với mọi người ngay | Khôi phục bởi quản trị viên trong 30 ngày làm cùng trung tâm quản trị (Phase 11); Learn ghi bước xoá cho quản trị viên, trang hỗ trợ cho chủ nhóm xoá nhóm đã lưu trữ — BlueChat cho chủ nhóm xoá mọi nhóm | `TeamsTests.A_deleted_team_disappears…`, `TeamPanels.test.tsx` |

### 8.3 Kênh

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-070 | Kênh chuẩn | 8.3 | Kênh chuẩn "open to all members"; tối đa 1 000 kênh trong đời nhóm, kể cả kênh đã xoá; mô tả tuỳ chọn; tên không có `~ # % & * { } + / \ : < > ?` , dấu gạch đứng, `' " ,` hay "..", không bắt đầu bằng _ hoặc ., không kết thúc bằng ., không là từ dành riêng | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/create-a-standard-or-private-channel-in-microsoft-teams-fda0b75e-5b90-4fb8-8857-7e102b014525); [learn.microsoft.com, cập nhật 2026-11-09, đọc 2026-11-29](https://learn.microsoft.com/en-us/microsoftteams/limits-specifications-teams) | Đang làm — tạo kênh chuẩn theo đúng luật tên, duy nhất không phân biệt hoa thường, giới hạn 1 000 kể cả đã xoá; web: thêm kênh (nêu luật tên), mô tả kênh hiện dưới đầu kênh | Độ dài tối đa 50 là lựa chọn của BlueChat; chưa có bài đăng | `TeamsTests.Channel_names_follow…`, `TeamPanels.test.tsx`, `teams.spec.ts` |
| T-071 | Kênh riêng tư (thành viên riêng, chủ kênh) | 8.3 | "By default, any team owner or team member can create a private channel. Guests can't"; người tạo là chủ kênh; người trong kênh phải là thành viên nhóm; chỉ người trong kênh thấy kênh, chủ nhóm thấy ở "Manage team"; chỉ chủ kênh thêm/xoá người và sửa kênh; chủ kênh hoặc chủ nhóm xoá kênh; rời nhóm là rời mọi kênh riêng tư, vào lại phải được thêm lại; chủ kênh cuối không bị xoá được; không đổi loại kênh | [learn.microsoft.com, cập nhật 2026-10-07, đọc 2026-11-29](https://learn.microsoft.com/en-us/microsoftteams/private-channels) | Đang làm — máy chủ đủ các luật trên (bài đăng, ghim/ẩn, sự kiện realtime chỉ cho người trong kênh); chủ nhóm bật/tắt quyền thành viên tạo kênh riêng tư; tối đa 5 000 người; web: chọn Chuẩn/Riêng tư và người khi tạo, biểu tượng khoá, "Người trong kênh" (thêm, đặt chủ kênh, xoá, rời), chủ nhóm xem và xoá kênh riêng tư trong Quản lý nhóm | Trang hỗ trợ ghi 250 người và 30 kênh riêng tư, Learn (mới hơn) bỏ giới hạn 30 — BlueChat theo Learn (tính chung 1 000 kênh) và bảng giới hạn (5 000 người); chưa đối chiếu trên Teams desktop | `PrivateChannelsTests`, `TeamPanels.test.tsx`, `TeamsWorkspace.test.tsx`, `teams.spec.ts` |
| T-072 | Kênh chia sẻ với người/nhóm khác (trong tenant) | 8.3 | "Only team owners can create a shared channel"; người tạo là chủ kênh; chủ kênh thêm "anyone from the organization"; người khác trong nhóm mẹ không thấy kênh; chủ nhóm mẹ thấy tên và xoá được; chia sẻ cho nhóm mình làm chủ có hiệu lực ngay, nhóm khác cần chủ nhóm đó nhận (14 ngày) rồi chủ kênh duyệt; lưu trữ nhóm mẹ thì bỏ chia sẻ cho nhóm khác | [learn.microsoft.com, cập nhật 2026-02-20, đọc 2026-11-29](https://learn.microsoft.com/en-us/microsoftteams/shared-channels) | Đang làm — chỉ chủ nhóm tạo; thêm bất kỳ ai trong tổ chức (không cần ở nhóm mẹ, họ thấy nhóm mẹ chỉ với kênh đó, đánh dấu "Kênh chia sẻ"); chia sẻ/ngừng chia sẻ cho nhóm mình làm chủ (có hiệu lực ngay); mời nhóm của người khác (tìm chủ nhóm rồi chọn nhóm), chủ nhóm đó nhận/từ chối trong 14 ngày ở "Quản lý nhóm", rồi chủ kênh duyệt/từ chối trong 14 ngày; lời mời quá hạn tự mất và mời lại được; thành viên nhóm nhận thấy kênh trong danh sách nhóm của mình (gọi API theo nhóm chủ), chủ nhóm nhận không xoá được kênh; quyền đọc/ghi tính ở một chỗ (`ChannelReaders`, docs/00 D20) cho bài, tệp, tải tệp, ghim, điều tiết, ghi chú; lưu trữ nhóm mẹ bỏ các lượt chia sẻ; rời nhóm mẹ không mất kênh chia sẻ; web: loại "Chia sẻ" khi tạo kênh, biểu tượng chia sẻ, thêm người trong tổ chức và chia sẻ cho nhóm trong "Người trong kênh" | Chưa đối chiếu trên Teams desktop (cần người thứ hai và nhóm thứ hai; chỉ được dùng chat "Just me") | `SharedChannelsTests`, `TeamPanels.test.tsx` |
| T-073 | Kênh chia sẻ liên tenant (Phase 11) | 8.3 | | | Chưa làm | | |
| T-074 | Kênh Chung mặc định, không xoá được | 8.3 | "Your first channel can't be archived or deleted"; đổi tên được ("used to be called the general channel, but you can rename it") | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/create-a-team-from-scratch-174adf5f-846b-4780-b765-de1a0a737e2b) | Đang làm — kênh đầu tiên do người tạo đặt tên, đổi tên được, không xoá được; web: kênh đầu tiên không có nút xoá | Chưa đối chiếu trên Teams desktop | `TeamsTests.Channel_names_follow…`, `TeamPanels.test.tsx`, `teams.spec.ts` |
| T-075 | Ghim, ẩn, sắp xếp kênh | 8.3 | Ẩn kênh khỏi danh sách của mình, kênh ẩn "will still receive notifications for @Mentions"; hiện lại qua "See all your teams and channels" → "Show"; "Make channels easier to find by pinning them" (Pin/Unpin); kéo nhóm "anywhere on your list of teams"; kéo kênh trong mục khi sắp theo Custom | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/teams-channels/show-hide-or-favorite-a-channel-in-microsoft-teams); [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/teams-channels/reorder-the-teams-list-in-microsoft-teams) | Đang làm — theo từng người: ẩn/hiện kênh (kênh đầu tiên luôn hiện), ghim/bỏ ghim (mục "Đã ghim" ở đầu, tối đa 50, sắp lại được), thứ tự nhóm của riêng mình; web: nút ghim và ẩn ở đầu kênh, "Hiện n kênh đã ẩn" dưới nhóm, nút đưa nhóm lên/xuống | Chưa kéo thả (nút lên/xuống thay); chưa sắp kênh trong nhóm và chưa đưa kênh vào mục tự tạo của chat (T-014); thông báo cho kênh ẩn ở Phase 4; giới hạn 50 ghim là của BlueChat | `TeamsTests.Each_person_hides_pins…`, `TeamsWorkspace.test.tsx`, `teams.spec.ts` |
| T-076 | Đổi tên, xoá, khôi phục kênh | 8.3 | "Channels can be restored within 30 days, but no new channels can be created with the same name as the deleted channel within that 30-day window" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/office/create-a-standard-or-private-channel-in-microsoft-teams-fda0b75e-5b90-4fb8-8857-7e102b014525) | Đang làm — đổi tên, xoá mềm, danh sách kênh đã xoá, khôi phục trong 30 ngày, giữ tên 30 ngày; web: sửa, xoá (hỏi lại), khôi phục trong quản lý nhóm | — | `TeamsTests.A_deleted_channel_keeps…`, `TeamPanels.test.tsx`, `teams.spec.ts` |
| T-077 | Bố cục bài đăng (tiêu đề + luồng trả lời) | 8.3 | "Start a new post"; "Choose a subject for your post, then add a message"; "select the Reply link below the message", trả lời "stay attached to the original message"; chọn bài mới ở trên hay ở dưới ("See new posts at top"/"at bottom") | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/teams-channels/send-or-reply-to-a-channel-message-in-microsoft-teams) | Đang làm — máy chủ: bài có tiêu đề tuỳ chọn, trả lời, sửa/xoá/khôi phục, cảm xúc, quyền theo thành viên nhóm (docs/00 D19); web: "Bắt đầu bài đăng" (tiêu đề tuỳ chọn), "Trả lời" dưới bài, 2 trả lời mới nhất và "Xem cả n trả lời", chọn bài mới ở trên/dưới (nhớ trên máy) | Bài sắp theo hoạt động mới nhất (Microsoft không nói rõ bài có trả lời mới có lên đầu không); soạn bài/trả lời là ô chữ thường, chưa có định dạng và tệp; web có sửa, xoá/hoàn tác tin của mình và nút thích (bộ chọn đủ emoji chỉ có ở chat); chưa đối chiếu trên Teams desktop | `ChannelPostsTests`, `ChannelPosts.test.tsx`, `teams.spec.ts` |
| T-078 | Bố cục luồng (threads) | 8.3 | Đổi ở "Edit channel" → "Conversation layout"; luồng "encourages immediate back-and-forth"; gõ tin rồi "Send" (không tiêu đề); "Reply in thread" mở "the threaded conversation in a side panel"; có "Thread only"/"Thread and channel" | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/teams-channels/choose-your-channel-layout-in-microsoft-teams); [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/teams-channels/send-or-reply-to-a-channel-message-in-microsoft-teams) | Đang làm — chọn bố cục Bài đăng/Luồng khi sửa kênh (người được sửa kênh), mọi người thấy cùng bố cục; web: bố cục luồng như chat (tin cũ trên, mới dưới, ô soạn ở cuối, không tiêu đề), "Trả lời trong luồng" mở khung bên | Chưa có lựa chọn "Thread and channel" (gửi trả lời ra cả kênh); chưa đối chiếu trên Teams desktop | `ChannelPostsTests.A_channel_switches…`, `ChannelPosts.test.tsx`, `teams.spec.ts` |
| T-079 | Thông báo (announcement) có ảnh nền tiêu đề | 8.3 | Chỉ có trong kênh, không có ở chat; "type a headline", rồi "Color scheme" hoặc "Upload an image" làm nền | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/teams-channels/send-an-announcement-to-a-channel-in-microsoft-teams) | Đang làm — bài thông báo có dòng tiêu đề bắt buộc và màu nền chọn trong bảng 7 màu (máy chủ chỉ nhận màu trong bảng); web: "Thông báo" khi soạn bài, chọn màu, băng tiêu đề trên bài | Chưa có ảnh nền tải lên (chờ tệp của kênh, T-083); bảng màu là của BlueChat; chưa đối chiếu trên Teams desktop | `ChannelPostsTests.An_announcement_has…`, `ChannelPosts.test.tsx`, `teams.spec.ts` |
| T-080 | Đăng chéo một bài sang nhiều kênh | 8.3 | "Choose the channels you want to post in"; "You can post only in channels where you are a member"; phải có quyền đăng, "Channel moderation settings may restrict posting"; bài "is posted to all selected channels"; sửa bài để thêm/bớt kênh | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/en-us/teams/teams-channels/cross-post-a-channel-conversation-in-microsoft-teams) | Đang làm — chọn 2–20 kênh ở mọi nhóm mình đang ở; máy chủ kiểm mọi kênh (thành viên, kênh riêng tư, lưu trữ, điều tiết) trước khi đăng; mỗi kênh một bài riêng, trả lời tách theo kênh; gửi lặp không tạo thêm bài; web: "Đăng ở nhiều kênh" khi soạn | Chưa thêm/bớt kênh khi sửa bài; chưa đánh dấu bài là đăng chéo (Microsoft không nói); giới hạn 20 là của BlueChat; thông báo không đăng chéo được trên web; chưa đối chiếu trên Teams desktop | `ChannelPostsTests.A_cross_post_lands…`, `ChannelPosts.test.tsx`, `teams.spec.ts` |
| T-081 | Điều tiết kênh (ai bắt đầu bài, ai trả lời, bot) | 8.3 | Mặc định không điều tiết: "anyone can post, react, and reply"; bật thì "only moderators can start new posts" hoặc "Everyone except guests can start a new post"; người điều tiết "Control whether team members can reply"; cho kênh chuẩn, không cho kênh chung và kênh riêng tư | [support.microsoft.com, đọc 2026-11-29](https://support.microsoft.com/office/change-moderator-roles-and-settings-in-a-channel-6ac54758-3440-4f6a-9bd5-cebf97cb7ea6) | Đang làm — chủ nhóm bật/tắt, chọn ai bắt đầu bài (chỉ người điều tiết / mọi người trừ khách), có cho trả lời không, chọn người điều tiết trong nhóm; chủ nhóm luôn điều tiết; máy chủ chặn bài và trả lời theo luật; web: "Điều tiết kênh" ở đầu kênh, ẩn ô soạn và nút trả lời khi không được phép | Chưa có tuỳ chọn cho bot (chờ Bot API, Phase 10); chưa đối chiếu trên Teams desktop | `ChannelPostsTests.Moderated_channels_let…`, `TeamPanels.test.tsx`, `ChannelPosts.test.tsx` |
| T-082 | Theo dõi kênh/luồng; mức thông báo theo kênh | 8.3 | Thông báo "for all new messages or posts"; "Activity and banner" hoặc "Activity"; "Include thread replies"; tự theo dõi luồng khi trả lời/được nhắc/luồng từ tin của mình; "Follow thread" | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/topic/c72b8c07-37e1-4a0b-82c9-fdfda04f15b2) | Đang làm — mỗi kênh: mọi bài mới, mọi trả lời, chỉ Hoạt động hoặc kèm cửa sổ thông báo; tự theo dõi bài khi viết, trả lời, được nhắc; nút Theo dõi/Đang theo dõi; bỏ theo dõi thì không tự theo dõi lại; mục Hoạt động "bài mới" và "trả lời trong bài theo dõi" (docs/00 D27) | Giá trị mặc định là của BlueChat (Microsoft không ghi); bố cục luồng chưa có nút theo dõi; chưa đối chiếu trên Teams desktop | `ChannelNotificationsTests`, `TeamPanels.test.tsx`, `ChannelPosts.test.tsx` |
| T-083 | Tab kênh: Tệp | 8.3 | | | Đang làm — đính tệp vào bài và trả lời của kênh (tải lên tus theo kênh, chỉ người được đăng trong kênh), tab "Tệp" liệt kê tệp đã gửi trong kênh, người đọc được kênh thì tải được tệp (kể cả kênh riêng tư chỉ cho người trong kênh); tệp tải lên cho kênh không gửi sang chat hay kênh khác được; web: tab "Bài đăng / Tệp", nút "Đính tệp" khi soạn bài | Chưa đọc tài liệu Microsoft về tab Tệp (thư viện SharePoint của kênh); chưa tải tệp thẳng vào thư viện kênh mà không qua bài, chưa có thư mục; chưa đối chiếu trên Teams desktop | `ChannelPostsTests.Files_sent_in_a_channel…`, `ChannelView.test.tsx`, `ChannelPosts.test.tsx` |
| T-084 | Tab kênh: Ghi chú (soạn chung) | 8.3 | | | Đang làm — mỗi kênh một trang ghi chú giàu định dạng (lọc HTML như tin nhắn), người đọc được kênh thì xem, người đăng được thì sửa; lưu nêu phiên bản đã sửa từ đó, lưu từ bản cũ bị từ chối (`note_changed`) để không ghi đè người khác; nhóm lưu trữ thì chỉ đọc; web: tab "Ghi chú" với trình soạn của chat, báo khi có người vừa lưu và cho tải bản mới | Chưa đọc tài liệu Microsoft về tab Ghi chú hiện hành (Teams dùng OneNote/Loop); chưa sửa đồng thời theo thời gian thực (chỉ chống ghi đè); chưa đối chiếu trên Teams desktop | `ChannelPostsTests.The_channel_note_is…`, `ChannelNotePanel.test.tsx` |
| T-085 | Tab kênh: Trang web (danh sách miền được phép) | 8.3 | "Add a tab (+)", "Website", dán URL và tên; từ 7/2024 mở trong tab trình duyệt mới (Microsoft Q&A — nguồn cộng đồng) | [learn.microsoft.com/answers, đọc 2026-11-30](https://learn.microsoft.com/en-us/answers/questions/4427762/cant-add-website-directly-into-teams-app-opens-lin) | Đang làm — tab trang web (tên + https) mở trong tab trình duyệt mới, không nhúng; miền theo chính sách nhóm (trống = mọi https, có miền con); chủ nhóm/chủ kênh/thành viên khi được phép thêm và bỏ; tối đa 25 (docs/00 D31) | Nguồn chỉ là Q&A cộng đồng; chưa có giao diện quản trị danh sách miền (Phase 11), tab ứng dụng (Phase 10), đổi thứ tự; chưa đối chiếu trên Teams desktop | `ChannelTabsTests`, `ChannelView.test.tsx` |
| T-086 | Tab kênh: ứng dụng | 8.3 | | | Chưa làm | | |
| T-087 | Địa chỉ email của kênh | 8.3 | | | Ngoài phạm vi | Đặc tả 8.3, 11: cần máy chủ thư, để khi tích hợp BlueMail | |
| T-088 | Họp kênh (chat của họp nằm trong kênh) | 8.3 | | | Chưa làm | | |

### 8.4 Hoạt động và thông báo

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-090 | Dòng hoạt động (nhắc tên, trả lời, cảm xúc, gọi nhỡ, mời họp, thêm vào nhóm, kênh theo dõi, ứng dụng) | 8.4 | "@mentions of you", "@team mentions", "@channel mentions", "replies to your posts", "You were added to a team", "You were made a team owner", lời mời họp; giữ 30 ngày | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/teams/notifications-settings/explore-the-activity-feed-in-microsoft-teams) | Đang làm — nhắc người/@mọi người/@nhóm/@kênh/nhãn, trả lời bài kênh, cảm xúc, được thêm vào nhóm, được làm chủ nhóm; mỗi người một mục theo lý do cụ thể nhất; chỉ hiện khi còn đọc được; giữ 30 ngày; mở tới đúng tin trong chat hoặc bài kênh (docs/00 D24) | Chưa có gọi nhỡ (Phase 6), mời họp (Phase 7), kênh theo dõi (T-082), ứng dụng (Phase 10), gộp cảm xúc; chưa đối chiếu trên Teams desktop | `ActivityTests`, `ActivityPage.test.tsx` |
| T-091 | Lọc hoạt động theo loại | 8.4 | Bộ lọc Unread, @Mentions, Tag mentions, Replies, Reactions | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/teams/notifications-settings/explore-the-activity-feed-in-microsoft-teams) | Đang làm — API lọc chưa đọc, nhắc tên, nhắc nhãn, trả lời, cảm xúc; web lọc chưa đọc/nhắc tên/trả lời/cảm xúc/khác | Web chưa có bộ lọc riêng cho nhắc nhãn; chưa có ô tìm trong dòng hoạt động | `ActivityTests` |
| T-092 | Đánh dấu đã đọc từng mục / tất cả | 8.4 | "More options > Mark all as read"; số đếm "clears when you navigate to the activity app" | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/teams/notifications-settings/catch-up-with-and-manage-badge-count-activity-in-microsoft-teams) | Đang làm — đọc từng mục (khi chọn), đánh dấu chưa đọc, đọc hết; số đếm trên thanh ứng dụng là mục mới từ lần mở gần nhất, xoá khi mở trang Hoạt động, cập nhật tức thời | Số đếm chung của Chat/Nhóm (theo Microsoft) chưa cộng vào | `ActivityTests`, `ActivityPage.test.tsx` |
| T-093 | Thông báo đẩy Web Push (trình duyệt, PWA) | 8.4 | Spec: Web Push RFC 8030/8291/8292 tự viết; thông báo khi không dùng ứng dụng | [RFC 8291](https://www.rfc-editor.org/rfc/rfc8291), [RFC 8292](https://www.rfc-editor.org/rfc/rfc8292) | Đang làm — mã hoá RFC 8291 và VAPID tự viết bằng mật mã .NET (khớp giá trị mẫu của RFC); outbox trong cùng giao dịch; gửi tin chat (trừ chat tắt tiếng) và mục hoạt động; không gửi khi đang dùng app hoặc Không làm phiền (trừ danh sách ưu tiên); chỉ gửi tới dịch vụ push của trình duyệt (chống SSRF); service worker mở đúng chỗ; công tắc trong Cài đặt (docs/00 D26) | Chưa thử với dịch vụ push thật của Chrome/Firefox/Edge (cần trình duyệt có giao diện và mạng ra ngoài); chưa có giờ yên lặng, tắt theo kênh, đổ chuông cuộc gọi | `WebPushCryptoTests`, `WebPushTests`, `SettingsPage.test.tsx` |
| T-094 | Thông báo trên màn hình khi đang mở ứng dụng; âm báo bật/tắt | 8.4 | Spec: thông báo trên màn hình khi đang mở ứng dụng; âm báo bật/tắt | — | Đang làm — khi đang mở BlueChat: hoạt động mới (ngoài trang Hoạt động) và tin chat mới của người khác (ngoài trang Chat, trừ tin nhắc tới mình vì đã có thông báo hoạt động) hiện thông báo ở góc màn hình, bấm vào mở đúng chỗ; âm báo riêng của BlueChat (Web Audio), bật/tắt trong Cài đặt | Chưa đối chiếu kiểu thông báo của Teams desktop | `InAppNotifications.test.tsx` |
| T-095 | Giờ yên lặng (theo giờ/ngày) | 8.4 | Giờ yên lặng hằng ngày và cả ngày; "you won't receive sound or push notifications", mở app vẫn thấy, "Your status is unaffected"; theo giờ của thiết bị | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/office/quiet-time-in-microsoft-teams-for-mobile-devices-174c4d2d-c7c1-4228-80a7-031c14f9bcf2) | Đang làm — Cài đặt: bật giờ yên lặng, khung giờ hằng ngày (được qua nửa đêm), các ngày yên lặng cả ngày; tính theo múi giờ của người dùng; trong giờ yên lặng không gửi Web Push, trong ứng dụng vẫn hiện, trạng thái không đổi | Chưa đồng bộ với Outlook (ngoài phạm vi) | `QuietTimeTests`, `WebPushTests` |
| T-096 | Tắt thông báo theo chat/kênh | 8.4 | Spec: tắt theo chat/kênh | — | Đang làm — chat: tắt tiếng (đã có) làm Web Push bỏ qua; kênh: tắt "mọi bài mới" và chọn "chỉ trong Hoạt động" (T-082) | Kênh chưa có một nút "tắt hết"; nhắc tên trực tiếp vẫn luôn được báo | `WebPushTests`, `ChannelNotificationsTests` |
| T-097 | Thư tóm tắt hoạt động bị bỏ lỡ, tần suất tuỳ chọn | 8.4 | Thư "summarizing your missed activity" khi "you've been away"; mặc định "once every hour"; mỗi giờ / hằng ngày / tắt | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/teams/notifications-settings/change-how-often-you-receive-missed-activity-emails-in-microsoft-teams) | Đang làm — thư (text + HTML, theo ngôn ngữ người nhận) liệt kê hoạt động chưa đọc khi vắng mặt, có đường dẫn tới đúng chỗ; mỗi giờ (mặc định) / hằng ngày / tắt trong Cài đặt; máy khách SMTP tự viết (docs/00 D28) | Định nghĩa "bỏ lỡ" là của BlueChat; STARTTLS/TLS chưa thử với máy chủ thật; chưa có tin chat chưa đọc ngoài hoạt động | `MissedDigestTests` |

### 8.5 Trạng thái hiện diện

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-100 | Trạng thái chọn tay (Sẵn sàng, Bận, Không làm phiền, Sẽ quay lại, Đi vắng, Ẩn/ngoại tuyến) | 8.5 | Available, Busy, Do not disturb, Be right back, Appear away, Appear offline; trạng thái chọn không nâng được mức tự tính | [learn.microsoft.com, cập nhật 2026-07-28, đọc 2026-11-30](https://learn.microsoft.com/en-us/microsoftteams/presence-admins) | Đang làm — chọn trong menu tài khoản, đặt lại trạng thái; chỉ hạ mức; "Hiện là ngoại tuyến" luôn là Ngoại tuyến; chấm trạng thái (hình và màu riêng của BlueChat) ở ảnh đại diện và chat 1-1 (docs/00 D25) | Chưa có lệnh gõ /available…; chưa đối chiếu trên Teams desktop | `PresenceTests`, `presence.test.tsx` |
| T-101 | Trạng thái tự động (Đang họp, Đang gọi, Đang trình bày, Không hoạt động sau N phút) | 8.5 | Away khi "inactive for a few minutes or if the computer is locked"; Offline khi không thiết bị nào; In a call/In a meeting/Presenting tự đặt | [learn.microsoft.com, cập nhật 2026-07-28, đọc 2026-11-30](https://learn.microsoft.com/en-us/microsoftteams/presence-admins) | Đang làm — Đi vắng sau 5 phút không thao tác hoặc tab ẩn; Ngoại tuyến khi không thiết bị nào còn nhịp tim (90 giây) | Đang gọi/Đang họp/Đang trình bày ở Phase 6–7 | `PresenceTests` |
| T-102 | Đặt trạng thái có thời hạn | 8.5 | Mặc định: Appear offline "Indefinitely", Busy/DND "For 1 day", khác "For 7 days"; "Reset status after" | [learn.microsoft.com, cập nhật 2026-07-28, đọc 2026-11-30](https://learn.microsoft.com/en-us/microsoftteams/presence-admins) | Đang làm — API nhận thời hạn hoặc dùng mặc định của Microsoft; menu web dùng mặc định | Web chưa có ô chọn "Đặt lại sau" | `PresenceTests` |
| T-103 | Lời nhắn trạng thái có hạn, "hiện khi người khác nhắn cho tôi" | 8.5 | "Show when people message me", "Clear status message after" | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/teams/notifications-settings/set-your-status-message-in-microsoft-teams) | Đang làm — đặt/xoá lời nhắn (tối đa 280 ký tự), chọn xoá sau (không bao giờ, 1 giờ, 4 giờ, hôm nay, 1 tuần), cờ hiện khi người khác nhắn; người khác thấy khi còn hạn | Chưa hiện lời nhắn trong khung soạn tin của người nhắn tới; chưa @nhắc người trong lời nhắn | `PresenceTests` |
| T-104 | Vắng mặt có thời gian và lời nhắn | 8.5 | Out of Office đặt khi có trả lời tự động hoặc lịch "Out of Office" | [learn.microsoft.com, cập nhật 2026-07-28, đọc 2026-11-30](https://learn.microsoft.com/en-us/microsoftteams/presence-admins) | Đang làm — API đặt khoảng thời gian và lời nhắn; người khác thấy cờ vắng mặt (vòng quanh chấm) và lời nhắn khi đang trong khoảng | Web chưa có màn hình đặt vắng mặt; chưa nối lịch (Phase 7) | `PresenceTests` |
| T-105 | Danh sách được phép làm phiền khi Không làm phiền | 8.5 | Người trong danh sách ưu tiên vẫn hiện thông báo và gọi được khi DND | [learn.microsoft.com, cập nhật 2026-07-28, đọc 2026-11-30](https://learn.microsoft.com/en-us/microsoftteams/presence-admins) | Đang làm — lưu danh sách (tối đa 100 người cùng tổ chức) | Tác dụng với thông báo (Web Push, lát sau) và cuộc gọi (Phase 6); web chưa có màn hình | `PresenceTests` |
| T-106 | Gộp trạng thái nhiều thiết bị theo quy tắc ưu tiên | 8.5 | "the device where they were active most recently determines their presence" | [learn.microsoft.com, cập nhật 2026-07-28, đọc 2026-11-30](https://learn.microsoft.com/en-us/microsoftteams/presence-admins) | Đang làm — mỗi thiết bị một nhịp tim trong Valkey; thiết bị hoạt động gần nhất quyết định | — | `PresenceTests` |

### 8.6 Tìm kiếm

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-110 | Ô tìm chung (`Ctrl+E`): tin, người, nhóm/kênh, tệp; gợi ý khi gõ | 8.6 | Spec 8.6 | — | Đang làm — ô tìm ở thanh trên cùng, `Ctrl+E`; gợi ý 5 mục mỗi nhóm (tin, người, nhóm/kênh, tệp) khi gõ; không phân biệt dấu/hoa thường (docs/00 D29) | Chưa có trang kết quả đầy đủ; chưa đối chiếu cách hiện gợi ý của Teams desktop | `GlobalSearchTests`, `GlobalSearch.test.tsx` |
| T-111 | Bộ lọc (người gửi, thời gian, kênh, có tệp, nhắc tên tôi) | 8.6 | Spec 8.6 | — | Đang làm — API: người gửi, từ/đến thời gian, có tệp, nhắc tôi (có thể không cần từ khoá); web: lọc nhanh có tệp, nhắc tôi | Web chưa có bộ lọc người gửi/thời gian/kênh | `GlobalSearchTests` |
| T-112 | Mở kết quả tới tin trong ngữ cảnh | 8.6 | Spec 8.6 | — | Đang làm — tin trong chat mở chat và nhảy tới đúng tin; tin kênh mở bài với mọi trả lời; tệp mở tin chứa tệp; người mở chat 1-1 | — | `GlobalSearch.test.tsx` |
| T-113 | Chỉ trả kết quả người tìm có quyền xem | 8.6 | Spec 8.6: lọc trong truy vấn | — | Đang làm — lọc trong truy vấn: chat theo cửa sổ lịch sử, kênh theo `ChannelReaders`, tệp theo tin chứa nó, nhóm/kênh theo quyền đọc, người cùng tổ chức | — | `GlobalSearchTests` |
| T-114 | Lệnh gõ tắt trong ô tìm | 8.6 | Lệnh dùng được trong ô tìm: /available, /away, /brb, /busy, /dnd, /offline (đặt trạng thái), /chat (gửi tin nhanh), /goto (tới chat/kênh); gõ "/" để thấy danh sách | [support.microsoft.com, đọc 2026-11-30](https://support.microsoft.com/en-us/article/use-commands-in-teams-88f61508-284d-417f-a53d-9e082164050b) | Đang làm — gõ "/" trong ô tìm hiện các lệnh; lệnh trạng thái đặt trạng thái ngay; /goto tìm kênh, nhóm, người và mở; /chat tìm người và mở chat 1-1 | /chat chưa gửi tin ngay từ ô tìm (mở chat để soạn); lệnh của khung soạn (/mute, /hide, /schedulemessage…) và lệnh của ứng dụng chưa có | `GlobalSearch.test.tsx` |

### 8.7 Tệp

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-120 | Tải lên (tiếp tục khi đứt mạng), tải xuống | 8.7 | Spec 8.7: tus, tiếp tục khi đứt mạng | — | Đang làm — tải lên tus tự viết (tiếp tục từ offset máy chủ báo, từ chối offset sai), tải xuống theo quyền đọc tin (có từ Phase 2, xem T-020); màn hình Tệp có nút tải xuống | — | `FileUploadTests` |
| T-121 | Xem trước ảnh, PDF, video, âm thanh, văn bản | 8.7 | Spec 8.7 | — | Đang làm — trong chat: ảnh hiện trong tin, video/âm thanh phát tại chỗ, PDF xem trong khung (T-040); màn hình Tệp: xem trước tệp văn bản (.txt, .csv, .md, .log, .json, tối đa 256 KB) dưới dạng chữ thuần; chỉ loại an toàn mới mở trực tiếp | Màn hình Tệp chưa xem trước ảnh/PDF/video | `FileUploadTests.Programs_are_blocked…`, `FilesPage.test.tsx` |
| T-122 | Phiên bản, đổi tên, xoá, sao chép liên kết | 8.7 | Spec 8.7 | — | Đang làm — người tải lên đổi tên (làm sạch như khi tải lên, không đổi sang đuôi chương trình) và xoá tệp (tệp biến khỏi mọi tin, xoá dữ liệu trong kho); sao chép liên kết tới tin chứa tệp (chỉ người đọc được tin mới mở được); mở nơi đã gửi | Chưa có phiên bản tệp; tin hiện tại không báo cho người đang mở khi tệp bị xoá/đổi tên | `FilesOverviewTests` |
| T-123 | Màn hình Tệp chung (gần đây, tôi đã chia sẻ, trong các nhóm) | 8.7 | Spec 8.7 | — | Đang làm — màn hình Tệp với ba cách xem: gần đây, tôi đã chia sẻ, trong các nhóm; chỉ tệp của tin người dùng đọc được (cùng luật với tìm kiếm); lọc theo tên, sắp xếp; tải xuống; mở nơi đã gửi | Chưa đối chiếu với ứng dụng Tệp của Teams | `FilesOverviewTests`, `FilesPage.test.tsx` |
| T-124 | Quét tệp: chữ ký byte, chặn loại nguy hiểm, giới hạn cỡ theo chính sách | 8.7 | Spec 8.7 | — | Đang làm — loại tệp lấy từ byte đầu (không tin tên hay trình duyệt), chặn chương trình/script theo phần mở rộng, chỉ loại an toàn mở trực tiếp; cỡ tối đa theo chính sách nhắn tin (`MaxChatFileMegabytes`); có từ Phase 2 | Chưa quét mã độc (không có trình quét tự viết) | `FileUploadTests.Programs_are_blocked…`, `FileUploadTests.Size_and_count_limits_apply` |
| T-125 | Mở/sửa tài liệu Office trực tuyến | 8.7 | | | Ngoài phạm vi | Đặc tả 8.7, 11: để khi tích hợp BlueOffice/BlueDrive | |

### 9.1 Cuộc gọi

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-130 | Gọi thoại/video 1-1 từ chat | 9.1 | | | Chưa làm | | |
| T-131 | Gọi nhóm từ chat | 9.1 | | | Chưa làm | | |
| T-132 | Đổ chuông mọi thiết bị; nhận / từ chối / nhắn lại | 9.1 | | | Chưa làm | | |
| T-133 | Cuộc gọi nhỡ vào chat và dòng hoạt động | 9.1 | | | Chưa làm | | |
| T-134 | Thêm người vào cuộc gọi | 9.1 | | | Chưa làm | | |
| T-135 | Chuyển thoại sang video | 9.1 | | | Chưa làm | | |
| T-136 | Chia sẻ màn hình, chat trong cuộc gọi | 9.1 | | | Chưa làm | | |
| T-137 | Giữ máy (hold) có âm báo | 9.1 | | | Chưa làm | | |
| T-138 | Lịch sử cuộc gọi, quay số nhanh | 9.1 | | | Chưa làm | | |
| T-139 | PSTN, hộp thư thoại, chuyển cuộc gọi kiểu tổng đài | 9.1 | | | Ngoài phạm vi | Đặc tả 9.1, 11 | |

### 9.2 Lên lịch họp

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-140 | Tạo cuộc họp (tiêu đề, người dự bắt buộc/tuỳ chọn, trong/ngoài tổ chức, giờ, múi giờ, nội dung) | 9.2 | | | Chưa làm | | |
| T-141 | Họp lặp lại (RRULE) | 9.2 | | | Chưa làm | | |
| T-142 | Họp trong kênh | 9.2 | | | Chưa làm | | |
| T-143 | Lời mời iCalendar qua email; cập nhật và huỷ đúng `SEQUENCE` | 9.2 | | | Chưa làm | | |
| T-144 | Trả lời lời mời (qua liên kết trong thư) | 9.2 | | | Chưa làm | | |
| T-145 | Màn hình Lịch họp ngày/tuần/tháng, tham gia một nút | 9.2 | | | Chưa làm | | |
| T-146 | Họp ngay trong kênh hoặc chat | 9.2 | | | Chưa làm | | |
| T-147 | Tham gia bằng liên kết hoặc mã cuộc họp + mật mã | 9.2 | | | Chưa làm | | |
| T-148 | Tuỳ chọn cuộc họp (bỏ qua phòng chờ, ai trình bày, mic/camera người dự, chat, cảm xúc, tự ghi, khoá, ẩn tên, thông báo vào/ra — đủ danh sách của Teams) | 9.2 | | | Chưa làm | | |

### 9.3 Trong cuộc họp

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-150 | Màn hình trước khi vào (thiết bị, xem trước, mic/camera, tên khách) | 9.3 | | | Chưa làm | | |
| T-151 | Phòng chờ: cho vào từng người / tất cả, từ chối | 9.3 | | | Chưa làm | | |
| T-152 | Vai trò tổ chức / đồng tổ chức / trình bày / người dự; đổi vai trò trong họp | 9.3 | | | Chưa làm | | |
| T-153 | Tắt/bật mic `Ctrl+Shift+M`, camera `Ctrl+Shift+O` | 9.3 | | | Chưa làm | | |
| T-154 | Giơ tay `Ctrl+Shift+K`, thứ tự giơ tay | 9.3 | | | Chưa làm | | |
| T-155 | Cảm xúc bay trên màn hình | 9.3 | | | Chưa làm | | |
| T-156 | Chat trong họp (lưu sau họp) | 9.3 | | | Chưa làm | | |
| T-157 | Danh sách người tham gia (mic/camera/tay) | 9.3 | | | Chưa làm | | |
| T-158 | Chia sẻ màn hình / cửa sổ / tab, có âm thanh; viền và nút dừng; người xem phóng to | 9.3 | | | Chưa làm | | |
| T-159 | Bố cục lưới nhiều trang | 9.3 | | | Chưa làm | | |
| T-160 | Bố cục người nói, tập trung nội dung | 9.3 | | | Chưa làm | | |
| T-161 | Ghim cho riêng mình | 9.3 | | | Chưa làm | | |
| T-162 | Nổi bật (spotlight) cho mọi người | 9.3 | | | Chưa làm | | |
| T-163 | Ẩn video của mình; ẩn người không bật camera | 9.3 | | | Chưa làm | | |
| T-164 | Người tổ chức: tắt mic tất cả, khoá mic/camera người dự (máy chủ không chuyển gói) | 9.3 | | | Chưa làm | | |
| T-165 | Đưa người ra, khoá cuộc họp, kết thúc cho mọi người | 9.3 | | | Chưa làm | | |
| T-166 | Chỉ báo chất lượng mạng | 9.3 | | | Chưa làm | | |
| T-167 | Báo "mic đang tắt" khi đang nói; cảnh báo thiết bị lỗi | 9.3 | | | Chưa làm | | |
| T-168 | Phòng nhóm: tạo tự động/thủ công | 9.3 | | | Chưa làm | | |
| T-169 | Phòng nhóm: hẹn giờ, thông báo tới mọi phòng | 9.3 | | | Chưa làm | | |
| T-170 | Phòng nhóm: chuyển người, mở/đóng, người tổ chức vào từng phòng | 9.3 | | | Chưa làm | | |
| T-171 | Thăm dò trong họp | 9.3 | | | Chưa làm | | |
| T-172 | Hỏi & Đáp có kiểm duyệt, bình chọn câu hỏi | 9.3 | | | Chưa làm | | |
| T-173 | Ghi chú cuộc họp (soạn chung) | 9.3 | | | Chưa làm | | |
| T-174 | Ghi hình, biểu ngữ "đang ghi" | 9.3 | | | Chưa làm | | |
| T-175 | Trình phát bản ghi nhiều luồng | 9.3 | | | Chưa làm | | |
| T-176 | Báo cáo điểm danh, tải CSV | 9.3 | | | Chưa làm | | |
| T-177 | Tổng kết sau họp (bản ghi, chat, ghi chú, điểm danh) | 9.3 | | | Chưa làm | | |
| T-178 | Khách không tài khoản vào bằng tên, qua phòng chờ | 9.3 | | | Chưa làm | | |
| T-179 | Kết nối lại trong 2 phút giữ danh tính | 9.3 | | | Chưa làm | | |

### 9.4 Webinar và town hall

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-185 | Webinar: trang đăng ký (trường tuỳ chỉnh, duyệt, giới hạn số lượng) | 9.4 | | | Chưa làm | | |
| T-186 | Webinar: email xác nhận và nhắc | 9.4 | | | Chưa làm | | |
| T-187 | Webinar: người trình bày / người dự tách biệt; người dự mặc định không mic/camera | 9.4 | | | Chưa làm | | |
| T-188 | Webinar: báo cáo người đăng ký và người dự | 9.4 | | | Chưa làm | | |
| T-189 | Town hall: người dự chỉ xem, quy mô lớn, độ trễ thấp | 9.4 | | | Chưa làm | | |
| T-190 | Town hall: Hỏi & Đáp có kiểm duyệt | 9.4 | | | Chưa làm | | |

### Giao diện

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-200 | Phím tắt chính; bảng phím tắt `Ctrl+.` | 7.1 | | | Chưa làm | | |
| T-201 | Chủ đề sáng/tối/tương phản cao; mật độ; cỡ chữ | 7.1 | | | Chưa làm | | |
| T-202 | Chạy ở 1366×768 và 375×812 (PWA) | 7.1 | | | Chưa làm | | |

### 10.1 Ứng dụng và tích hợp

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-210 | Webhook đến (văn bản hoặc thẻ) | 10.1 | | | Chưa làm | | |
| T-211 | Webhook đi (khi @nhắc, ký HMAC, trả lời đăng lại) | 10.1 | | | Chưa làm | | |
| T-212 | Bot API: sự kiện tin nhắn/cài đặt, gửi tin và thẻ, cập nhật thẻ, nhắn chủ động | 10.1 | | | Chưa làm | | |
| T-213 | Tab ứng dụng có SSO, danh sách miền hợp lệ | 10.1 | | | Chưa làm | | |
| T-214 | Quản lý ứng dụng trong tenant (duyệt, chặn, ghim) | 10.1 | | | Chưa làm | | |
| T-215 | API công khai + đăng ký nhận thay đổi | 10.1 | | | Chưa làm | | |

### 10.2 Trung tâm quản trị

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-230 | Quản lý nhóm (thành viên, kênh, chủ, lưu trữ, xoá/khôi phục, nhóm không có chủ) | 10.2 | | | Chưa làm | | |
| T-231 | Chính sách nhắn tin | 10.2 | | | Chưa làm | | |
| T-232 | Chính sách họp | 10.2 | | | Chưa làm | | |
| T-233 | Chính sách cuộc gọi | 10.2 | | | Chưa làm | | |
| T-234 | Chính sách webinar / town hall | 10.2 | | | Chưa làm | | |
| T-235 | Chính sách nhóm (ai tạo nhóm, kênh riêng/chia sẻ) | 10.2 | | | Chưa làm | | |
| T-236 | Chính sách khách | 10.2 | | | Chưa làm | | |
| T-237 | Chính sách ứng dụng (quyền, thiết lập) | 10.2 | | | Chưa làm | | |
| T-238 | Gán chính sách theo người/nhóm, mặc định tổ chức | 10.2 | | | Chưa làm | | |
| T-239 | Truy cập bên ngoài (tất cả / cho phép / chặn) | 10.2 | | | Chưa làm | | |
| T-240 | Khách mời | 10.2 | | | Chưa làm | | |
| T-241 | Báo cáo sử dụng, xuất Excel/CSV | 10.2 | | | Chưa làm | | |
| T-242 | Bảng chất lượng cuộc gọi | 10.2 | | | Chưa làm | | |
| T-243 | Nhật ký kiểm toán | 10.2 | | | Chưa làm | | |

### 10.3 Tuân thủ

| Mã | Chức năng | Mục | Hành vi của Teams | Nguồn | BlueChat | Khác biệt | Bằng chứng |
|---|---|---|---|---|---|---|---|
| T-250 | Lưu giữ tin nhắn, tệp, bản ghi | 10.3 | | | Chưa làm | | |
| T-251 | Giữ pháp lý theo người/nhóm (giữ mọi phiên bản) | 10.3 | | | Chưa làm | | |
| T-252 | eDiscovery: tìm và xuất kèm kê khai SHA-256 | 10.3 | | | Chưa làm | | |
| T-253 | Rào thông tin | 10.3 | | | Chưa làm | | |
| T-254 | Ngăn rò rỉ dữ liệu theo mẫu | 10.3 | | | Chưa làm | | |

### 11 Ngoài phạm vi

| Mã | Chức năng | BlueChat | Lý do |
|---|---|---|---|
| T-300 | Ứng dụng di động gốc | Ngoài phạm vi | Cần bộ WebRTC gốc; bản này dùng PWA |
| T-301 | Phụ đề trực tiếp, chép lời, dịch, trợ lý AI | Ngoài phạm vi | Đặc tả 11 |
| T-302 | Nền ảo / làm mờ nền | Ngoài phạm vi | Cần mô hình học máy |
| T-303 | Bảng trắng | Ngoài phạm vi | Đặc tả 11 |
| T-304 | PowerPoint Live | Ngoài phạm vi | Đặc tả 11 |
| T-305 | Thành phần cộng tác kiểu Loop | Ngoài phạm vi | Đặc tả 11 |
| T-306 | Chế độ Together | Ngoài phạm vi | Đặc tả 11 |
| T-307 | Planner / Approvals / Shifts | Ngoài phạm vi | Đặc tả 11 |
| T-308 | Liên thông Teams / Slack / Skype | Ngoài phạm vi | Đặc tả 11 |
| T-309 | Mã hoá đầu-cuối | Ngoài phạm vi | Giai đoạn sau với SFrame (RFC 9605) |
| T-310 | Bản ghi dạng một video lưới | Ngoài phạm vi | Cần giải mã và mã hoá lại (đặc tả 6.7) |
