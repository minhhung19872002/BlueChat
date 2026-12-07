# 06 — Kịch bản kiểm thử

## Lệnh

| Việc | Lệnh |
|---|---|
| Unit test DTLS (Windows) | `BC_OPENSSL_DIR="C:/Program Files/Git/mingw64/bin" dotnet test tests/BlueChat.Media.Dtls.Tests` |
| Unit test DTLS (Linux) | `dotnet test tests/BlueChat.Media.Dtls.Tests` (cần `libssl3`) |
| Trình duyệt thật ↔ DTLS | `dotnet run --project tools/DtlsProbe` rồi `cd tests/phase0 && npm install && npx playwright install chromium firefox && npm run dtls` |
| Đối chứng độc lập (Pion, aiortc, tshark, coturn, netem) | `docker compose -f tests/interop/compose.yml up -d --build` rồi `sh tests/interop/run-z4.sh`; dọn: `docker compose -f tests/interop/compose.yml down` |
| Web unit + build | `cd web && npm test && npm run build` |
| Web E2E không có BlueID | `cd web && npm run e2e` |
| Stack Compose kiểm thử | `docker compose -p bluechat-verify -f deploy/docker-compose.yml -f deploy/docker-compose.test.yml --env-file deploy/.env.dev up -d --build --wait` |
| Cuộc gọi qua SFU, trình duyệt thật (Phase 6) | `dotnet run --project tools/CallLab` rồi `cd tests/phase0 && node call-browsers.mjs` (3 người, Chromium rồi Firefox); `MIX=1 BROWSERS=chromium` trộn trình duyệt; `PEOPLE=9 TILES=4 W=320 BROWSERS=chromium` cho 9 người |
| Cuộc gọi dưới mạng xấu (Phase 6, D35) | `docker compose -f tests/interop/call-netem.yml up -d` rồi `sh tests/interop/run-call-netem.sh` (`PROFILES="clean loss5 loss10 loss20 delay150 delay300 rate500"`, `PEOPLE=9`); dọn: `docker compose -f tests/interop/call-netem.yml down`. Hồ sơ băng thông giới hạn chung cả container trình duyệt: đo với `PEOPLE=2` |

Thiết bị giả cho trình duyệt: Chromium `--use-fake-device-for-media-stream --use-fake-ui-for-media-stream`
(video từ tệp: `--use-file-for-fake-video-capture=<tệp .y4m>`); Firefox `media.navigator.streams.fake = true`,
`media.navigator.permission.disabled = true`.

Mạng xấu: `tc qdisc add dev eth0 root netem loss 10% delay 150ms` (thêm `rate 500kbit` để giới hạn băng thông) trong
container `tools`; gỡ bằng `tc qdisc del dev eth0 root`.

## Phase 0

| Mã | Kịch bản | Mong đợi | Kết quả | |
|---|---|---|---|---|
| P0-01 | Bắt tay hai `DtlsSession` trong tiến trình | Connected, DTLSv1.2, AEAD_AES_128_GCM, khoá đối xứng chéo | `Two_sessions_complete_the_handshake…` (Windows 3.2.3, Linux 3.0.13) | ✅ |
| P0-02 | Fingerprint trong SDP sai | Failed `fingerprint_mismatch`, không có khoá | `Wrong_SDP_fingerprint_fails…` | ✅ |
| P0-03 | Gói rác | Không Connected, không khoá | `Garbage_datagram_fails…` | ✅ |
| P0-04 | Chromium 159 ↔ nguyên mẫu | connected, gói SRTP của trình duyệt mở được bằng khoá xuất | Windows và Linux | ✅ |
| P0-05 | Firefox 159 ↔ nguyên mẫu | như P0-04 | Windows và Linux | ✅ |
| P0-06 | Pion v4.2.29 ↔ nguyên mẫu | connected, SRTP mở được | mạng sạch và netem 10 %/150 ms | ✅ |
| P0-07 | aiortc 1.16.0 ↔ nguyên mẫu | như P0-06 | mạng sạch và netem 10 %/150 ms | ✅ |
| P0-08 | tshark chấm gói STUN/DTLS và gói máy chủ gửi | 0 gói hỏng | 20 gói, 0 hỏng | ✅ |
| P0-09 | coturn `turnutils_uclient` | chạy, 0 % mất | 0 % | ✅ |

## Phase 1 (phần không cần BlueID thật)

| Mã | Kịch bản | Mong đợi | Kết quả | |
|---|---|---|---|---|
| P1-01 | Vitest giao diện | Chuỗi dịch, token, ngày giờ, workspace và cơ chế auth an toàn đều qua kiểm | 76/76 | ✅ |
| P1-02 | Playwright mở web khi `blueIdAuthority` rỗng | Hiện hướng dẫn cấu hình; không có nút hoặc đường đăng nhập tạm | `e2e/not-configured.spec.ts` Chromium | ✅ |
| P1-03 | Compose cô lập có issuer kiểm thử | PostgreSQL, Valkey, Garage, issuer, API, Gateway, web, Caddy healthy | `docker compose ... up --wait` | ✅ |
| P1-05 | Stack cô lập sau khi API bắt buộc S3 (2026-11-29, cổng 59xxx vì 58xxx đang bận) | postgres, valkey, garage, test issuer, web, API, Gateway healthy; mọi migration (gồm `chat.bc_fold`/`unaccent`) chạy trên image thật; `s3-init.sh` tạo bucket | `docker compose -p bluechat-verify … up --wait` | ✅ (Caddy không lên vì cổng máy bận, không liên quan) |
| P1-04 | Proxy Caddy | `/config.json` và `/health/ready` trả 200; `POST /hubs/events/negotiate` không token trả 401 | kiểm thủ công qua Caddy, 2026-11-28 | ✅ |

