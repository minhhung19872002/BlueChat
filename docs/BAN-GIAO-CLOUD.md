# Bàn giao từ phiên cloud và kết quả nhận trên máy của Hung (2026-12-27)

Không có mật khẩu, khoá hay token trong tệp này. Bản bàn giao gốc của phiên cloud nằm trong lịch sử git của tệp.

## Trạng thái khi dừng, 28/12/2026 khoảng 11:00
Phiên tổng hợp chuyển lời Hung: cập nhật trạng thái, đẩy lên main rồi dừng. Phiên Chat làm thêm một đoạn ngắn theo mục tiêu đặt trong cửa sổ của nó, tạm dừng khi lời này được nhắc lại, rồi làm nốt T-1036 vì mục tiêu trong cửa sổ còn bật.

- **Đã xong, ở `main`:** tới T-1035 và BUG-378. Web 1768/1768. Máy chủ: trọn bộ chạy lần cuối ở mã qua T-1030; sau T-1033 chạy lại 107 phép thử liên quan, đạt.
  App 25/25. E2E với BlueID dev, cả hai khổ: T-1030, T-1031, T-1033, T-1035 đạt; 20 bước còn lại của nhóm channels đạt.
- **Bước E2E của T-1035:** đã sửa và đạt ở cả hai khổ (chạy cùng T-084). Lỗi nằm ở bước thử: kênh mở lại tab dùng lần cuối (T-910) nên đang ở tab Ghi chú. Nhánh `wip/e2e-t1035` không còn cần.
- **T-1036 và BUG-379 (thẻ cuộc gọi đến của app Windows: "Nhắn lại"; chữ của app theo ngôn ngữ vừa chọn):** xong, ở `main`. Thẻ được thử riêng ngoài màn hình, trang được thử với máy chủ thật
  bằng tín hiệu giả từ app; 31/12 đã thử trọn trong app thật (từ chối bằng lời có sẵn và lời tự viết). Nhánh `wip/t1036-ring-card` không còn cần.
- **31/12, T-1037 (kiểu phụ đề):** xong, ở `main`; chỉ đổi web. Phép thử liên quan đạt, xem bằng mắt ở cả hai khổ với cuộc họp mẫu.
- **31/12, T-1038 (phụ đề CART cho khách và người của tổ chức khác):** xong, ở `main`; không có migration, cần triển khai cả nút media. Máy chủ 67, nút media 36, web đạt;
  thử thật với một người tổ chức và một khách vào bằng liên kết, cả hai thấy phụ đề. Chưa thử với hai tổ chức thật.
- **31/12, T-1039 (Quản trị › "Cuộc họp và cuộc gọi"):** xong, ở `main`; không có migration. Phép thử máy chủ và web đạt, thử với cuộc gọi thật giữa hai người ở hai khổ (31/12).
- **31/12, T-1040 (lịch người khác khi xem tháng):** xong, ở `main`; chỉ đổi web.
- **31/12, T-1049 (check-in phòng họp, tự nhả phòng):** xong; bảng mới `meeting.room_check_ins`, cột `meeting.rooms.release_after_minutes`; cần triển khai Api và web. Mặc định tắt ở mọi phòng.
- **31/12, T-1048 (Markdown ở kênh, @nhắc tên, BUG-380):** xong; chỉ cần triển khai web.
- **31/12, T-1047 (đặt chỗ ngồi từ Lịch):** xong; hai bảng mới `meeting.desks`, `meeting.desk_reservations`; cần triển khai Api và web. "Scheduling poll" (bình chọn giờ họp) không làm: tài liệu Microsoft chỉ nêu Outlook, không nêu Teams (đọc 31/12).
- **31/12, T-1046 (chọn mở kênh ở chỗ đọc dở hay ở bài mới nhất):** xong; chỉ sửa web, không đổi cơ sở dữ liệu.
- **31/12, T-1045 (lời xin đồng ý trước khi họp theo ngôn ngữ, có nhật ký):** xong; không đổi cơ sở dữ liệu; cần triển khai Api và web.
- **31/12, T-1044 (công bố bản ghi họp toàn thể):** xong; có một migration chỉ thêm cột; cần triển khai Api và web.
- **31/12, T-1043 (lọc ở Khám phá, đăng ký của mình):** xong; cần triển khai Api và web; không đổi cơ sở dữ liệu.
- **31/12, T-1042 (họp toàn thể ở Khám phá):** xong, ở `main`; cần triển khai Api và web; không đổi cơ sở dữ liệu.
- **31/12, T-1041 (ghi chú tự lưu, viết cùng lúc):** xong, ở `main`; chỉ đổi web; còn chạy nghiệm thu T-084, T-173, T-1023 với BlueID dev.
- **Cổng dev trên máy này:** sau khi khởi động lại, Windows có thể giữ riêng cổng 58432, 58900 và 58443 nên Postgres, Garage và Caddy dev không mở cổng ra máy (container vẫn báo healthy).
  Container `bluechat-dev-hostfwd` chuyển tiếp Postgres sang 54632 và Garage sang 54690; script thử trong `D:\tmp-bluechat` tự dùng khi nó đang chạy, `scripts/dev-blueid.sh` thì chưa.
