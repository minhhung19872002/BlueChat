# Checklist đối chiếu trên Teams desktop

Lập ngày 2026-12-07 từ bảng chức năng `docs/doi-chieu-teams.md` (Z8). Quy tắc theo docs/00 Z9:

- Chỉ thao tác trong chat **"Just me"**. Không nhắn, không mời ai, không mở chat hay nhóm khác.
- Chỉ quan sát như người dùng: không đọc mã, không chặn lưu lượng mạng, không gọi API nội bộ của Teams.
- Không ghi gì vào tenant Microsoft 365 thật: không tạo nhóm, kênh hay cuộc họp; không đổi cài đặt quản trị.
- Ảnh đưa vào kho mã được cắt chỉ còn phần đang so, không có tên, tin nhắn hay thông báo của người khác. Ảnh toàn cửa sổ chỉ để ở thư
  mục tạm và xoá sau khi dùng.
- Mỗi dòng làm xong ghi vào `doi-chieu-teams.md`: "đối chiếu tay trên Teams desktop, tài khoản do chủ sản phẩm cấp, chat Just me,
  ngày …".

Ký hiệu cột **Cách làm**:

| Ký hiệu | Nghĩa |
|---|---|
| **JM** | Làm được ngay trong "Just me" |
| **JM↺** | Làm trong "Just me" nhưng đổi trạng thái riêng của tài khoản (ghim, ẩn, mục, chủ đề…): ghi lại trạng thái cũ và trả về ngay sau khi xem |
| **XEM** | Mở được một màn hình ngoài "Just me" để xem bố cục, nhưng màn hình có dữ liệu của người khác: chỉ xem, không bấm vào mục nào, ảnh phải cắt. **Cần chủ sản phẩm đồng ý trước** |
| **2N-x** | Cần người thứ hai: theo kịch bản `x` ở cuối tài liệu, chủ sản phẩm đóng vai người thứ hai |
| **TL** | Chỉ đối chiếu theo tài liệu Microsoft: muốn làm trên Teams thật thì phải ghi vào tenant (tạo nhóm, họp, đổi cài đặt quản trị) hoặc cần quyền quản trị |
| **✓** | Đã đối chiếu tay (ngày ghi trong `doi-chieu-teams.md`) |

Thứ tự ưu tiên: làm hết **JM**, rồi **JM↺**, rồi hỏi chủ sản phẩm về **XEM**, cuối cùng hẹn giờ chạy các kịch bản **2N**.

Ghi chú 2026-12-08: agent-desktop ở chế độ không giành chuột/bàn phím (mặc định của phiên tự động) đọc được cây giao diện của Teams desktop nhưng không mở được menu của nó (bấm "Settings and more" không có tác dụng) và không gửi được phím tắt. Các mục **JM** còn lại cần chế độ `--headed` (chuột và bàn phím thật), nên chỉ làm khi chủ sản phẩm cho phép điều khiển máy bằng thao tác thật trong lúc đó.

---

## 1. Danh sách chat (thanh Chat bên trái)

| Mã | Chức năng | Cách làm | Việc cần xem |
|---|---|---|---|
| T-008 | Chat với chính mình | ✓ | — |
| T-013 | Lọc danh sách | ✓ | — |
| T-009 | Ghim chat | JM↺ | Ghim "Just me": vị trí mục Đã ghim, giới hạn số chat ghim, kéo thả thứ tự. Bỏ ghim sau khi xem |
| T-010 | Ẩn chat | JM↺ | Ẩn "Just me": chat có quay lại khi có tin mới không, tìm lại chat đã ẩn ở đâu. Hiện lại sau khi xem |
| T-011 | Tắt thông báo một chat | JM↺ | Biểu tượng chat đã tắt tiếng, menu Thông báo của chat. Bật lại sau khi xem |
| T-012 | Đánh dấu chưa đọc | JM | Chấm và chữ đậm, số đếm trên biểu tượng Chat, mở lại thì hết |
| T-014 | Mục tự tạo (sections) | JM↺ | Tạo một mục, chuyển "Just me" vào, đổi tên, xoá mục. Ghi các giới hạn mà giao diện báo |
| T-015 | Gộp hay tách chat và kênh | JM↺ | Chỗ đặt tuỳ chọn, các bố cục có sẵn. Trả về như cũ |
| T-001 | "Chat mới" | XEM | Hộp chọn người: gợi ý khi gõ, cách hiện tên và e-mail. Không chọn ai, đóng hộp |