Luồng đăng nhập OIDC end-to-end với BlueID thật không thuộc các kịch bản trên và chỉ được thêm khi có hợp đồng Z1.

## Nghiệm thu với BlueID dev thật (2026-12-07, gói `BlueID.AspNetCore` 1.26.0)

Stack chạy trên máy (`scripts/dev-blueid.sh api|gateway|media|web`), BlueID dev `https://id.blue.test:54443`, tài khoản mẫu của BlueID
docs/12 §5. Script: `cd tests/phase0 && PASSWORD=… node identity-blueid.mjs` (kết quả ở `out/identity.json`) và `node stickers-blueid.mjs`.

| Mã | Kịch bản | Mong đợi | Kết quả | |
|---|---|---|---|---|
| ID-01 | Đăng nhập qua BlueID (trình duyệt mới) | BlueID hỏi mật khẩu, về app, `/api/v1/me` 200 | 1 689 ms từ nút "Đăng nhập" tới app | ✅ |
| ID-02 | Phiên BFF (D32) | Trình duyệt chỉ có `__Host-bc.session` (HttpOnly), không có thẻ trong localStorage/sessionStorage | đúng | ✅ |
| ID-03 | Thiết bị thứ hai | Đăng nhập riêng | 1 357 ms | ✅ |
| ID-04 | Đăng xuất một thiết bị | Về trang đăng nhập, API trả 401; thiết bị kia vẫn dùng được; đăng nhập lại thì BlueID hỏi mật khẩu (phiên BlueID đã hết) | 406 ms về trang đăng nhập; đăng nhập lại 1 336 ms có hỏi mật khẩu | ✅ |
| ID-05 | Đồng bộ danh bạ (D83) | Vòng đầy đủ `users/delta` khi API khởi động | tenant lớn 10 054 người, tenant nhỏ 40 người | ✅ |
| ID-06 | Sticker của tổ chức (D82) end-to-end, hai người | Thêm, tìm, gửi giữ chữ đang gõ, xem ở 375 px, tắt sticker, tắt thêm sticker, gỡ | 7/7 sau khi sửa BUG-093 | ✅ |
| ID-07 | Người dùng thu hồi **một** phiên ở cổng BlueID (`/me/v1/sessions`) | Chỉ trình duyệt đó bị từ chối; thiết bị kia và người khác vẫn dùng | 542 ms từ trả lời của BlueID tới 401 | ✅ |
| ID-08 | Quản trị viên thu hồi mọi phiên của một người | Mọi trình duyệt của người đó bị từ chối, người khác không | 232 ms | ✅ |
| ID-09 | Khoá rồi mở tài khoản | Bị từ chối ngay; mở rồi đăng nhập lại được | 209 ms | ✅ |
| ID-10 | Xoá rồi khôi phục người dùng | Bị từ chối ngay; khôi phục rồi đăng nhập lại được | 258 ms | ✅ |
| ID-11 | Người điều hành nền tảng tạm dừng tenant | Mọi người của tenant bị từ chối | 383 ms và 394 ms (hai người) | ✅ |
| ID-12 | Mở lại tenant | Đăng nhập lại được | 2 871 ms từ trả lời của BlueID tới khi đăng nhập xong (gồm một lần đăng nhập ~1,3 s). BlueID trả lời trước khi `tenant.resumed` tới BlueChat: đăng nhập trong khoảng hở đó vẫn bị từ chối | ✅ |
| ID-13 | Tên tổ chức (BUG-094) | Tên lấy từ danh sách tenant được phục vụ, không phải mã tenant | chattest "BlueChat nghiệm thu", "Blue Mail Test" sau vòng đồng bộ đầu | ✅ |
| ID-14 | Đồng bộ nhóm danh bạ (D86) | Vòng đầy đủ `groups/delta`, chỉ thành viên trực tiếp | 10 nhóm, 10 006 lượt thành viên | ✅ |

ID-07..12 chạy bằng `PASSWORD=… OPERATOR_PASSWORD=… node identity-admin-blueid.mjs` (kết quả `out/identity-admin.json`), **chỉ** trên tenant thử
`chattest` mà phiên BlueID tạo cho BlueChat (không đụng acme). Mật khẩu là của BlueID dev, không ghi vào kho mã. Ghi chú: thẻ cấp trong
cùng giây với lệnh "thu hồi mọi phiên" cũng bị coi là đã thu hồi (`iat` tính theo giây, hợp đồng 7.5), nên đăng nhập lại ngay trong
giây đó bị từ chối; script đợi 1,5 s trước khi đăng nhập lại.

## Phase 2 (lõi chat, đang làm)

