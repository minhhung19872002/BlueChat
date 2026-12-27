# 02 — Hướng dẫn quản trị BlueChat

Dành cho người cài đặt và vận hành máy chủ, và quản trị viên tổ chức (tenant). Cài đặt mạng và tường lửa ở
`docs/04-cai-dat-mang-va-tuong-lua.md`, sao lưu ở `docs/03-sao-luu-phuc-hoi.md`, API ở `docs/05-api.md`.

## 1. Thành phần

| Dịch vụ (compose) | Vai trò |
|---|---|
| `caddy` | Cổng HTTPS duy nhất: chứng chỉ (Let's Encrypt hoặc CA nội bộ), chuyển `/api`, `/auth`, `/hubs`, `/media`, còn lại tới `web` |
| `web` | Ứng dụng web (tệp tĩnh), `/config.json`, bản phát hành ứng dụng desktop ở `/desktop/` |
| `api` | REST, đăng nhập web qua BlueID (BFF), các worker nền (thông báo đẩy, thư, lưu giữ, nhắc webinar, quét cuộc gọi…) |
| `gateway` | SignalR: đẩy sự kiện thời gian thực, trạng thái online |
| `media` | Nút SFU: báo hiệu WebSocket, ICE/DTLS/SRTP, cổng UDP/TCP `BC_MEDIA_PORT` mở ra Internet |
| `recorder` | Ghi hình cuộc họp (WebM/MKA) lên S3 |
| `turn` | STUN/TURN (UDP 3478, TCP/TLS 443 trên IP riêng) cho mạng chặn UDP |
| `postgres`, `valkey`, `garage` | CSDL, sự kiện/sổ đăng ký nút, kho S3 (tệp, bản ghi, xuất dữ liệu, sao lưu) |

BlueID (đăng nhập, người dùng, nhóm, tổ chức) là **dịch vụ riêng**; BlueChat không quản lý mật khẩu.

## 2. Cài đặt lần đầu

1. Cài Docker Engine + Compose v2. Mở cổng theo `docs/04`.
2. `cp deploy/.env.example deploy/.env`, điền mọi giá trị (bí mật sinh bằng `openssl rand -hex 32`), giữ một bản offline.
3. Đăng ký BlueChat ở BlueID (chủ BlueID làm, hợp đồng BlueID 1.18, docs/00 R3): tài nguyên
   `https://api.chat.<tên miền>` với phạm vi `chat.read`, `chat.write` và vai trò `Chat.Admin`, `Chat.ComplianceReader`; ứng
   dụng bí mật `bluechat` (private_key_jwt) có JWKS của khoá trong `BC_BLUEID_KEY_FILE`; đường đăng nhập
   `https://chat.<tên miền>/signin-oidc`, đăng xuất `/signout-callback-oidc`, sự kiện `/blueid/events`, đăng xuất kênh sau
   `/blueid/backchannel-logout`.
4. `docker compose -f deploy/docker-compose.yml --env-file deploy/.env up -d`, rồi `sh scripts/s3-init.sh deploy/docker-compose.yml deploy/.env`
   (tạo bucket). `docker compose … ps -a`: mọi dịch vụ `healthy`. API thoát với "BC_BLUEID_AUTHORITY is not set" nghĩa là chưa
   điền BlueID.
5. Người đăng nhập đầu tiên của tổ chức có email trong `BC_BOOTSTRAP_ADMINS` trở thành quản trị viên tổ chức. Về sau quyền
   quản trị lấy từ vai trò `Chat.Admin` gán trong BlueID.

Nâng cấp: đổi `BC_VERSION`, `docker compose … pull && up -d`. Migration CSDL chạy khi API khởi động. Sao lưu trước khi nâng
cấp (`docs/03`).

## 3. Nhiều nút, cuộc họp lớn

- **Gateway** và **media** chạy được nhiều bản: thêm dịch vụ cùng ảnh với `BC_MEDIA_NODE_ID` khác nhau. Nút media tự ghi
  danh vào Valkey mỗi 5 s; API đặt cuộc gọi mới vào nút còn nhiều chỗ nhất (`BC_MEDIA_CAPACITY`, mặc định 300 người).
- **Họp toàn thể**: khi nút chứa cuộc gọi đã dùng 80 % sức chứa, người dự sang nút khác và nút đó nhận luồng từ nút gốc qua
  WebSocket nội bộ (`BC_MEDIA_INTERNAL_URL`, docs/00 D62). Mỗi nút cần IP công khai và cổng media riêng.
- **Bộ ghi**: nhiều bản `recorder` với `BC_RECORDER_ID` khác nhau; mỗi bản ghi tối đa `BC_RECORDER_CAPACITY` cuộc họp.
  Không chạy bộ ghi nào thì đặt `BC_RECORDING_DEPLOYED=false`, để BlueAdmin không báo ghi hình gián đoạn.
  Tệp đang ghi nằm ở volume `recorderwork`: chừa đĩa 1,5 GB cho mỗi cuộc họp ghi cùng lúc. Tắt bộ ghi có thể mất vài phút vì nó tải tệp lên trước.

## 4. Trang Quản trị (trong ứng dụng)

Mở **Quản trị** trên thanh ứng dụng (chỉ người có quyền thấy). Mỗi mục hiện theo quyền:

| Mục | Ai | Làm gì |
|---|---|---|
| Nhóm | quản trị viên | Xem mọi nhóm, chủ nhóm, lưu trữ/khôi phục/xoá, đổi chủ; kênh của nhóm (kể cả kênh riêng tư): đổi tên, xoá, khôi phục |
| Mẫu nhóm | quản trị viên (quyền `chat.admin.teams.templates.edit`) | Mẫu của tổ chức: tên, mô tả, riêng tư/công khai, tối đa 15 kênh (mỗi dòng "tên" hoặc "tên: mô tả"); tạo mới, nhân bản một mẫu (kể cả mẫu có sẵn), sửa, xoá, tạo từ một nhóm có sẵn. Mẫu có sẵn của BlueChat chỉ xem. Ẩn mẫu với một số người: chính sách Nhóm → "Mẫu nhóm ẩn với những người này". Cài sẵn bot cho một số người: chính sách Thiết lập ứng dụng → "Bot cài sẵn" |
| Ứng dụng (bot) | quản trị viên | Bot của tổ chức; trong nhóm, chủ nhóm quyết thành viên có được thêm/gỡ ứng dụng không; người dùng tắt thông báo của từng ứng dụng trong Cài đặt |
| Chính sách | quản trị viên | Nhắn tin, Cuộc họp, Cuộc gọi, Webinar và họp toàn thể, Truy cập của khách, Nhóm, Ứng dụng (chặn từng ứng dụng sẵn có hoặc của tổ chức): tạo chính sách, đặt mặc định, gán cho người; xem chính sách hiệu lực của một người |
| Ứng dụng | quản trị viên | Ứng dụng tab của tổ chức: tên, mã ứng dụng BlueID, trang https của tab, tên miền hợp lệ; tắt thì tab của nó ẩn ở mọi kênh và chat, xoá thì tab đi theo |
| Sử dụng | quản trị viên | Người hoạt động, tin nhắn, cuộc gọi/họp theo ngày; xuất CSV |
| Chất lượng cuộc gọi | quản trị viên | Mất gói, độ trễ, rung pha theo cuộc gọi và người; đánh dấu cuộc gọi kém |
| Tuân thủ | tuân thủ (quản trị viên chỉ xem) | Chính sách lưu giữ (giữ/xoá sau N ngày; toàn tổ chức hoặc theo người — chat của họ — và theo nhóm — kênh của nhóm), giữ pháp lý theo người/nhóm |
| Rào chắn thông tin, DLP | tuân thủ (quản trị viên chỉ xem) | Phân đoạn người, rào chắn giữa hai phân đoạn (chặn cả vào chung phòng gọi/họp); chặn số thẻ, CCCD, từ khoá trong chat/kênh, kể cả lựa chọn thăm dò, tin chuyển tiếp, thẻ webhook; chính sách có thể cho phép vẫn gửi nếu nêu lý do (ghi kiểm toán `dlp.override`) |
| eDiscovery | tuân thủ | Tìm tin theo người, nơi, thời gian, từ; xuất kèm tệp đính kèm (tối đa 200 MB mỗi lần) và bảng băm SHA-256 |
| Nhật ký kiểm toán | quản trị viên | Mọi thay đổi quản trị, đăng nhập, xuất dữ liệu; kiểm tra có bị sửa không (chuỗi băm); xuất CSV |

Chính sách áp dụng theo thứ tự: gán riêng cho người → mặc định của tổ chức → giá trị nền. Chính sách cuộc họp và sự kiện
lấy theo **người tổ chức**; truy cập của khách chỉ áp cho tài khoản khách (`acct = guest` của BlueID).

## 5. Khách

- **Khách có tài khoản** (khách B2B): do quản trị BlueID mời vào tổ chức (BlueChat chưa tự mời được, docs/00 R1). Chủ nhóm
  thêm họ vào nhóm như thành viên; họ luôn mang vai trò Khách. Giới hạn của khách: không tạo nhóm, không tìm nhóm công khai,
  không tạo cuộc họp, không thêm ứng dụng/tab; các quyền gọi, video, chia sẻ màn hình, chat, sửa/xoá tin theo mục "Truy cập
  của khách" (docs/00 D64, D65).
- **Người không có tài khoản** vào cuộc họp bằng liên kết trong thư mời, hoặc mã + mật mã (hoặc liên kết riêng của webinar), qua phòng chờ, được
  ghi "Chưa xác minh". Tắt bằng chính sách cuộc họp "Người không có tài khoản được vào cuộc họp".

## 6. Ứng dụng desktop (Windows)

- Phát hành: trên máy có khoá phát hành (docs/00 D69), `scripts/desktop-release.sh <phiên bản> https://chat.<tên miền>/desktop/`
  ghi gói và tệp kê đã ký vào `deploy/desktop` (hoặc `BC_DESKTOP_DIR`), container web phục vụ ở `/desktop/`.
- Người dùng tải `BlueChat-<phiên bản>-windows-x64.zip`, giải nén, chạy `BlueChat.exe`, nhập địa chỉ
  `https://chat.<tên miền>`. Ứng dụng tự cập nhật từ `/desktop/windows-x64.json`, chỉ cài bản ký đúng khoá.
- Cần Microsoft WebView2 Runtime (có sẵn trên Windows 10/11 cập nhật).

## 7. Theo dõi

- Sức khoẻ: `GET /health/live`, `/health/ready` (API: CSDL, Valkey); nút media `GET /health/ready` (số phòng, người).
- Log JSON ở `BC_LOG_DIR` của từng dịch vụ (mặc định `/var/log/bluechat` trong ảnh) và `docker compose logs <dịch vụ>`.
- Số đo tải tham khảo (docs/00 D68): chat ~340 tin/s trên một máy phát triển khi mọi thứ chung máy; gateway 10 000 kết nối,
  mọi sự kiện tới đủ.

## 8. Địa chỉ người dùng và proxy

Các giới hạn chống lạm dụng theo địa chỉ máy khách (đăng ký webinar, đoán mã/mật mã cuộc họp, giới hạn nhịp chung) cần API
thấy **địa chỉ thật** của người dùng. Caddy tin `X-Forwarded-For` từ các dải riêng (`trusted_proxies static private_ranges`) và
API tin `BC_TRUSTED_PROXIES`. Nếu trước Caddy còn bộ cân bằng tải, NAT hay proxy của Docker làm mọi kết nối hiện ra từ một
địa chỉ `172.x`, mọi người sẽ dùng chung một hạn mức: đặt cả hai về đúng dải của proxy thật (không để cả dải riêng tư) và để
proxy đó chuyển `X-Forwarded-For`.

## 9. Sự cố thường gặp

| Hiện tượng | Kiểm tra |
|---|---|
| Web báo "BlueID chưa được thiết lập" | `BC_BLUEID_AUTHORITY` trống hoặc API không khởi động (`docker compose logs api`) |
| Đăng nhập xong quay lại trang đăng nhập | Đồng hồ máy chủ lệch; `BC_WEB_HOST` khác tên miền người dùng mở; cookie bị chặn bởi proxy không phải HTTPS |
| Gọi không có tiếng/hình | `BC_MEDIA_PUBLIC_IP` sai, cổng `BC_MEDIA_PORT` UDP/TCP chưa mở; mạng chặn UDP thì cần `turn` (docs/04) |
| Không ghi hình | Có `recorder` sống (`docker compose ps`), chính sách cuộc họp cho ghi hình, bucket `bc-recordings` đã tạo |
| Khách báo "Tổ chức này đã tắt quyền truy cập của khách" | Chính sách "Truy cập của khách" mặc định đang tắt |

## 10. Nhận câu trả lời lời mời họp từ Outlook, Gmail

Không bắt buộc. Chưa khai thì người được mời vẫn trả lời bằng các liên kết trong thư; nút Chấp nhận / Có thể / Từ chối của ứng dụng lịch gửi thư tới người
tổ chức và BlueChat không biết. Muốn BlueChat nhận câu trả lời từ các nút đó (docs/00 D141):

1. Chọn một tên miền con **chỉ dùng cho việc này**, ví dụ `replies.chat.<tên miền>`, và trỏ bản ghi MX của nó về máy chủ thư của bạn.
2. Trong `deploy/.env`: `BC_MEETING_REPLY_DOMAIN=replies.chat.<tên miền>` và `BC_INBOUND_MAIL_SECRET` (sinh bằng `openssl rand -hex 32`; dùng chung với email vào
   kênh nếu đã có). Phải có cả hai. Khởi động lại `api`.
3. Cho máy chủ thư chuyển **mọi địa chỉ** của miền đó thành một lời gọi HTTPS, thân là thư nguyên gốc, `to` là người nhận trong phong bì (không lấy từ tiêu đề
   `To`):

   ```
   curl --silent --output /dev/null --write-out '%{http_code}' --data-binary @- \
     -H "Authorization: Bearer $BC_INBOUND_MAIL_SECRET" -H "Content-Type: message/rfc822" \
     "https://chat.<tên miền>/api/v1/inbound/meeting-reply?to=<người nhận, mã hoá URL>"
   ```

   Với Postfix là một dịch vụ `pipe` trong `master.cf` và một dòng `transport_maps` cho miền. Mã `200`: đã nhận. Mã `4xx`: trả thư lại cho người gửi (thoát với
   mã 67); riêng `429`, mã `5xx` hoặc không kết nối được: giữ lại gửi sau (thoát với mã 75).
4. Giới hạn thư của miền này ở 1 MB. Giữ lọc thư rác như các miền khác. Không ghi địa chỉ người nhận đầy đủ vào nhật ký nhiều người đọc được: ai có địa chỉ đó
   thì trả lời được thay người được mời.
5. Thử: mời một địa chỉ ngoài, bấm Chấp nhận trong ứng dụng lịch, rồi xem người được mời trong chi tiết cuộc họp ở Lịch.

Người đã được mời trước khi khai miền vẫn dùng cách cũ. Đừng đổi hoặc bỏ miền khi còn cuộc họp sắp tới: ứng dụng lịch của người được mời có thể không nhận bản
cập nhật. Phần này mới thử bằng thư tự viết, **chưa thử với Outlook, Gmail và máy chủ thư thật**.