## 2. Khung soạn tin trong "Just me"

| Mã | Chức năng | Cách làm | Việc cần xem |
|---|---|---|---|
| T-016 | Định dạng chữ | ✓ | — |
| T-019 | Emoji, dán ảnh | ✓ | — |
| T-020 | Đính kèm tệp | ✓ | — |
| T-017 | Khối mã | JM | Chèn khối mã, chọn ngôn ngữ, tô màu cú pháp sau khi gửi, giới hạn độ dài |
| T-018 | Phím tắt kiểu Markdown | JM | Gõ `**đậm**`, `_nghiêng_`, `` `mã` ``, `> ` và `- ` ở đầu dòng: cái nào tự đổi định dạng |
| T-028 | Khung soạn mở rộng | JM | Nút mở rộng, phím tắt, chỗ có tiêu đề, cách gửi |
| T-029 | Lưu nháp | JM | Gõ dở, sang màn hình khác rồi quay lại; dấu bút chì "Nháp" trong danh sách |
| T-030 | Hẹn giờ gửi | JM | Menu chuột phải nút Gửi, các mốc gợi ý, sửa hoặc huỷ tin đã hẹn. Gửi cho chính mình |
| T-031 | Đánh dấu quan trọng | JM | Nhãn "QUAN TRỌNG" trên tin, màu, cách bật trong tuỳ chọn gửi |
| T-032 | Tin khẩn | JM | Chat với chính mình có tuỳ chọn Khẩn không. Có thì ghi chu kỳ nhắc mà giao diện nói. Không có thì chuyển sang 2N-A |
| T-062 | Emoji, sticker của tổ chức | JM | Bảng sticker (tab, tìm, mục tổ chức tải lên), ai thêm được. Chỉ xem, không tải sticker lên |
| T-063 | GIF | JM | Bảng GIF: tìm, nhà cung cấp. Tổ chức tắt GIF thì nút có bị ẩn không |
| T-039 | Xem trước liên kết | JM | Dán một trang công khai (ví dụ learn.microsoft.com): thẻ xem trước, nút bỏ xem trước trước khi gửi |
| T-040 | Xem trước ảnh, PDF | JM | Gửi một ảnh và một PDF thử cho chính mình: trình xem, phóng to, tải xuống |
| T-041 | Thăm dò | JM | Thăm dò trong "Just me" có không. Có thì xem các tuỳ chọn (nhiều lựa chọn, ẩn danh, hạn chót). Không có thì 2N-B |
| T-033 | Nhắc tên @ | XEM | Gõ `@` để xem danh sách gợi ý. Danh sách hiện tên người khác, nên **không chọn ai**, xoá chữ rồi cắt ảnh |

## 3. Thao tác trên một tin trong "Just me"

| Mã | Chức năng | Cách làm | Việc cần xem |
|---|---|---|---|
| T-021 | Sửa tin | ✓ | — |
| T-023 | Trả lời trích dẫn | ✓ | — |
| T-022 | Xoá, hoàn tác | JM | Chữ thay thế "Tin đã bị xoá", nút Hoàn tác và nó còn trong bao lâu |
| T-025 | Cảm xúc | JM | Sáu cảm xúc nhanh và bảng mọi emoji, số lượng tối đa trên một tin, ai đã thả |
| T-026 | Ghim tin | JM | Thanh tin đã ghim trên đầu chat, số tin ghim tối đa, bỏ ghim |
| T-027 | Lưu tin | JM | Lưu, xem danh sách Đã lưu, bỏ lưu |
| T-024 | Chuyển tiếp | JM | Mở hộp Chuyển tiếp để xem bố cục (thêm lời nhắn, chọn người nhận), rồi **Huỷ**. Không chọn ai |
| T-042 | Thẻ Adaptive Card | TL | Chỉ có khi một ứng dụng hay bot gửi tới |

## 4. Tab trong chat "Just me"