- **Chưa kiểm:** tự mở cửa sổ nằm trên cùng khi rời tab (T-1032); T-1018 với hai tổ chức thật; T-1020 với sự kiện dài, đông người.
- **Chờ Hung:** triển khai lên chat.bluestar.com.vn (máy chủ thật đang chạy `022cf823`; sao lưu CSDL trước, các migration chỉ thêm bảng và cột), rồi phát hành app 1.11.0
  (bản đã phát hành gần nhất là 1.10.0); sao lưu hằng đêm và bật ghi hình trên máy chủ; lịch Outlook, Google; khảo sát P-CHAT-25; xoá CSDL thử `bluechat_migtest`; nhánh `wip/cloud-handoff`.

## Đang ở đâu
- `main` đã gồm trọn `wip/cloud-server`. **Chưa triển khai**: máy chủ thật vẫn chạy bản cũ (`022cf823`). Triển khai là quyết định của Hung.
- `wip/cloud-handoff` (cũ): việc trong đó đã vào `main` bằng commit khác. Không tự xoá: hỏi Hung.

## Migration
Mới nhất: `ChannelAutoAdd` (T-1033): thêm hai cột có giá trị mặc định vào `team.channels`; đã chạy trên CSDL thử, CSDL xem thử và CSDL dev (581 kênh còn nguyên).

Phiên máy 2026-12-28 thêm `ChatNotes` (T-1023: một bảng mới `chat.chat_notes`) và `QaPrivateRepliesAndArchive` (T-1021): chỉ thêm ba cột cho câu hỏi và câu trả lời; đã chạy trên CSDL dev (43 câu hỏi cũ còn nguyên). E2E: meeting-c 8/8 (có T-1021, T-1022) và webinar 3/3, ở cả hai khổ. Trên mã `8fbf451e` (thêm T-1023, T-1024): chat-a, chat-b, activity, meeting-a, meeting-b đạt hết, ở cả hai khổ; media node 51/51.

Sáu migration của phiên cloud, chỉ thêm bảng hoặc cột: `InvitationReplies`, `FollowNewPosts`, `TeamLabelForwarding`, `ScheduledPosts`,
`MeetingLinkSecrets`, `RepliesLimited`. Sau đó có thêm `MeetingLocation` (T-1006) và `MeetingProposalsAndOccurrencePlaces` (T-1006, T-1007): chỉ thêm cột cho phép trống. Đã chạy trên CSDL dev có dữ liệu:
sáu migration đầu không làm đổi số dòng của 155 bảng có sẵn; `MeetingLocation` chạy sau, 264 cuộc họp còn nguyên. Năm migration cuối (tới `CollaborationGroupTeams`, P-CHAT-24) cũng chỉ thêm cột và một chỉ mục: thử trên bản sao
rồi mới áp lên CSDL dev, 3662 tin nhắn, 314 nhóm và 266 cuộc họp còn nguyên. `OccurrenceRemovals` (T-1013) thêm một cột, đã chạy trên CSDL dev. `GroupGuestAccess` (D157) và `SingleOccurrences` (T-1014) mỗi cái thêm một cột, `KeptOutMembers` (D157) thêm một cột và thay chỉ mục `ix_team_members_tenant_id` (chỉ mục tenant + người vẫn còn), đã chạy trên CSDL dev 27/12 (4104 tin nhắn, 361 nhóm, 792 dòng thành viên, 276 người được mời còn nguyên).
- E2E với BlueID dev thật (1.87, 27/12): đạt mọi nhóm đã chạy — teams, channels, chat-a/b/c, activity, search, files, shell, admin, compliance, apps, calls, channel-meet, meeting-link, meeting-a/b/c/d, webinar, townhall, calendar (T-1013), group-teams (P-CHAT-24). Vài mục trượt khi hai lượt chạy chồng nhau, chạy lại riêng thì đạt. Bốn nhóm còn lại: xem mục kế. Lỗi thật tìm được: BUG-363, BUG-364.
- P-CHAT-27 (khách theo `guestAccess`) với BlueID dev 1.89 và một khách thật, 27/12: Admin thử bật, tắt, bật lại, đạt. Kênh riêng tư khi khách trở lại mới có phép thử tự động (`GroupTeamsTests.cs`).

