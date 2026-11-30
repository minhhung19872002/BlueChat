# 04 — Cài đặt mạng và tường lửa

Tài liệu này mô tả stack hiện có ở Phase 1. Chỉ Caddy nhận lưu lượng người dùng. PostgreSQL, Valkey và Garage được
publish vào loopback theo mặc định để vận hành cục bộ, không phải cổng Internet.

## Cổng hiện có

| Thành phần | Cổng container | Publish mặc định | Mở Internet | Mục đích |
|---|---:|---|---|---|
| Caddy HTTP | 80/TCP | `BC_HTTP_PORT` (80) | Có, chỉ chuyển hướng HTTPS | Chuyển hướng web |
| Caddy HTTPS | `BC_HTTPS_PORT`/TCP | `BC_HTTPS_PORT` (443) | Có | SPA, `/api/*`, `/hubs/*` |
| PostgreSQL | 5432/TCP | `127.0.0.1:58432` | Không | Quản trị cục bộ/backup |
| Valkey | 6379/TCP | `127.0.0.1:58379` | Không | Cache, Gateway relay |
| Garage S3 API | 3900/TCP | `127.0.0.1:58900` | Không | Khởi tạo bucket, backup |

Đặt `BC_HTTP_BIND` và `BC_HTTPS_BIND` để giới hạn địa chỉ bind của Caddy khi cần. Không thay các mapping dữ liệu sang
`0.0.0.0` trừ khi có firewall mạng riêng và nhu cầu quản trị đã được xem xét. API và Gateway không publish cổng host;
Caddy chuyển tiếp nội bộ đến hai dịch vụ này.

## TLS và hostname

- Đặt `BC_WEB_HOST` là hostname chính và `BC_WEB_HOSTS` là danh sách hostname phân cách bằng dấu phẩy. Chúng phải có
  bản ghi DNS trỏ đến máy Caddy trước khi dùng ACME.
- `BC_TLS=internal` chỉ cho development/test. Production dùng email của tài khoản ACME trong `BC_TLS` và cổng 80/443
  phải tới được máy chủ để cấp/gia hạn chứng chỉ.
- Khi HTTPS không dùng 443, đặt `BC_HTTPS_PORT` và `BC_PUBLIC_PORT_SUFFIX` cùng cổng, ví dụ `8443` và `:8443`, để
  `BC_WEB_URL` và redirect HTTP khớp URL công khai.
- `BC_TRUSTED_PROXIES` chỉ gồm CIDR của reverse proxy thật. Không thêm mạng rộng chỉ để xử lý `X-Forwarded-*`.

## BlueID và trạng thái chưa cấu hình

API và Gateway yêu cầu `BC_BLUEID_AUTHORITY`; không có biến này, hai service dừng có chủ ý và web chỉ hiện hướng dẫn
cấu hình. Đây không phải lỗi health hay lý do để thêm tài khoản cục bộ. Cấu hình theo `docs/00-quyet-dinh-ky-thuat.md` D32:

- `BC_BLUEID_AUTHORITY` (issuer HTTPS), `BC_BLUEID_RESOURCE` (tài nguyên của BlueChat, ví dụ `https://api.chat.example.com`).
- API đăng nhập người dùng web bằng client của BlueChat: `BC_BLUEID_CLIENT_ID`, `BC_BLUEID_KEY_FILE` (khoá riêng PEM, gắn
  vào container như một secret), `BC_BLUEID_KEY_ID`. BlueID chỉ giữ JWKS công khai.
- Ở BlueID khai: redirect `https://<web>/signin-oidc`, sau đăng xuất `https://<web>/signout-callback-oidc`, back-channel
  `https://<web>/blueid/backchannel-logout`, sự kiện `https://<web>/blueid/events`. Caddy phải chuyển `/auth/*`,
  `/signin-oidc`, `/signout-callback-oidc`, `/blueid/*` tới API.
- Web, API và Gateway **cùng một origin** (cookie `__Host-` của phiên chỉ gửi tới đúng host đó).
- BlueID có chứng chỉ từ CA riêng (BlueID dev): `BC_BLUEID_CA_FILE` trỏ vào gốc CA, chỉ tin cho BlueID.
- BlueID hỏi tình trạng tenant ở `https://api.chat.<domain>/blueid/tenants/{tid}/status` (identifier của tài nguyên): thêm
  tên miền đó vào `BC_WEB_HOSTS` của Caddy.

`deploy/docker-compose.test.yml` thêm một issuer **chỉ cho kiểm thử/CI**. Không dùng overlay này, `BC_BLUEID_ALLOW_HTTP=true`
hay `TestBlueIdRunner` trong môi trường thật.

## Media và TURN (chưa triển khai trong Compose)

Các thư viện media/TURN đã có nhưng SFU, signalling và port publish chưa được đưa vào Compose vì cần BlueID và quyết định
hạ tầng Z2. Khi triển khai, cần IP công khai cố định cho media, UDP media riêng và TCP/UDP 3478 cho TURN. TURN-TLS 443
cần IP riêng hay máy khác vì 443 trên IP web thuộc Caddy; không chuyển lưu lượng RTP, SRTP hoặc TURN qua Caddy.