| Mã | Chức năng | Cách làm | Việc cần xem |
|---|---|---|---|
| T-044 | Tìm trong chat (`Ctrl+F`) | ✓ | — |
| T-043 | Tab Tệp, Ảnh | JM | Danh sách tệp đã gửi trong "Just me", sắp xếp, mở. Thêm tab ứng dụng (+) thì chỉ xem danh sách, không cài |
| T-120 | Tải lên, tải xuống | JM | Tải tệp lớn (khoảng 100 MB) lên "Just me": thanh tiến trình, huỷ, lỗi khi mất mạng |
| T-121 | Xem trước tệp | JM | Ảnh, PDF, video, âm thanh, văn bản |
| T-122 | Phiên bản, đổi tên, xoá, liên kết | JM | Từ tab Tệp của "Just me": các mục trong menu tệp, hộp "Sao chép liên kết" (chỉ xem các phạm vi chia sẻ, không đổi) |
| T-125 | Mở tài liệu Office | JM | Mở một .docx thử trong Teams: xem trong Teams hay mở trình duyệt hay mở ứng dụng. Không ở phạm vi của BlueChat (Ngoài phạm vi): chỉ ghi để so |

## 5. Hoạt động

| Mã | Chức năng | Cách làm | Việc cần xem |
|---|---|---|---|
| T-090 | Dòng hoạt động | XEM | Các loại mục và biểu tượng. Danh sách có tên người khác: không mở mục nào, chỉ cắt phần đầu (bộ lọc, tiêu đề) |
| T-091 | Lọc theo loại | XEM | Các bộ lọc có sẵn |
| T-092 | Đánh dấu đã đọc | XEM | Menu "Đánh dấu tất cả đã đọc". **Không bấm**: nó đổi trạng thái thông báo thật của chủ tài khoản |

## 6. Trạng thái hiện diện (bấm ảnh đại diện)

Đổi trạng thái thì đồng nghiệp của chủ tài khoản đều thấy. Mọi dòng dưới đây cần chủ sản phẩm đồng ý, và phải trả về như cũ ngay.

| Mã | Chức năng | Cách làm | Việc cần xem |
|---|---|---|---|
| T-100 | Trạng thái chọn tay | XEM | Danh sách trạng thái và màu. Chỉ mở menu, không chọn |
| T-102 | Trạng thái có thời hạn | XEM | Các mốc "Thời hạn" trong menu |
| T-103 | Lời nhắn trạng thái | XEM | Hộp lời nhắn: giới hạn ký tự, "Xoá sau", "Hiện khi người khác nhắn cho tôi". Đóng mà không lưu |
| T-104 | Vắng mặt | XEM | Hộp "Lên lịch vắng mặt": trường, lịch, liên kết với thư tự trả lời. Đóng mà không lưu |
| T-105 | Ưu tiên khi Không làm phiền | XEM | Cài đặt > Quyền riêng tư > Quản lý quyền truy cập ưu tiên: bố cục. Không thêm ai |
| T-101, T-106 | Tự động, nhiều thiết bị | 2N-C | Người thứ hai nhìn trạng thái của chủ tài khoản đổi theo cuộc gọi |

## 7. Tìm kiếm

| Mã | Chức năng | Cách làm | Việc cần xem |
|---|---|---|---|
| T-110 | Ô tìm chung, gợi ý | XEM | Chỉ tìm một chuỗi riêng đã gửi trong "Just me" (ví dụ `bc-kiemtra-2026`): gợi ý khi gõ, các tab kết quả |
| T-111 | Bộ lọc | XEM | Các bộ lọc ở trang kết quả cho chuỗi đó |
| T-112 | Mở tin trong ngữ cảnh | JM | Từ kết quả của chuỗi đó, mở tới tin trong "Just me" |
| T-114 | Lệnh gõ tắt | XEM | Gõ `/` trong ô tìm: danh sách lệnh. Không chạy lệnh nào có tác dụng (ví dụ `/available`) |
| T-113 | Chỉ trả kết quả có quyền | TL | Cần người thứ hai và một nhóm thử |

## 8. Cài đặt và giao diện

| Mã | Chức năng | Cách làm | Việc cần xem |
|---|---|---|---|
| T-200 | Phím tắt, bảng `Ctrl+.` | JM | Mở bảng phím tắt, chép danh sách phím chính để so (không chép nhãn hay bố cục) |
| T-201 | Chủ đề, mật độ, cỡ chữ | JM↺ | Cài đặt > Giao diện: các chủ đề, tương phản cao, mật độ. Trả về như cũ |
| T-202 | Cửa sổ nhỏ | JM | Thu cửa sổ về 1366×768: thanh bên, danh sách chat, khung soạn |
| T-094 | Thông báo trên màn hình, âm báo | XEM | Cài đặt > Thông báo: các mục và mức. Chỉ xem, không đổi |
| T-096 | Tắt thông báo theo chat | JM↺ | Như T-011 |
| T-037 | Đã xem (cài đặt) | XEM | Cài đặt > Quyền riêng tư > Xác nhận đã đọc: chữ mô tả. Không đổi. Hành vi trong chat thì xem 2N-A |
| T-097 | Thư tóm tắt hoạt động bị bỏ lỡ | XEM | Cài đặt > Thông báo > E-mail: các tần suất |