## Kết quả kiểm trên máy của Hung, với gói BlueID.AspNetCore 1.26.0 thật
- **28/12 trưa, T-1033 tới T-1035, BUG-378** (`d76ce523` và sau đó): các lớp thử máy chủ về nhóm, kênh, nhãn, thông báo ứng dụng, dữ liệu mẫu đạt (107), app 25/25. Thử thật
  trong trình duyệt với ba người: gán nhãn và vào nhóm thì tự vào kênh riêng tư; bài có tệp đang tải tự đăng khi tải xong. Trong app Windows:
  thu nhỏ cửa sổ đang gọi thì cửa sổ nhỏ hiện trên cùng (T-1034). Thoát app khi cửa sổ nhỏ đang mở: đã thử 2026-12-31.
- **28/12 trưa, T-1031, T-1032 và trọn bộ thử máy chủ** (mã qua T-1030): 927 đạt, một phép thử đỏ vì thứ tự trong chính nó, đã sửa và chạy lại đạt. Xem trong trình duyệt:
  cài đặt cuộc gọi ở trang Cuộc gọi, cửa sổ nằm trên cùng mở bằng nút. Dựng thử bản phát hành app (win-x64, tự chứa) được, 144 MB; chưa phát hành gì.
- **28/12 sáng, T-1026 tới T-1030, BUG-375, BUG-376**: trọn bộ thử web 1761/1761 (mã `51631e68`), các lớp thử máy chủ liên quan đạt. Thử thật: mic trên
  thanh tác vụ Windows ở cửa sổ chính và cửa sổ tách riêng; họp ngay từ phần trả lời với hai người; mời riêng cả kênh.
- **28/12 sáng, app Windows chạy thật** (bản dựng thử, phiên có dữ liệu mẫu): T-1023, T-1024, T-1025 chạy đúng trong app; tìm ra và sửa BUG-375 (mất chữ ghi chú khi
  đóng app hay cửa sổ tách). Phần sửa có đổi mã app, nên cần phát hành app 1.11.0 cùng lúc triển khai máy chủ.
- **28/12 sáng, mã `8d60c8f2`** (thêm T-1021 tới T-1025): đủ mọi lớp test tích hợp máy chủ, 933 đạt; web 1755/1755; media node 51/51. Một phép thử đỏ ở lượt đầu
  (`CrossAccessTests` chưa biết địa chỉ ghi chú của chat) đã bổ sung và chạy lại đạt. E2E với BlueID dev: T-161, T-162, T-1024, T-1025 đạt ở cả hai khổ.
- **28/12, mã `a26e8073`** (thêm T-1018, T-1019, T-1020): đủ mọi lớp test tích hợp máy chủ, 923 đạt, 0 đỏ; web 1742/1742. Media node 50/50 và bộ ghi 20/20
  chạy trên `b23998e0`. E2E với BlueID dev và bộ ghi thật: townhall 3/3 (có T-1020, tua lại khi đang phát), ở cả hai khổ. Migration `Rewinds` (một bảng mới) đã
  chạy trên CSDL dev; phần giữ lại và dòng của nó được xoá khi sự kiện kết thúc.
- **27/12 tối, mã `f74d322c`** (gồm T-864, T-834, T-980, T-1015): đủ mọi lớp test tích hợp máy chủ, 919 đạt, 0 đỏ; web 1730/1730. Sau đó chỉ sửa
  BUG-369 (web) và kịch bản nghiệm thu. E2E với BlueID dev trên mã đã sửa: chat-b 16/16, townhall 2/2, activity 16/16, search 6/6, shell 3/3, channels 19/19, ở cả hai khổ. Người của tổ chức khác chat trong
  cuộc họp (T-1015) mới có phép thử tự động, chưa thử bằng hai tổ chức thật. Sau đó thêm T-1016, T-1017 (nhân bản họp toàn thể
  và webinar): chỉ chạy lại các lớp sự kiện và cuộc họp, đều đạt; không có migration.