| Mã | Kịch bản | Mong đợi | Kết quả | |
|---|---|---|---|---|
| P2-01 | Tạo chat 1-1, gửi lại cùng `client_message_id` | Một conversation và một message `seq=1`; HTML đầu vào không được thực thi | `ChatCoreTests.Direct_chat…` | ✅ |
| P2-02 | Ba HTTP request gửi cùng id thật sự song song | Chỉ một row message và một sequence | `ChatCoreTests.Three_truly_parallel…` | ✅ |
| P2-03 | Người tenant khác đọc/gửi vào conversation | 404, không lộ membership | `ChatCoreTests.A_user_from_another_tenant…` | ✅ |
| P2-04 | Event gửi tin và physical schema | Event chỉ sau commit; `chat.messages` HASH-partition 32 nhánh theo tenant | `ChatCoreTests.Message_event…`, `Messages_table…` | ✅ |
| P2-05 | Thành viên thường thêm 3 người với lịch sử không / 1 ngày / toàn bộ | Mỗi người chỉ thấy phần lịch sử được chia sẻ + thông báo; 1 tin chưa đọc; thêm trùng 409 | `ChatMembershipTests.Any_member_adds…` | ✅ |
| P2-06 | Thêm vào chat 1-1, `history=Days` thiếu số ngày, người ngoài chat | 400 / 400 / 404 không lộ chat | `ChatMembershipTests.Adding_is_refused…` | ✅ |
| P2-07 | Xoá người khi chính sách tắt, rồi bật | 403 `policy_denied`; sau khi bật: người bị xoá đọc tới thông báo, không gửi được, không thấy tin sau; chat còn 3 người thì không xoá tiếp | `ChatMembershipTests.Removal_needs…` | ✅ |
| P2-08 | Rời chat nhóm, rời lần hai, rời chat với chính mình, được thêm lại | Thông báo "đã rời"; 404; 400; thêm lại với "không" chỉ thấy từ thông báo thêm | `ChatMembershipTests.Leaving_works…` | ✅ |
| P2-09 | Đổi tên chat nhóm | Tên mới cắt khoảng trắng, mọi người thấy; tên rỗng 400 | `ChatMembershipTests.Renaming…` | ✅ |
| P2-10 | Ba thành viên cùng lúc thêm một người | 1 thành công, 2 nhận 409; 1 hàng thành viên, 1 tin hệ thống | `ChatMembershipTests.Parallel_additions…` | ✅ |
| P2-11 | Sửa tin hai lần, sửa cùng chữ, người khác sửa | Thân mới đã mã hoá HTML, `editedAt`; 2 bản cũ trong `message_versions`; cùng chữ không đổi số; người khác 403 | `ChatMessageChangeTests.Only_the_sender_edits…` | ✅ |
| P2-12 | Xoá, người khác xoá, sửa/thả cảm xúc tin đã xoá, hoàn tác | Chỗ giữ rỗng, không cảm xúc; 403; 409; 400; hoàn tác trả lại thân và cảm xúc | `ChatMessageChangeTests.A_deleted_message…` | ✅ |
| P2-13 | Chính sách gán cho một người tắt sửa/xoá | Người đó 403 `policy_denied`; người khác vẫn xoá được | `ChatMessageChangeTests.A_messaging_policy…` | ✅ |
| P2-14 | Cảm xúc lặp, nhiều người, gỡ, emoji sai, quá 20 | Một nhóm theo emoji; gỡ chỉ mình; 5 giá trị sai 400; thứ 21 400 `reaction_limit`; 11 ca kiểm emoji | `ChatMessageChangeTests.Reactions…`, `…Emoji_validation…` | ✅ |
| P2-15 | Client lỡ sự kiện sửa, tin mới, cảm xúc | `changes?after=` trả đúng 2 tin theo thứ tự thay đổi, bản mới nhất; gọi lại rỗng, con trỏ giữ nguyên; phân trang `hasMore` | `ChatMessageChangeTests.A_client_that_missed…` | ✅ |
| P2-16 | 8 người cùng thả một emoji | 8 số thay đổi khác nhau, 8 người trong nhóm | `ChatMessageChangeTests.Parallel_reactions…` | ✅ |
| P2-17 | Ghim hai chat, sắp lại, sắp lại sai danh sách, bỏ ghim | Chat ghim lên đầu theo thứ tự chọn; 409 `pins_changed`; người bên kia không thấy ghim | `ChatListStateTests.Pinned_chats…` | ✅ |
| P2-18 | Ẩn chat, người kia gửi tin | Biến khỏi danh sách, thấy được với `includeHidden`; tin mới làm hiện lại | `ChatListStateTests.A_hidden_chat…` | ✅ |
| P2-19 | Tắt thông báo không hạn / có hạn / hạn đã qua, tin mới | `MaxValue`; đúng mốc; 400; vẫn đếm 1 chưa đọc | `ChatListStateTests.Muting…` | ✅ |
| P2-20 | Đánh dấu chưa đọc rồi mở lại | Cờ bật, `chat.list.changed` tới phiên của chính mình; đọc lại xoá cờ | `ChatListStateTests.Mark_as_unread…` | ✅ |
| P2-21 | Ghim/ẩn/tắt/đánh dấu chat của người khác | 404 `conversation_not_found` cả bốn | `ChatListStateTests.List_state…` | ✅ |
| P2-22 | Giao diện: mục ghim, bộ lọc, menu thao tác | Lọc đúng; menu gửi đúng thao tác rồi đóng | Vitest `ChatWorkspace.test.tsx` | ✅ |
| P2-23 | Trả lời tin dài, sửa gốc, xoá gốc, trả lời tin đã xoá / tin chat khác | Trích 200 ký tự + "…"; trích dẫn theo bản sửa; "đã xoá"; 400 cả hai | `ChatReplyForwardPinSaveTests.A_reply…` | ✅ |
| P2-24 | Chuyển tiếp 2 tin không theo thứ tự, sửa gốc, người không đọc được nguồn, không ghi chú, 6 tin | Bản sao theo thứ tự gốc; bản sao không đổi; 400; được; 400 | `ChatReplyForwardPinSaveTests.Forwarding…` | ✅ |
| P2-25 | Ghim, người kia thay, bỏ ghim, ghim tin không có | Mọi người thấy, `pinnedBy` đúng; thay thế; rỗng; 400 | `ChatReplyForwardPinSaveTests.One_message…` | ✅ |
| P2-26 | 6 yêu cầu ghim song song | Tất cả 200, đúng 1 ghim còn hiệu lực | `ChatReplyForwardPinSaveTests.Parallel_pins…` | ✅ |
| P2-27 | Lưu 2 tin (một tin 2 lần), sửa một, xoá một, bỏ lưu, lưu tin chat khác | Mới nhất trước; bản sửa; đã xoá; riêng người lưu; 404 | `ChatReplyForwardPinSaveTests.Saved_messages…` | ✅ |
| P2-28 | Mọi mã lỗi trong `src/` có tiêu đề en và vi | Không thiếu | `ErrorCodeCatalogTests` | ✅ |
| P2-30 | Nhóm 3 người: một người đọc hết, một người đọc tin đầu | `seenUpTo` theo người chậm nhất; `chat.read` tới người gửi; "Đã đọc bởi" đúng; người khác hỏi tin không phải của mình 404 | `ChatReadReceiptsTests.Seen_follows…` | ✅ |
| P2-31 | Một bên tắt biên nhận rồi đọc | Cả hai bên `available=false`; danh sách đọc rỗng; không có `chat.read` | `ChatReadReceiptsTests.Turning_receipts_off…` | ✅ |
| P2-32 | Chính sách tắt cho mọi người / bật cho mọi người (người dùng đã tắt) | Không áp / áp | `ChatReadReceiptsTests.The_messaging_policy…` | ✅ |
| P2-33 | Nhóm 21 và 20 người | Không áp / áp | `ChatReadReceiptsTests.Receipts_stop…` | ✅ |
| P2-34 | Nháp: lưu hai lần, thiết bị thứ hai, người kia, gửi tin, nháp trống | Một nháp mới nhất kèm tin trả lời; thiết bị khác thấy; người kia không; gửi xoá nháp; trống xoá | `ChatDraftsAndPriorityTests.A_draft…` | ✅ |
| P2-35 | Gửi quan trọng, sửa về thường, sửa thành khẩn | Đúng mức; 400 | `ChatDraftsAndPriorityTests.Importance…` | ✅ |
| P2-36 | Tin khẩn trong nhóm 3 người, một người đọc ở phút 2 | Không nhắc trước 2 phút; người đã đọc nhận 1 lần; người chưa đọc nhận đúng 10 lần; hết lịch | `ChatDraftsAndPriorityTests.Urgent_messages…` | ✅ |
| P2-37 | 4 lượt worker cùng lúc trên một hàng đến hạn | Xử lý đúng 1 lần, còn 9 lần | `ChatDraftsAndPriorityTests.Two_workers…` | ✅ |
| P2-38 | Chính sách tắt tin khẩn | 403 | `ChatDraftsAndPriorityTests.The_messaging_policy…` | ✅ |
| P2-39 | Giao diện: mở với nháp, lưu sau khi ngừng gõ, gửi kèm mức ưu tiên | Lưu một lần sau 0,8 s với chữ và mức mới; gửi đúng mức | Vitest `ChatComposer.test.tsx` | ✅ |
| P2-40 | Hẹn giờ, người kia xem, sửa chữ + đổi giờ, chạy worker giờ cũ rồi giờ mới, sửa sau khi gửi | Người kia không thấy; giờ cũ không gửi; giờ mới gửi đúng chữ/mức/người gửi; 409; người khác 404 | `ChatScheduledTests.A_rescheduled…` | ✅ |
| P2-41 | Huỷ rồi chạy worker; giờ đã qua; chat không thuộc về mình | Không gửi; 400; 404 | `ChatScheduledTests.A_cancelled…` | ✅ |
| P2-42 | 4 worker cùng lúc, rồi giả lập nút chết sau khi gửi | Đúng 1 tin | `ChatScheduledTests.Parallel_workers…` | ✅ |
| P2-43 | Hẹn giờ rồi rời nhóm | `Failed` với `conversation_not_found`, sự kiện cho người gửi, tin không xuất hiện | `ChatScheduledTests.A_message_scheduled…` | ✅ |
| P2-44 | Giao diện: gửi sau với giờ đã qua / giờ tương lai | Báo lỗi, không gọi; gọi hẹn giờ, không gửi ngay | Vitest `ChatComposer.test.tsx` | ✅ |
| P2-45 | Định dạng: tiêu đề, đậm/nghiêng/gạch, màu/cỡ, danh sách, trích dẫn, khối mã có ngôn ngữ, bảng, liên kết | Giữ đúng; class lạ bị bỏ; liên kết có rel/target; chữ có xuống dòng và tab | `MessageContentTests.Formatting…` | ✅ |
| P2-46 | Bộ mẫu XSS 17 vector | Phân tích lại kết quả: chỉ thẻ cho phép, không thuộc tính on*, không javascript:/data:/url()/expression()/position | `MessageContentTests.No_xss_vector_survives` | ✅ |
| P2-47 | Nhắc thành viên, người ngoài chat, mọi người, nhắc trùng | Ghi người trong chat và everyone, mỗi người một lần; người ngoài chỉ còn chữ | `MessageContentTests.Mentions…` | ✅ |
| P2-48 | Gửi/sửa qua API bằng HTML có script và nhắc tên; HTML chỉ có script | Lưu HTML sạch, chữ "Hi @Bob", nhắc tên đúng; sửa tính lại; 400 | `RichMessageApiTests` | ✅ |
| P2-49 | Danh sách thành viên có tên; người ngoài chat hỏi | Tên theo thứ tự; 404 | `ChatMembershipTests.Members_are_listed…` | ✅ |
| P2-50 | DOMPurify phía trình duyệt: định dạng, nhắc tên, khối mã; vector đã lọt máy chủ | Giữ và tô màu; bỏ img/onerror/javascript:/script/onclick | Vitest `SafeHtml.test.tsx` | ✅ |
| P2-51 | Editor thật: `**đậm**`, @Mi → chọn Minh, Ctrl+Enter; thanh định dạng → khối mã | Đậm và nhắc tên trong editor và trong tin đã gửi; khối mã hiển thị | Playwright `e2e/rich-editor.spec.ts` (Chromium) | ✅ |
| P2-52 | **Nghiệm thu Phase 2**: 6 người gửi song song 25 tin mỗi người; 1/3 lần gửi "mất phản hồi" rồi gửi lại cùng id (một nửa số đó gửi lại chạy đua với lần đầu); một client vừa đọc vừa phân trang | Đúng 150 tin; sequence 1…150 không hổng; mỗi id một tin; thứ tự từng người giữ nguyên; client đọc song song thấy mọi sequence đúng một lần, theo thứ tự (3/3 lần chạy) | `ChatAcceptanceTests` | ✅ |
| P2-53 | Chính sách địa chỉ thật với máy chủ loopback, `localhost` | Không tải, máy chủ không nhận yêu cầu nào | `LinkPreviewFetcherTests.The_production_policy…` | ✅ |
| P2-54 | URL cổng 8080, có user:pass, ftp, file | Từ chối | `LinkPreviewFetcherTests.Only_http…` | ✅ |
| P2-55 | Trang og qua chuyển hướng; chuyển hướng tới 169.254.169.254 và 10.0.0.1 (cổng 80 được phép); JSON; trang 2 MB | Đọc đúng og; hai chuyển hướng bị chặn ở bước kiểm địa chỉ; JSON bỏ qua; trang lớn vẫn đọc được tiêu đề | `LinkPreviewFetcherTests.An_allowed_page…` | ✅ |
| P2-56 | Hai người xem cùng tin có liên kết; tin không liên kết; người ngoài; chính sách tắt | Trang chỉ bị tải 1 lần; null; 404; null | `LinkPreviewApiTests` | ✅ |
| P2-57 | 120 tin: trang mới nhất, lùi hai trang, trang quanh tin 35 rồi tiến | 71–120 còn nữa, `newestSequence` 120; 21–70; 1–20 hết; 26–35; 36–40 | `ChatPagingAndSearchTests.Paging…` | ✅ |
| P2-58 | Tìm "dang", "ĐẶNG", "hop voi", "100%", "1_0", 1 ký tự, người ngoài | Khớp bỏ dấu/hoa thường, mới nhất trước, không có tin đã xoá; % là chữ; `_` không là ký tự đại diện; 400; 404 | `ChatPagingAndSearchTests.Search…` | ✅ |
| P2-59 | Cửa sổ web: mới nhất → cũ hơn; trộn bản sửa (bản cũ hơn đến cùng lô) và tin mới; nhảy rồi tin mới không tạo hổng; bù hai trang thay đổi | Đúng thứ tự 1–100; bản mới nhất thắng; tin mới chờ "mới hơn"; con trỏ 7 → 8 → 9 | Vitest `useMessageThread.test.tsx` | ✅ |
| P2-60 | Ctrl+F, chọn kết quả, Esc, tải cũ hơn, về mới nhất, tới tin chưa đọc | Gọi đúng | Vitest `ChatWorkspace.test.tsx` | ✅ |
| P2-61 | Tìm người "dang van", chính mình, theo e-mail, người tenant khác, khách tìm | Chỉ "Đặng Văn An"; không có mình; 1; không lộ tenant khác; 403 | `PeopleTests` | ✅ |
| P2-62 | Giao diện chat mới: một người / hai người thiếu tên / có tên | "Mở chat"; nút tạo bị khoá; gọi tạo với tên đã cắt khoảng trắng | Vitest `ChatPeople.test.tsx` | ✅ |
| P2-63 | Giao diện thành viên: không có nút xoá chính mình; thêm với 3 ngày; xoá bị chính sách chặn | Gọi thêm đúng; hiện tiêu đề lỗi của máy chủ | Vitest `ChatPeople.test.tsx` | ✅ |
| P2-64 | Tạo 2 mục, chuyển chat giữa mục, sắp chat trong mục, sắp mục, sắp sai, xoá mục, bỏ khỏi mục | Mỗi chat một mục; đúng thứ tự; 409; chat của mục bị xoá chuyển tiếp được | `ChatSectionsTests.Chats_move…` | ✅ |
| P2-65 | Đưa chat của người khác vào mục, sửa mục của người khác, mục thứ 51 | 404; 404; 400 `sections_full` | `ChatSectionsTests.Sections_are_personal…` | ✅ |
| P2-66 | Giao diện mục | Chat nằm đúng mục; menu chuyển tới/mục mới/đưa xuống | Vitest `ChatWorkspace.test.tsx` | ✅ |
| P2-67 | Chữ ký SigV4 "get-vanilla" của AWS; mã hoá ký tự | Đúng chữ ký mẫu | `SigV4Tests` | ✅ |
| P2-68 | Garage thật: khoá có dấu/khoảng trắng/#, multipart 2 phần gửi ngược thứ tự, sai khoá bí mật | Đọc lại đúng, xoá xong không còn; ghép đúng thứ tự; 403 | `ObjectStoreTests` | ✅ |
| P2-69 | Tệp 16 MiB + 12 KB gửi theo khúc 3 MiB (qua ranh giới phần 8 MiB); người nhận trước/sau khi gửi; người ngoài; gửi lại tệp | Byte y hệt; 404 rồi đọc được; 404; 400 | `FileUploadTests.A_file_uploaded…` | ✅ |
| P2-70 | Dừng ở 400 000 byte, HEAD, PATCH lệch offset, tiếp tục | Offset 400 000; 409; tệp đầy đủ | `FileUploadTests.An_upload_resumes…` | ✅ |
| P2-71 | setup.exe (MZ), MZ đổi tên .png, PNG thật, HTML | Blocked + 409 tải + 400 đính kèm; image/png inline; HTML tải về octet-stream, nosniff, CSP sandbox | `FileUploadTests.Programs_are_blocked…` | ✅ |
| P2-72 | Tệp 101 MB; 11 tệp một tin; 10 tệp | 413; 400; được | `FileUploadTests.Size_and_count…` | ✅ |
| P2-73 | Client tus: tệp 8 MiB + 100 B, mạng rớt sau khi máy chủ nhận 10 byte của khúc 2; máy chủ từ chối 413 | POST, PATCH, PATCH (rớt), HEAD, PATCH từ offset 8 MiB + 10; dừng ngay với mã `file_too_large` | Vitest `tus.test.ts` | ✅ |
| P2-74 | Tab Tệp: tệp chữ + PNG đã gửi, một tệp chưa gửi; lọc ảnh | Mới nhất trước, có người gửi; chỉ PNG; không có tệp chưa gửi | `FileUploadTests.The_files_tab…`, Vitest `FilesPanel.test.tsx` | ✅ |
| P2-75 | Ảnh nhóm: tệp chữ, tệp của người khác, PNG của chính mình, bỏ ảnh, chat 1-1 | 400; 400; tin hệ thống, mọi người tải được, `imageVersion` đổi; 404 sau khi bỏ; 400 | `FileUploadTests.A_group_chat_image…` | ✅ |
| P2-76 | Đính kèm video, PDF, tệp không an toàn | Video chỉ tải khi bấm phát rồi hiện trình phát; PDF có nút mở và tải; tệp không an toàn chỉ tải xuống | Vitest `Attachments.test.tsx` | ✅ |
| P2-77 | Thả tệp lên khung soạn (bật/tắt đính kèm); thả vào editor thật | Thành tệp đính kèm, không chèn chữ; tắt thì bỏ qua | Vitest `ChatComposer.test.tsx`, Playwright `rich-editor.spec.ts` | ✅ |
| P2-78 | Dọn ở +2 giờ và +8 ngày: tải dở, tải xong chưa gửi, đã gửi, ảnh nhóm | +2 giờ không dọn gì; +8 ngày xoá hai tệp đầu, giữ tệp đã gửi và ảnh nhóm | `FileUploadTests.Cleanup…` | ✅ |
| P2-79 | Lighthouse trên `preview.html` (giao diện chat với dữ liệu mẫu), desktop và mobile | Trợ năng 100; không lỗi console | Desktop 100, mobile 100 (2026-11-29); lỗi console duy nhất là thiếu icon ở `preview.html`, đã thêm | ✅ |
| P2-80 | Ảnh xem trước liên kết: PNG thật được giữ; SVG khai là `image/png`, ảnh > 2 MB, chuyển hướng tới 169.254.169.254 bị bỏ; người xem tải ảnh từ BlueChat, người ngoài chat và khi chính sách tắt → 404 | Đúng như mô tả | `LinkPreviewFetcherTests.Preview_images…`, `LinkPreviewApiTests` (2026-11-29) | ✅ |
| P2-81 | Sửa nội dung và giờ của tin hẹn giờ trên web; đổi giờ giữ định dạng | Gửi đúng giờ mới, giữ `<strong>` | Vitest `ScheduledList`, `ReviewRegressionTests.Rescheduling…` (2026-11-29) | ✅ |
| P2-82 | Bảng chọn emoji: 1906 emoji + 1495 biến thể màu da đều được máy chủ nhận; Lighthouse khi bảng đang mở | Không emoji nào bị từ chối; trợ năng 100 | `EmojiCatalogTests`, Lighthouse desktop 100 (2026-11-29) | ✅ |
| P2-83 | Danh sách chat khi một chat có 200 000 tin chưa đọc (chèn bằng `generate_series` trên PostgreSQL của Testcontainers) | Nhanh, không phụ thuộc số tin chờ | Trước khi giới hạn: 56–115 ms và tăng theo tổng số tin chưa đọc; sau: đếm tối đa 100 (`ChatLimits.MaxUnreadCount`), web hiện "99+" (2026-11-29) | ✅ |
| P2-84 | Chat 200 000 tin (Testcontainers, `generate_series`, ANALYZE), đo qua API 3 lần mỗi đường | Mỗi yêu cầu < 100 ms khi đã ấm | Trang mới nhất 18–33 ms (lần đầu 166 ms), trang cũ 11–13 ms, tìm hiếm 16–23 ms, tìm phổ biến 11 ms, không có kết quả 6–7 ms, `changes?after=0` 16 ms (trang 100), danh sách chat 17–22 ms (2026-11-29, máy phát triển, Docker Desktop) | ✅ |
| P2-85 | Danh sách chat của một người có 1001 chat nhóm, mỗi chat 3 tin chưa đọc (nhân bản bằng SQL) | < 100 ms | 32–96 ms, 310 KB JSON chưa nén (Caddy nén zstd/gzip mọi phản hồi, kể cả `/api/*`) (2026-11-29). Chưa phân trang danh sách: ghi nhận cho Phase 12 (quy mô) | ✅ |
| P2-86 | Gửi tin trong chat nhóm 250 người (tối đa), đo 5 lần qua API | Gửi không chậm theo số người | Trước: ~225 ms/tin (250 lệnh PUBLISH tuần tự); sau `PublishManyAsync` (gom lệnh qua một kết nối Valkey): 29–50 ms (2026-11-29) | ✅ |
| P2-87 | Truy cập chéo (spec §7.2): mọi endpoint có `{conversationId}` của `ChatsController` (tìm bằng reflection, hiện 39) và mọi endpoint theo id riêng (tin hẹn giờ, mục, tệp: `ChatsController`, `FilesController`), gọi bởi người ngoài cùng tenant và người tenant khác, kèm thân JSON hợp lệ chung | 403/404 hết, tin của chat không đổi | Đạt sau khi sửa BUG-043 (2026-11-29) | ✅ |
| P2-88 | Quét mã: chỉ `MessageStore` ghi `chat.messages`; mọi khoá chính sách/cấu hình có chỗ đọc; mọi test được dẫn trong bảng đối chiếu còn tồn tại; không tệp văn bản nào có ký tự điều khiển | Không vi phạm | `CodeScanTests` (2026-11-29) | ✅ |
| P2-89 | Số chưa đọc khớp đếm độc lập (spec §12): 3 người, 4 chat, 120 bước gửi/đọc ngẫu nhiên có seed cố định | `unreadCount` = số tin sau vị trí đã đọc, không phải của mình (tối đa 100) | `ReviewRegressionTests.Unread_counts_match_an_independent_count` (2026-11-29) | ✅ |
| P2-90 | Bộ mẫu XSS: 35 vector phía máy chủ + fuzz 10 000 đầu vào ngẫu nhiên phía máy chủ và 3000 phía trình duyệt (seed cố định) (HtmlSanitizer), 13 vector phía trình duyệt (DOMPurify) chạy độc lập | Không phần tử/thuộc tính nguy hiểm nào còn | `MessageContentTests.No_xss_vector_survives`, Vitest `SafeHtml.test.tsx` (2026-11-29) | ✅ |
| P2-91 | Fuzz đầu vào thô: 150 chuỗi tìm (trong chat, tìm người), 150 header `Upload-Metadata`/`Upload-Length` của tus, 20 000 chuỗi cho bộ kiểm emoji, các tham số số và ngày của phân trang (âm, 0, cực lớn, không phải số), thân JSON ngẫu nhiên cho mọi POST/PUT của chat (15 mỗi endpoint), 3000 trang HTML hỏng cho bộ đọc xem trước liên kết | Không lỗi 5xx, không ngoại lệ; `%`, `_`, `\` tìm theo nghĩa đen | `InputFuzzTests` (2026-11-29), sau khi sửa BUG-050 | ✅ |
| P2-92 | Fuzz đồng thời: 60 thao tác song song ngẫu nhiên (sửa, cảm xúc, xoá/khôi phục, ghim, lưu) của hai người trên một tin | Không 5xx/429; số thay đổi không trùng; trạng thái theo luồng thay đổi = trạng thái đọc lại | `ConcurrencyFuzzTests` (3 lần liên tiếp, 2026-11-29) | ✅ |
| P2-93 | E2E trên trang xem trước (Chromium, Firefox ở 1366×768; Chromium 375×812): soạn giàu định dạng, khối mã có ngôn ngữ, kéo tệp vào, ghim bằng kéo thả / menu / chỉ bàn phím, chuyển tiếp nhiều tin kèm ghi chú, hẹn giờ rồi sửa rồi huỷ, thả cảm xúc từ bảng emoji theo tên tiếng Việt, tab Trò chuyện/Tệp/Ảnh bằng phím mũi tên giữ chữ đang gõ | Đạt | 29 lượt qua, 4 bỏ qua có chủ đích theo bố cục; Lighthouse desktop (tab Tệp mở) và mobile: trợ năng 100 (2026-11-29) | ✅ |
| P2-29 | Giao diện: trích dẫn, chuyển tiếp, ghim, lưu | Trả lời/ghim/lưu gọi đúng; menu chuyển tiếp không có chat hiện tại; thanh ghim và mục Đã lưu hiển thị, bỏ lưu đúng | Vitest `chatMessages.test.tsx` | ✅ |

## Phase 5 (thư viện media, làm trước Phase 1–4 theo đồng ý của chủ sản phẩm)

Lệnh: `dotnet test BlueChat.slnx` (Windows: đặt `BC_OPENSSL_DIR`); vòng lặp: `dotnet run --project tools/MediaLoopback`
rồi `cd tests/phase0 && node loopback-browsers.mjs` (`ONLY=firefox:tcp REPEAT=25` để lặp một kịch bản); TURN:
`docker compose -f tests/interop/turn-compose.yml up -d && sh tests/interop/run-turn.sh`.

| Mã | Kịch bản | Mong đợi | Kết quả | |
|---|---|---|---|---|
| P5-01 | STUN: vector RFC 5769 §2.1–2.4, RFC 8489 B.1 (errata 6268) | xác thực đúng; bộ ghi tái tạo §2.2 từng byte | 26 phép thử | ✅ |
| P5-02 | STUN: 20 000 đột biến | không ném ngoại lệ, không xác thực nhầm | `Random_mutations…` | ✅ |
| P5-03 | ICE-lite: đề cử, đề cử lại, 487, 420, consent 10 s/30 s, ICE restart, mux chỉ gắn địa chỉ qua kiểm có xác thực | như RFC 8445/7675 | 21 phép thử | ✅ |
| P5-04 | SRTP/SRTCP: vector RFC 3711, 7714; ROC, cửa sổ chống phát lại; không cấp phát bộ nhớ | đúng vector; 0 byte cấp phát mỗi gói | 35 phép thử | ✅ |
| P5-05 | SRTP ↔ libsrtp hai chiều | trùng từng byte; libsrtp mở 180/180 gói của mình | `LibsrtpInteropTests` | ✅ |
| P5-06 | RTP/RTCP ↔ Pion hai chiều | 47 gói Pion đọc đúng; Pion đọc đúng 20 gói của mình | 84 phép thử | ✅ |
| P5-07 | SDP: 17 offer thật (Chromium, Firefox, WebKit), đột biến, câu trả lời được trình duyệt nhận | parse, ghi lại y nguyên, answer hợp lệ | 153 phép thử; 15/15 answer được 3 trình duyệt nhận | ✅ |
| P5-08 | SDP: Firefox max-bundle (`a=bundle-only`, port 0) | video không bị từ chối | `Bundle_only…` (BUG-005) | ✅ |
| P5-09 | TURN: mọi phương thức, nhánh lỗi, chặn 41 địa chỉ, hạn mức, đồng hồ giả, socket thật UDP/TCP/TLS | như RFC 8656 | 105 phép thử | ✅ |
| P5-10 | TURN ↔ coturn `turnutils_uclient` UDP/TCP/TLS | 0 % mất | 0 % cả ba | ✅ |
| P5-11 | TURN ↔ Pion `turn/v4` ChannelData UDP/TCP/TLS | 200/200 | 200/200 cả ba | ✅ |
| P5-12 | TURN: peer nội bộ/chính máy TURN/ngoài danh sách; sai secret | 403; không cấp phát | 403; từ chối | ✅ |
| P5-13 | Vòng lặp Chromium 159: UDP, ICE-TCP, ICE restart (nút Windows và Linux) | nhận lại video ≥ 60 khung, âm ≥ 150 gói, đúng giao vận, video tiếp tục sau restart | qua cả 6 ô | ✅ |
| P5-14 | Vòng lặp Firefox 159: như P5-13 | như P5-13 | Windows 28/28 TCP; Linux 51/55 TCP (4 lần do Docker Desktop, BUG-006) | ✅ |


## Phase 11–14 (khách, chính sách sự kiện, webinar, town hall, ghép tầng, tải, desktop, dữ liệu mẫu)

| Mã | Kịch bản | Mong đợi | Kết quả | Trạng thái |
|---|---|---|---|---|
| P12-01 | Webinar công khai sức chứa 2, danh sách chờ, câu hỏi bắt buộc; huỷ bằng liên kết riêng | 2 đăng ký, người thứ 3 chờ rồi được lên; thiếu câu trả lời 400; trùng email 409; CSV có câu hỏi | `WebinarTests.A_public_webinar…` | ✅ |
| P12-02 | Webinar riêng tư duyệt tay; người ngoài; người trong tổ chức | Người ngoài 404/401; người trong đăng ký chính mình, chờ duyệt, được duyệt thì là khách mời | `WebinarTests.A_private_webinar…` | ✅ |
| P12-03 | Vào webinar bằng liên kết riêng; thư nhắc 1 ngày/1 giờ; huỷ webinar; thời gian đã dự | Vào không cần tên/mật mã; đúng 2 thư nhắc; thư huỷ; 600 s đã dự | `WebinarTests.A_registrant_joins…` | ✅ |
| P12-04 | Town hall: người dự không mic/camera dù đổi tuỳ chọn; chờ tới Bắt đầu; không thấy nhau; Hỏi & Đáp kiểm duyệt; khách vào sau khi bắt đầu | Như mô tả (D61) | `TownHallTests` | ✅ |
| P12-05 | Gốc đã dùng 80 %: khán giả sang nút biên, vé mang `up`/`upt` quyền Relay; người tổ chức ở gốc; người của cuộc gọi cộng qua các nút | Như mô tả (D62) | `TownHallTests.Once_the_origin_is_busy…` | ✅ |
| P12-06 | Hai nút trong tiến trình: người trình bày ở gốc, người xem ở biên; relay cần quyền Relay và phòng có ở gốc | Roster, slot video/âm, cảm xúc ngược lên, rời phòng; 401/404 | `CascadeTests` | ✅ |
| P12-07 | Ghép tầng với Chromium thật, 4–40 người xem, simulcast, LAYER=0 | Mọi người xem giải mã ≥ 200 khung/10 s, 0 lần đứng hình; gốc giữ lớp lớn khi xin lớp nhỏ | `tests/phase0/cascade-browsers.mjs` (2026-12-06: 40/40) | ✅ |
| P12-08 | Tải chat (BC_LOAD=1): 200 người × 50 tin, 64 song song | 0 lỗi, mọi người nhận đủ; ghi tin/s, độ trễ | `ChatLoadTests` (339 tin/s, p99 264 ms, D68) | 📏 đo |
| P12-09 | Tải gateway (BC_LOAD=1): 10 000 kết nối, 5 đợt sự kiện | Mọi sự kiện tới; ghi kết nối/s, bộ nhớ, độ trễ | `GatewayLoadTests` (50 000/50 000, p99 378 ms, D68) | 📏 đo |
| P11-01 | Chính sách sự kiện: tắt town hall, webinar chỉ tổ chức, tắt ghi hình webinar | 403 đúng mã; webinar công khai cũ ẩn với người ngoài | `EventsPolicyTests` | ✅ |
| P11-02 | Truy cập của khách: tắt chat/sửa tin/gọi; tắt hẳn truy cập | 403 đúng mã; thành viên không bị ảnh hưởng; khách mới bị 403 `guest_access_disabled` | `GuestAccessTests.Guests_follow…` | ✅ |
| P11-03 | Khách không tạo nhóm/cuộc họp/tab, không tìm nhóm công khai; quyền khách trong nhóm | 403 `guest_not_allowed`; bật quyền thì khách tạo/xoá kênh, không tạo kênh riêng tư | `GuestAccessTests` | ✅ |
| P13-01 | Liên kết `bluechat:`, tệp kê cập nhật ký ECDSA, gói bị sửa, khoá khác, cầu nối web | Chỉ mở trang trên máy chủ cấu hình; chỉ cài bản ký đúng, mới hơn, khớp SHA-256 | `BlueChat.Desktop.Tests`, Vitest `bridge.test.ts` | ✅ |
| P13-02 | Chạy ứng dụng Windows thật (WebView2) | Trang web hiện; bản thứ hai trao liên kết cho bản đang chạy; scheme đăng ký | Thử tay 2026-12-06 (sửa `[STAThread]`) | ✅ |
| P14-01 | Dữ liệu mẫu qua API, chạy hai lần | 2 tổ chức × 20 người, 3 nhóm, chat, thăm dò, tệp, cuộc họp; lần hai không thêm | `SampleDataTests` | ✅ |
| P14-02 | API: tài liệu khớp mã | 287 endpoint trong docs/05 | `ApiDocTests` | ✅ |
| P14-03 | Sao lưu → phá dữ liệu (tin, nhóm, đối tượng S3) → phục hồi trên stack đầy đủ có dữ liệu mẫu | Mọi số đếm và đối tượng như trước khi sao lưu | docs/03 mục Nghiệm thu (6 s sao lưu, 29 s phục hồi, khớp hết) | ✅ |