## 9. Tệp (ứng dụng Tệp ở thanh bên)

| Mã | Chức năng | Cách làm | Việc cần xem |
|---|---|---|---|
| T-123 | Màn hình Tệp chung | XEM | Các mục (Gần đây, Đã chia sẻ…), cột, bộ lọc. Danh sách có tệp của người khác: chỉ cắt phần đầu |

## 10. Lịch, cuộc gọi, họp

Tạo cuộc họp hay "Họp ngay" là ghi vào lịch của tenant thật, nên không làm. Mọi việc cần cuộc gọi thật đều theo kịch bản 2N.

| Mã | Chức năng | Cách làm | Việc cần xem |
|---|---|---|---|
| T-145 | Màn hình Lịch | XEM | Các chế độ ngày/tuần/tháng, nút "Tham gia". Lịch có cuộc họp của người khác: chỉ cắt thanh công cụ |
| T-140 | Hộp tạo cuộc họp | XEM | Mở "Cuộc họp mới" để xem các trường, rồi **Đóng mà không lưu** (không mời ai, không gửi) |
| T-138 | Lịch sử cuộc gọi | XEM | Ứng dụng Cuộc gọi: bố cục danh sách, quay số nhanh. Có tên người khác: chỉ cắt phần đầu |
| T-147 | Tham gia bằng mã | XEM | Lịch > "Tham gia bằng ID": các trường. Không nhập mã |
| T-130–T-137 | Gọi 1-1 và gọi nhóm | 2N-D | — |
| T-148, T-150–T-167 | Trong cuộc họp | 2N-E | — |
| T-168–T-170 | Phòng nhóm | 2N-F | — |
| T-171–T-179 | Thăm dò, Hỏi & Đáp, ghi hình, điểm danh, khách | 2N-E | Ghi hình chỉ khi chủ sản phẩm đồng ý |
| T-141–T-144, T-146 | Họp lặp lại, họp kênh, lời mời qua thư | TL | — |
| T-185–T-190 | Webinar, town hall | TL | — |
| T-139 | PSTN | TL | Ngoài phạm vi |

## 11. Nhóm và kênh

Không mở nhóm nào (Z9), không tạo nhóm thử trên tenant thật. Toàn bộ mục 8.2 và 8.3 (T-050–T-088) chỉ đối chiếu theo tài liệu.
Riêng T-072 đã đối chiếu tay. Nếu chủ sản phẩm có tenant thử riêng cho phép ghi, kịch bản 2N-G dùng để đối chiếu phần này.

| Mã | Cách làm |
|---|---|
| T-050–T-067 (nhóm) | TL, hoặc 2N-G khi có tenant thử |
| T-070–T-088 (kênh) | TL, hoặc 2N-G khi có tenant thử |

## 12. Quản trị, ứng dụng, tuân thủ

Trung tâm quản trị Teams, Purview và Entra không được thao tác (không ghi vào tenant thật). T-210–T-215, T-230–T-243, T-250–T-254: **TL**.
Muốn xem bố cục trang quản trị thì cần chủ sản phẩm mở và đồng ý từng trang, chỉ xem.

---

## Kịch bản hai người

Người A: tài khoản chủ sản phẩm cấp, do Claude điều khiển trên Teams desktop. Người B: **chủ sản phẩm**, dùng một tài khoản khác cùng
tổ chức (hoặc tài khoản thử mà chủ sản phẩm chọn) trên máy hoặc điện thoại khác. Trước mỗi kịch bản, chủ sản phẩm xác nhận tài khoản B
và cho phép mở đúng một chat 1-1 hoặc một cuộc gọi giữa A và B. Xong thì xoá các tin thử nếu chủ sản phẩm muốn.

**2N-A — Chat 1-1: đã xem, đang gõ, tin chưa đọc, tin khẩn (T-037, T-038, T-045, T-032, T-033).** Chủ sản phẩm (B) là người nhận rồi trả lời.
1. A mở chat 1-1 với B (chủ sản phẩm cho phép), gửi "thử 1".
2. B mở chat: A ghi lúc nào dấu "Đã gửi" chuyển thành "Đã xem".
3. B gõ nhưng chưa gửi: A ghi chữ "đang gõ" xuất hiện ở đâu, mất sau bao lâu.
4. B gửi 30 tin liền trong lúc A ở chat khác. A mở lại: có nhảy tới tin chưa đọc đầu tiên không, có vạch "Tin mới" không.
5. A gửi một tin khẩn: B ghi chu kỳ thông báo nhắc lại và khi nào nó dừng.
6. B nhắc `@A`: A ghi kiểu thông báo và mục trong Hoạt động.