- **E2E với BlueID dev, 27/12 17:52, mã `c9179c69`:** bots 1/1, webhooks 2/2, org-apps 4/4, group-teams 2/2, calendar 10/10, channels 19/19, teams 15/15,
  meeting-a 10/10, đều ở khổ máy tính và điện thoại (trừ org-apps, không có giao diện). Còn chưa chạy: org-tiles (cần BlueAdmin). App Windows: thử thật
  cửa sổ nội dung chia sẻ và chống chụp màn hình với cuộc họp mẫu.
- **27/12, 17:17, mã `b6071760`:** web 1721/1721, kiểu TypeScript sạch. Máy chủ: đủ mọi lớp test tích hợp, 917 đạt, 0 đỏ. 786 phép thử trong số đó
  chạy trên `b520419c`; sau hai thay đổi máy chủ tiếp theo (BUG-365 và thư báo nhóm sắp hết hạn, T-741) chỉ chạy lại các lớp liên quan, đều đạt.
  Các bộ media, gateway và app máy tính chưa chạy lại trên mã này. Các dòng dưới là những lượt trước đó.
- Trọn bộ test tích hợp trên mã hiện tại (27/12, gồm T-1004, T-1006, T-1007 và BUG-353…357): 894 đạt, 1 bỏ qua, 0 đỏ.
- Sau đó (T-979, T-954, T-960, T-1004 cho chat, P-CHAT-24, BUG-359, BUG-360) mới chạy lại các nhóm test máy chủ liên quan (đạt) và trọn bộ web
  1713/1713; trọn bộ máy chủ và nghiệm thu qua BlueID dev trên mã này chưa chạy lại.
- Web trước đó: 1688/1688. Các bộ test khác (media, gateway, app máy tính…) đạt, chạy trước T-1006.
- Trình duyệt thật (`web/e2e`): Chromium khổ máy tính và điện thoại đạt; Firefox chưa chạy được.
- Nghiệm thu qua BlueID dev (`tests/phase0/accept`, khổ máy tính và điện thoại): mọi nhóm đạt, trong đó có `meeting-link` mới. Các hàng từng đỏ
  đều do kịch bản cũ hơn giao diện, đã sửa. Chuỗi nhật ký kiểm toán trên dev kiểm nguyên vẹn (T-243).
- Lỗi tìm ra trong lúc kiểm và đã sửa: BUG-350…357 (xem `docs/08-so-loi.md`).

## Trước khi triển khai
1. Sao lưu CSDL thật (máy chủ chưa có sao lưu tự động hằng đêm).
2. Triển khai xong thì bấm "Kiểm tra có bị sửa không" ở Quản trị › Nhật ký kiểm toán. Nếu từng có tổ chức bị xoá trước BUG-350, chuỗi báo hỏng từ
   chỗ đó và không tự lành.
3. App máy tính: `src/BlueChat.Desktop.*` đã đổi (T-1000, T-984, T-1026, BUG-367, BUG-368, BUG-375), cần phát hành 1.11.0; khoá ký chỉ có trên máy Windows.

## Chưa kiểm được
Outlook, Gmail và máy chủ thư thật; camera, micro thật; 49 camera cùng lúc; mạng xấu; Firefox, Safari (Firefox của Playwright không khởi động được trên
máy này); cài và chia sẻ trên điện thoại thật; trình đọc màn hình.

## Còn dở
- Thăm dò và lời khen chưa hẹn giờ, đánh dấu quan trọng hay giới hạn trả lời được; bài nhiều kênh chưa hẹn giờ được và chưa kèm tệp.
- Từ cần người Việt xem: "họp toàn thể", "phòng chuẩn bị", "chỗ chờ", "thông báo bật lên", "Tin chưa xem", "giao diện cuộc họp".

- P-CHAT-25 (khảo sát NPS): câu hỏi hiện cho mọi người dùng, chờ Hung quyết. P-CHAT-26 (mở sớm theo kênh phát hành): chưa làm, chưa có tính năng nào đang thử.

## Còn khác Teams, đã có thiết kế nhưng chưa làm
- Hiện lịch Outlook hoặc Google trong BlueChat: chờ Hung quyết.

## Mã còn trống
T-1050, BUG-381, D160. Các số nhỏ hơn không thấy trong sổ là bỏ trống.

## Còn hiệu lực từ trước
- `BlueID.AspNetCore` đang dùng 1.26.0, đã có bản mới hơn, chưa nâng.
- Trên máy chủ: chưa có sao lưu tự động hằng đêm, đã hỏi Hung, chưa có trả lời; ghi hình đang tắt.
- Tải gói BlueID cần token GitHub Packages (quyền `read:packages`) trong biến môi trường `GITHUB_PACKAGES_TOKEN`.