**2N-B — Chat nhóm (T-002–T-007, T-034, T-041).** Chủ sản phẩm (B) là thành viên thứ hai. Cần thêm người thứ ba C (chủ sản phẩm chọn)
nếu muốn xem xoá người (Teams cần nhóm từ 3 người).
1. A tạo chat nhóm với B, đặt tên, đổi ảnh.
2. A thêm C với "chia sẻ lịch sử N ngày": B ghi tin hệ thống; C ghi phần lịch sử thấy được.
3. A xoá C (nếu tổ chức cho phép), B rời chat: ghi tin hệ thống.
4. A dùng `@mọi người`; A tạo thăm dò, B bỏ phiếu.

**2N-C — Trạng thái tự động (T-101, T-106).** Chủ sản phẩm (B) quan sát trạng thái của A.
1. A ở yên 5 phút rồi 10 phút: B ghi lúc nào A chuyển sang "Đi vắng".
2. Trong kịch bản 2N-D, B ghi trạng thái "Đang gọi" của A và lúc nó hết sau khi gác máy.

**2N-D — Cuộc gọi 1-1 (T-130–T-137).** Chủ sản phẩm (B) là người được gọi rồi người gọi lại.
1. A gọi thoại B: B ghi màn hình đổ chuông, các nút (nhận, từ chối, nhắn lại).
2. B từ chối: A ghi tin "cuộc gọi nhỡ" trong chat và mục trong Hoạt động.
3. A gọi lại, B nhận. A bật video, chia sẻ màn hình (một cửa sổ trống), giữ máy rồi tiếp tục: B ghi âm báo khi bị giữ máy và bố cục.
4. A thêm người vào cuộc gọi: chỉ mở hộp và xem, không thêm ai trừ khi chủ sản phẩm chỉ định.

**2N-E — Cuộc họp có phòng chờ và vai trò (T-148, T-150–T-167, T-171–T-178).** Chủ sản phẩm (B) là **người tổ chức**: B tạo một cuộc họp
thử trên lịch của B và mời A, vì A không được tạo họp trên tenant thật.
1. B bật phòng chờ cho mọi người. A vào: A ghi màn hình trước khi vào và màn hình chờ; B ghi thông báo "có người đang chờ".
2. B cho A vào, đổi A thành người dự rồi người trình bày: A ghi các nút bị ẩn hay hiện.
3. A giơ tay, thả cảm xúc, chia sẻ màn hình; B tắt mic tất cả, khoá mic người dự, nổi bật A, đưa A ra rồi kết thúc họp cho mọi người.
4. B tạo một thăm dò và mở Hỏi & Đáp; A trả lời. Xong họp, B tải báo cáo điểm danh: A chỉ ghi các cột B đọc lên.
5. Khách không tài khoản (T-178): chỉ làm khi chủ sản phẩm mở liên kết họp bằng một trình duyệt riêng tư và đóng vai khách.

**2N-F — Phòng nhóm (T-168–T-170).** Chủ sản phẩm (B) là người tổ chức của cuộc họp ở 2N-E, A là người dự.
1. B tạo 2 phòng (tự động), đặt hẹn giờ, mở phòng. A ghi thông báo chuyển phòng và đồng hồ đếm.
2. B gửi thông báo tới mọi phòng, chuyển A sang phòng khác, đóng phòng. A ghi điều mình thấy.

**2N-G — Nhóm và kênh (T-050–T-088), chỉ khi có tenant thử riêng cho phép ghi.** Chủ sản phẩm (B) là **chủ nhóm**, A là thành viên.
1. B tạo nhóm riêng tư và một kênh riêng tư, thêm A. A ghi thông báo được thêm.
2. A thử tạo kênh, xoá bài của B, nhắc `@nhóm`: ghi cái nào bị chặn với cài đặt mặc định.
3. B đổi cài đặt thành viên, lưu trữ nhóm: A ghi nhóm ở chế độ chỉ đọc.
4. A xin vào một nhóm riêng tư khác bằng mã: B duyệt.
