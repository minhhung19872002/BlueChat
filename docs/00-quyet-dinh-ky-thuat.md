# 00 — Quyết định kỹ thuật (Technical decisions)

Tài liệu kỹ thuật nội bộ. Mỗi quyết định ghi: **bối cảnh → quyết định → bằng chứng → hệ quả**.
Mục nào cần chủ sản phẩm xác nhận được đánh dấu **[CẦN CHỦ SẢN PHẨM]**.

Ngày lập: 2026-11-25 (Phase 0). Đặc tả: `PROMPT_BlueChat_ClaudeCode.md`.

## Tình trạng Phase 0

| # | Việc | Tình trạng |
|---|---|---|
| Z1 | BlueID | **Đã đối chiếu** hợp đồng 1.15 với B1–B9 (2026-11-29): B1–B3, B5–B8 đủ; B4, B9 thiếu — yêu cầu R1–R6 gửi BlueID. Chưa tích hợp tới khi gói `BlueID.AspNetCore` phát hành |
| Z2 | Hạ tầng mạng | **Chưa quyết** (chủ sản phẩm, 2026-11-25) — mọi thử nghiệm media chạy trên máy dev |
| Z3 | DTLS qua OpenSSL | **Xong** — Chromium 159 và Firefox 159, trên Windows (OpenSSL 3.2.3) và Linux (OpenSSL 3.0.13) |
| Z4 | Khung kiểm thử media | **Xong** — Pion, aiortc, coturn, tshark, netem chạy; Pion và aiortc bắt tay được với nguyên mẫu (mục "Z4 — kết quả") |
| Z5 | Kho S3 | **Xong** — Garage v2.5.0 (giống BlueMail) |
| Z6 | Giới hạn của Teams | **Xong** — bảng trong `doi-chieu-teams.md` (trang đọc 2026-11-25) |
| Z7 | Ước lượng tải | **Xong (ước lượng, chưa đo)** — sẽ đo lại ở Phase 6 và 12 |
| Z8 | Khung bảng đối chiếu | **Xong** — `doi-chieu-teams.md`, mọi dòng `Chưa làm` / `Ngoài phạm vi` |
| Z9 | Đối chiếu Teams | **Thay quy trình** — đối chiếu tay trên Teams desktop qua điều khiển máy tính, chỉ trong chat "Just me" (mục Z9) |

---

## Z1. BlueID — đang tích hợp (hợp đồng 1.18, gói `BlueID.AspNetCore` 1.18.1; xem D32)

**Bối cảnh.** Đặc tả (mục 2.1) yêu cầu BlueChat không tự quản người dùng. Trên máy dev, BlueID đang nằm trong
BlueMail (`BlueMail.Identity`, OpenIddict, chung CSDL với BlueMail, chỉ có client `bluemail-web`).

**Quyết định (chủ sản phẩm, 2026-11-25).** **Không** dùng và không sửa BlueID trong BlueMail. BlueID được xây ở kho
riêng; phiên làm BlueID đối chiếu hợp đồng tích hợp với bảng B1–B9 dưới đây. Khi BlueID có
`docs/05-hop-dong-tich-hop.md`, chủ sản phẩm gửi sang để BlueChat đối chiếu lại B1–B9. BlueChat **không** dựng bản
đăng nhập tạm (đặc tả 2.1).

**Hệ quả.** Phase 1–4 chờ BlueID. Chủ sản phẩm đồng ý (2026-11-25) làm trước **thư viện media của Phase 5** (SDP,
STUN/ICE-lite/ICE-TCP, DTLS-SRTP, RTP/RTCP, TURN) tới phép thử vòng lặp (trình duyệt gửi và nhận lại chính luồng của
mình), vì chúng không cần đăng nhập. **Chưa** làm SFU hay báo hiệu có vé vào họp (cần BlueID).

**BlueChat cần BlueID cung cấp** (để chủ sản phẩm đối chiếu khi viết BlueID):

| # | Năng lực | Chi tiết BlueChat dùng |
|---|---|---|
| B1 | OIDC chuẩn | Discovery `/.well-known/openid-configuration`, JWKS; authorization code + PKCE (S256) cho SPA `bluechat-web`; refresh token; end-session. Access token JWT có `sub` (user id), `tid` (tenant id), `sid` (phiên), `aud` = `bluechat-api` |
| B2 | 2FA | Do BlueID làm hoàn toàn; BlueChat chỉ đọc claim `amr` nếu có |
| B3 | Danh bạ của tenant | API máy-với-máy (client credentials, scope ví dụ `directory.read`): liệt kê và tìm người dùng (id, tên hiển thị, email, ảnh, phòng ban, chức danh, quản lý, trạng thái, `is_guest`), nhóm người dùng và thành viên nhóm; trả theo trang và có **con trỏ thay đổi** (delta) để BlueChat cập nhật bản sao `org.users_cache` mà không tải lại toàn bộ |
| B4 | Khách mời | Tạo/mời tài khoản khách theo email vào một tenant; claim hoặc trường `is_guest` |
| B5 | Sự kiện tài khoản | Webhook ký HMAC (hoặc hàng đợi) khi tài khoản **bị khoá, bị xoá, đổi mật khẩu, thu hồi phiên** — BlueChat ngắt ngay WebSocket, phiên chat và rời mọi cuộc họp của người đó (đặc tả 2.1, bài học 8). Cần có id sự kiện để chống trùng và gửi lại khi BlueChat không nhận được |
| B6 | Kiểm phiên | Cách kiểm một `sid` còn hiệu lực (introspection hoặc sự kiện B5) để Gateway và SFU từ chối phiên đã bị thu hồi trước hạn token |
| B7 | Ứng dụng OAuth cho tích hợp | Đăng ký client của bên thứ ba (bot, ứng dụng tab, API công khai Phase 10) với phạm vi quyền và sự đồng ý của quản trị viên tenant |
| B8 | Đa tenant | Một BlueID phục vụ nhiều tenant; tên miền đăng nhập theo tenant (`bluechat.test`, `acme.test` khi dev) |
| B9 | Thẻ ngắn hạn cho tab SSO | Trao đổi token (token exchange hoặc `prompt=none`) để tab ứng dụng nhúng lấy thẻ BlueID ngắn hạn (Phase 10) |

### Đối chiếu B1–B9 với hợp đồng BlueID 1.15 (2026-11-29)

Nguồn: `docs/05-hop-dong-tich-hop.md` bản **1.15** (2026-11-29, đã duyệt) và `docs/11-huong-dan-tich-hop.md` của kho
<https://github.com/minhhung19872002/BlueID>, cùng phần đăng ký sẵn `OAuthSeeder` (`BID_RESOURCE_CHAT`). Chủ sản phẩm
(2026-11-29): BlueID đã xong; **chưa tích hợp** cho tới khi gói `BlueID.AspNetCore` được phát hành.

| # | Kết quả | Hợp đồng có gì | Việc của BlueChat khi tích hợp |
|---|---|---|---|
| B1 | **Đủ** | Discovery + RFC 8414, JWKS xoay vòng (RS256 và ES256), code + PKCE S256 bắt buộc, refresh token xoay vòng, RP-Initiated và Back-Channel Logout; access token RFC 9068 có `sub`, `tid`, `sid` (05 mục 2, 4, 5, 6) | `aud` là identifier tài nguyên `https://api.chat.<domain>` (dev `https://api.chat.blue.test`), **không** phải `bluechat-api`; gửi `resource=` ở authorize và token; kiểm `typ: at+jwt`, `iss` nguyên chuỗi kèm `/` cuối; quyền theo `scp` (`chat.read`, `chat.write`), `roles` (`Chat.Admin`, `Chat.ComplianceReader`), `lic` (`chat.standard`) |
| B2 | **Đủ** | `amr` (RFC 8176) và `acr` (`1fa` / `mfa` / `phr`), `acr_values` ở authorize (5.3.1) | Chỉ đọc `amr`/`acr`; không tự làm 2FA |
| B3 | **Đủ** | `/directory/v1` users/groups/members, `manager`, `photo`, `department`, `jobTitle`, `status`, `accountType`; con trỏ trang; delta `users/delta`, `groups/delta` (`directory.delta`, client credentials `directory.read.all`) (05 mục 8) | Bản sao `org.users_cache` theo delta; khách: `accountType = GUEST` / claim `acct = guest` (thay claim `guest` đang giả định); tên tenant lấy từ `GET /directory/v1/tenant` (không có claim `tenant_name`) |
| B4 | **Thiếu một phần** | Khách mời có `sub` riêng, `acct = guest`, `home_tid`, tham số `bid_tenant` (4.1). Mời chỉ qua `POST /admin/v1/guests/invitations` với quyền quản trị `directory.guests.invite` | Xem yêu cầu **R1** dưới đây |
| B5 | **Đủ (tốt hơn yêu cầu)** | SET ký JWS (RFC 8417) thay cho HMAC: đẩy RFC 8935 thử lại 72 giờ, kéo RFC 8936 dự phòng, chống trùng `jti`, `bid_seq` theo đối tượng; `user.disabled`, `user.deleted`, `user.sessions_revoked`, `user.credentials_changed` (05 mục 7) | Endpoint nhận SET; ngắt WebSocket, phiên chat, cuộc họp; đệm thu hồi dùng chung qua Valkey (`IBlueIdRevocations`, `IBlueIdEventStore`) vì Gateway nhiều nút |
| B6 | **Đủ** | `GET /internal/v1/sessions/{sid}` (`internal.sessions.read`), introspection RFC 7662, Back-Channel Logout có `sid` (05 mục 2, 6, 10) | Gateway/SFU kiểm `sid` khi bắt tay và theo sự kiện |
| B7 | **Đủ cho Phase 10, cần bổ sung phạm vi** | Tài nguyên khai `scopes` (`adminConsentRequired`), `appRoles` cho người và ứng dụng, đồng ý của quản trị viên, `app.consent_revoked`, thẻ ứng dụng `idtyp = app` (05 mục 3, 7) | Khi tới Phase 10 gửi BlueID danh sách phạm vi và vai trò ứng dụng của API công khai/Bot (**R4**) |
| B8 | **Đủ** | Một issuer nhiều tenant, `tid` trong thẻ, `bid_tenant` nhận mã tenant hoặc tên miền đã xác minh (05 mục 2, 4.1) | Dev: BlueID chỉ dựng sẵn `bluemail.test` và `acme.test` (`SampleDataSeeder`), chưa có `bluechat.test` (**R5**) |
| B9 | **Thiếu** | Token Exchange chỉ giữa hai tài nguyên đã đăng ký, theo luật của quản trị viên nền tảng (05 mục 9); `prompt=none` có nhưng trang BlueID cấm nhúng (`frame-ancestors 'none'`) nên không lấy thẻ im lặng trong iframe được | Xem yêu cầu **R2** |

**Cần chuyển cho BlueID** (chủ sản phẩm chuyển; BlueChat không sửa kho BlueID):

- **R1 — Mời khách từ sản phẩm (B4).** Teams cho chủ nhóm (không phải quản trị viên) thêm khách theo email nếu tổ chức cho
  phép. Hợp đồng chỉ có `/admin/v1/guests/invitations` cần quyền quản trị, và docs/05 không nói sản phẩm gọi `/admin/v1`
  bằng thẻ nào. Cần: một phạm vi cho sản phẩm (uỷ quyền, ví dụ `directory.guests.invite` cho người dùng thường, hoặc ứng
  dụng `…invite.all`) mà BlueID vẫn kiểm cài đặt của tenant ("thành viên được mời khách", tên miền được/không được mời) và
  cài đặt liên tenant; trả `sub` của khách ngay để BlueChat thêm vào nhóm trước khi khách chấp nhận; ghi vào docs/05.
  **Xong ở BlueID 1.26 (docs/05 4.1), BlueChat dùng từ 2026-12-07 (D85).**
- **R2 — Thẻ ngắn hạn cho tab SSO (B9, Phase 10).** Ứng dụng bên thứ ba do quản trị viên tenant đăng ký cần khai "máy
  khách được uỷ quyền trước" (pre-authorized client: `bluechat-web`, ứng dụng desktop) để BlueChat xin thẻ cho tài nguyên
  của ứng dụng đó thay người đang đăng nhập **không cần hỏi đồng ý và không cần iframe** (ví dụ refresh token của
  `bluechat-web` với `resource=<ứng dụng tab>`, hoặc Token Exchange theo khai báo của ứng dụng thay vì luật nền tảng).
  Cần ghi rõ: thời hạn tối đa, `azp`/`client_id` trong thẻ (để ứng dụng tab biết thẻ do BlueChat xin), cách thu hồi khi
  rút đồng ý. **BlueID 1.26 có (docs/05 9.1: `api://{clientId}`, `access_as_user`, uỷ quyền trước theo tài nguyên BlueChat,
  Token Exchange ≤ 15 phút, sự kiện `app.preauthorization_changed`); BlueChat dùng từ 2026-12-07 (D87, T-213).**
- **R3 — Đăng ký BlueChat (B1, B5, B6).** `OAuthSeeder` mới có **tài nguyên** BlueChat (`chat.read`, `chat.write`,
  `chat.standard`, `Chat.Admin`, `Chat.ComplianceReader`, `groupClaims = SECURITY`) nhưng chưa có: `eventEndpoint`
  (`https://api.chat.<domain>/blueid/events`), `eventTypes` (`user.*`, `group.*`, `tenant.*`, `app.*`),
  `backchannelLogoutUri`; ứng dụng bí mật `bluechat` (private_key_jwt, gắn tài nguyên, phạm vi `directory.read.all`,
  `directory.delta`, `internal.sessions.read`, `events.poll`); ứng dụng công khai `bluechat-web` (SPA, PKCE, redirect và
  post-logout URI `https://chat.<domain>/…`, `offline_access`); sau này ứng dụng desktop (Phase 13, loopback RFC 8252 và
  scheme `bluechat:`). BlueChat sẽ gửi giá trị cụ thể (URI, JWKS) khi bắt đầu tích hợp.
- **R4 — Phạm vi của API công khai (B7, Phase 10).** **BlueID 1.26 có đúng 9 phạm vi và 8 vai trò dưới (docs/05 3.1); BlueChat dùng phạm vi uỷ quyền từ 2026-12-07 (D89); BlueChat phải kiểm
  `idtyp=app` cho thẻ ứng dụng. Thẻ client credentials mang `tid` của tenant sở hữu ứng dụng.** Hai phạm vi hiện có chưa đủ cho Bot API và API công khai (đọc/gửi
  tin thay người, đọc kênh, quản lý nhóm, họp, đăng ký thay đổi). **Danh sách đã gửi phiên BlueID ngày 2026-12-07** (cùng R1, R2,
  R6 do phiên điều phối chuyển), đối chiếu với Microsoft Graph permissions-reference (learn.microsoft.com/graph/permissions-reference,
  cập nhật 2026-12-03, đọc 2026-12-07), teams-changenotifications-chatmessage (cập nhật 2026-04-03) và RSC
  (learn.microsoft.com/microsoftteams/platform/graph-api/rsc/resource-specific-consent, cập nhật 2026-11-02). Tài nguyên
  `https://api.chat.<domain>`; tên là của BlueChat:

  | Phạm vi uỷ quyền (thẻ người) | Quản trị viên phải đồng ý | Gần với Graph |
  |---|---|---|
  | `chat.read` (có) | không | Chat.Read, ChatMessage.Read, Chat.ReadBasic |
  | `chat.write` (có) | không | Chat.ReadWrite, ChatMessage.Send, Chat.Create |
  | `channel.read` — nhóm, kênh (tên, mô tả, thành viên của nhóm người đó ở) | không | Team.ReadBasic.All, Channel.ReadBasic.All |
  | `channel.messages.read` — bài và trả lời trong kênh người đó đọc được | **có** | ChannelMessage.Read.All |
  | `channel.messages.send` — đăng bài, trả lời | không | ChannelMessage.Send |
  | `team.manage` — tạo nhóm/kênh, thêm bớt thành viên, đổi cài đặt (trong quyền của người đó) | **có** | Team.Create, Channel.Create, TeamMember.ReadWrite.All, ChannelMember.ReadWrite.All, TeamSettings.ReadWrite.All |
  | `meetings.readwrite` — họp của người đó | không | OnlineMeetings.Read, OnlineMeetings.ReadWrite |
  | `meetings.artifacts.read` — bản ghi, bản chép lời | **có** | OnlineMeetingRecording.Read.All, OnlineMeetingTranscript.Read.All |
  | `presence.read` | không | Presence.Read.All |

  | Vai trò ứng dụng (thẻ ứng dụng, luôn cần quản trị viên đồng ý) | Gần với Graph |
  |---|---|
  | `Chat.Messages.Read.All` — mọi chat và tin của tổ chức | Chat.Read.All, ChatMessage.Read.All |
  | `Chat.Create.All` — tạo chat (nhắn chủ động của bot) | Chat.Create (ứng dụng) |
  | `Channel.Messages.Read.All` — mọi bài kênh | ChannelMessage.Read.All (ứng dụng) |
  | `Team.Read.All` — nhóm, kênh, thành viên | Team.ReadBasic.All, Channel.ReadBasic.All, TeamMember.Read.All |
  | `Team.Manage.All` — tạo nhóm/kênh, thành viên, cài đặt | Team.Create, Channel.Create, TeamMember.ReadWrite.All, TeamSettings.ReadWrite.All |
  | `Meetings.ReadWrite.All` | OnlineMeetings.ReadWrite.All |
  | `Presence.Read.All` | Presence.Read.All |
  | `Chat.Bot` — danh tính của bot: nhận sự kiện và gửi tin/thẻ **chỉ nơi bot được cài** | Bot Framework + RSC (`ChannelMessage.Read.Group`, `ChannelMessage.Send.Group`, `ChatMessage.Read.Chat`) |

  Đăng ký nhận thay đổi: **không** có phạm vi riêng — như Graph, quyền đăng ký đi theo quyền đọc tương ứng (`chat.read` /
  `channel.messages.read`, hoặc vai trò `*.Read.All`). Cài theo phạm vi một nhóm/một chat (kiểu RSC) do BlueChat tự giữ và tự kiểm
  (chủ nhóm hoặc thành viên chat cài ứng dụng); BlueID chỉ cần cấp thẻ ứng dụng có `Chat.Bot`. Xin BlueID: cho `Chat.Bot` được cấp
  khi quản trị viên tenant đồng ý một lần cho ứng dụng (hoặc ghi rõ nếu BlueID muốn khác), và ghi các phạm vi/vai trò trên vào
  docs/05 cùng tài nguyên BlueChat.
- **R5 — Tenant dev `bluechat.test` (B8).** Hoặc BlueID dựng sẵn thêm tenant này, hoặc BlueChat đổi phép thử sang
  `acme.test`/`bluemail.test`. Không chặn tích hợp.
- **R6 — Ngoài B1–B9, cần cho Phase 11.** Truy cập bên ngoài (chat với người của tổ chức khác mà **không** làm khách) và
  kênh chia sẻ liên tenant: cài đặt liên tenant hiện chỉ nói về khách (`inboundAllowed`, `outboundAllowed`). Cần cài đặt
  riêng cho truy cập bên ngoài/kết nối trực tiếp (tổ chức/tên miền được phép, chặn) mà sản phẩm **đọc được** bằng thẻ ứng
  dụng, kèm sự kiện khi thay đổi. Chưa gấp. **BlueID 1.26 có (docs/05 4.6: `externalAccess`/`directConnect` vào/ra, mặc định tắt;
  `GET /directory/v1/crossTenantAccess/{tenant|tên miền}`, `GET /directory/v1/external/users/by-address`, sự kiện
  `tenant.cross_tenant_changed`); BlueChat chưa làm (T-239, T-073).**
- **R7 — Thẻ ứng dụng cho bot do tenant tự đăng ký (2026-12-08, T-212).** Quản trị viên tenant đăng ký ứng dụng bí mật
  (`POST /admin/v1/applications`) và gán được vai trò `Chat.Bot` của BlueChat cho nó (`/admin/v1/app-role-assignments`,
  `applicationId`), nhưng ứng dụng đó chỉ có grant `authorization_code`, `refresh_token` (BlueID `AppFeatures.cs`, đăng ký ứng dụng),
  nên `client_credentials` trả `unauthorized_client` và bot không có thẻ ứng dụng (`idtyp = app`) để gọi Bot API. Xin BlueID: cho ứng
  dụng bí mật của tenant dùng `client_credentials` (ít nhất khi có vai trò ứng dụng được gán — như Entra cấp thẻ chỉ có vai trò đã
  được quản trị viên đồng ý). Chặn nghiệm thu T-212 ở giao diện thật (`tests/phase0/accept/bots.mjs`). **BlueID 1.36 có (2026-12-13,
  BlueID D76): ứng dụng bí mật của tổ chức gọi `client_credentials` với `resource`, không `scope`; thẻ `idtyp = app`, `tid` = tổ chức,
  `roles` = vai trò tổ chức đó gán; chưa gán vai trò → `unauthorized_client`. Nghiệm thu T-212 đạt 2026-12-13.**
- **R8 — Tên ứng dụng trong thẻ ứng dụng (2026-12-13, T-215).** Thẻ `client_credentials` của BlueID 1.36 không có tên ứng dụng (chỉ
  `client_id`), và sản phẩm không có API đọc tên ứng dụng (chỉ `/admin/v1/applications`, thẻ quản trị). Thay đổi do ứng dụng có
  `Team.Manage.All` làm (thêm thành viên, tạo kênh…) vì thế hiện dưới mã `app-…` thay vì tên ứng dụng. Xin BlueID: thêm claim
  `app_displayname` (tên đăng ký của ứng dụng, như thẻ ứng dụng của Entra) vào thẻ ứng dụng. BlueChat đã đọc claim này (rồi `name`),
  có thì tên tự đúng, không cần đổi gì. Không chặn. **BlueID 1.37 có (2026-12-13, BlueID D78, commit 712600b): thẻ `idtyp=app` mang
  `app_displayname` = tên đăng ký lúc cấp thẻ; chỉ là nhãn để hiện (tổ chức tự đặt), nhận diện và quyền vẫn theo `client_id`/`roles`.
  BlueID dev chưa chạy bản này.**

**Phía BlueChat khi tích hợp** (không phải việc của BlueID): sửa `src/BlueChat.Infrastructure/Identity/BlueId.cs` theo
bảng trên (audience, `typ`, `acct` thay `guest`, bỏ `tenant_name`), cho bộ phát thẻ thử nghiệm của CI phát đúng khuôn
thẻ 1.15 (`typ at+jwt`, `iss` có `/`, `aud`, `acct`, `idtyp`, `scp`, `ver`), dùng `@blueid/client` cho web.

---

## Z2. Hạ tầng mạng — **chưa quyết**

Chủ sản phẩm (2026-11-25): để sau, chưa quyết. Mọi thử nghiệm media chạy trên máy dev; không tự chọn hạ tầng thay chủ
sản phẩm. Những điều cần biết khi quyết (ghi lại để không quên):

Cần biết trước Phase 5–6:

- IP công khai cố định cho nút media; mở UDP dải cổng media (BlueChat dùng **một cổng UDP dùng chung** mỗi nút, ví dụ
  50000) và UDP/TCP 3478 cho STUN/TURN.
- **Một IP riêng** cho TURN-TLS trên TCP 443 (vì 443 của IP chính đã thuộc Caddy cho HTTPS). Máy chủ dùng chung của
  BlueStar (14.225.83.93) đã có Caddy chiếm 443 cho nhiều trang, nên TURN-TLS cần IP thứ hai hoặc máy khác.
- Băng thông ra và giá theo GB: cuộc họp 50 người có video lưới ≈ 50 × (0,3–1,5 Mbps) chiều xuống mỗi người, tức
  vài chục Mbps đến hàng trăm Mbps mỗi cuộc họp.


---

## Z3. DTLS 1.2 qua OpenSSL 3.x bằng P/Invoke — **xong**

**Bối cảnh.** .NET không có DTLS. Đặc tả cho phép gọi OpenSSL của hệ điều hành chỉ cho bắt tay DTLS và xuất khoá SRTP.

**Quyết định.** Thư viện `src/BlueChat.Media.Dtls`:

- `Native` — `LibraryImport` tới `libssl`/`libcrypto` 3.x. Tìm thư viện theo hệ điều hành
  (`libssl.so.3`, `libssl-3-x64.dll`, `libssl.3.dylib`), có thể chỉ thư mục bằng `BC_OPENSSL_DIR`.
  Kiểu C `long` dùng `CLong` (32 bit trên Windows).
- `DtlsCertificate` — chứng chỉ ECDSA P-256 tự ký **sinh bằng .NET**; OpenSSL chỉ nhận DER. Fingerprint SHA-256
  dạng `AB:CD:…` (RFC 8122).
- `DtlsContext` — `SSL_CTX` với DTLS ≥ 1.2, `use_srtp` = `SRTP_AEAD_AES_128_GCM:SRTP_AES128_CM_SHA1_80`, bắt buộc
  có chứng chỉ của trình duyệt.
- `DtlsSession` — **BIO bộ nhớ**: không I/O, nhận datagram vào, trả datagram ra, nên unit test và fuzz không cần
  mạng. MTU đặt tay (`SSL_OP_NO_QUERY_MTU`); bản ghi được gom vào datagram ≤ MTU, không cắt đôi bản ghi. Sau khi bắt tay,
  **kiểm fingerprint chứng chỉ trình duyệt khớp SDP trước khi trả khoá**; sai thì phiên hỏng (`fingerprint_mismatch`).
  Xuất `EXTRACTOR-dtls_srtp` (RFC 5705/5764) và tách khoá/salt của mỗi bên.

**Bằng chứng.**

1. Unit test `tests/BlueChat.Media.Dtls.Tests` (6 phép thử) xanh trên Windows (OpenSSL 3.2.3 của Git for Windows)
   và Linux (`mcr.microsoft.com/dotnet/sdk:10.0`, OpenSSL 3.0.13): bắt tay hai phiên, khoá đối xứng chéo, sai fingerprint
   thì không có khoá, gói rác không làm phiên kết nối, gom bản ghi đúng.
2. **Trình duyệt thật** (`tools/DtlsProbe` + `tests/phase0/dtls-browsers.mjs`): trang tạo `RTCPeerConnection` có micro
   giả, máy chủ trả SDP ICE-lite một cổng UDP, trả lời STUN (kiểm USERNAME và MESSAGE-INTEGRITY), bắt tay DTLS làm
   server (`a=setup:passive`), rồi **mở một gói SRTP thật của trình duyệt** bằng khoá phiên dẫn xuất từ khoá vừa xuất
   (KDF RFC 3711 §4.3 + AES-GCM RFC 7714). Thẻ xác thực đúng tức là khoá đúng.

| Máy chủ | Trình duyệt | Kết quả |
|---|---|---|
| Windows, OpenSSL 3.2.3 | Chromium 159.0.8154.6 | connected, DTLSv1.2, ECDHE-ECDSA-AES128-GCM-SHA256, AEAD_AES_128_GCM, gói SRTP mở được |
| Windows, OpenSSL 3.2.3 | Firefox 159.0 | như trên |
| Linux (container), OpenSSL 3.0.13 | Chromium 159.0.8154.6 | như trên |
| Linux (container), OpenSSL 3.0.13 | Firefox 159.0 | như trên |

Chạy lại: `dotnet run --project tools/DtlsProbe` rồi `cd tests/phase0 && npm install && npm run dtls`.

**Hệ quả.**

- **OpenSSL tối thiểu: 3.0** (đã thử 3.0.13 và 3.2.3). Image chạy thật dựa trên Debian/Ubuntu có `libssl3`.
- Bản cài Windows Server: cần kèm `libssl-3-x64.dll`/`libcrypto-3-x64.dll` (bản dựng chính thức của OpenSSL 3.x),
  vì Windows không có sẵn OpenSSL. Ghi ở `docs/09`.
- DTLS 1.3: chưa bật; xem lại khi Chrome/Firefox và OpenSSL đều ổn định (đặc tả 6.3).
- Gói `AES_CM_128_HMAC_SHA1_80` chưa thử với trình duyệt (cả hai đều chọn GCM); sẽ ép profile này trong phép thử ở Phase 5.

---

## Z4. Khung kiểm thử media

`tests/interop/compose.yml` dựng mạng riêng `10.78.0.0/24` (BlueMail dùng `10.77.0.0/24`): `probe` (10.78.0.10) và
`tools` (10.78.0.20, image `bluechat/interop-tools:dev`, chỉ dùng cho kiểm thử). `tools` có Pion (Go), aiortc
(Python), coturn + `turnutils`, tshark, `tc netem`. Kiểm: `sh tests/interop/run-z4.sh`.

Trình duyệt thật: Playwright (Chromium, Firefox) với thiết bị giả `--use-fake-device-for-media-stream`,
`media.navigator.streams.fake`. Video giả từ tệp: `--use-file-for-fake-video-capture=<y4m>` (Phase 6).

Kết quả: xem mục "Z4 — kết quả" cuối tệp.

---

## Z5. Kho S3: **Garage v2.5.0**

Dùng cùng lựa chọn với BlueMail (docs/00 Z3 của BlueMail, 2026-11-23): MinIO đã lưu trữ (archived), Garage phát hành
đều. Chạy **nguyên bản, dịch vụ riêng, không sửa mã**, nói chuyện qua API S3 chuẩn, nên nghĩa vụ AGPL-3.0 không phát
sinh với BlueChat. Đổi sang SeaweedFS hay S3 đám mây chỉ là đổi cấu hình. Bucket: `bc-files`, `bc-recordings`,
`bc-exports`, `bc-backups`.

---

## Z6. Giới hạn của Teams

Đọc trang "Limits and specifications for Microsoft Teams"
(learn.microsoft.com/en-us/microsoftteams/limits-specifications-teams, cập nhật 2026-11-09) ngày 2026-11-25.
Bảng giới hạn mục tiêu ở `doi-chieu-teams.md`, mục "Giới hạn". Nguyên tắc: BlueChat **bằng hoặc hơn** Teams, trừ khi
số đo ở Phase 12 cho thấy hạ tầng không gánh nổi (ghi lại ở đó).

---

## Z7. Ước lượng tải cho một máy 8 nhân / 16 GB (ngưỡng ban đầu, **chưa đo**)

Đây là ước lượng để đặt ngưỡng cho phép thử tải. Phase 6 (SFU) và Phase 12 thay bằng số đo thật.

| Đại lượng | Ước lượng | Cơ sở |
|---|---|---|
| Kết nối WebSocket rảnh mỗi nút Gateway | 50 000 | SignalR ≈ 20–40 KB/kết nối → 1–2 GB RAM; nhịp tim 15 s |
| Tin nhắn ghi vào CSDL | 2 000 tin/s duy trì | Mỗi tin: 1 câu `UPDATE … next_seq` + 1 `INSERT` trong một giao dịch, PostgreSQL trên SSD |
| Sự kiện phát tới phiên | 50 000 sự kiện/s | Valkey pub/sub + SignalR, gói nhỏ |
| Luồng media chuyển tiếp mỗi nút SFU | 2 000 luồng ra (≈ 1,5 Gbps) | Không giải mã; chi phí chính là SRTP giải/mã hoá AES-GCM (có AES-NI) và syscall UDP |
| Người trong một phòng (một nút) | 300 tương tác | Bằng mức thấp của Teams (Z6); 1 000 cần ghép tầng (Phase 12) |
| Độ trễ thêm của SFU | < 5 ms p99 | Xử lý gói không cấp phát bộ nhớ |

---

## Z8. Khung bảng đối chiếu

`doi-chieu-teams.md`: mỗi chức năng ở mục 8–10 của đặc tả có một mã `T-xxx`. Đánh số theo nhóm: 8.1 chat
`T-001…`, 8.2 nhóm `T-050…`, 8.3 kênh `T-070…`, 8.4 hoạt động `T-090…`, 8.5 hiện diện `T-100…`, 8.6 tìm kiếm `T-110…`,
8.7 tệp `T-120…`, 9.1 cuộc gọi `T-130…`, 9.2 lịch họp `T-140…`, 9.3 trong họp `T-150…`, 9.4 webinar `T-185…`, phím tắt
`T-200`, 10.1 ứng dụng `T-210…`, 10.2 quản trị `T-230…`, 10.3 tuân thủ `T-250…`, mục 11 ngoài phạm vi `T-300…`.

---

## Z9. Đối chiếu Teams — đối chiếu tay trên Teams desktop

**Quyết định (chủ sản phẩm, 2026-11-25).** Không dùng biến môi trường `BC_TEAMS_TEST_USERS` nữa (bỏ phần Playwright
đăng nhập Teams web của đặc tả 3.1). Chủ sản phẩm mở sẵn ứng dụng Teams desktop đã đăng nhập; Claude Code xem và thao
tác qua điều khiển máy tính (agent-desktop). Chủ sản phẩm cho dùng tài khoản đang đăng nhập (không phải tenant thử
nghiệm riêng — chủ sản phẩm đã chấp nhận) với phạm vi thao tác **chỉ trong chat "Just me"** (chat với chính mình).

Quy tắc:

- Chỉ thao tác trong chat "Just me". Không nhắn, không mời ai, không mở chat hay nhóm khác.
- Chỉ quan sát như người dùng: không đọc mã, không chặn lưu lượng mạng, không gọi API nội bộ của Teams.
- Ảnh chụp đưa vào kho mã cắt chỉ còn phần chức năng đang so; không để lộ tên, tin nhắn, thông báo của người khác.
  Ảnh chụp toàn cửa sổ chỉ nằm ở thư mục tạm và xoá sau khi dùng.
- Mỗi dòng đối chiếu ghi "đối chiếu tay trên Teams desktop, tài khoản do chủ sản phẩm cấp, chat Just me, ngày …";
  chức năng chưa xem được trên Teams thật ghi "chỉ đối chiếu theo tài liệu".
- Chức năng cần nhiều người (gọi, chat nhóm, phòng chờ, vai trò): ghi kịch bản từng bước và báo chủ sản phẩm; chủ sản
  phẩm đóng vai người thứ hai.
- Không đối chiếu được (bị chặn thao tác, sai tài khoản…) thì báo lý do cụ thể, không đoán hành vi của Teams.

Kiểm tài khoản (2026-11-25): cửa sổ Teams desktop mở, đã đăng nhập; chủ sản phẩm xác nhận dùng tài khoản này.

---

## D1. Tự viết STUN tối thiểu trong nguyên mẫu

`tools/DtlsProbe/MiniStun.cs` là phần STUN tối thiểu chỉ để nguyên mẫu Z3 chạy (Binding request → success,
MESSAGE-INTEGRITY, FINGERPRINT). Đây là công cụ Phase 0, không bàn giao; thư viện thật là `BlueChat.Media.Stun`
(Phase 5) có vector RFC 5769 và fuzz.

## D2. Thành viên chat nhóm và tin hệ thống (Phase 2, 2026-11-29)

Hành vi theo trang hỗ trợ Microsoft đọc ngày 2026-11-29:
[Leave or remove someone from a group chat](https://support.microsoft.com/en-us/teams/chat/leave-or-remove-someone-from-a-group-chat-in-microsoft-teams),
[Chat with others](https://support.microsoft.com/en-us/teams/chat/chat-with-others-in-microsoft-teams).

- **Ai làm được gì.** Mọi thành viên đang ở trong chat nhóm thêm được người, đổi tên chat và tự rời. Xoá người khác cần
  chat có từ 3 người và chính sách nhắn tin `allowRemoveGroupChatMembers` (mặc định **tắt**: Microsoft ghi "Your admin
  needs to turn on this setting"). Chat 1-1 và chat với chính mình không rời được; thêm người vào chat 1-1 bị từ chối —
  client tạo chat nhóm mới (Microsoft: chỉ chat nhóm mới chia sẻ được lịch sử).
- **Lịch sử.** Người được thêm đọc theo lựa chọn: không (chỉ từ thông báo "đã thêm"), N ngày gần nhất (1–365), toàn bộ.
  Thêm lại người đã rời với "không" thì không thấy gì trước đó, kể cả lúc vắng mặt — mở lại cửa sổ cũ sẽ lộ tin lúc vắng.
  Người rời hoặc bị xoá giữ `history_to_sequence` = sequence của thông báo, nên vẫn đọc tin cũ, không gửi được, không
  thấy tin mới; chat vẫn ở danh sách của họ với `hasLeft = true`.
- **Tin hệ thống.** Mỗi thay đổi (thêm, xoá, rời, đổi tên) là một tin `kind = System` có `event_data` jsonb (loại sự
  kiện, người làm, người liên quan, tên mới); không lưu chữ hiển thị, client dịch theo ngôn ngữ người đọc. Thông báo và
  thay đổi thành viên nằm trong **một transaction** của `IMessageStore.StoreSystemAsync`; kiểm tra (đã là thành viên,
  ≤ 250 người, ≥ 3 người khi xoá) chạy **sau** khi `UPDATE chat.conversations` cấp sequence khoá hàng, nên các thay
  đổi đồng thời trên cùng chat được xét lần lượt (phép thử ba người cùng thêm một người: đúng 1 thành công, 2 nhận 409).
- **Chính sách.** `admin.policies` (loại, tên, `is_default`, `settings` jsonb chỉ chứa khoá khác mặc định) và
  `admin.policy_assignments` (gán trực tiếp cho người). Thứ tự: gán trực tiếp → mặc định của tenant → giá trị trong
  code. Gán theo nhóm chờ nhóm thư mục của BlueID (Z1, B3). Giao diện quản trị chính sách thuộc Phase 11.

## D3. Sửa, xoá, cảm xúc và số thay đổi (Phase 2, 2026-11-29)

Nguồn đọc ngày 2026-11-29:
[Edit or delete a sent message](https://support.microsoft.com/en-us/teams/chat/edit-or-delete-a-sent-message-in-microsoft-teams),
[Like or react to messages](https://support.microsoft.com/en-us/office/like-or-react-to-messages-834681bf-ad45-4c12-a384-82db7208d5c8).

- **Số thay đổi (change sequence).** Sửa, xoá, khôi phục, cảm xúc không tạo sequence mới nên không đồng bộ được bằng
  sequence. Mỗi conversation có `next_change_sequence`; mỗi lần tạo/đổi một tin lấy một số dưới **cùng khoá hàng**
  conversation, ghi vào `messages.change_sequence`. Vì khoá giữ tới commit, các số được commit theo thứ tự: đọc con trỏ
  trước rồi đọc hàng thì không bỏ sót. `GET /chats/{id}/messages` trả `changeCursor`; `GET /chats/{id}/changes?after=N`
  trả các tin đổi sau N theo thứ tự và con trỏ mới. Thao tác không đổi gì (sửa cùng chữ, thả lại cùng emoji) rollback
  và không tiêu số. Dữ liệu cũ được backfill `change_sequence = sequence`.
- **Sửa.** Chỉ người gửi, chỉ tin chữ, không giới hạn số lần (Microsoft: "no limit"). Bản cũ vào
  `chat.message_versions` cho tuân thủ, thành viên chỉ thấy bản mới và nhãn "Đã sửa".
- **Xoá và hoàn tác.** Chỉ người gửi. Tin xoá giữ chỗ trong dòng thời gian (bộ lọc của `chat.messages` chỉ còn tenant),
  thân và cảm xúc trả rỗng; người gửi khôi phục ("Undo") được. Microsoft không nêu thời hạn hoàn tác nên BlueChat không
  đặt thời hạn — spec ghi "hoàn tác trong khoảng ngắn"; chủ sản phẩm muốn thời hạn thì thêm khoá chính sách.
- **Chính sách.** `allowEditSentMessages`, `allowDeleteSentMessages` mặc định bật; Microsoft: "may be due to settings set
  by your IT admin".
- **Cảm xúc.** Một hàng mỗi (tin, người, emoji); gỡ là xoá mềm nên thả lại được. Tối đa 20 cảm xúc mỗi người mỗi tin
  (Microsoft: "up to 20 reactions per message"). Chỉ nhận đúng một emoji: một cụm grapheme bắt đầu bằng ký tự hình,
  cặp cờ hoặc keycap; có màu da, ZWJ. Không nhận trên tin đã xoá hoặc tin hệ thống. Emoji tuỳ biến của tổ chức chưa làm.
- **Người đã rời** thấy bản hiện tại của các tin trong cửa sổ của mình (kể cả nếu tin đó được sửa sau khi họ rời).

## D4. Trạng thái danh sách chat theo người (Phase 2, 2026-11-29)

Nguồn: [Hide, unhide, mute, add a chat to Favorites, or mark a chat as unread](https://support.microsoft.com/en-us/teams/chat/hide-unhide-mute-add-a-chat-to-favorites-or-mark-a-chat-as-unread-in-microsoft-teams), đọc 2026-11-29.

- Ghim, ẩn, tắt thông báo, đánh dấu chưa đọc nằm trên **hàng thành viên của chính người đó** (`pinned_order`, `hidden`,
  `muted_until`, `marked_unread`), nên không ai khác thấy; mỗi thay đổi phát `chat.list.changed` tới các phiên khác của
  người đó. Áp cả cho chat đã rời.
- **Ghim**: thêm vào cuối, sắp lại bằng `PUT /chats/pins` với đúng danh sách đang ghim (lệch → 409 `pins_changed`, tránh
  hai thiết bị ghi đè nhau). Microsoft không nêu số tối đa; BlueChat chặn ở 100. Tên tính năng là "Ghim" (spec), không
  dùng tên của Teams.
- **Ẩn**: biến khỏi danh sách tới khi có tin mới — bỏ ẩn cho mọi người nằm trong transaction gửi tin; tin hệ thống không
  bỏ ẩn. `GET /chats?includeHidden=true` để tìm và bỏ ẩn.
- **Tắt thông báo**: `muted_until` (không thời hạn = `DateTimeOffset.MaxValue`), vẫn đếm chưa đọc. Việc không cộng vào
  huy hiệu và chỉ báo khi @nhắc tên thuộc thông báo/hoạt động (Phase 4).
- **Đánh dấu chưa đọc**: cờ được xoá ở lần đọc kế tiếp (`PUT /read`, kể cả khi không có tin mới).
- **Lọc** (Tất cả, Chưa đọc, Chat, Cuộc họp, Đã tắt thông báo) chạy ở client trên danh sách đã tải; các trang Microsoft đã
  đọc không liệt kê bộ lọc của Teams.

## D5. Trả lời trích dẫn, chuyển tiếp, ghim tin, lưu tin (Phase 2, 2026-11-29)

Nguồn đọc 2026-11-29: [Forward messages](https://support.microsoft.com/en-us/teams/chat/forward-messages-in-microsoft-teams), [Pin a chat message](https://support.microsoft.com/en-gb/teams/chat/pin-a-chat-message-to-the-top-of-a-chat-in-microsoft-teams), [Save a chat or channel message](https://support.microsoft.com/en-us/teams/chat/save-a-chat-or-channel-message-in-microsoft-teams).
Không tìm thấy trang Microsoft hiện hành về trả lời trích dẫn trong chat (chỉ có hỏi đáp cộng đồng, mâu thuẫn nhau).

- **Trả lời**: `reply_to_message_id` trỏ tới tin chữ chưa xoá trong **cùng** chat và trong cửa sổ đọc của người trả lời.
  Trích dẫn tính lúc đọc (200 ký tự, không cắt đôi cặp surrogate): sửa gốc thì trích dẫn đổi, xoá gốc thì hiện "đã xoá".
- **Chuyển tiếp**: tối đa 5 tin, gộp vào **một** tin theo thứ tự gốc, ghi chú tuỳ chọn ở trên. Lưu **bản sao** vào
  `forwarded_from` jsonb (người gửi, thời điểm, thân lúc chuyển) vì người nhận có thể không được đọc chat nguồn; sửa gốc
  sau đó không đổi bản sao. Nguồn phải là tin chữ chưa xoá trong cửa sổ đọc của người chuyển; sai bất kỳ nguồn nào →
  400 chung `forward_source_invalid` (không cho dò chat khác). Nhãn độ nhạy chặn chuyển tiếp từ kênh: xem đoạn dưới.
- **Chuyển tiếp từ kênh** (T-980, 2026-12-26): cùng đường gửi và cùng `forward` như chat (`IMessageStore`), nguồn là mã bài và mã tin.
  Quyền xét bằng `ChannelReaders` lúc chuyển, không bằng dòng thành viên lười của bài (D19, BUG-279); không đọc được thì cùng lỗi
  `forward_source_invalid`, kể cả khi nhãn cũng chặn. Nhãn của **nhóm chủ kênh** (`team.labels.allow_forwarding`, mặc định cho) chặn bằng
  `team_label_forwarding_off`; cuộc họp kênh tắt chuyển tiếp chặn như chat cuộc họp. `ChannelPostDto.forwardingOff` cho giao diện ẩn nút.
  DLP, rào chắn, quyền khách và chat ngoài tổ chức xét ở nơi đến như mọi tin; DLP đọc cả tiêu đề bài.
  Bản sao giữ người viết (bài của ứng dụng: tên ứng dụng), giờ, tiêu đề và thân bài; **không** mang tên nhóm, tên kênh, mã nhóm, mã kênh
  hay tệp, vì người nhận có thể không được biết kênh đó tồn tại. Mã bài và mã tin trong bản sao không mở được gì nếu không đọc được kênh.
- **Ghim tin**: `chat.pins` với chỉ mục duy nhất theo chat (một tin mỗi chat). Mọi thành viên trừ khách ghim, thay, bỏ
  ghim được; thay đổi khoá hàng conversation (`SELECT … FOR UPDATE`) nên ghim song song luôn còn đúng một. Phát
  `chat.pin.changed` tới thành viên. Microsoft không nói có tin hệ thống nên không tạo.
- **Lưu tin**: `chat.saved_messages` riêng từng người; danh sách "Đã lưu" luôn là bản hiện tại (Microsoft: "will reflect
  those edits"), tin bị xoá hiện là đã xoá, và chỉ trong cửa sổ đọc của người đó (kể cả sau khi rời chat).
- **Mã lỗi**: phép thử `ErrorCodeCatalogTests` quét mọi mã lỗi trong `src/` và đòi có tiêu đề en và vi.

## D6. Đã gửi / đã xem (Phase 2, 2026-11-29)

Nguồn đọc 2026-11-29: [Use read receipts for messages](https://support.microsoft.com/en-us/teams/chat/use-read-receipts-for-messages-in-microsoft-teams), [Messaging policies](https://learn.microsoft.com/microsoftteams/messaging-policies-in-teams).

- Dùng lại vị trí đọc `last_read_sequence`, không thêm bảng. `GET /chats/{id}/receipts` trả `seenUpTo` = vị trí đọc
  **nhỏ nhất** của các thành viên khác đang ở trong chat: tin của mình có sequence ≤ `seenUpTo` là "Đã xem" (Microsoft:
  nhóm hiện "Seen" khi "everyone has read"), còn lại "Đã gửi". `GET …/messages/{mid}/read-by` liệt kê người đã đọc
  một tin **của chính mình**.
- Chỉ áp khi **mọi** thành viên (kể cả người hỏi) bật, chat ≤ 20 người, không phải chat với chính mình. Một người tắt
  thì cả hai phía không thấy (Microsoft: "everyone must have read receipts turned on").
- Bật/tắt: chính sách `readReceipts` = `UserControlled` (mặc định; theo cài đặt `readReceiptsEnabled` của người dùng,
  mặc định bật) | `OnForEveryone` | `OffForEveryone`.
- Khi vị trí đọc tiến lên, phát `chat.read` tới thành viên khác **chỉ khi** biên nhận áp dụng, để người đã tắt không lộ
  việc mình đã đọc. "Đã xem" tính theo lần client đánh dấu đọc khi chat đang mở (Microsoft: người nhận phải đang ở cửa
  sổ chat, không tính thông báo).

## D7. Nháp, tin quan trọng, tin khẩn (Phase 2, 2026-11-29)

Nguồn đọc 2026-11-29: [Mark a message as important](https://support.microsoft.com/en-us/teams/chat/mark-a-message-as-important-in-microsoft-teams), [Priority notifications](https://learn.microsoft.com/en-us/microsoftteams/teams-add-on-licensing/pri-message), [Messaging policies for
healthcare](https://learn.microsoft.com/en-us/microsoft-365/frontline/messaging-policies-hc).

- **Nháp**: `chat.drafts` (người, chat, `body` jsonb: chữ, tin đang trả lời, mức ưu tiên), duy nhất theo (người, chat).
  Web lưu sau 0,8 giây ngừng gõ; mọi thiết bị của người đó thấy cùng nháp (`chat.draft.changed`); gửi tin xoá nháp. Hai
  thiết bị tạo nháp cùng lúc: bên sau ghi đè. Nháp của chat đã rời không còn trong danh sách.
- **Quan trọng**: nhãn "QUAN TRỌNG!" (chữ riêng của BlueChat); chọn khi soạn hoặc đổi khi sửa (Microsoft cho đổi sau khi
  gửi). Sửa không đặt được "khẩn" vì nhắc lại chỉ bắt đầu lúc gửi.
- **Khẩn**: khi gửi, mỗi thành viên khác đang ở chat có một hàng `chat.urgent_notifications` (đến hạn sau 2 phút, còn 10
  lần). `UrgentReminderWorker` (mỗi 10 giây, trong tiến trình API) lấy hàng đến hạn bằng `FOR UPDATE SKIP LOCKED` nên
  chạy nhiều nút không gửi trùng; mỗi lần phát `chat.urgent.reminder`, dừng khi người nhận đã đọc tới tin đó, đã rời, tin
  bị xoá hoặc hết 10 lần (Microsoft: "every 2 minutes for 20 minutes or until … read"). Chính sách `allowUrgentMessages`
  ("Priority notifications") mặc định bật. Mỗi lần nhắc cũng xếp một thông báo đẩy `UrgentReminder` (cùng giao dịch) cho
  thiết bị không mở BlueChat: tiêu đề "… gửi bạn một tin khẩn", cùng `tag` với thông báo của tin nên thay chỗ nó, `renotify`
  để kêu lại (2026-12-06). Trong app: âm báo mỗi lần nhắc (nếu bật âm), thanh cảnh báo ở Chat, thông báo bật lên ở trang khác.

## D8. Hẹn giờ gửi (Phase 2, 2026-11-29)

Nguồn: [Schedule chat messages](https://support.microsoft.com/en-us/teams/chat/schedule-chat-messages-in-microsoft-teams), đọc 2026-11-29 — sửa chữ, đổi giờ, xoá được; phải đang ở trong chat; không nêu
giới hạn thời gian.

- `chat.scheduled_messages` (chat, người gửi, `draft` jsonb, `send_at`, trạng thái Pending/Sent/Failed/Cancelled,
  `client_message_id` cố định từ lúc hẹn). Chỉ người gửi thấy trước khi gửi.
- `ScheduledSendWorker` (mỗi 5 giây, tiến trình API) lấy hàng đến hạn bằng `FOR UPDATE SKIP LOCKED` và **giữ khoá trong lúc
  gửi**; mỗi tin gửi qua `IMessageStore` trong một scope **đóng vai người gửi** (`JobIdentity`: tenant phải hoạt động,
  người dùng phải Active, không mang quyền quản trị). Nút chết sau khi gửi mà chưa ghi trạng thái → lần sau gửi lại cùng
  `client_message_id` nên chỉ phát lại, không nhân đôi.
- Sửa/huỷ khoá hàng `FOR UPDATE`; nếu worker đang gửi thì chờ, rồi trả 409 `scheduled_message_not_pending`.
- Lỗi lúc gửi (đã rời chat, chính sách cấm tin khẩn, tin được trả lời đã xoá…) → `Failed` + mã lỗi, phát
  `chat.scheduled.failed` cho người gửi; thành công phát `chat.scheduled.sent`.

## D9. Thân tin giàu định dạng và nhắc tên (Phase 2, 2026-11-29)

- Client gửi `html` (soạn bằng TipTap, spec §1) hoặc `text` thuần. Máy chủ lọc bằng **HtmlSanitizer** (MIT, thư viện bảo
  mật theo spec) với danh sách cho phép cố định: p, br, strong/b, em/i, u, s/strike/del, span, h1–h3, ul/ol/li, blockquote,
  pre/code, a, table/thead/tbody/tr/th/td, hr; thuộc tính href, class, style, data-type, data-id, colspan, rowspan, start;
  CSS chỉ color, background-color, font-size, text-align; giao thức http, https, mailto. `class` chỉ giữ một
  `language-xxx` trên `code` (tô màu cú pháp ở client). Liên kết luôn có `target="_blank" rel="noopener noreferrer nofollow"`.
- Thẻ không có trong danh sách bị bỏ nhưng **giữ chữ bên trong** (nội dung dán từ nơi khác hay bọc trong div/font); riêng
  script, style, template, noscript, iframe, object, embed, svg, math, title, textarea, select, head bị bỏ **cả nội dung**.
- `body_text` lấy từ cây đã lọc (xuống dòng theo khối, tab giữa ô bảng) cho xem trước, trích dẫn, tìm kiếm; tối đa
  20 000 ký tự, HTML vào tối đa 100 000.
- **Nhắc tên**: `<span data-type="mention" data-id="…">`, id là user id hoặc `everyone`. Chỉ người **đang ở trong chat**
  được ghi vào `messages.mentions` (jsonb); nhắc người ngoài chat giữ lại chữ, bỏ đánh dấu. Sửa tin tính lại nhắc tên.
  Thông báo ưu tiên cho người được nhắc (kể cả chat đã tắt thông báo) thuộc Phase 4 (hoạt động).
- **Web**: soạn bằng TipTap 3 (StarterKit có phím tắt kiểu Markdown: `**đậm**`, `*nghiêng*`, `#`, `-`, `1.`, `>`, ```` ``` ````),
  khối mã lowlight, màu/cỡ chữ, bảng, liên kết (chỉ http/https/mailto), @gợi ý từ `GET /chats/{id}/members` (tên hiển
  thị từ `users_cache`) và "Mọi người". Hiển thị qua DOMPurify với cùng danh sách cho phép rồi tô màu khối mã có ngôn ngữ
  bằng highlight.js và lọc lại. Nút "Định dạng" mở thanh công cụ và khung soạn cao hơn (khung soạn mở rộng). Nháp và tin
  hẹn giờ lưu cả HTML. Phép thử thành phần thay editor bằng textarea (ProseMirror cần API bố cục jsdom không có); editor
  thật được kiểm bằng Playwright trên `preview.html`.
- Phép thử: bộ mẫu XSS 17 vector (script, sự kiện on*, javascript:/data:, svg/math mXSS, noscript, form, object, base,
  meta, CSS url/expression/position) được kiểm bằng cách **phân tích lại** kết quả như trình duyệt, không so chuỗi.

## D11. Xem trước liên kết (Phase 2, 2026-11-29)

Nguồn: [Teams settings and policies reference](https://learn.microsoft.com/en-us/microsoftteams/settings-policies-reference), đọc 2026-11-29 — "URL previews | On | Controls automatic URL
previewing in messages".

- Hỏi theo **tin nhắn** (`GET /chats/{id}/messages/{mid}/link-preview`), người hỏi phải đọc được tin; máy chủ lấy liên kết
  đầu tiên (thẻ `a` của thân giàu, nếu không thì URL trong chữ). Không có API nhận URL tuỳ ý nên không thành proxy mở.
- `LinkPreviewFetcher`: chỉ http/https, cổng 80/443, không có thông tin đăng nhập trong URL; **tự phân giải DNS và kiểm địa
  chỉ ngay trong `ConnectCallback`** (một tên phân giải ra bất kỳ địa chỉ nội bộ nào bị từ chối cả), kiểm lại địa chỉ đầu
  bên kia sau khi nối; không proxy, không cookie; tự theo tối đa 3 chuyển hướng và kiểm lại từng bước; 5 giây; chỉ
  `text/html`/`application/xhtml+xml`; đọc tối đa 512 KB. Quy tắc địa chỉ là **của TURN** (`PeerAddressPolicy.DenyPrivate`:
  RFC 1918, CGNAT, loopback, link-local, ULA, metadata 169.254.169.254 và fd00:ec2::254, multicast, dạng IPv6 nhúng IPv4)
  nên Infrastructure tham chiếu `BlueChat.Turn` để chỉ có một bộ quy tắc.
- Lưu `chat.link_previews` theo tenant và SHA-256 của URL, 24 giờ (cả kết quả bị từ chối/lỗi, để không tải lại liên tục).
  Hiện chữ (tiêu đề og/title, mô tả, tên trang) và **ảnh og:image qua kho của BlueChat** (cập nhật 2026-11-29, khi đã có
  S3): máy chủ tải ảnh theo cùng quy tắc địa chỉ/chuyển hướng như trang, tối đa 2 MB (lớn hơn thì bỏ, không cắt), chỉ giữ
  PNG/JPEG/GIF/WebP **theo byte đầu** (kiểu khai báo không được tin, SVG không bao giờ giữ), lưu S3 khoá
  `link-previews/{tenant}/{sha256 url}`, làm mới cùng bản xem trước (24 giờ). Người xem tải ảnh từ
  `GET …/link-preview/image` (cùng kiểm quyền đọc tin và chính sách, `nosniff`, CSP `default-src 'none'; sandbox`); trình duyệt
  người xem không bao giờ gọi trang bên thứ ba, nên không lộ IP và thời điểm đọc.
- Chính sách `allowUrlPreviews` (mặc định bật) áp cho **người xem**.

## D12. Cửa sổ tin nhắn, đồng bộ phía client, tìm trong chat (Phase 2, 2026-11-29)

- **Sửa lỗi**: web trước đây tải `afterSequence=0` tức 50 tin **cũ nhất**; chat dài hơn 50 tin không hiện tin mới. Nay
  `GET /messages?beforeSequence=` phân trang lùi (giá trị rất lớn = trang mới nhất) và trả `newestSequence`.
- Web giữ cửa sổ bằng `useInfiniteQuery` hai chiều: trang đầu là mới nhất, hoặc quanh một tin khi nhảy tới (kết quả tìm,
  tin chưa đọc đầu tiên); "Xem tin cũ hơn"/"mới hơn"/"Về tin mới nhất".
- Sự kiện realtime **không refetch** cửa sổ (trang mới nhất tải lại sẽ trượt và để hổng trước trang kế). Client gọi
  `GET /changes?after=<con trỏ>` và trộn theo id, bản có `changeSequence` lớn hơn thắng (kể cả khi một tin đến hai lần
  trong cùng lô); tin mới chỉ nối vào khi cửa sổ đang ở mới nhất. Bù cả khi tab hiện lại hoặc có mạng lại.
- Vị trí đọc chỉ tiến khi tin mới nhất đang hiển thị.
- **Tìm trong chat** (`GET /chats/{id}/search?q=`): 2–200 ký tự, chữ thường và bỏ dấu ở cả hai phía bằng hàm
  `chat.bc_fold` (IMMUTABLE, bọc `unaccent` với từ điển chỉ định) có chỉ mục GIN trigram; ký tự `%`, `_` là chữ thường;
  chỉ tin chữ chưa xoá trong cửa sổ đọc của người hỏi. Web: Ctrl/Cmd+F mở ô tìm, chọn kết quả để nhảy tới và tô sáng.

- **Danh sách chat theo sự kiện (2026-11-29)**: `chat.message.created` của tin thường trong chat đã có trong danh sách được
  áp tại chỗ (thời điểm tin cuối, +1 chưa đọc nếu người khác gửi, giới hạn 100, thứ tự như máy chủ); tin hệ thống, chat
  chưa có trong danh sách (mới, đang ẩn) thì tải lại; sửa/cảm xúc không tải lại danh sách. Payload sự kiện tin là **thông báo gọn** (id, chat, số thứ tự, số thay đổi, người gửi, loại, thời điểm, đã xoá; camelCase), không mang thân tin: client lấy thân qua luồng thay đổi. Thân đầy đủ có thể vượt giới hạn 256 KB/sự kiện của Gateway và bị bỏ.
- **Giới hạn cửa sổ (2026-11-29)**: `maxPages = 10` (500 tin). Cuộn tiếp về một phía thì bỏ trang ở đầu kia; "Xem tin
  mới hơn/cũ hơn" tải lại. Cuộn lùi bao xa thì bộ nhớ và DOM vẫn giữ tối đa 500 tin.

## D13. Tìm người, chat mới, quản lý thành viên trên web (Phase 2, 2026-11-29)

- `GET /api/v1/people?q=` tìm người **đang hoạt động trong cùng tổ chức** theo tên hoặc e-mail, bỏ dấu/hoa thường
  (`chat.bc_fold`), không liệt kê chính mình; khách bị từ chối (403). Nguồn tạm là `org.users_cache` nên chỉ thấy người đã
  đăng nhập ít nhất một lần — đủ dùng thật trong lúc chờ danh bạ BlueID (Z1, B3), khi có B3 chỉ đổi nguồn. **Đã đổi (D83,
  2026-12-07):** `org.users_cache` giờ là bản sao cả danh bạ BlueID của tổ chức.
- Web: nút "Chat mới" (một người → chat 1-1 dùng lại nếu đã có; từ hai người → chat nhóm phải có tên), bảng "Người trong
  chat" cho chat nhóm: đổi tên, xoá người, thêm người với lựa chọn chia sẻ lịch sử (không / N ngày / toàn bộ), rời chat.
  Lỗi hiện đúng tiêu đề máy chủ trả (ví dụ chính sách không cho xoá).
- `LikePattern.Contains` dùng chung cho mọi tìm kiếm LIKE từ dữ liệu người dùng (ký tự đại diện là chữ thường).

## D14. Mục tự tạo trong danh sách chat (Phase 2, 2026-11-29)

Nguồn đọc 2026-11-29: [Reorder chats and channels](https://support.microsoft.com/en-us/teams/teams-channels/reorder-chats-and-channels-in-microsoft-teams) ("Create up to 50 sections. Each section can include up to 50
conversations", "Move to", kéo thả trong mục và kéo cả mục), [New chat and channels experience](https://support.microsoft.com/en-us/teams/teams-channels/explore-the-new-chat-and-channels-experience-in-microsoft-teams) (mục chứa cả chat và
kênh; xem Combined/Separate).

- `chat.sections` (người, tên ≤ 100, thứ tự) và `chat.section_items` (mục, người, chat, thứ tự). Mỗi chat của một người ở
  **tối đa một mục** (chỉ mục duy nhất), vì thao tác của Teams là "Move to". Chuyển mục = xoá mềm hàng cũ rồi thêm hàng mới,
  hai lần lưu trong một transaction để chỉ mục không từ chối. Xoá mục: các chat trở về danh sách chung.
- Giới hạn 50 mục/người, 50 chat/mục. Sắp lại mục và chat trong mục bằng danh sách đầy đủ (lệch → 409 `sections_changed`).
- Web: mục "Đã ghim" (tính năng ghim của BlueChat), rồi các mục riêng, rồi "Cuộc trò chuyện". Menu chat có "Chuyển tới
  <mục>", "Bỏ khỏi mục", "Chuyển tới mục mới…"; menu mục có đổi tên, đưa lên/xuống, xoá. Kéo thả và kênh (Phase 3) chưa làm;
  chế độ xem gộp/tách (T-015) chờ có kênh.

## D15. Client S3 tự viết (SigV4 trên BCL) — **chủ sản phẩm có thể chọn AWSSDK.S3 thay thế**

Tệp đính kèm cần kho S3 (Garage, Z5). BlueMail dùng AWSSDK.S3 (Apache-2.0); spec yêu cầu hỏi chủ sản phẩm trước khi thêm
thư viện vào đường xử lý chính, nên BlueChat **không thêm thư viện** mà tự viết client tối thiểu: `SigV4` (chữ ký AWS
Signature Version 4 bằng HMAC-SHA256 của BCL, có vector "get-vanilla" của bộ kiểm thử AWS) và `S3ObjectStore` (đường dẫn
kiểu path-style, ký SHA-256 của mọi thân yêu cầu; PUT/GET/DELETE, multipart). Phép thử chạy với **Garage v2.5.0 thật**
(Testcontainers, cấu hình `deploy/garage/garage.toml`, khởi tạo như `scripts/s3-init.sh`). Đổi sang AWSSDK.S3 chỉ là thay
lớp cài đặt `IObjectStore`.

## D16. Tệp đính kèm: tải lên tus, kiểm byte, quyền tải xuống (Phase 2, 2026-11-29)

- **tus 1.0** (core + creation) tự viết: `POST /api/v1/files` (Upload-Length, Upload-Metadata: conversationId, filename),
  `HEAD` (Upload-Offset), `PATCH` (application/offset+octet-stream, tối đa 64 MB/lần), `OPTIONS`. Byte đến được ghép thành
  phần multipart **8 MiB** trên S3; phần dư lưu thành đối tượng `<key>.tail` nên **nút API nào cũng tiếp tục được**. Mỗi
  PATCH khoá hàng tệp `FOR UPDATE`; lệch offset → 409; **kết nối đứt giữa chừng vẫn lưu phần đã nhận**.
- Hoàn tất: ghép multipart, đọc lại để tính SHA-256 và **xác định loại theo byte đầu** (PNG, JPEG, GIF, WebP, PDF, MP4, WebM,
  MP3, OGG, WAV, Office zip, chữ UTF-8, còn lại octet-stream). **Chặn** tệp thực thi (MZ, ELF, Mach-O) và đuôi chạy được
  (.exe, .bat, .ps1, .js, .msi, .jar…, kể cả khi đổi đuôi thành .png): xoá byte, trạng thái Blocked.
- Giới hạn: 100 MB/tệp trong chat (Z6; chính sách `maxChatFileMegabytes` nâng được) → 413; 10 tệp/tin; một tệp chỉ gửi kèm
  một tin (chỉ mục duy nhất, tranh chấp → 409).
- Tải xuống `GET /api/v1/files/{id}/content`: người tải lên, hoặc thành viên đọc được tin chứa tệp (cửa sổ lịch sử áp dụng).
  Chỉ ảnh/PDF/âm thanh/video an toàn hiển thị inline; còn lại `attachment` + `application/octet-stream`; luôn `nosniff` và
  `Content-Security-Policy: default-src 'none'; sandbox`.
- API bắt buộc `BC_S3_ENDPOINT/ACCESS_KEY/SECRET_KEY` (Gateway không cần). Phép thử dùng Garage thật trong fixture chung.
- Web: client tus tự viết (`web/src/api/tus.ts`, không thêm thư viện): khúc 8 MiB; lỗi mạng/5xx/409 → chờ 1–3–5–10 giây,
  `HEAD` lấy offset máy chủ giữ rồi tiếp; lỗi 4xx khác dừng ngay. Gửi tin: tải từng tệp lên trước rồi gửi tin kèm id; tải
  hỏng thì nháp và tệp vẫn còn để gửi lại. Ảnh an toàn hiện trong tin (tải bằng `fetch` có token → object URL, giải phóng
  khi rời màn hình); tệp khác có nút tải xuống.
- **Dọn**: `FileCleanupWorker` (10 phút/lần, SKIP LOCKED) xoá byte và xoá mềm tệp tải dở quá 1 ngày và tệp đã tải xong nhưng
  không gửi kèm tin nào quá 7 ngày (trừ tệp đang là ảnh nhóm).
- Chưa làm: ảnh thu nhỏ phía máy chủ, xem PDF bằng pdf.js ngay trong chat, quét virus (ngoài spec).

- **Ngoại lệ kiến trúc**: `FilesController` gọi thẳng `FileUploads` thay vì một lệnh MediatR, vì thân `PATCH` là luồng byte
  (tối đa 64 MB) đọc thẳng từ `Request.Body` vào S3 theo từng phần; bọc vào một request MediatR nghĩa là giữ luồng HTTP
  trong một đối tượng lệnh. Controller chỉ đọc/ghi header tus; kiểm quyền, kiểm byte, giới hạn đều ở `FileUploads`
  (Infrastructure) và được phép thử truy cập chéo phủ (`CrossAccessTests`).

## D10. Việc nền: BackgroundService + `FOR UPDATE SKIP LOCKED` thay cho Hangfire — **cần chủ sản phẩm xác nhận**

Spec §1 ghi Hangfire (PostgreSQL) cho việc nền. Nhắc tin khẩn (D7) và hẹn giờ gửi (D8) hiện chạy bằng `BackgroundService`
của .NET, đọc thẳng bảng nghiệp vụ (`chat.urgent_notifications`, `chat.scheduled_messages`) bằng `FOR UPDATE SKIP LOCKED`.
Lý do: hàng nghiệp vụ chính là hàng đợi (không có bản sao trạng thái ở bảng job, sửa/huỷ chỉ là cập nhật một hàng), khoá
hàng cho đúng một lần trên nhiều nút, nhịp 5–10 giây (cron của Hangfire tối thiểu 1 phút), không thêm gói
Hangfire.PostgreSql (LGPL, bên thứ ba). Không thêm thư viện nào. Nếu chủ sản phẩm muốn giữ Hangfire, hai worker này chuyển
sang job Hangfire mà không đổi bảng hay API.

---

## D17. Cảnh báo `npm audit` của react-router-dom 6.30.6 (2026-11-29) — đã nâng lên 7.18.7 (2026-12-12)

`npm audit --omit=dev` báo 2 lỗ hổng mức trung bình, chỉ sửa được bằng react-router 7 (thay đổi phá vỡ):
- GHSA-wrjc-x8rr-h8h6 (chuyển hướng mở bằng dấu `\` trong `<Link>`/`useNavigate`): BlueChat chỉ điều hướng tới đường
  cố định, trừ đường quay lại sau đăng nhập, và đường đó đi qua `safeReturnPath` (`web/src/auth/auth.ts`), vốn từ chối
  `\`, `//`, ký tự điều khiển và mọi thứ không bắt đầu bằng `/`. Không khai thác được.
- GHSA-337j-9hxr-rhxg (`deserializeErrors()` khi hydrate SSR): BlueChat là SPA, không dùng SSR. Không áp dụng.

Đề xuất: giữ 6.30.6 cho tới Phase 14 (hoàn thiện), nâng lên 7.x khi rà bảo mật; nếu chủ sản phẩm muốn nâng ngay thì
việc thay đổi chỉ ở `App.tsx`, `AppShell.tsx`, `Pages.tsx`. Các cờ tương lai v7 (`v7_startTransition`, `v7_relativeSplatPath`) đã bật trong `App.tsx` và trang xem trước (2026-11-29), nên hành vi đã như v7.

**2026-12-12 — đã nâng lên react-router-dom 7.18.7.** `npm audit` báo thêm hai lỗ hổng (công bố 2026-12-01), chỉ sửa ở 7.18.3+:
GHSA-x8j4-g9rr-8j87 / CVE-2026-139998 (mức **cao**, ReDoS trong `matchPath`/`matchRoutes`, có ở chế độ Declarative mà BlueChat
dùng: một liên kết dựng sẵn có thể làm treo thẻ trình duyệt của người bấm) và GHSA-7m2v-44vx-v55w (chuyển hướng mở qua ký tự tab
trong `redirect()`, chỉ chế độ Data/Framework, BlueChat không dùng). Lỗ hổng mức cao vượt điều kiện "giữ tới khi rà bảo mật" ở trên,
nên nâng theo đề xuất của chính mục này. Thay đổi: bỏ prop `future` (v7 đã mặc định như vậy) ở `App.tsx` và `preview/main.tsx`;
typecheck, 497 phép thử vitest, build đều qua; `npm audit --omit=dev` còn 0.

## Z10. Chờ chủ dự án quyết (cập nhật 2026-12-13)

Mỗi dòng một việc; phiên làm việc làm việc khác trong lúc chờ.

- ~~Cổng 5173 cho BlueMail chạy bộ e2e cũ~~ — đã quyết 2026-12-08: BlueMail dùng 5173 từ 23:00 đến 05:00, BlueChat bật lại vite sau đó.
- Tổ chức thứ hai có quản trị viên (tạo tenant mới ở BlueID dev hoặc đặt lại mật khẩu chattest): T-073, T-239, T-213 nhiều tenant.
- Cho phép thao tác có giao diện (`--headed`) trên Teams desktop của chủ dự án, chỉ trong chat "Just me": khoảng 30 mục JM của docs/10.
- Nhiều máy tải để đo 10 000 người xem town hall: T-189.
- BlueID cho dịch vụ đọc danh sách quản trị viên của tổ chức (hiện `admin-role-assignments` chỉ nhận thẻ quản trị ủy quyền): T-053
  "mọi quản trị viên tự làm chủ nhóm toàn tổ chức".
- Chủ nhóm xoá tin của người khác trong kênh (Graph teamMessagingSettings `allowOwnerDeleteMessages`, không nêu mặc định): có làm
  không, và mặc định bật hay tắt (T-059, 2026-12-13).

## Z4 — kết quả (2026-11-25, `sh tests/interop/run-z4.sh`)

| Công cụ | Phiên bản | Kết quả với nguyên mẫu OpenSSL (Linux, 3.0.13) |
|---|---|---|
| Pion | `github.com/pion/webrtc/v4` v4.2.29 | connected; DTLSv1.2 ECDHE-ECDSA-AES128-GCM-SHA256; AEAD_AES_128_GCM; gói SRTP mở được. Cũng connected dưới netem mất 10 % + trễ 150 ms |
| aiortc | 1.16.0 | như Pion, cả mạng sạch lẫn netem |
| tshark | 4.0.17 | 20 gói STUN/DTLS (hai chiều) và mọi gói do máy chủ gửi: **0** gói hỏng. Bắt tay đầy đủ hai chiều có chứng chỉ: máy chủ gửi 2/11/12/13/14, máy khách 1 rồi 11/16/15 |
| coturn / turnutils | 4.6.1 | `turnutils_uclient` với coturn: 0 % mất — sẵn sàng làm đối chứng cho `BlueChat.Turn` ở Phase 5 |
| tc netem | iproute2 6.1.0 | chạy được trong container `tools` (`cap_add: NET_ADMIN`) |

Ghi chú: thân gói SRTP/SRTCP đã mã hoá nên tshark không đánh giá được; nó gắn cờ "malformed" cho phần mã hoá RTCP
của Pion. Phép kiểm vì thế chỉ chấm STUN/DTLS (hai chiều) và gói do máy chủ của mình gửi. Phase 5 sẽ cho tshark khoá
SRTP để chấm cả RTP/RTCP sau giải mã.

Kết luận Z4: khung kiểm thử media chạy; nguyên mẫu DTLS bắt tay được với **bốn** cài đặt độc lập (Chrome, Firefox,
Pion, aiortc).

---

## Tình trạng 2026-11-25 (tạm dừng theo chủ sản phẩm)

Chủ sản phẩm yêu cầu **tạm dừng đến khi BlueID xong**. Khi BlueID có `docs/05-hop-dong-tich-hop.md`: đối chiếu B1–B9 (mục Z1)
rồi sửa `src/BlueChat.Infrastructure/Identity/BlueId.cs` (tên claim, audience) — đó là chỗ duy nhất phụ thuộc hợp đồng.
**2026-11-29:** BlueID đã xong, hợp đồng 1.15 đã đối chiếu (mục Z1, yêu cầu R1–R6 gửi BlueID). Tích hợp khi gói
`BlueID.AspNetCore` được phát hành.

| Phần | Tình trạng |
|---|---|
| Phase 0 | Z3–Z9 xong; Z1 xong (BlueID tích hợp qua `BlueID.AspNetCore` 1.26, D32); Z2 chưa quyết. Cập nhật 2026-12-08 |
| Phase 5 (làm trước) | Xong: thư viện media + vòng lặp trình duyệt (docs/07) |
| Phase 1 — backend | Xong, đã commit: Domain, Infrastructure (BC_*, DbContext + bộ lọc tenant đóng mặc định, xoá mềm, chặn ghi chéo tenant, nhật ký chuỗi băm, i18n en/vi, Serilog, health), Application (MediatR 12.5.0: /me, cài đặt, kiểm chuỗi nhật ký), Api (khuôn trả, RFC 7807 có code, RequirePermission/SelfGuarded + phép thử quét), migration `Initial` (unaccent, pg_trgm). Phép thử tích hợp 21/21, Gateway 9/9 |
| Phase 1 — Gateway | Xong, đã commit: hai nút, mỗi sự kiện tới đúng mọi phiên của đúng người đúng một lần, cắt phiên theo lệnh, giới hạn kết nối |
| Phase 1 — giao diện web (`web/`) | Khung React đã dựng: i18n, RTL, thiết lập giao diện, PWA shell và bản xem trước cục bộ; Vitest 76/76 và Playwright smoke xác nhận không có đường đăng nhập khi BlueID chưa cấu hình. Luồng đăng nhập thực vẫn chờ BlueID. |
| Phase 1 — Docker Compose (`deploy/`, `scripts/`) | Đã dựng và kiểm qua stack cô lập: PostgreSQL, Valkey, Garage, test issuer, API, Gateway, web và Caddy đều healthy; `/config.json` và `/health/ready` trả 200, negotiate Gateway không token trả 401. Test issuer chỉ dành cho CI/E2E trước khi BlueID có. |
| Phase 1 — nghiệm thu "đăng nhập được" | Xong với BlueID dev (chạy được từ 2026-11-30; nghiệm thu từ 2026-12-07): mọi nhóm nghiệm thu `tests/phase0/accept` đăng nhập bằng BlueID qua giao diện thật |
| Phase 3 — nhóm và kênh | Xong phần làm được trước BlueID (2026-11-30; D18–D23): nhóm, thành viên, quyền, mã nhóm, đề nghị thêm người, lưu trữ/xoá nhóm, ảnh, nhãn, tạo từ nhóm khác và từ mẫu (T-051); kênh chuẩn/riêng tư/chia sẻ trong tenant kèm lời mời nhóm (T-072); bài đăng, luồng, thông báo, đăng chéo, điều tiết, tệp, ghi chú; nhắc người/@nhóm/@kênh/nhãn và cài đặt (T-035, T-036, T-061); emoji riêng của tổ chức (T-062). Còn lại vì phụ thuộc: nhóm toàn tổ chức (T-053, chờ danh bạ BlueID), quyền khách (T-060, Phase 11), theo dõi kênh/mức thông báo (T-082, Phase 4), tab trang web và ứng dụng (T-085, T-086, Phase 9–10), họp kênh (T-088, Phase 7), kênh liên tenant (T-073, Phase 11), giao diện quản trị mẫu và emoji (Phase 11). Đối chiếu trên Teams desktop cho nhóm/kênh chưa làm được vì chỉ được dùng chat "Just me"; cần chủ sản phẩm đóng vai người thứ hai |
| Phase 4 — hoạt động, thông báo, hiện diện, tìm kiếm, tệp | Xong (2026-12-08: T-090–T-123 là Xong; nghiệm thu activity, search, files ở hai cỡ). Lát đầu (D24–D29, 2026-11-30): dòng hoạt động (T-090–T-092), Web Push tự viết (T-093), thông báo trong ứng dụng và âm báo (T-094), giờ yên lặng (T-095), thông báo theo kênh và theo dõi bài (T-082, T-096), thư hoạt động bị bỏ lỡ qua SMTP tự viết (T-097), trạng thái hiện diện (T-100–T-106), tìm kiếm chung (T-110–T-113), màn hình Tệp (T-123). Lúc đó còn lại (đã làm sau): lệnh gõ tắt (T-114), phiên bản/đổi tên/xoá tệp (T-122), xem trước văn bản (T-121), trạng thái tự động khi gọi/họp (Phase 6–7) |
| Phase 2 — chat | Xong (2026-12-08: mọi dòng T-001–T-049 của bảng đối chiếu là Xong, nghiệm thu chat-a/b/c ở hai cỡ). Lịch sử: chat với chính mình, 1-1, nhóm; thêm người có chia sẻ lịch sử, xoá người theo chính sách, rời chat, đổi tên, tin hệ thống (D2); đồng bộ theo sequence, gửi lặp idempotent, đã đọc, đang gõ. Sửa/xoá/khôi phục, cảm xúc, đồng bộ theo số thay đổi (D3). Ghim, ẩn, tắt thông báo, đánh dấu chưa đọc, lọc (D4). Trả lời trích dẫn, chuyển tiếp, ghim tin, lưu tin (D5); đã gửi/đã xem (D6); nháp, quan trọng, khẩn (D7); hẹn giờ gửi (D8); thân tin giàu định dạng và nhắc tên (D9); xem trước liên kết (D11); nghiệm thu mất/trùng/thứ tự (P2-52). Cửa sổ tin, đồng bộ client, tìm trong chat (D12); tìm người, chat mới, quản lý thành viên trên web (D13); mục tự tạo (D14). Tệp đính kèm qua tus + S3 tự viết (D15, D16); ảnh xem trước liên kết qua kho BlueChat (D11); khoá theo người cho ghim, mục, nháp; bảy vòng rà soát độc lập và fuzz (HTML, đầu vào thô, thân JSON, đồng thời; docs/08 BUG-008..055). Phép thử tích hợp 195/195 (cả solution 634/634), Vitest 174/174, Playwright 35 passed (Chromium + Firefox 1366×768, mobile 375×812), Lighthouse trợ năng 100 (2026-11-29). **Chờ chủ sản phẩm**: xác nhận D10 (BackgroundService thay Hangfire) và D15 (S3 tự viết hay AWSSDK.S3); nghiệm thu với BlueID thật; đối chiếu trên Teams desktop |
| Phase 6–8 — gọi, họp, ghi hình (cập nhật 2026-12-06) | Xong phần làm được: SFU, cuộc gọi, cuộc họp đầy đủ (D33–D47), ghi hình + trình phát, điểm danh, tổng kết; khách không tài khoản. Nghiệm thu 50 người với trình duyệt thật hoãn tới khi có máy đủ RAM (D39) |
| Phase 9–11 — thẻ, ứng dụng, quản trị, tuân thủ (2026-12-06) | Xong: thẻ, thăm dò, tab web, webhook đến/đi, chính sách (nhắn tin, họp, gọi, sự kiện, khách, nhóm), báo cáo, chất lượng cuộc gọi, kiểm toán, lưu giữ, giữ pháp lý, eDiscovery, rào chắn, DLP, khách và quyền khách (D48–D59, D63–D67). Sau đó (tới 2026-12-08) đã làm thêm khi BlueID có: ứng dụng của tổ chức, tab SSO, API công khai, mời khách, truy cập bên ngoài, chat và kênh liên tenant (D85–D92). Còn chờ: nghiệm thu với tổ chức thứ hai (T-073, T-239), xem Z10 |
| Phase 12 — quy mô (2026-12-06) | Xong: nhiều nút, ghép tầng SFU (40 người xem đo bằng trình duyệt thật), webinar, town hall, phép thử tải chat/gateway có số đo (D60–D62, D68). Chưa đo ở quy mô nghìn người (cần nhiều máy tải) |
| Phase 13 — desktop (2026-12-06) | Windows xong (D69): WebView2, thông báo, khay, tự khởi động, `bluechat:`, phím tắt tắt mic, tự cập nhật ký ECDSA. macOS cần máy Mac |
| Phase 14 — hoàn thiện (2026-12-06) | Xong: tài liệu 01, 02, 05 (sinh từ API), dữ liệu mẫu (D70), nghiệm thu sao lưu/phục hồi trên stack đầy đủ (docs/03), rà an ninh các phần mới (BUG-074, giới hạn đăng ký webinar). Còn: rà bảng đối chiếu Teams lần cuối (cần Teams desktop), nghiệm thu với BlueID thật |

## D18. Nhóm, thành viên và kênh chuẩn (Phase 3, lát 1, 2026-11-29)

Chủ sản phẩm (2026-11-29) cho bắt đầu Phase 3 trước khi tích hợp BlueID; như Phase 2, phép thử dùng bộ phát thẻ thử nghiệm.

- Bảng `team.teams`, `team.team_members`, `team.channels` (đặc tả mục 5). Rời nhóm hay bị xoá khỏi nhóm là xoá mềm dòng
  thành viên; vào lại thì thêm dòng mới. Một người chỉ có một dòng thành viên sống mỗi nhóm (chỉ mục duy nhất).
- Mọi thay đổi thành viên và kênh của một nhóm chạy lần lượt (khoá advisory theo nhóm), nên số chủ nhóm, giới hạn và tên
  kênh luôn đúng. Tên kênh sống là duy nhất trong nhóm, không phân biệt hoa thường (chỉ mục biểu thức
  `ux_channels_team_name`); thêm luật của Microsoft: tên của kênh đã xoá giữ trong 30 ngày.
- Nhóm luôn có ít nhất một chủ nhóm: chủ nhóm cuối cùng không rời được, không tự hạ vai trò được (`team_last_owner`).
  Microsoft không nói rõ trường hợp này trong trang đã đọc; đây là lựa chọn của BlueChat, cần đối chiếu trên Teams.
- Thành viên thường không thêm người (Microsoft: chỉ chủ nhóm thêm; người khác "submit a request" — T-056, lát sau).
- Nhóm toàn tổ chức chưa tạo được (`team_visibility_invalid`): cần danh bạ BlueID để tự thêm mọi người (Z1, B3). **Đã làm: D84.**
- Khách: vai trò `Guest` có trong mô hình nhưng chỉ đến từ tài khoản khách của BlueID (Z1, B4 và yêu cầu R1).
- Quyền thành viên với kênh (`MembersCanCreateUpdateChannels`, `MembersCanDeleteRestoreChannels`) mặc định bật; chính sách
  Teams `AllowCreateTeams` (mặc định bật) chặn tạo nhóm.
- Thêm 2026-12-12/13 (T-059): "Thêm và gỡ ứng dụng" (`MembersCanAddRemoveApps`, Graph `allowAddRemoveApps`), "Sửa tin của mình" và
  "Xoá tin của mình" trong kênh của nhóm (`MembersCanEditMessages`, `MembersCanDeleteMessages`, Graph teamMessagingSettings
  `allowUserEditMessages` / `allowUserDeleteMessages`, cập nhật 2024-11-21, đọc 2026-12-13). Graph không nêu mặc định: cả ba bật
  như hành vi trước đó. Áp cho thành viên và khách, không cho chủ nhóm (người đặt); chính sách nhắn tin vẫn áp cho mọi người; tin của
  bot không bị (bot sửa tin của nó theo D91). `allowOwnerDeleteMessages` (chủ nhóm xoá tin của mọi người) chưa làm: Graph không nêu
  mặc định, mà cho chủ nhóm xoá tin người khác là quyền mới cần quyết định riêng.
- Độ dài tên nhóm 256 và tên kênh 50 ký tự là lựa chọn của BlueChat (Microsoft không ghi).
- Sự kiện realtime `team.changed` (`teamId`) tới mọi thành viên và người vừa bị xoá/vừa rời; client tải lại nhóm.
- Chưa có trong lát này: bài đăng trong kênh (lát 2, dùng `chat.conversations` kiểu `ChannelThread` qua `IMessageStore`),
  kênh riêng tư/chia sẻ, mẫu nhóm, mã tham gia, yêu cầu tham gia, lưu trữ/xoá nhóm, nhãn, giao diện web.

## D19. Bài đăng trong kênh (Phase 3, lát 2, 2026-11-29) — **máy chủ và web cơ bản xong**

Theo mô hình dữ liệu của đặc tả (mục 5): mỗi bài đăng là một `chat.conversations` kiểu `ChannelThread` có `team_id`,
`channel_id`, `root_message_id`; tin số 1 là bài, các tin sau là trả lời. Mọi tin vẫn đi qua `IMessageStore` (sequence,
idempotent, sửa/xoá/cảm xúc, lịch sử phiên bản), không viết đường ghi thứ hai.

- **Quyền** lấy từ tư cách thành viên nhóm (kênh chuẩn), không từ danh sách thành viên của conversation: nhóm 25 000
  người × nhiều bài không thể có một dòng `conversation_members` cho mỗi người mỗi bài. Dòng thành viên của bài được tạo
  **lười** (khi người đó đăng, trả lời, thả cảm xúc hoặc đọc) để giữ vị trí đọc, `HistoryFromSequence = 0`.
- **Rời/bị xoá khỏi nhóm**: mọi dòng thành viên bài của nhóm đó của người ấy được đánh dấu rời trong cùng giao dịch; API
  kênh kiểm thành viên nhóm **trước** mọi thao tác.
- **API chat không nhận bài kênh**: danh sách chat, trang tin, tìm kiếm, ghim, chuyển tiếp… của `/api/v1/chats` loại
  `ChannelThread` (trả `conversation_not_found`), để dòng thành viên lười không mở đường đọc vòng qua nhóm. Có phép thử
  quét: mọi handler chat đọc conversation đều lọc loại này.
- **API** `/api/v1/teams/{teamId}/channels/{channelId}/posts`: danh sách bài mới nhất trước (phân trang theo hoạt động
  gần nhất), tạo bài (tiêu đề tuỳ chọn + thân giàu định dạng như chat), trả lời, sửa/xoá/khôi phục, cảm xúc — mỗi thao
  tác gọi `IMessageStore` sau khi kiểm thành viên nhóm và tạo dòng thành viên lười.
- **Realtime**: `IMessageStore` vẫn báo cho thành viên của bài; thêm sự kiện gọn `channel.activity` (`teamId`,
  `channelId`, `conversationId`, `sequence`) tới mọi thành viên nhóm (`PublishManyAsync`), không mang thân tin (BUG-056).
- **Đã làm (máy chủ)**: chốt chặn `ChannelThreadGuard` cho mọi request chat và tệp có `ConversationId`; danh sách chat loại bài kênh; bài, trả lời, sửa, xoá/khôi phục, cảm xúc; đăng lặp cùng `clientMessageId` trả bài cũ; bài bị từ chối không để lại bài rỗng; rời/bị xoá khỏi nhóm đóng các dòng thành viên bài, vào lại thì mở lại. Phép thử quét mọi route chat có `{conversationId}` với mã bài kênh (đã bắt được tab Tệp chưa được chặn).
- **Giới hạn hiện tại**: bài chưa có tệp đính kèm; nhắc tên chỉ ghi người đã có dòng thành viên trong bài; tải tệp lên (tus) với mã bài kênh vẫn nhận nhưng không gắn được vào đâu và bị dọn như tệp mồ côi.
- **Chưa đối chiếu** với Teams: bố cục bài đăng mới nhất (tiêu đề, "trả lời" mở luồng, sắp theo hoạt động mới), bố cục
  luồng (T-078), thông báo kênh (T-079), điều tiết (T-081). Đọc tài liệu Microsoft hiện hành trước khi làm từng mục.


## D20. Kênh chia sẻ trong tenant (T-072) — **đã làm**

Nguồn: learn.microsoft.com/en-us/microsoftteams/shared-channels (cập nhật 2026-02-20, đọc 2026-11-29) và hai trang hỗ trợ
"share a channel with people / with a team" (đọc 2026-11-29).

- Chỉ chủ nhóm tạo kênh chia sẻ; người tạo là chủ kênh. Chủ kênh thêm **bất kỳ ai trong tổ chức** (không cần ở nhóm mẹ);
  người khác trong nhóm mẹ không thấy kênh. Chủ nhóm mẹ thấy tên mọi kênh chia sẻ và xoá được, nhưng không thấy bài, tệp,
  danh sách người nếu không ở trong kênh. Không đổi loại kênh, không chuyển nhóm; xoá khôi phục trong 30 ngày kèm cả quyền
  thành viên. Lưu trữ nhóm mẹ thì bỏ các lượt chia sẻ cho nhóm khác.
- Chia sẻ cho nhóm: nhóm mình làm chủ thì có hiệu lực ngay; nhóm khác thì mời chủ nhóm đó, họ nhận trong 14 ngày, rồi chủ
  kênh duyệt trong 14 ngày.
- **Thiết kế BlueChat**: kênh `Type = Shared` dùng `team.channel_members` cho người được thêm trực tiếp (không cần là thành
  viên nhóm mẹ) và `team.channel_shares` (kênh, nhóm nhận, trạng thái Invited/Accepted/Active, hạn) cho chia sẻ cho nhóm.
  Quyền đọc/ghi một kênh chia sẻ = thành viên trực tiếp **hoặc** thành viên của một nhóm nhận đang Active — tính ở **một chỗ**
  (`ChannelReaders`) mà bài, tệp, ghim, điều tiết, tải tệp đều gọi, thay cho kiểm "thành viên nhóm mẹ" hiện nay.
- Danh sách: người được thêm trực tiếp mà không ở nhóm mẹ thấy nhóm mẹ trong danh sách chỉ với kênh đó; thành viên nhóm nhận
  thấy kênh dưới nhóm của mình, có dấu chia sẻ.
- Phép thử bắt buộc: quét mọi route kênh với người ngoài kênh (như `No_chat_route_opens_a_channel_post`) để không lộ kênh.

## D21. Mẫu nhóm (T-051)

- Nguồn: Microsoft Learn "Get started with Teams templates in the admin center" và "Get started with Teams templates"
  (cập nhật 2026-02-04, đọc 2026-11-30). Mẫu gồm tên, mô tả, riêng tư/công khai, cài đặt nhóm và tối đa 15 kênh chuẩn;
  không mang thành viên, ảnh nhóm, tệp, nội dung, cài đặt kênh; không tạo kênh riêng tư/chia sẻ.
- Mẫu dựng sẵn là **của BlueChat** (Dự án, Sự kiện, Bàn hỗ trợ, Tiếp nhận nhân sự), lời lẽ tự viết, không chép danh sách mẫu
  hay kênh của Microsoft. Tên lấy từ tài nguyên máy chủ theo `Accept-Language` (middleware đặt `CurrentUICulture`; định
  dạng số/ngày vẫn bất biến). Mẫu dựng sẵn không lưu trong CSDL nên không cần `tenant_id`.
- Mẫu riêng của tenant ở `team.templates`; quản trị viên (quyền `chat.admin.teams.templates.edit`) tạo, sửa, xoá, tạo từ
  một nhóm có sẵn (kênh chuẩn trừ kênh đầu, cài đặt, riêng tư/công khai). Mỗi thay đổi ghi nhật ký kiểm tra.
- Giao diện quản trị mẫu (2026-12-13): mục "Mẫu nhóm" trong trang Quản trị (`TemplatesAdmin`) — danh sách (mẫu có sẵn chỉ
  xem), tạo/sửa (tên, mô tả, riêng tư/công khai, kênh mỗi dòng một), xoá, tạo từ nhóm có sẵn; sửa giữ nguyên cài đặt đã lưu của mẫu.
- Chính sách mẫu (2026-12-13): khoá `hiddenTeamTemplates` (tối đa 100 id, không trùng) trong chính sách Nhóm, gán cho người
  hay nhóm như mọi chính sách. Microsoft Learn "Manage templates policies"
  (https://learn.microsoft.com/en-us/microsoftteams/templates-policies, cập nhật 2026-12-09, đọc 2026-12-13): mỗi chính sách
  chọn mẫu hiện/ẩn, "Any new templates are visible by default", tối đa 100 mẫu ẩn. Teams để nó thành loại chính sách riêng;
  BlueChat gộp vào chính sách Nhóm để khỏi thêm một loại. `GET /teams/templates` bỏ mẫu bị ẩn; tạo nhóm từ mẫu bị ẩn trả
  `team_template_hidden` (403); `?all=true` (người giữ mẫu hoặc xem chính sách) trả mọi mẫu.
- Tạo mẫu từ mẫu khác (2026-12-13): nút "Nhân bản" trên mọi mẫu, kể cả mẫu có sẵn, mở biểu mẫu mẫu mới đã điền kênh, cài
  đặt, riêng tư của mẫu gốc; lưu thành mẫu của tổ chức (không cần API riêng).
- Chưa có: ứng dụng và tab trong mẫu. Mẫu không tạo nhóm toàn tổ chức (D84: chỉ tạo từ đầu).

## D22. Nhắc tên trong kênh: người, @nhóm, @kênh, nhãn (T-035, T-036, T-061)

- Nguồn: Microsoft Support "Use @mentions to get someone's attention in Microsoft Teams" (đọc 2026-11-30, trang không ghi
  ngày): "@<team name> to notify everyone on that team", "@<channel name> to notify everyone in that channel", "A team owner
  must first enable these features"; Microsoft Learn "Manage tags" (cập nhật 2026-10-07): khi nhãn có người thì "can be used
  in @mentions by anyone on the team", nhãn dùng được cả trong kênh riêng tư và chia sẻ.
- Trang Microsoft không ghi giá trị mặc định, cũng không nói chủ nhóm có bị chặn khi tắt hay không. BlueChat suy ra từ câu
  "A team owner must first enable": chủ nhóm luôn dùng được @nhóm/@kênh; thành viên chỉ dùng được khi chủ nhóm bật
  (`membersCanMentionTeam`, `membersCanMentionChannel`, mặc định tắt). Cần đối chiếu lại khi có người thứ hai trên Teams.
- Bài kênh nhắc được **người đọc kênh** (`ChannelReaders.UserIds`), không chỉ người đã có trong luồng bài. Trước đây nhắc
  một đồng nghiệp chưa từng trả lời bài thì nhắc đó bị bỏ (lỗi đã sửa ở đây). Trong kênh không có @everyone (chỉ có trong chat).
- @nhóm chỉ có trong kênh chuẩn; ở kênh riêng tư hay kênh chia sẻ, người đọc kênh khác với người trong nhóm nên không có.
  Nhắc nhóm không được phép thì máy chủ để lại thành chữ thường; nhắc nhóm luôn hiện tên nhóm, kênh hoặc nhãn hiện tại.
- Thông báo cho người được nhắc thuộc Phase 4 (Hoạt động). Ở đây chỉ lưu nhắc tên (`kind` team/channel/tag kèm `targetId`).
- Đăng chéo vẫn chỉ gửi chữ (mỗi kênh có người đọc riêng, nên nhắc tên không chuyển qua được).

## D23. Emoji riêng của tổ chức (T-062)

- Nguồn: Microsoft Learn "Custom emojis in Microsoft Teams" (cập nhật 2026-10-07, đọc 2026-11-30). Mọi người trong tenant
  đều thấy; tối đa 5 000 emoji mỗi tenant; mặc định ai cũng tải lên được, còn chỉ quản trị viên được xoá; tenant có công tắc
  "use custom emojis"; chính sách nhắn tin có "Upload custom emojis" và "Delete custom emojis".
- Ánh xạ: công tắc tenant là `allowCustomEmojis` của chính sách nhắn tin Global. Chính sách BlueChat tính theo từng người,
  nên công tắc này cũng chặn được theo người. Tải lên là `allowUploadCustomEmojis` (mặc định bật). Xoá là
  `allowDeleteCustomEmojis` (mặc định tắt), hoặc quyền quản trị `chat.admin.emojis.delete` có sẵn trong TenantAdmin. Mỗi
  lần xoá ghi nhật ký kiểm tra.
- Microsoft không nêu luật ảnh hay luật tên, nên BlueChat tự đặt: PNG, GIF, JPEG hoặc WebP, nhận diện theo byte đầu của tệp
  chứ không tin loại tệp client gửi; tối đa 256 KB; tên 2–32 ký tự gồm a-z, 0-9, `_`, `-`, không trùng trong tenant; hiện
  là `:tên:`. Ảnh lưu trong kho đối tượng của BlueChat và chỉ phục vụ cho người cùng tenant.
- Dùng trong cảm xúc (chat và kênh) với khoá `custom:<id>`. Emoji đã xoá thì mất khỏi bảng chọn và không thả mới được,
  nhưng cảm xúc cũ vẫn hiện ảnh và vẫn gỡ được (Microsoft chỉ nói xoá "may take up to 24 hours to reflect").
- Sửa luôn: cảm xúc trong kênh trước đây nhận mọi chuỗi; giờ cả chat lẫn kênh dùng chung một luật (một emoji Unicode, hoặc
  một emoji riêng còn tồn tại).
- Chưa có: chèn emoji riêng vào nội dung tin (cần sanitizer nhận ảnh nội tuyến), sticker hoặc meme, và giao diện quản trị
  công tắc (Phase 11).

## D24. Dòng hoạt động (Phase 4, lát 1: T-090, T-091, T-092)

Chủ sản phẩm cho bắt đầu Phase 4 trước BlueID (2026-11-30); như Phase 2–3, phép thử dùng bộ phát thẻ thử nghiệm.

- Nguồn: Microsoft Support "Explore the Activity feed in Microsoft Teams" và "Catch up with and manage badge count activity"
  (đọc 2026-11-30, trang không ghi ngày). Loại hoạt động: "@mentions of you", "@team mentions", "@channel mentions", "replies
  to your posts", cảm xúc, "You were added to a team", "You were made a team owner". Bộ lọc: Unread, @Mentions, Tag mentions,
  Replies, Reactions. Có "Mark all as read". Mục được giữ "for 30 days". Số trên biểu tượng là "the number of new activity
  items since your last visit" và "clears when you navigate to the activity app".
- Bảng `activity.items` (mỗi người nhận một dòng). Dòng được ghi **trong cùng giao dịch** với thứ gây ra nó (tin nhắn, sửa
  tin, cảm xúc, thêm vào nhóm, đổi vai trò); sự kiện `activity.new` chỉ gửi sau khi commit (`ActivityFeed`).
- Người nhận:
  - Nhắc người: chỉ khi người đó đọc được nơi đó.
  - @everyone: thành viên chat.
  - @nhóm: thành viên nhóm.
  - @kênh: người đọc kênh.
  - Nhãn: người trong nhãn có đọc được kênh.
  - Một người bị nhắc nhiều cách thì chỉ nhận một mục, theo lý do cụ thể nhất: người > nhãn > kênh > nhóm > mọi người.
  - Sửa tin chỉ báo cho người mới được nhắc.
  - Trả lời bài kênh báo cho tác giả bài.
  - Cảm xúc chỉ báo một lần cho mỗi (người thả, tin, emoji).
  - Không bao giờ báo cho chính mình.
- Mục chỉ hiện khi người nhận **còn đọc được** nơi nó trỏ tới (lọc ngay trong truy vấn): tin chưa bị xoá; với kênh thì qua
  `ChannelReaders`; với chat thì còn là thành viên, tính từ chỗ lịch sử của họ bắt đầu; với nhóm thì còn trong nhóm. Rời đi
  thì mục mất, quay lại thì hiện lại. Sau 30 ngày mục bị xoá hẳn (`ActivityCleanupWorker`).
- Số đếm là số mục chưa đọc mới hơn lần mở dòng hoạt động gần nhất (`activity.seen`). Đọc từng mục, đánh dấu chưa đọc và
  đọc hết là thao tác riêng.
- Web: mở trang thì xoá số đếm; chọn một mục thì đánh dấu đã đọc; nút "Mở tới nơi đó" đưa tới chat (nhảy tới đúng tin) hoặc
  bài kênh (mở hết trả lời) hoặc nhóm.
- Chưa có:
  - Cuộc gọi nhỡ (Phase 6), mời họp (Phase 7), ứng dụng (Phase 10).
  - Kênh theo dõi và mức thông báo (T-082/T-096).
  - Gộp nhiều cảm xúc thành một mục.
  - Web Push, giờ yên lặng, thư tóm tắt (các lát sau của Phase 4).

## D25. Trạng thái hiện diện (Phase 4, lát 2: T-100–T-106)

- Nguồn: Microsoft Learn "User presence in Teams" (presence-admins, cập nhật 2026-07-28, đọc 2026-11-30) và Microsoft
  Support "Change your status in Microsoft Teams", "Set your status message in Microsoft Teams" (đọc 2026-11-30).
- Trạng thái người dùng tự chọn: Available, Busy, Do not disturb, Be right back, Appear away, Appear offline. Thời hạn mặc
  định khi không chọn: Appear offline là "Indefinitely", Busy/DND "For 1 day", các trạng thái khác "For 7 days".
- Cách tính:
  - Nhiều thiết bị: "the device where they were active most recently determines their presence".
  - Thiết bị đang được dùng thì Sẵn sàng; thiết bị nhàn rỗi thì Đi vắng; không thiết bị nào mở thì Ngoại tuyến.
  - Trạng thái tự chọn chỉ được hạ mức sẵn sàng, không được nâng ("a more available status will not override a less
    available status"). Thứ tự từ sẵn sàng nhất của Microsoft: Available, Busy, In a meeting, In a call, Do not disturb,
    Be right back, Away, Offline.
  - "Appear offline" luôn hiện là Ngoại tuyến.
- Lưu trữ:
  - Hoạt động sống của từng thiết bị nằm trong Valkey (hash theo người, TTL 90 giây). Nhịp tim 30 giây một lần, và gửi
    ngay khi người dùng chuyển giữa đang dùng và nhàn rỗi.
  - Những gì người dùng tự đặt (trạng thái kèm hạn, lời nhắn, vắng mặt, danh sách ưu tiên) ít khi đổi, nên nằm ở
    `presence.settings` trong PostgreSQL. Như vậy đúng yêu cầu "không ghi PostgreSQL mỗi lần đổi" cho phần tự động.
- Giá trị BlueChat tự đặt vì Microsoft không ghi:
  - Nhàn rỗi sau 5 phút không có thao tác, hoặc khi tab bị ẩn (Microsoft chỉ viết "a few minutes").
  - Lời nhắn trạng thái và lời nhắn vắng mặt tối đa 280 ký tự.
  - Danh sách ưu tiên tối đa 100 người.
- Thời gian thực:
  - Ai hỏi trạng thái của một người thì được báo thay đổi trong 2 phút (sorted set trong Valkey).
  - Web hỏi lại mỗi 60 giây, vì khi một thiết bị đóng thì không có sự kiện nào phát ra.
  - Chỉ trả về người cùng tổ chức.
- Danh sách ưu tiên mới được lưu. Tác dụng của nó (thông báo và cuộc gọi vẫn qua được khi đang Không làm phiền) sẽ có cùng
  Web Push (lát sau) và cuộc gọi (Phase 6). Trạng thái tự động Đang gọi, Đang họp, Đang trình bày đến ở Phase 6–7.
- Đang trình bày (T-101, 2026-12-06): nút media ghi `bc:media:screens:{call}:{node}` (ai có luồng chia sẻ màn hình đang chảy)
  cùng nhịp 5 giây với danh sách người; lượt quét ghi cờ `presenting` trên đoạn điểm danh đang mở và báo người theo dõi hỏi
  lại. Learn presence-admins (cập nhật 2026-07-28, đọc 2026-12-06): "Presenting" do ứng dụng đặt, cùng dấu với Do not
  disturb, nên BlueChat hiện Không làm phiền kèm hoạt động "Đang trình bày" (thắng Đang họp/Đang gọi). Trang không nói việc
  tắt thông báo khi trình bày: thông báo đẩy vẫn chỉ theo Không làm phiền người đó tự đặt. Người tự đặt Không làm phiền hoặc
  Hiện là ngoại tuyến không lộ hoạt động.
- Trạng thái tự đặt khi đang gọi hay họp (BUG-149, 2026-12-08): Learn presence-admins (cập nhật 2026-07-28, đọc 2026-12-08)
  viết "Users in a call or in a meeting can select any status, and it lasts during the call or the meeting. Otherwise, users
  can select any status that is less available than the automatically calculated status". Vì vậy trong lúc có hoạt động
  (đang gọi, đang họp theo phòng hay theo lịch, đang trình bày), trạng thái tự đặt nào cũng là thứ người khác thấy, kể cả
  Sẵn sàng, và hoạt động không hiện kèm; bỏ đặt thì quay về hoạt động. Ngoài lúc đó quy tắc chỉ hạ mức ở trên vẫn giữ.

## D26. Thông báo đẩy Web Push (Phase 4, lát 3: T-093)

- Chuẩn: RFC 8030 (giao thức push), RFC 8291 (mã hoá tin) trên lớp mã hoá nội dung "aes128gcm" của RFC 8188, RFC 8292 (VAPID).
  Tự viết, chỉ dùng mật mã của .NET: ECDH P-256, HMAC-SHA-256 (HKDF), AES-128-GCM, ECDSA P-256 (ES256). Mỗi tin là một bản
  ghi 4 096 byte, nên phần nội dung tối đa 3 993 byte. Mỗi tin có khoá ECDH và salt mới.
- Kiểm chứng:
  - `WebPushCryptoTests` khớp đúng từng byte với giá trị mẫu ở Phụ lục A của RFC 8291.
  - `WebPushTests` đóng vai trình duyệt: tự tạo khoá, giải mã theo RFC 8291 phía trình duyệt, và kiểm chữ ký VAPID của
    những gì một dịch vụ push giả nhận được.
- Đăng ký:
  - Bảng `push.subscriptions`, mỗi trình duyệt một dòng, tối đa 20 dòng mỗi người.
  - Một endpoint đăng ký lại thì thay khoá cũ. Dịch vụ push trả 404/410 thì xoá đăng ký đó.
  - **Chống SSRF:** máy chủ chỉ gửi tới các dịch vụ push mà trình duyệt dùng. Đó là các host có hậu tố fcm.googleapis.com,
    push.services.mozilla.com, notify.windows.com hoặc push.apple.com, chỉ qua https, cổng mặc định. Endpoint khác bị từ
    chối ngay lúc đăng ký. `BC_PUSH_ALLOWED_ORIGINS` thêm được origin khác, dùng cho phép thử.
- Gửi:
  - Bảng `push.messages` là outbox, ghi cùng giao dịch với mục hoạt động hoặc tin chat gây ra nó.
  - Worker lấy việc bằng `FOR UPDATE SKIP LOCKED`, thử tối đa 3 lần, bỏ tin sau 1 giờ.
  - Tin chat gửi cho các thành viên khác chưa tắt tiếng chat; người đã nhận qua dòng hoạt động (nhắc tên) không nhận thêm.
    Bài kênh chỉ thông báo qua dòng hoạt động.
  - Không gửi khi người nhận đang dùng BlueChat (có thiết bị đang hoạt động), vì họ đã thấy trong ứng dụng.
  - Không gửi khi người nhận đang Không làm phiền, trừ khi người gửi nằm trong danh sách ưu tiên (T-105).
  - Nội dung thông báo theo ngôn ngữ của người nhận (cài đặt cá nhân, không có thì lấy mặc định của tenant), gồm tiêu đề,
    đoạn đầu của tin, và đường dẫn mở tới đúng chat, bài kênh hoặc nhóm.
- Cấu hình: thiếu `BC_VAPID_PRIVATE_KEY` thì push tắt và API báo `enabled=false`. `BC_VAPID_SUBJECT` mặc định là địa chỉ web.
- Web:
  - `sw.js` hiện thông báo; bấm vào thông báo thì mở hoặc chuyển sang tab BlueChat tại đúng đường dẫn.
  - Cài đặt có công tắc "Thông báo trên thiết bị này": bật thì xin quyền trình duyệt rồi đăng ký với khoá VAPID; tắt thì huỷ
    đăng ký.
- Chưa có:
  - Thông báo trong ứng dụng khi đang mở, và bật/tắt âm báo (T-094).
  - Giờ yên lặng (T-095).
  - Tắt thông báo theo kênh (T-096).
  - Đổ chuông cuộc gọi (Phase 6).

## D27. Thông báo theo kênh và theo dõi bài (T-082, T-096)

- Nguồn: Microsoft Support "Manage channel notifications in Microsoft Teams" (đọc 2026-11-30, trang không ghi ngày).
  - Theo kênh: bật hoặc tắt thông báo "for all new messages or posts"; hiện ở "Activity and banner" hoặc chỉ "Activity";
    "Include thread replies".
  - Theo dõi bài: "You'll automatically follow a thread if you replied in the thread, if you're @mentioned in the thread,
    or if someone else starts a thread from your original message"; theo dõi bằng tay qua "Follow thread".
  - Microsoft không ghi giá trị mặc định. BlueChat mặc định: không nhận mọi bài mới, có cửa sổ thông báo, không nhận mọi
    trả lời.
- Ba cờ mới trên tuỳ chọn kênh của từng người:
  - `NotifyNewPosts`: nhận mọi bài mới.
  - `NotifyBanner`: có cửa sổ thông báo. Tắt thì chỉ ghi vào Hoạt động, không có Web Push.
  - `IncludeThreadReplies`: nhận mọi trả lời trong kênh.
- Bảng `team.post_follows`:
  - Tự theo dõi khi viết bài, trả lời, hoặc được nhắc trong bài.
  - Bỏ theo dõi thì ghi `Following = false`, và lần sau không tự theo dõi lại nữa, kể cả với tác giả.
- Hai loại hoạt động mới: `NewPost` (bài mới) và `ThreadReply` (trả lời trong bài đang theo dõi, hoặc mọi trả lời của
  kênh).
  - Mỗi người vẫn chỉ nhận một mục, theo lý do cụ thể nhất: nhắc tên trước, rồi trả lời bài của mình, rồi trả lời trong bài
    theo dõi.
  - Chỉ người còn đọc được kênh mới nhận.
  - Nhắc tên và trả lời bài của mình luôn có cửa sổ thông báo; thông báo riêng của kênh theo `NotifyBanner`.
- Tắt thông báo theo chat đã có từ trước (tắt tiếng chat; Web Push bỏ qua chat bị tắt tiếng). Phía kênh, cài "chỉ Activity"
  và tắt "mọi bài mới" thì thôi nhận thông báo của kênh.

## D28. Thư báo hoạt động bị bỏ lỡ và máy khách SMTP (T-097)

- Nguồn: Microsoft Support "Change how often you receive missed activity emails in Microsoft Teams" và "Learn more about
  missed activity emails in Microsoft Teams for personal use" (đọc 2026-11-30, không ghi ngày). Thư "summarizing your
  missed activity", gửi khi "you've been away"; "By default, you'll receive a missed activity email once every hour"; các
  lựa chọn là mỗi giờ, hằng ngày, tắt. Microsoft không định nghĩa thế nào là "bỏ lỡ".
- BlueChat coi là bỏ lỡ khi một mục hoạt động thoả cả bốn điều:
  - chưa đọc;
  - mới hơn thư trước và mới hơn lần mở trang Hoạt động gần nhất;
  - đã cũ ít nhất 15 phút;
  - người nhận không có thiết bị nào đang dùng.
- Mỗi thư liệt kê tối đa 20 mục, mỗi mục có đường dẫn tới đúng chỗ, viết theo ngôn ngữ của người nhận. Mỗi người tối đa
  một thư mỗi khoảng thời gian đã chọn; khoá theo người nên nhiều nút chạy cùng lúc vẫn không gửi trùng. Bảng
  `activity.digests` ghi lần gửi gần nhất.
- Máy khách SMTP tự viết (`SmtpSender`):
  - RFC 5321, có STARTTLS (RFC 3207), TLS ngay từ đầu (RFC 8314, cổng 465) và AUTH PLAIN (RFC 4954).
  - Thư theo RFC 5322 và MIME (RFC 2045–2047): multipart/alternative gồm text và HTML, UTF-8 base64, tiêu đề non-ASCII
    dùng encoded word, có `Auto-Submitted: auto-generated`.
  - Luôn kiểm chứng chỉ của máy chủ; không có tuỳ chọn nào bỏ qua bước này.
  - Địa chỉ chứa ký tự xuống dòng hoặc `<`, `>` thì bị từ chối, để không chèn lệnh SMTP được.
- Cấu hình: `BC_SMTP_HOST`, `BC_SMTP_PORT`, `BC_SMTP_SECURITY` (None, StartTls, Implicit), `BC_SMTP_USER`,
  `BC_SMTP_PASSWORD`, `BC_MAIL_FROM`. Thiếu `BC_SMTP_HOST` thì không gửi thư.
- Kiểm chứng: Mailpit (axllent/mailpit v1.27.0) làm máy chủ SMTP độc lập trong phép thử, đi qua AUTH PLAIN. STARTTLS và
  TLS ngay từ đầu chưa được thử với máy chủ thật (cần chứng chỉ mà phép thử tin được).

## D29. Tìm kiếm chung (T-110–T-113)

- Spec 8.6 yêu cầu một ô tìm chung (`Ctrl+E`) cho tin nhắn, người, nhóm/kênh và tệp, có gợi ý khi gõ và có bộ lọc; chỉ trả
  kết quả người tìm có quyền xem, và việc lọc quyền phải nằm trong truy vấn.
- API `GET /api/v1/search` gồm `q`, `scope` (all, messages, people, teams, files), `from`, `after`, `before`, `hasFile`,
  `mentionsMe`. Với `all`, mỗi nhóm kết quả trả 5 mục để làm gợi ý; với một nhóm cụ thể thì trả tối đa 50 mục.
- Khớp chữ không phân biệt dấu và hoa thường, dùng `Fold` (unaccent và lower) cùng chỉ mục trigram như tìm trong một chat.
  Từ khoá dài 2–200 ký tự; được bỏ trống khi đã chọn một bộ lọc.
- Quyền xem:
  - Tin chat: còn là thành viên và tin nằm trong cửa sổ lịch sử của mình, tức từ `HistoryFromSequence` tới
    `HistoryToSequence` nếu đã rời chat.
  - Tin kênh: qua `ChannelReaders`.
  - Tệp: phải gắn vào một tin mình đọc được.
  - Nhóm: chỉ nhóm mình là thành viên; kênh: chỉ kênh mình đọc được; người: người đang hoạt động trong cùng tổ chức.
- Chữ mà tin mang theo cũng được tìm (BUG-302): bản chuyển tiếp (chữ, tên người viết, tiêu đề), chữ trên thẻ, câu hỏi và lựa chọn thăm
  dò, tiêu đề bài đăng. Quyền xem không đổi. Truy vấn là hợp (UNION) các mã tin, không phải OR, để chỉ mục trigram của chữ trong tin vẫn được
  dùng; phần mang theo không có chỉ mục riêng, chỉ đọc trong các cuộc trò chuyện của người tìm. eDiscovery thì đọc cả tổ chức.
  Đo 2026-12-26 với 600.000 tin (12.000 tin chuyển tiếp), người tìm có 61 cuộc: ô tìm chung 0,1–0,4 giây, từ gặp nhiều 0,8–1,2 giây, tìm
  trong chat 0,04 giây, eDiscovery khoảng 1 giây (máy đang chạy việc khác). Tổ chức lớn hơn nhiều thì nên thêm chỉ mục một phần cho tin chuyển tiếp và thẻ.
- Bộ lọc "nhắc tới tôi" là nhắc trực tiếp, dùng `jsonb @>` trên cột `mentions`.
- Web: ô tìm ở thanh trên cùng, `Ctrl+E` để vào ô. Gợi ý chia theo nhóm và có lọc nhanh "Có tệp", "Nhắc tới tôi". Bấm vào
  kết quả thì mở đúng tin trong chat, bài kênh, nhóm hoặc kênh; bấm vào một người thì mở chat 1-1 với người đó.
- Nhóm/kênh và trang tiếp (T-110, T-111, 2026-12-06): `teamId` (và `channelId`, cần `teamId`) giữ tin và tệp trong một nhóm
  hoặc một kênh (bài và trả lời), vẫn qua cùng quyền đọc; khi đó không trả người, nhóm. `cursor` = `next` của trang trước,
  chỉ với `scope` messages hoặc files: khoá (thời điểm gửi, mã tin, mã tệp), mới trước, duy nhất nên không lặp không sót
  (bài học 7); `next` có khi trang đầy. Trang kết quả trên web: ô "Ở đâu" (mọi nơi, cả nhóm, từng kênh) và "Xem thêm".
- Chưa có:
  - Lệnh gõ tắt (T-114): cần đối chiếu danh sách lệnh của Teams còn hiệu lực.

## D30. Thăm dò trong chat và kênh (T-041, Phase 9 làm trước)

Chủ sản phẩm (2026-11-30) cho làm trước các phần của Phase 9 không cần SFU: thăm dò trong chat, tập con Adaptive Cards
và tab trang web.

- Nguồn: Microsoft Support "Create a poll in Microsoft Teams" (đọc 2026-11-30, trang không ghi ngày).
  - Tạo được trong chat hoặc kênh, cần một câu hỏi và ít nhất hai câu trả lời. Bản di động ghi tối đa 10 lựa chọn.
  - Các tuỳ chọn: "Multiple selections"; "Record names of respondents", với "Only you can see the respondent names and
    individual responses"; "Share aggregated results with respondents".
  - Trang không nói gì về hạn chót, cách đóng thăm dò, cách đổi phiếu, hay người trả lời thấy gì.
- BlueChat tự quyết những phần Microsoft không ghi:
  - Đổi được phiếu cho tới khi người tạo đóng thăm dò; chỉ người tạo được đóng.
  - Người trả lời chỉ thấy số phiếu sau khi đã bỏ phiếu, và chỉ khi người tạo bật chia sẻ kết quả. Người tạo luôn thấy.
  - Mặc định: chọn một đáp án, không ghi tên, có chia sẻ kết quả.
  - Câu hỏi tối đa 500 ký tự, mỗi lựa chọn tối đa 200 ký tự, các lựa chọn không được trùng nhau.
- Lưu trữ:
  - Thăm dò là một tin nhắn có kèm dòng ở `chat.polls`, ghi cùng giao dịch với tin. Câu hỏi đồng thời là nội dung chữ của
    tin, nên tìm kiếm và xem trước vẫn dùng được.
  - Mỗi người có một dòng phiếu ở `chat.poll_votes`.
- Quyền: đọc, bỏ phiếu và xem kết quả đều theo quyền đọc tin (`MessageReading`), nên thăm dò trong kênh riêng tư chỉ dành
  cho người của kênh đó.
- Có thay đổi thì sự kiện `poll.changed` báo cho người đọc tin. Thăm dò trong kênh được tạo qua đường của kênh, nên theo
  quyền và điều tiết của kênh; đường tạo thăm dò của chat từ chối bài kênh.
- Chưa có: hạn chót tự đóng, xuất kết quả ra tệp, các loại thăm dò khác (quiz, word cloud, xếp hạng; thuộc thăm dò trong
  họp ở Phase 8).

## D31. Tab trang web trong kênh (T-085, Phase 9 làm trước)

- Spec: "Tab kênh: Trang web (danh sách miền được phép)". Microsoft không còn trang hướng dẫn chính thức cho tab Website.
  Microsoft Q&A (đọc 2026-11-30) mô tả các bước "Add a tab (+)", chọn "Website", dán URL, đặt tên; và ghi rằng từ tháng
  7/2024 "Website tabs … now opening links in a new browser tab for enhanced security". Nguồn này là của cộng đồng, cần đối
  chiếu lại trên Teams desktop.
- Cách làm của BlueChat:
  - Tab gồm tên (tối đa 64 ký tự) và địa chỉ https có host, không chứa tên người dùng hay mật khẩu.
  - Mở ở tab trình duyệt mới với `noopener noreferrer`, không bao giờ nhúng iframe. Nhờ vậy BlueChat không phải cho phép
    framing hay nới chính sách nội dung, và trang ngoài không đọc được gì của BlueChat.
  - Mỗi kênh tối đa 25 tab.
- Miền được phép nằm ở `WebsiteTabDomains` trong chính sách nhóm của tổ chức (Global hoặc theo người). Danh sách trống thì
  nhận mọi trang https; mỗi miền trong danh sách cũng gồm cả các miền con của nó. Giao diện quản trị để đặt danh sách này
  thuộc Phase 11.
- Quyền thêm/bỏ tab: chủ nhóm, chủ kênh, và thành viên khi nhóm bật "Thêm và bỏ tab" (`MembersCanManageTabs`, mặc định
  bật như các quyền thành viên khác). Nhóm đã lưu trữ thì không ai đổi được. Người đọc kênh thì thấy tab.
- Chưa có: tab ứng dụng (Phase 10), tab trong chat, đổi thứ tự tab.

## D32. Tích hợp BlueID theo hợp đồng 1.18 (2026-11-30)

Chủ sản phẩm (2026-11-30): gói phát hành lên GitHub Packages là **1.18.1** (thẻ `v1.18.0` hỏng trước khi đẩy gói, BlueID BUG-120; không có gói 1.18.0). Web dùng mô hình **BFF** như hợp
đồng khuyến nghị (BlueID docs/11 mục 1). Không cần `@blueid/client` (câu "dùng `@blueid/client` cho web" ở Z1 hết hiệu lực).

**Lấy gói.** `nuget.config` ở gốc kho (BlueID docs/11 mục 6): chỉ `BlueID.*` lấy từ `https://nuget.pkg.github.com/minhhung19872002/index.json`, mật khẩu `%GITHUB_PACKAGES_TOKEN%`, `<clear />` ở `packageSources`, `disabledPackageSources` và `packageSourceMapping` (nguồn trùng tên ở cấu hình máy không che được, NU1100). Không có token trong kho. Máy dev: biến môi trường `GITHUB_PACKAGES_TOKEN` (token `read:packages`). CI (khi có): secret `BLUEID_PACKAGES_TOKEN` (GitHub cấm tên secret bắt đầu bằng `GITHUB_`) đưa vào biến khi restore, `GITHUB_PACKAGES_TOKEN: ${{ secrets.BLUEID_PACKAGES_TOKEN }}`; ảnh Docker nhận nó qua BuildKit secret `github_packages_token`. Feed cục bộ tạm dùng lúc chưa có token đã bỏ (2026-11-30): gói 1.18.1 restore từ GitHub Packages, `.nupkg.metadata` ghi đúng nguồn đó.

**Đối chiếu B1–B9 với 1.18** (thay bảng 1.15 ở trên ở những chỗ khác):

| # | 1.18 | Việc phía BlueChat |
|---|---|---|
| B1 | `aud` = tài nguyên `https://api.chat.<domain>` (dev `https://api.chat.blue.test`), `typ at+jwt`, `iss` có `/`, RS256/ES256, lệch 60 s (5.2). Thẻ không có `tenant_name` hay `guest`: dùng `acct` (`member`/`guest`), `idtyp`, `scp`, `ver` (5.3). `amr`, `roles`, `lic` luôn là mảng | Kiểm thẻ qua `AddBlueId` (xong); từ chối thẻ `idtyp = app`; GET cần `chat.read` hoặc `chat.write`, ghi cần `chat.write` (xong) |
| B2 | Như cũ; thêm phiên hỗ trợ `amr = support`, `act.bid_support` (5.3) | Hiện báo phiên hỗ trợ trên web (bước 2) |
| B3 | Như cũ. Tên tenant chỉ có ở `GET /directory/v1/tenant` (thẻ `aud = {issuer}/directory`) | Tên tenant là `tid` cho tới khi BFF lấy tên bằng refresh token của phiên với `resource = {issuer}/directory` (bước 2) |
| B4 | Vẫn chỉ `POST /admin/v1/guests/invitations` | R1 còn mở |
| B5 | Thêm `tenant.deleted` (PHẢI xoá dữ liệu tenant), không thử lại khi 401/403/404, `setErrs` không gửi lại | Bước 3: `MapBlueIdEvents`, handler idempotent, thu hồi và chống trùng lưu ở Valkey (nhiều nút) |
| B6 | Như cũ | — |
| B7 | Như cũ | Phase 10 |
| B8 | Thêm 7.7: PHẢI có `GET {tài nguyên}/blueid/tenants/{tid}/status` | Bước 3: `MapBlueIdTenantStatus` |
| B9 | Vẫn chỉ luật `A → B` do quản trị nền tảng đặt | R2 còn mở |

Yêu cầu tới BlueID: R3 đã xong ở 1.16 (`BID_PRODUCT_CLIENTS_FILE`, D36 của BlueID). R1, R2, R4, R5, R6 còn mở.

**Bước 1 — kiểm thẻ (xong).** `BlueId.cs` dùng `AddBlueId` của gói (scheme `BlueID` làm mặc định). Biến môi trường mới:
`BC_BLUEID_RESOURCE` (bắt buộc, thay `BC_BLUEID_AUDIENCE`), `BC_BLUEID_CLIENT_ID`, `BC_BLUEID_KEY_FILE`, `BC_BLUEID_KEY_ID`,
`BC_BLUEID_EVENT_TOKEN`, `BC_BLUEID_CA_FILE` (chỉ tin gốc CA của Caddy dev, BlueID docs/12 mục 3). Bộ phát thẻ thử nghiệm
phát đúng khuôn 1.18 (`typ at+jwt`, `iss` có `/`, `aud` là tài nguyên, `acct`, `idtyp`, `scp`, `jti`, `iat`, `client_id`,
`ver`).

**Bước 2 — BFF (xong).**
- API giữ đăng nhập (`BlueIdSessions.cs`, `AuthEndpoints.cs`): `GET /auth/signin?returnTo=&lang=&claims=`,
  `POST /auth/signout` (form, gửi `id_token_hint`), `GET /auth/session`, callback `/signin-oidc`. OpenID Connect code + PKCE,
  `response_mode=query`, `resource` ở cả authorize và token, `private_key_jwt` (client `bluechat`), luôn gửi
  `claims={"access_token":{"xms_cc":{"values":["cp1"]}}}` (cộng `nbf` khi đăng nhập lại sau `insufficient_claims`), PAR khi
  discovery có.
- Cookie `__Host-bc.session` (`Secure`, `HttpOnly`, `SameSite=Lax`, `Path=/`, 12 giờ trượt) chỉ mang claims của **access
  token** (đã kiểm như bước 1) và mã phiên. Thẻ (access, refresh, ID) nằm trong Valkey, mã hoá bằng Data Protection; khoá Data
  Protection dùng chung giữa các nút ở Valkey (`bc:dataprotection:keys`). Không có thẻ nào tới trình duyệt.
- Mỗi yêu cầu: bản ghi phiên phải còn, `IBlueIdRevocations` không thu hồi (thu hồi → 401 cùng
  `WWW-Authenticate: Bearer error="insufficient_claims", claims="…"`, web đăng nhập lại ngay với `claims` đó). Còn dưới 2 phút
  thì API làm mới dưới khoá Valkey theo phiên; yêu cầu khác (cả nút khác) chờ kết quả thay vì dùng lại refresh token cũ.
  `invalid_grant` → hết phiên. BlueID không trả lời và thẻ đã hết hạn quá 5 phút → 401, phiên vẫn giữ.
- Tên tenant: lúc đăng nhập, refresh token của phiên xin thẻ `resource = {issuer}/directory`, `scope = directory.read` và đọc
  `GET /directory/v1/tenant` (contract 3.2: "dùng refresh token xin thẻ mới với resource khác"). Chưa kiểm với BlueID thật;
  nếu BlueID từ chối, tên vẫn là `tid` và có log cảnh báo.
- Đăng xuất kênh sau `POST /blueid/backchannel-logout`: kiểm `typ logout+jwt`, `iss`, `aud = client_id`, chữ ký, sự kiện
  back-channel, có `sid`, không có `nonce`; mọi phiên web của `sid` đó kết thúc.
- CSRF: yêu cầu ghi tới `/api` bằng cookie phải có `X-BlueChat-Csrf: 1` (`csrf_required`); kết nối hub bằng cookie phải có
  `Origin` = `BC_WEB_URL`. Web, API, Gateway cùng origin (Caddy chuyển `/auth/*`, `/signin-oidc`, `/signout-callback-oidc`,
  `/blueid/*` tới API; Vite proxy giữ nguyên Host để `redirect_uri` là `http://localhost:5173/signin-oidc`).
- Bearer (công cụ, kiểm thử, ứng dụng Phase 10) vẫn đi scheme `BlueID`; hub vẫn nhận `access_token` trong query cho máy
  khách bearer (trình duyệt không dùng).
- Web bỏ `oidc-client-ts`; `config.json` không còn `clientId`.
- Bộ phát thẻ thử nghiệm: `TestBlueIdOidcServer` gộp vào `TestBlueId` (authorize, token với `private_key_jwt`, refresh xoay
  vòng và đếm lần dùng lại, `/directory/v1/tenant`, end-session, logout token). `TestBlueIdRunner --client-key-out` ghi khoá
  client cho API trong `docker-compose.test.yml`.
- Đăng ký ở BlueID dev: `clientId` `bluechat`, `resource` `https://api.chat.blue.test`, redirect
  `http://localhost:5173/signin-oidc`, sau đăng xuất `http://localhost:5173/signout-callback-oidc`, back-channel
  `http://localhost:5180/blueid/backchannel-logout`, sự kiện `http://localhost:5180/blueid/events`, khoá `bluechat-1`
  (`scripts/dev-product-key.py bluechat` của BlueID; khoá riêng ở lại với BlueChat, không vào kho).
**Bước 3 — sự kiện, thu hồi dùng chung, tình trạng tenant (xong).**
- Thu hồi (`ValkeyRevocations`) và chống trùng sự kiện (`ValkeyEventStore`: `jti` 7 ngày, `bid_seq` chỉ tiến) nằm ở Valkey,
  dùng chung cho mọi nút API/Gateway (mặc định của gói là bộ nhớ một tiến trình).
- `POST /blueid/events` (`MapBlueIdEvents`; bearer `BC_BLUEID_EVENT_TOKEN` nếu đăng ký có). `BC_BLUEID_POLL_EVENTS=true` bật
  đường kéo (RFC 8936) khi BlueID không đẩy tới được.
- `BlueChatEventHandler` (idempotent):
  - `user.disabled` → bản sao người dùng `Locked`; `user.deleted` → `Deleted`; `user.enabled`/`restored` → `Active`.
  - Ba sự kiện trên, `user.credentials_changed` (`password`) và `user.sessions_revoked` không có `sessionIds`: mọi phiên web
    của người đó kết thúc, mọi WebSocket của người đó đóng.
  - `user.sessions_revoked` có `sessionIds`: chỉ những phiên đó (web và WebSocket).
  - `tenant.suspended`/`resumed` → trạng thái tenant, đóng WebSocket của cả tenant khi tạm ngừng.
  - `tenant.deleted` → `Deleting` (không bao giờ trở lại), `TenantPurgeWorker` xoá tệp S3 rồi mọi dòng của mọi bảng có
    `tenant_id`, dòng tenant cuối cùng. Riêng nhật ký kiểm toán: xoá sạch nội dung nhưng giữ mắt xích (hai mã băm), vì mọi tổ chức
    dùng chung một chuỗi; chuỗi ghi lại số dòng đã xoá (`tenant.purged`) nên tự xoá nội dung một dòng bằng tay vẫn bị phát hiện (BUG-350).
  - Đăng xuất kênh sau cũng đóng WebSocket của `sid` đó (lệnh `UserControl` mang `Session`).
  - `user.updated`, `user.license_changed`, `group.*`, `role.assignment_changed`, `tenant.domain_*`: không cần làm gì lúc
    này (vai trò và tên đi theo thẻ kế tiếp).
- Vai trò ứng dụng trong thẻ: `Chat.Admin` → `TenantAdmin`, `Chat.ComplianceReader` → `ComplianceOfficer`, cộng thêm vào
  vai trò gán trong trung tâm quản trị của BlueChat.
- `GET /blueid/tenants/{tid}/status` (contract 7.7, `MapBlueIdTenantStatus`): `provisioned`, số người đang hoạt động, tổng
  byte tệp. BlueID gọi nó dưới identifier của tài nguyên (`https://api.chat.<domain>/blueid/…`): tên miền đó phải trỏ vào
  BlueChat (Caddy) và chuyển `/blueid/*` tới API.
- Giấy phép `chat.standard` (`lic`): chủ sản phẩm (2026-11-30) chọn **chưa buộc**; đổi khi có kế hoạch bán gói.

**Ngoài phạm vi "chỉ sửa `BlueId.cs`"** (CLAUDE.md cũ): gói không có phần đăng nhập BFF, không có đăng xuất kênh sau, và web phải
bỏ `oidc-client-ts`, nên bước 2–3 chạm thêm API, Gateway và web. Đây là hệ quả của mô hình BFF chủ sản phẩm chọn.


## D33. Phase 6: SFU, media-client, cuộc gọi trong chat (bắt đầu 2026-11-30)

Chủ sản phẩm (2026-11-30) cho bắt đầu Phase 6 sau khi có BlueID. Nghiệm thu (mục 14): gọi 1-1 và nhóm 9 người ổn định trên
mạng xấu theo ngưỡng.

**Mô hình chuyển tiếp: "ô" (slot) phía nhận.**
- Mỗi người có **một** `RTCPeerConnection` (6.8). Chiều lên: các track của người đó (mic, camera có simulcast, màn hình).
- Chiều xuống không theo từng người gửi mà theo **ô**: một số ô âm thanh cố định (3 người to tiếng nhất, như Last-N âm thanh)
  và các ô video máy khách xin theo những gì đang hiện trên màn hình (6.5 "Last-N và phân trang ô video"). Mỗi ô có SSRC
  riêng do SFU khai trong SDP; nguồn của ô đổi thì SFU **viết lại SSRC, số thứ tự, dấu thời gian, PictureID/TL0PICIDX**
  để luồng của ô liền mạch với bộ giải mã của trình duyệt.
- Người vào, người ra không cần đàm phán lại SDP; chỉ khi máy khách cần **thêm** ô (lưới lớn hơn) thì máy khách đề nghị lại
  (máy khách luôn là bên offer, SFU luôn answer).
- Đổi nguồn hoặc lên lớp simulcast chỉ ở **khung khoá**; xuống lớp thời gian ở ranh giới lớp. Chờ khung khoá thì SFU xin
  PLI người gửi (gộp, tối đa một lần mỗi 500 ms mỗi track).
- NACK từ người nhận được trả bằng RTX từ bộ đệm gói của ô (gói đã viết lại); không có trong bộ đệm thì bỏ qua.

**Thành phần.**
- `src/BlueChat.Media` (thư viện, không EF/MediatR, không I/O): phòng, người tham gia, track, ô, bộ viết lại, bộ đệm gói,
  người đang nói, ước lượng băng thông chiều xuống, phân bổ ô.
- `src/BlueChat.MediaNode` (tiến trình): `MediaNode` của Phase 5 + WebSocket báo hiệu + đăng ký sức chứa vào Valkey.
- Vé vào cuộc gọi: Api ký (ES256, khoá của BlueChat, BCL), vài phút, chứa phiên gọi, người, vai trò, quyền (mic, camera,
  chia sẻ); nút media kiểm bằng khoá công khai Api công bố. Người dùng lấy vé bằng phiên web (D32).
- `web/src/media` (`@bluechat/media-client`): một PeerConnection, simulcast, đăng ký ô theo ô hiển thị, getStats, ICE restart.

**Lát thực hiện.** (1) lõi chuyển tiếp: viết lại, đổi nguồn ở khung khoá, bộ đệm NACK/RTX, gộp PLI — kiểm bằng gói tổng hợp;
(2) phòng, ô âm thanh theo mức âm, người đang nói; (3) tiến trình nút media + báo hiệu + vé; (4) media-client + gọi 1-1 trên
web (thử bằng trình duyệt thật như vòng lặp Phase 5); (5) simulcast, transport-cc và ước lượng băng thông; (6) cuộc gọi trong
chat: đổ chuông (WebSocket + Web Push), nhận/từ chối, cuộc gọi nhỡ, lịch sử; (7) nghiệm thu 9 người dưới `tc netem`.

**Tiến độ D33 (2026-11-30).**
- Lát 1–2 xong: `BlueChat.Media` (`SlotForwarder`, `PacketCache`/`Rtx`, `KeyFrameRequests`, `ActiveSpeakers`,
  `AudioSlotAssignment`, `Room`, `CallTicket`), 16 test.
- Lát 3 xong: `src/BlueChat.MediaNode` (WebSocket `/media/ws?ticket=…`, giao thức v1 ở `Signals.cs`, kiểm vé bằng JWKS của
  Api `BC_MEDIA_TICKET_KEYS_URL`, `CallSession` trả NACK bằng RTX và chuyển PLI/FIR tới người gửi). Phần mở rộng tiêu đề
  RTP bị xoá trắng trước khi chuyển (id theo từng kết nối), PT viết lại theo SDP của người nhận.
- Ô âm thanh: im lặng xét theo **đỉnh** 100 ms trong cửa sổ (tiếng người và mic giả đều ngắt quãng); còn chỗ (≤ 3 người khác)
  thì ai có mic cũng được nghe, Last-N chỉ có tác dụng khi đông hơn.
- Bằng chứng: `dotnet run --project tools/CallLab` rồi `cd tests/phase0 && node call-browsers.mjs` — 3 Chromium, 3 Firefox,
  và 2 Chromium + 1 Firefox (`MIX=1`) cùng một cuộc gọi: mỗi người giải mã video và nhận tiếng của hai người kia, không nhận
  của chính mình (2026-11-30: PASS cả ba).
- Còn lại của lát 3: Api phát vé và JWKS, chọn nút theo tải trong Valkey (cùng lát 6 cuộc gọi trong chat).

## D34. Cuộc gọi trong chat: phía Api (Phase 6 lát 6, T-130–T-133)

- **Hành vi Teams** (Microsoft Learn, đọc 2026-11-30): "if a user or tenant admin doesn't change their call answering rules,
  unanswered calls go to voicemail after 30 seconds"
  (https://learn.microsoft.com/en-us/microsoftteams/user-call-settings); thời gian chờ đặt được 5–60 giây, mặc định 20
  (https://learn.microsoft.com/en-us/powershell/module/teams/set-csusercallingsettings). BlueChat không có hộp thư thoại
  (đặc tả 9.1: ngoài phạm vi): sau **30 giây** không ai nhận, cuộc gọi thành **cuộc gọi nhỡ** (tin trong chat + dòng hoạt
  động). Cần đối chiếu lại trên Teams desktop.
- Bảng `chat.calls` (một cuộc gọi chưa kết thúc mỗi chat: chỉ mục unique có điều kiện, bài học 1) và `chat.call_participants`
  (mỗi người một dòng: chờ / đã vào / từ chối / nhỡ).
- `POST /api/v1/chats/{id}/calls {video}`: tạo cuộc gọi hoặc trả cuộc gọi đang có của chat, chọn nút media, đổ chuông những
  người khác (sự kiện `call.ringing` tới mọi thiết bị đang mở + Web Push). `POST /api/v1/calls/{id}/ticket` → vé (D33) và địa
  chỉ WebSocket của nút; người lấy vé phải đọc được chat. `POST …/decline`, `POST …/leave`.
- Vé ký bằng khoá ES256 của Api (P-256), giữ trong Valkey, mã hoá bằng Data Protection (dùng chung giữa các nút Api, D32);
  `GET /api/v1/calls/ticket-keys` công bố JWK công khai cho nút media.
- Nút media ghi `bc:media:node:{id}` (địa chỉ, số người, hạn 15 giây) mỗi 5 giây; Api chọn nút còn sống ít người nhất.
  Nút cũng ghi số người của từng cuộc gọi; cuộc gọi đã có người vào mà 30 giây không còn ai thì kết thúc.

## D35. Mạng xấu: phép đo và ngưỡng cho cuộc gọi (Phase 6 lát 5/7, 2026-11-30)

- Giàn: `docker compose -f tests/interop/call-netem.yml up -d` rồi `sh tests/interop/run-call-netem.sh` (CallLab và Chromium
  trong hai container Linux, mạng `10.78.1.0/24`, `tc netem` áp ở cả hai đầu nên cả hai chiều đều chịu). Đo bằng `getStats`:
  phần thời gian video đóng băng (`totalFreezesDuration` / thời gian / số ô), phần âm thanh bị che lấp
  (`concealedSamples` / `totalSamplesReceived`). 9 người, mỗi người 4 ô video 320×180 và 3 ô âm thanh, đo 30 giây.
- Phục hồi đã làm: chiều xuống, NACK của người nhận được trả bằng RTX từ bộ đệm của ô; chiều lên, nút NACK người gửi
  (ngay khi thấy hở, thử lại mỗi 60 ms, tối đa 3 lần, bỏ sau 1 giây), mở RTX của người gửi thành gói gốc, gửi RR mỗi giây.
- Kết quả (2026-11-30):

  | Hồ sơ | Video đóng băng | Âm thanh che lấp | Ghi chú |
  |---|---|---|---|
  | sạch | 0 | ~0,04 | mốc (khởi động, 9 trình duyệt trên một máy) |
  | mất 10 % mỗi chiều, chưa phục hồi chiều lên | 0,70–0,93 | ~0,19 | trước lát này |
  | mất 10 % mỗi chiều, có NACK/RTX chiều lên | 0,11–0,18 | ~0,20 | BUG-063: FEC Opus chưa bật |
  | mất 10 % mỗi chiều, RR audio đúng (BUG-063 sửa) | 0,10–0,13 | ~0,18 | FEC Opus chạy (140–220 gói FEC/luồng); cần RED |
  | mất 5 % mỗi chiều, có RED | 0,02–0,03 | ~0,04 | RED (RFC 2198) qua SFU |
  | mất 10 % mỗi chiều, có RED | 0,13–0,16 | ~0,05 | |
  | mất 20 % mỗi chiều, có RED | 0,30–0,56 | ~0,12 | một người không vào kịp (báo hiệu qua TCP chậm khi mất 20 %) |
  | trễ 150 ms (thêm vào vòng) | 0–0,02 | ~0,01 | trước RED |
  | trễ 300 ms | 0–0,04 | ~0,03 | trước RED |
  | 1-1, 500 kbps | 0 | ~0,12 | chưa có ước lượng băng thông; `rate` giới hạn chung cả container nên chỉ đo 1-1 |
  | 1-1, 500 kbps, có transport-cc chiều lên | 0 | ~0,003 | GCC của trình duyệt hạ bitrate gửi theo phản hồi của nút |
  | 9 người, mất 10 %, có transport-cc | 0,08–0,11 | ~0,04 | |

  Đo theo ngưỡng (cửa sổ ổn định 30 giây sau 5 giây khởi động; 9 người; simulcast, ô lớp ½; RED; transport-cc; lớp bị tạm dừng
  không bị chờ; tập "người được nghe" có độ trễ chống nhảy), 2026-11-30:

  | Hồ sơ | Video đóng băng | Âm thanh che lấp | Ngưỡng | |
  |---|---|---|---|---|
  | sạch | 0 (một lần chạy khác 0,04, tải CPU) | 0,001–0,004 | 0,02 / 0,02 | đạt |
  | mất 5 % | 0,014–0,019 | 0,009–0,011 | 0,05 / 0,03 | đạt |
  | mất 10 % | 0,048–0,052 | 0,024–0,027 | 0,10 / 0,05 | đạt |
  | mất 20 % | 0,07–0,15 | 0,098–0,104 | 0,25 / 0,10 | video đạt; âm thanh sát ngưỡng, chưa đạt |
  | mất 20 %, RED hai khung ở chiều xuống | 0,11–0,25 | 0,044–0,062 (một người 0,098) | 0,25 / 0,10 | đạt (3 lần chạy); đối chứng tắt trần lớp: video 0,09–0,25, cùng khoảng — dao động do tải máy 9 trình duyệt |
  | trễ 150 / 300 ms | ≤ 0,008 | ≤ 0,016 | 0,04 / 0,04 | đạt |
  | 1-1, 500 kbps | 0 | 0 | 1 / 0,03 | đạt |

- **Ngưỡng** (chủ sản phẩm duyệt 2026-11-30; đo ở cửa sổ ổn định sau 5 giây khởi động): mất 5 %: video đóng
  băng ≤ 5 %, âm thanh che lấp ≤ 3 %; mất 10 %: ≤ 10 % và ≤ 5 %; mất 20 %: ≤ 25 % và ≤ 10 %; trễ 150/300 ms: như mạng sạch
  cộng 2 %; 500 kbps: âm thanh che lấp ≤ 3 % (video được hạ chất lượng, không cần đủ khung).
- Simulcast (xong 2026-11-30): máy khách gửi 3 lớp (¼, ½, đầy đủ; Chrome chỉ gửi 2 lớp với nguồn 640×360), nút học lớp qua MID + RID (RTX qua repaired-RID), mỗi ô nhận lớp theo kích thước (`watch` có `layers`), đổi lớp ở khung khoá.
- Phản hồi transport-cc chiều lên (xong 2026-11-30, `TwccRecorder`, mỗi 100 ms).
- Tắt lớp simulcast không ai xem (xong 2026-11-30, spec §6.5 "chiều lên"): mỗi giây nút gửi cho từng người gửi tín hiệu
  `layers` (`Room.WatchedLayers`: lớp nào đang được một slot mang hoặc sắp chuyển sang; lớp ¼ luôn bật để ô mới hiện ngay);
  trình duyệt đặt `encodings[i].active` theo đó. Một cuộc gọi 1-1 với ô nhỏ chỉ còn gửi lớp ¼ thay vì cả ba. Sửa sau khi thử
  trình duyệt: giữ bật mọi lớp ≤ lớp lớn nhất mà một ô xin (bộ chia chỉ chọn lớp đang chảy — tắt lớp nó chưa chọn khiến cuộc
  gọi kẹt mãi ở lớp ¼).
- Khởi động cuộc gọi (sửa 2026-11-30, chia đôi lịch sử commit bằng CallLab): một lần giảm theo mất gói lúc mới vào làm tạm dừng ô
  duy nhất của cuộc gọi 1-1, rồi độ trễ chống dao động giữ nó 5 s (đóng băng 0,27–0,42). Nay ô đứng đầu ưu tiên luôn giữ lớp nhỏ
  nhất; probe đầu tới 3 × ước lượng khởi đầu; hạ lớp trước khi probe đầu có kết quả (tối đa 3 s) không bị giữ. Sau sửa: 1-1
  simulcast 1280 và cuộc gọi 3 người mặc định không đóng băng (mỗi loại 3 lần); thử gọi qua BlueID thật đạt.
- RED sâu hơn ở chiều xuống (xong 2026-11-30, `RedHistory`): trình duyệt gửi RED một khung dự phòng; nút giữ hai khung gần
  nhất của mỗi slot âm thanh (kể cả khung mà RED chiều lên đã cứu) và gửi cho người nhận có RED gói với hai khung dự phòng
  (cả khi người gửi chỉ gửi Opus thường). Mất 20 % mỗi chiều: phần không cứu được ở chiều xuống từ ~4 % còn ~0,8 %; âm thanh che
  lấp đo được từ ~0,10 còn ~0,05.
- Ước lượng băng thông chiều xuống (2026-11-30, thay `DownstreamCap` chỉ dựa trên mất gói): nút gắn số transport-wide vào mọi
  gói gửi cho người nhận (phần mở rộng duy nhất trên gói đó) và đọc phản hồi transport-cc của trình duyệt. `DownstreamBwe` theo
  GCC (draft-ietf-rmcat-gcc-02): nhóm gói 5 ms, trendline 20 nhóm, bộ phát hiện quá tải ngưỡng thích ứng, AIMD (cắt về 85 % cái
  đã qua); phần mất gói (> 10 % thì hạ, học "mất gói nền" để mất gói ngẫu nhiên không kéo về 0); probe bằng bản sao RTX giãn theo
  media. Khi không mất gói, một lần cắt vì trễ không xuống dưới mức âm thanh + lớp nhỏ nhất của ô ưu tiên nhất (một đợt khung khoá
  không được lấy mất ô cuối cùng). `DownlinkController` mỗi giây chia ước lượng cho các ô (`LayerAllocator`: màn hình chia sẻ →
  người đang nói → theo thứ tự; mỗi ô lớp nhỏ nhất trước, phần còn lại nâng dần; dư 10 %; không vừa thì tạm dừng ô), hạ ngay nhưng
  nâng chỉ sau 5 s yên; probe một giây sau khi vào, tiếp một giây sau khi probe thành công, còn lại 5–10 s; RED hai khung chỉ khi
  mất ≥ 3 %. Lớp chưa đo được tính theo giá danh nghĩa (150 k / 500 k / 1,5 M; màn hình 1 M) để cuộc gọi mới bắt đầu nhỏ.
  Mô phỏng tất định (`DownlinkSimulationTests`: một hoặc ba người sau một hàng đợi drop-tail, có đợt khung khoá) đạt: lên đủ lớp
  trên đường rộng, ba người chung 1 Mbit vẫn giữ video với hàng đợi ngắn, đường hẹp giữa chừng thì hạ rồi lên lại.
  Trình duyệt thật (`run-call-netem.sh`, `NETEM_ON=lab` chỉ giới hạn chiều nút gửi, hồ sơ `down1000`, 3 người, camera 1280×720):
  âm thanh che lấp từ 0,07–0,12 (không ước lượng) còn 0–0,05, nhưng video phần lớn bị tạm dừng: hàng đợi chung dao động răng cưa
  (khung khoá và probe đổ cả đợt) nên bộ phát hiện báo quá tải liên tục. Phân tích tiếp (trace `--bwe-trace`, mô phỏng có khung
  khoá dùng chung): (1) mức sàn bị làm tròn xuống đúng dưới chỗ vừa một ô → ô bật/tắt liên tục — sửa (dư 2 %); (2) 1 Mbit cho
  3 × (âm thanh trình duyệt ~220 k + lớp nhỏ nhất ~200 k) vốn không chứa nổi; (3) với `NETEM_ON=lab` mọi người nhận chung một
  hàng đợi, nên mỗi bộ ước lượng thấy hàng đợi do video/probe của người khác — ngoài đời nút cổ chai là đường cuối riêng của
  từng người. Pacer đã thử trong mô phỏng: không đổi hàng đợi (36 so với 37 ms) nên không đưa vào. Kết quả sau sửa: `down1500`
  (3 người) âm thanh che lấp 0, mỗi người 1 ô nhưng đóng băng 0,08–0,2; `down600` (1-1, hai chiều vẫn chung đường): âm thanh 0,
  một lần đạt, một lần một người đóng băng 0,18; ước lượng mỗi người hội tụ quanh phần chia công bằng. **Còn mở**: đo với nút cổ
  chai riêng từng người (mỗi trình duyệt một container).
- Đo lại các hồ sơ đã duyệt cùng ngày, máy đang thiếu RAM: cả mã mới lẫn mã trước đó (fd027ef, chạy đối chứng cùng lúc) đều
  trượt mất 5 % và trễ 150 ms (mã cũ: video đóng băng tới 0,108 / 0,218; mã mới: tới 0,056). Số đo trong bảng trên giữ nguyên
  (đo khi máy rảnh); phải đo lại các hồ sơ khi máy rảnh trước khi đóng Phase 6. Đo lại lần nữa (3538c7d, 9 người, máy còn
  3,9 GB RAM trống): âm thanh che lấp đạt mọi hồ sơ (sạch ≤ 0,001; mất 5 % ≤ 0,012; 10 % ≤ 0,013; 20 % 0,044–0,053; trễ ≤ 0,004);
  video đóng băng trượt rải rác (sạch: một người 0,09; mất 20 %: 0,13–0,38; trễ 150 ms: tới 0,18). Ở hồ sơ sạch bộ ước lượng
  không can thiệp (0 lần quá tải, 0 lần cắt, ô giữ lớp 0 — lớp duy nhất ở 320 px) nên đóng băng là do máy, như lần đối chứng mã cũ.
- Rung trễ không phải nghẽn (cùng ngày): bộ phát hiện quá tải chỉ được cắt khi hàng đợi thật sự đầy (trễ một chiều tối thiểu
  theo ô 250 ms trong 10 s, vượt 15 ms mới tính); đợt dò chỉ tin tốc độ gửi khi trễ trong cụm không tăng (phần ba cuối so với
  phần ba đầu dưới 10 ms). Đo trên rig netshoot mới (không apt, 9 người, simulcast): âm thanh che lấp đạt mọi hồ sơ (sạch ≤ 0,01;
  mất 5 % ≤ 0,008; 10 % ≤ 0,013; 20 % 0,048–0,058; trễ 150/300 ms ≤ 0,005); video đóng băng: sạch đạt khi chạy riêng (0 lần đơ),
  trễ 150/300 ms phần lớn 0, rải rác tới 0,09; mất 5 % ≤ 0,056; 10 % tới 0,195; 20 % 0,10–0,17. Mất 10–20 % còn trượt ngưỡng 0,02
  (cần FEC/NACK tốt hơn ở chiều xuống), chưa đóng Phase 6.
- BUG-065 (sửa cùng lúc): đổi đơn vị đồng hồ tràn `long` trên Linux sau 2,56 giờ (phản hồi transport-cc chiều lên sai).
- Chưa làm: giới hạn băng thông theo từng người trong cuộc gọi nhóm (mỗi trình duyệt một container).

## D36. Cuộc họp: lưu trữ, mã tham gia, mật mã và lời mời email (Phase 7, 2026-11-30)

- Bảng `meeting.meetings`, `meeting.invitees`, `meeting.invitation_mails` theo §5; giờ lưu UTC (`timestamptz`), múi giờ IANA
  lưu riêng để lặp lại giữ đúng giờ địa phương qua DST. RRULE: tập con RFC 5545 mà Teams cho chọn (FREQ, INTERVAL, COUNT/UNTIL,
  BYDAY có thứ tự, BYMONTHDAY, BYSETPOS); chưa trải thành các lần họp (lát sau, `meeting.occurrences`).
- Mã tham gia 12 chữ số (chữ số đầu khác 0), duy nhất toàn hệ thống (index unique, sinh lại khi trùng). Mật mã 6 ký tự không
  có ký tự dễ nhầm, **chỉ lưu băm PBKDF2-SHA256** (100 000 vòng, muối 16 byte) như §5 (`passcode_hash`).
- Hệ quả của việc chỉ giữ băm: mật mã chỉ có lúc tạo — trả cho người tổ chức một lần và đi trong thư mời **đầu tiên**. Thư đó
  nằm trong hàng đợi (`invitation_mails.passcode`) cho tới khi gửi xong rồi bị xoá ngay; thư cập nhật/huỷ không mang mật mã
  (người dự dùng liên kết tham gia). Lựa chọn khác (mã hoá thay vì băm) trái §5 nên không dùng.
- Lời mời: iCalendar REQUEST/CANCEL (RFC 5545, iTIP 5546) trong thư iMIP (RFC 6047, phần `text/calendar; method=…` của
  multipart/alternative), SEQUENCE tăng mỗi lần sửa/huỷ; ai bị bỏ khỏi danh sách nhận CANCEL. Hàng đợi gửi lại 1, 2, 4… phút,
  tối đa 8 lần; không có SMTP thì không gửi. VTIMEZONE dựng từ quy tắc của .NET (DTSTART 1970 khớp quy tắc) cho Outlook.

## D37. Phòng họp áp dụng tuỳ chọn cuộc họp: phòng chờ, vai trò, khoá (Phase 7, 2026-12-05)

- Phòng họp là cuộc gọi trong chat của cuộc họp (D34). Mở phòng không đổ chuông ai: cuộc gọi `Active` ngay, không có
  người `Pending`, nên không có "cuộc gọi nhỡ"; phòng trống 30 giây thì kết thúc như mọi cuộc gọi. Cuộc họp đã huỷ không mở phòng.
- Cửa phòng nằm ở chỗ cấp vé (`POST /calls/{id}/ticket`), vì nút media chỉ tin vé: người tổ chức luôn vào; người đã vào
  (hoặc đã được cho vào) quay lại được; cuộc họp khoá thì không nhận ai mới (`403 meeting_locked`); ai không thuộc nhóm
  "vào thẳng" thì thành `Lobby` và nhận `409 call_in_lobby`. Người tổ chức hoặc người trình bày đang trong phòng cho vào
  (`Admitted`, vé lần sau đi qua) hoặc từ chối (`Denied`, `403 call_denied` cho cuộc gọi đó) bằng `POST /calls/{id}/lobby`;
  người chờ biết qua `call.changed`. Người chờ bỏ đi (`decline`) thì ra khỏi danh sách, vào lại thì chờ lại.
- Vai trò tính từ tuỳ chọn khi cấp vé và ghi vào `call_participants.role`: người tổ chức (thêm quyền `Moderate`), người
  trình bày (mic, camera, chia sẻ), người dự (không chia sẻ như Teams; mic/camera theo tuỳ chọn). Nút media bỏ gói vé không
  cho phép (D33), giao diện khoá nút tương ứng. "Trong tổ chức" và "mọi người" hiện trùng nhau vì chưa có khách (T-178).
- Đổi tuỳ chọn/vai trò khi đang họp, đưa người ra, kết thúc cho mọi người: qua kênh điều khiển D38.
- Tuỳ chọn "cho chuyển tiếp" (`allowForwarding`, 2026-12-06): Microsoft hiện chỉ ghi "Turn off copying and forwarding of
  meeting chat and transcripts" (Teams Premium; support.microsoft.com "Meeting options in Microsoft Teams", đọc 2026-12-06),
  không có tuỳ chọn chặn chuyển tiếp lời mời. BlueChat hiểu công tắc theo nghĩa đó: tắt thì máy chủ từ chối chuyển tiếp tin
  ra khỏi chat cuộc họp với mọi người, cả người tổ chức (`403 meeting_forwarding_off`); danh sách chat mang `forwardingOff`
  để web bỏ nút Chuyển tiếp. Chặn sao chép trong trình duyệt không làm được thật (bài học 3) nên không làm giả.
  Cập nhật 2026-12-14 (T-458): support.microsoft.com "Invite people to a meeting in Microsoft Teams" (đọc 2026-12-14) có chặn chuyển
  tiếp lời mời ("If the organizer turned off Allow forwarding in Response options, you won't be able to forward the meeting or series").
  BlueChat giữ `allowForwarding` cho tin trong chat cuộc họp (đổi nhãn cho rõ) và thêm `allowInviteForwarding` riêng cho lời mời.
- "Thông báo vào/ra": cùng trang ghi "Announce when people dialing in join or leave" — báo người tổ chức khi "people calling
  in by phone" vào hoặc ra. Chỉ người gọi bằng điện thoại; PSTN ngoài phạm vi (đặc tả 11, T-139) nên BlueChat không có tuỳ
  chọn này (đọc 2026-12-06). Ai đang trong cuộc họp thì xem ở danh sách người tham gia và báo cáo điểm danh.

## D38. Kênh điều khiển Api → nút media cho việc điều hành cuộc họp (Phase 7, 2026-12-05)

- Api cần tác động lên người đang trong phòng (tắt mic, đổi quyền, đưa ra, kết thúc) mà vé đã cấp không đổi được. Kênh:
  Valkey pub/sub `bc:media:control:{nodeId}`, lệnh JSON phiên bản 1 (`BlueChat.Media.NodeCommand`: `Mute`, `Permissions`,
  `Remove`, `End`), kiểm lược đồ, tối đa 1 KiB; nút chỉ áp cho cuộc gọi nó đang giữ, lệnh sai thì ghi log và bỏ. Valkey là
  thành phần nội bộ có xác thực, cùng mức tin cậy Api đã dành cho bản đăng ký của nút ở đó (D34); không mở cổng HTTP mới
  trên nút. Lựa chọn khác: Api gọi HTTP tới nút (phải mở và bảo vệ thêm một cổng quản trị, biết địa chỉ nội bộ từng nút) — không dùng.
- Pub/sub không lưu: nút đang khởi động lại không nhận lệnh, nhưng khi đó cũng chẳng còn ai trong phòng để áp; sự thật nằm ở
  Api (`call_participants`): người bị đưa ra thành `Denied` nên vé mới bị từ chối, vai trò mới nằm ở `role` và vào lại nhận vé theo nó.
- Trên nút: `Mute` = không chuyển tiếp mic (người đó tự bật lại được, gửi `unmute`, nếu còn quyền mic); `Permissions` = thay
  quyền, cái bị lấy đi không còn được chuyển tiếp; `Remove`/`End` = gỡ khỏi phòng ngay rồi đóng WebSocket với lý do
  `removed`/`ended`. Trình duyệt được báo (`muted`, `permissions`, lý do đóng) và tắt mic/camera/chia sẻ tương ứng.
- Ai làm được: tắt mic và đưa ra — người tổ chức hoặc người trình bày đang trong phòng; đổi vai trò, kết thúc cho mọi người —
  chỉ người tổ chức; người tổ chức không bao giờ là đối tượng. Đổi tuỳ chọn cuộc họp khi đang họp áp vai trò/quyền mới cho
  mọi người trong phòng (ghi đè vai trò đã đổi tay).
- Kiểm thử: `NodeCommandTests` (lược đồ), `MeetingRoomTests.The_organiser_and_presenters_moderate…` (Api phát đúng lệnh),
  `tests/BlueChat.MediaNode.Tests` (nút thật trong tiến trình, WebSocket thật với offer Chromium từ corpus: tắt mic, bật lại,
  mất quyền mic, đưa ra, kết thúc chỉ đóng đúng cuộc gọi).

## D39. Nghiệm thu Phase 7 (50 người trong một phòng): chưa đo được trên máy phát triển (2026-12-06)

- Thử trước khi chạy 50 người (`call-browsers.mjs`, Chromium, 4 ô 320 px, CallLab trên máy): máy 32 GB nhưng chỉ còn
  ~2,5 GB RAM trống (các container BlueMail/BlueDrive/BlueID đang chạy), CPU trung bình ~65 %. 16 người: 14/16 đạt, đóng băng
  0–0,41. 9 người, bốn lần, xen kẽ mã hiện tại và mã trước phiên (`2868178`, worktree riêng, cùng cổng):

  | Mã | Lần | Người trượt (thiếu ô) | Đóng băng trung bình | Cao nhất |
  |---|---|---|---|---|
  | trước phiên | a / b | 1 / 4 | 0,155 / 0,139 | 0,42 / 0,30 |
  | hiện tại | a / b | 3 / 2 | 0,103 / 0,099 | 0,14 / 0,14 |

  Không có hồi quy từ các thay đổi Phase 7 (mã hiện tại không kém mã trước); dao động là do máy, như D35 đã ghi ở hồ sơ sạch.
- Vì vậy chưa thể kết luận nghiệm thu 50 người trên máy này: mỗi trình duyệt ~120 MB và mã hoá 3 lớp simulcast, 50 trình duyệt
  cần ~6 GB và nhiều CPU hơn máy đang còn. Cần: máy rảnh (tắt các container khác) hoặc nhiều máy/VM chia trình duyệt, nút media
  chạy riêng; khi đó chạy `PEOPLE=50 TILES=4 W=320` (và bản web client `web-meeting-lab.mjs` cho các tính năng họp).

## D40. Ghi hình, lát 1: bộ ghi WebM và ghép khung từ RTP (Phase 8, 2026-12-06)

- Thư viện `BlueChat.Media.Recording` (không I/O, như các thư viện giao thức khác): EBML (RFC 8794) tự viết; mỗi luồng một
  tệp WebM một track (§6.7 "ghi riêng từng luồng"): VP8 (`V_VP8`) hoặc Opus (`A_OPUS`, `OpusHead` RFC 7845, `CodecDelay` =
  pre-skip 312, `SeekPreRoll` 80 ms). Thang thời gian 1 ms; Cluster mới ở mỗi khung khoá video, sau 5 s âm thanh, hoặc trước
  khi độ lệch 16 bit tràn. Ghi theo dòng chảy với kích thước "chưa biết"; `Finish` ghi Cues rồi quay lại điền Duration, vị
  trí Cues trong SeekHead và kích thước Segment — tệp dừng giữa chừng (sập) vẫn phát được từ đầu.
- Ghép khung: Opus một gói một khung; VP8 theo RFC 7741 (bỏ phần mô tả, khung bắt đầu ở S=1 PID=0, kết thúc ở bit marker),
  thiếu gói giữa khung thì bỏ khung, sau mất gói không ghi gì tới khung khoá kế tiếp; kích thước lấy từ đầu khung khoá
  (RFC 6386 §9.1) nên đổi độ phân giải giữa chừng đi qua; timestamp/sequence RTP được "mở vòng" sang 64 bit.
- Đối chứng độc lập: Chromium mã hoá VP8/Opus thật bằng WebCodecs (khung khoá mỗi 30 khung, đổi 640×360 → 320×180), công cụ
  `tools/WebmMux` đóng gói bằng thư viện này, Chromium phát lại: thời lượng 3,000 s, giải mã 90/90 khung, thấy cả hai kích
  thước, tua bằng Cues tới 1,50 s, Opus giải mã được (`tests/phase0/webm-browser.mjs`). Thử đơn vị: `BlueChat.Media.Recording.Tests`.
- Chưa làm (lát sau): tiến trình `BlueChat.Recorder` nhận bản sao gói đã giải mã SRTP từ nút media qua kênh nội bộ có xác
  thực; bảng đồng bộ NTP ↔ RTP từ RTCP SR; VP9/AV1/H.264 (Matroska); lưu S3; biểu ngữ "đang ghi"; bản ghi trong chat; trình phát
  nhiều luồng (T-175).

## D41. Ghi hình, lát 2a: nút media chép luồng cho bộ ghi (Phase 8, 2026-12-06)

- Kênh: WebSocket riêng `/media/record` trên nút, mở bằng vé ES256 như vé cuộc gọi nhưng mang quyền mới `Record` (32) và không
  quyền gửi; một bộ ghi mỗi cuộc gọi (bộ thứ hai bị đóng với `already_recording`); phòng hết người thì kết nối đóng với
  `call_ended`. Không mở cổng mới ngoài cổng báo hiệu sẵn có; kênh có xác thực như §6.7 yêu cầu.
- Nội dung: gói RTP **đã giải mã SRTP**. Video đi qua SFU như cho mọi người nhận: bộ ghi là một người nhận ảo xem mọi camera
  và màn hình chia sẻ ở lớp đầy đủ — bộ chia chỉ đổi lớp ở khung khoá và giữ mỗi luồng liền mạch (SSRC/sequence/timestamp),
  người mới và màn hình mới được thêm vào cuối nên ô đang ghi không đổi người. Âm thanh được chép theo từng người nói (mọi
  người, không chỉ ba người to nhất). Mỗi gói kèm loại (âm thanh/camera/màn hình), người, thời điểm đến (µs, đồng hồ nút);
  tin đầu là văn bản với payload type Opus/RED của phòng.
- Đồng bộ: vì bộ chia viết lại timestamp video khi đổi nguồn/lớp, bảng NTP ↔ RTP từ RTCP SR của người gửi không áp thẳng cho
  luồng ô; bộ ghi dùng thời điểm đến trên đồng hồ chung của nút (độ trễ nhỏ nhất quan sát được làm mốc) cho mọi luồng, và SR
  khi có cho âm thanh (lát sau). Lệch tối đa cỡ jitter mạng.

## D42. Ghi hình, lát 2b: phiên ghi và thử đầu-cuối (Phase 8, 2026-12-06)

- `RecordingSession` (thư viện, không I/O) nhận tin của nút (D41): mỗi (người, loại) một tệp `<loại>-<người>.webm`, RED
  (RFC 2198) bóc thành khối Opus chính, video bắt đầu ở khung khoá đầu tiên có kích thước; thời gian quy về đồng hồ nút bằng
  độ lệch nhỏ nhất (đến − thời gian RTP) đã thấy của từng luồng; mỗi tệp bắt đầu ở 0, `manifest.json` ghi độ lệch của nó
  trên dòng thời gian bản ghi, thời lượng, số khung.
- Thử đầu-cuối (`tests/phase0/record-browsers.mjs`, CallLab + `tools/RecordLab`): hai Chromium gọi nhau, ghi 8 giây:
  4 tệp (mỗi người camera + âm thanh), độ lệch bắt đầu 0–45 ms, Chromium phát lại tất cả, video 640×360, Opus giải mã.

## D43. Ghi hình, lát 3: Api điều khiển bộ ghi (Phase 8, 2026-12-06)

- Hợp đồng Api ↔ bộ ghi (`RecorderProtocol`, JSON phiên bản 1 qua Valkey, như kênh điều khiển nút D38): bộ ghi tự đăng ký
  (`bc:recorders`, `bc:recorder:{id}` hết hạn 15 s); Api gửi `Start` (địa chỉ ổ ghi của nút + vé chỉ có quyền Record, 2 phút)
  hoặc `Stop` trên `bc:recorder:control:{id}`; bộ ghi báo `Ready` (kèm manifest, tệp đã ở bucket `bc-recordings`, khoá
  `{tenant}/{recording}/{tệp}`) hoặc `Failed` trên `bc:recorder:events`.
- Nút media báo thêm địa chỉ nội bộ (`BC_MEDIA_INTERNAL_URL`, ví dụ `http://media:8080`) để bộ ghi nối thẳng trong mạng
  triển khai, không qua Caddy.
- `chat.recordings`: mỗi cuộc gọi tối đa một bản đang ghi (ràng buộc unique có điều kiện). Ai được ghi: trong họp người điều
  hành và người trình bày (như Teams), cuộc gọi thường người đang trong cuộc gọi. `CallDto.Recording` cho biểu ngữ "đang
  ghi" (người vào sau cũng thấy). Cuộc gọi kết thúc → bản ghi chuyển `Stopping` và bộ ghi được báo. Bản ghi sẵn sàng → tin hệ
  thống `recording.ready` trong chat của cuộc gọi (mang id bản ghi), sự kiện `recording.changed`.
- Xem: `GET /recordings/{id}` (thành viên chat của cuộc gọi), `GET /recordings/{id}/files/{tệp}` chỉ phát tệp có trong
  manifest, theo byte range (S3 `Range`), để trình phát tua.

## D44. Ghi hình, lát 4: tiến trình bộ ghi (Phase 8, 2026-12-06)

- `BlueChat.Recorder` là tiến trình riêng (lệnh `recorder` của ảnh `bluechat/server`, dịch vụ `recorder` trong compose, không
  mở cổng ra ngoài): đăng ký mỗi 5 s, nhận lệnh của Api (D43), mỗi bản ghi một job: nối ổ ghi của nút (D41) bằng vé Record,
  ghi bằng `RecordingSession` vào thư mục tạm (tmpfs 4 GB), khi cuộc gọi kết thúc hoặc có lệnh dừng thì đóng tệp, tải mọi
  tệp và `manifest.json` lên `bc-recordings` (multipart 8 MB cho tệp lớn), báo `Ready`, xoá thư mục. Không nối được, lỗi I/O
  hay S3 → báo `Failed` kèm lý do. Tắt tiến trình thì dừng và hoàn tất mọi bản ghi trước.
- Thử: `RecorderJobTests` (nút media thật trong tiến trình): kết thúc theo cuộc gọi, dừng theo lệnh khi cuộc gọi vẫn tiếp,
  không nối được thì báo thất bại; ghi thật hai trình duyệt: `tests/phase0/record-browsers.mjs` (D42).

## D45. Ghi hình, lát 5: dòng sự kiện, sắp thứ tự gói, bộ ghi xin khung khoá (Phase 8, 2026-12-06)

- Dòng sự kiện (spec §6.7 "bố cục … theo dòng thời gian sự kiện"): nút gửi bộ ghi các tin văn bản trên cùng đồng hồ với
  gói — `speaker` khi người nói nổi bật đổi (cùng nhịp với tín hiệu `speaker` cho trình duyệt) và `screens` khi có người
  bắt đầu/thôi chia sẻ; lúc bắt đầu ghi gửi ngay trạng thái hiện tại. `manifest.json` thêm `events` (`atMs`, `type`,
  `participant` hoặc `participants`), bản 1 vẫn đọc được (trường thêm vào).
- Trình phát: màn hình chia sẻ hiện to đúng lúc đang được chia sẻ theo `screens`; người nói được viền sáng (lưới) hoặc
  hiện to (bố cục Người nói), theo `speaker`.
- Sắp thứ tự (BUG-067): `ReorderBuffer` mỗi luồng, giữ tối đa 300 ms theo thời điểm đến hoặc 1024 gói; gói trễ hơn chỗ đã
  nhả hoặc trùng bị bỏ. Bản ghi không phát trực tiếp nên độ trễ này không ảnh hưởng ai.
- Bộ ghi xin khung khoá: khi bộ ghép VP8 chờ khung khoá (mới vào, hoặc mất gói thật sau 300 ms), bộ ghi gửi
  `{"v":1,"type":"keyframe","kind":"camera"|"screen","participant":…}` qua WebSocket ghi, tối đa 2 lần/giây mỗi luồng tới khi
  có; nút tìm ô của luồng đó và xin người gửi qua bộ gộp PLI (500 ms) như PLI của trình duyệt.
- Bảng đồng bộ NTP ↔ RTP từ RTCP SR vẫn không dùng (D41: bộ chia viết lại timestamp video khi đổi lớp); đo thật lệch giữa
  các luồng trên dòng thời gian của trình phát < 60 ms (`tests/phase0/record-browsers.mjs`).

## D46. Ghi hình, lát 6: chính sách họp — ai được ghi, bản ghi hết hạn (Phase 8, 2026-12-06)

- Nguồn: Microsoft Learn "Manage Teams recording policies for meetings and events"
  (learn.microsoft.com/microsoftteams/meeting-recording, cập nhật 2026-11-07, đọc 2026-12-06) và "Manage the auto-expiration of
  Teams meeting recordings" (learn.microsoft.com/microsoftteams/manage-teams-recording-expiration-policy, cập nhật 2026-08-31,
  đọc 2026-12-06).
- `MeetingPolicySettings` (chính sách loại Meeting, cùng cơ chế gán/mặc định tenant như Messaging/Teams):
  `allowCloudRecording` (Microsoft không ghi giá trị mặc định ở trang trên; BlueChat để bật) và
  `newMeetingRecordingExpirationDays` (mặc định 120; 1–99 999; −1 là không hết hạn).
- "Both the organizer and recording initiator need to have recording permissions": bắt đầu ghi cần chính sách của người bấm
  và của người tổ chức cuộc họp đều cho phép; không thì 403 `recording_disabled`. Vai trò được bấm vẫn như D43.
- Hạn được đặt khi bắt đầu ghi theo chính sách của người bấm, không đổi về sau ("only affect newly created recordings").
  Hết hạn: Teams chuyển vào thùng rác của OneDrive/SharePoint; BlueChat không có thùng rác cho bản ghi nên vòng quét
  (`RecordingExpiry`, 10 phút, SKIP LOCKED) xoá ngay mọi tệp và manifest khỏi bucket, giữ dòng ở trạng thái `Expired` để tin
  trong chat và trình phát báo "đã hết hạn". Khôi phục trong thời gian thùng rác là việc của Phase 11 (tuân thủ) nếu cần.

## D47. Khách không tài khoản vào họp (T-178, Phase 8, 2026-12-06)

- Nguồn: Microsoft Learn "Manage anonymous participant access to Teams meetings, webinars, and town halls"
  (learn.microsoft.com/microsoftteams/anonymous-users-in-meetings, cập nhật 2026-11-07, đọc 2026-12-06) và "Overview of lobby
  settings and policies" (learn.microsoft.com/microsoftteams/who-can-bypass-meeting-lobby, cập nhật 2026-07-09, đọc 2026-12-06).
- Khách ẩn danh không qua BlueID: mở liên kết `/meet/<mã>`, nhập tên và mã truy cập. API trả một **thẻ khách** niêm phong
  bằng Data Protection (12 giờ, chỉ cho một cuộc họp), trình duyệt gửi lại trong header `X-BC-Guest` — không cookie nên không
  cần CSRF; thẻ không mở được chat, tệp hay danh bạ (các route đăng nhập vẫn trả 401). Mã họp duy nhất toàn hệ thống nên mã
  xác định luôn tenant. Sai mã truy cập trả như sai liên kết (404).
- Theo Teams: khách chờ tới khi có người của tổ chức bắt đầu cuộc họp ("always wait in the lobby until a verified participant
  starts the meeting"); vào phòng chờ trừ khi "ai được bỏ qua phòng chờ" là Mọi người; cuộc họp khoá thì không nhận khách mới;
  tên kèm nhãn "Chưa xác minh" (Teams: "Unverified"); không có chat, ghi chú, Hỏi & đáp ("Don't have access to meeting chat
  before and after the meeting", "collaborative meeting notes"). Vai trò: người trình bày chỉ khi "ai trình bày" là Mọi người,
  còn lại là người dự.
- Chính sách họp của người tổ chức `allowAnonymousUsersToJoinMeeting` ("Anonymous users can join a meeting unverified");
  trang không nói mặc định, BlueChat để bật. Tắt → 403 `anonymous_join_disabled`.
- Khách là `chat.call_participants` có `guest_name`, `user_id` là id trong thẻ khách (không thuộc danh bạ). Không có sự kiện
  thời gian thực cho khách: trang khách hỏi lại mỗi 3 giây khi chờ; vé mới khi nối lại cũng lấy qua đường đó. Điểm danh
  ghi khách theo tên đã nhập.
- Chưa làm: xác minh khách bằng mã qua email (Teams Premium), "Anonymous users and dial-in callers can start a meeting".

## D48. Webhook đến và tập con Adaptive Cards (T-210, T-042, 2026-12-06)

- Nguồn: Microsoft Learn "Create incoming webhooks with Workflows for Microsoft Teams"
  (learn.microsoft.com/microsoftteams/platform/webhooks-and-connectors/how-to/add-incoming-webhook, cập nhật 2026-10-28),
  "Types of cards" (…/task-modules-and-cards/cards/cards-reference, cập nhật 2026-10-23), "Create and send messages"
  (…/webhooks-and-connectors/how-to/connectors-using), đọc 2026-12-06.
- Teams đã ngừng webhook kiểu Office 365 connector (05/2026); webhook nay là của Workflows, "linked only to specific users
  (owners of the workflow)", "configured for a specific channel or chat", người sở hữu bật/tắt/xoá. BlueChat làm giống ý đó,
  không sao chép giao diện Workflows: người dùng tạo webhook cho một chat hoặc kênh mình đăng được (menu "…" của chat, nút
  "Webhook…" trên thanh tab kênh); URL bí mật `…/api/v1/hooks/{id}/{bí mật}` chỉ hiện một lần (lưu SHA-256 của bí mật); tối
  đa 50 webhook mỗi người.
- Bài đăng vào URL: `{"text":"…"}` hoặc phong bì của Teams `{"type":"message","attachments":[{"contentType":
  "application/vnd.microsoft.card.adaptive","content":{…}}]}` (một thẻ). MessageCard cũ không hỗ trợ (400). Tối đa 28 KB (413);
  giới hạn 4/giây, 60/30 giây, 100/giờ mỗi webhook, đếm cả yêu cầu hỏng (429, đếm trong Valkey). Sai id, sai bí mật, đã tắt
  hoặc đã xoá đều trả 404 như nhau.
- Tin được gửi **là của người sở hữu** qua đúng lệnh gửi thường (`JobIdentity`): vẫn kiểm thành viên, điều tiết kênh (kênh có điều tiết:
  theo công tắc "Webhook đến được đăng" của kênh thay cho luật người, 2026-12-12, D91), cổng chat họp…; hiện "qua <tên webhook>". Người sở hữu không còn hoạt động → 403. Tin có thẻ không sửa được (409).
- Tập con thẻ (kiểm và dựng lại ở máy chủ, chỉ giữ thuộc tính trong danh sách): phiên bản ≤ 1.6; TextBlock (text, size,
  weight, color, isSubtle, wrap, maxLines, horizontalAlignment), Image (https hoặc data URL PNG/JPEG/GIF Base64), Container,
  ColumnSet/Column, FactSet, ActionSet; Action.OpenUrl (http/https), Action.ShowCard, Action.ToggleVisibility — đúng nhóm
  Teams hỗ trợ trong thẻ webhook ("supported actions are Action.OpenURL, Action.ShowCard, Action.ToggleVisibility";
  Action.Submit không). Phần tử/hành động ngoài tập con: bỏ nếu có `fallback: "drop"` (quy tắc của Adaptive Cards), còn lại
  400 kèm đường dẫn (`card.actions[0]`). Giới hạn 8 tầng, 200 phần tử, 6 hành động mỗi nhóm.
- Bộ hiển thị web tự viết (`AdaptiveCard.tsx`): chỉ dựng phần tử React, không HTML từ thẻ; Markdown nhỏ của TextBlock
  (**đậm**, _nghiêng_, [liên kết](https://…), danh sách); liên kết mở tab mới `noopener noreferrer`; ảnh `no-referrer`;
  căn trái/phải theo hướng chữ (start/end).
- Chưa làm: Action.Execute/Submit (cần Bot API, T-212), thẻ do bot cập nhật, webhook đi (T-211).

## D49. Lên lịch họp vào kênh (T-142, T-088, 2026-12-06)

- Nguồn: Microsoft Support "Schedule a meeting in Microsoft Teams" (support.microsoft.com/office/schedule-a-meeting-in-microsoft-teams-
  943507a9-8583-4c58-b5d2-8ec8265e04e5, đọc 2026-12-06, trang không ghi ngày): ô "Add channel"; "everyone in the team will be
  able to see it and join it in that channel"; "This feature isn't available in private channels"; "Add other attendees who
  are outside the team"; "Channels can't be edited or added once the invite is sent".
- Hộp tạo cuộc họp có ô "Thêm kênh" (một kênh chuẩn hoặc kênh chia sẻ của nhóm chưa lưu trữ). Lúc tạo: một bài đăng trong
  kênh (qua đúng luật đăng của kênh) báo cuộc họp, luồng bài là chat của cuộc họp (như "họp ngay", D-T146); người được mời,
  kể cả ngoài nhóm, là thành viên luồng đó và nhận thư mời như thường. Kênh riêng tư → 400 `channel_meeting_private`. Sửa
  cuộc họp không đổi kênh.
- Vào họp từ bài đăng: người đọc được kênh vào luồng; nếu phòng chưa mở thì người vào đầu tiên mở phòng (cuộc họp đã lên
  lịch); "họp ngay" đã kết thúc thì không mở lại (409 `call_ended`, như trước).
- Khác Teams có chủ ý: không gửi thư mời riêng cho mọi người trong nhóm (Teams nói vậy cho đường "Schedule a channel meeting";
  với nhóm lớn đó là thư hàng loạt) — người trong nhóm thấy bài đăng trong kênh.

## D50. Webhook đi (T-211, 2026-12-06)

- Nguồn: Microsoft Learn "Create Outgoing Webhooks" (learn.microsoft.com/microsoftteams/platform/webhooks-and-connectors/how-to/
  add-outgoing-webhook, cập nhật 2026-11-23, đọc 2026-12-06): "Webhooks are scoped at the team level"; tên là chỗ "@mention";
  địa chỉ "HTTPS endpoint"; khoá HMAC "doesn't expire and is unique for each configuration"; chữ ký `Authorization: HMAC
  <base64>` = HMAC-SHA256 trên thân yêu cầu với khoá giải Base64; "five seconds to respond"; câu trả lời `{"type":"message",
  "text"|"attachments"}` "appear in the same reply chain"; "only … in public channels"; thẻ chỉ có openURL.
- BlueChat: webhook đi thuộc một nhóm, chủ nhóm thêm/gỡ trong bảng quản lý nhóm (trang không nói ai được tạo; giống mục
  "Manage team > Apps"), thành viên xem danh sách để biết tên nào @nhắc được. Tên 1–40 ký tự (chữ, số, khoảng trắng, -, _),
  duy nhất trong nhóm. Khoá 32 byte, hiện một lần (Base64), lưu niêm phong bằng Data Protection.
- Kích hoạt: bài hoặc trả lời trong **kênh chuẩn** có "@Tên" đứng riêng (không khớp "email@Tên.x"), không phân biệt hoa thường;
  tin đến qua webhook không kích hoạt (tránh vòng lặp); kênh riêng tư và kênh chia sẻ không kích hoạt.
- Gửi: bảng `chat.outgoing_webhook_calls` (bền qua khởi động lại), worker gửi ngay khi được đánh thức, xem lại mỗi 5 giây,
  nhận việc bằng SKIP LOCKED; **gửi một lần** (đánh dấu trước khi gọi; Teams không nói có thử lại). Nội dung theo lược đồ
  activity mở của Bot Framework (type, id, timestamp, text, from, conversation, recipient, channelData gồm tenant/team/channel).
  Chặn SSRF như xem trước liên kết: kiểm địa chỉ lúc kết nối, chỉ địa chỉ công khai, không theo chuyển hướng; 5 giây; câu trả
  lời ≤ 28 KB. Lỗi lưu lại (`callback_timeout`, `callback_address_refused`, `callback_status_4xx`…).
- Câu trả lời đăng vào cùng luồng, lưu dưới người tạo webhook (giữ quyền kênh, DLP, kiểm duyệt, tuân thủ của người đó) nhưng là
  **của ứng dụng** (2026-12-08): cột `chat.messages.by_app`, mọi người thấy tên webhook kèm nhãn "Ứng dụng" thay cho tên người; người
  tạo không sửa/xoá/khôi phục được nó như tin của mình (403 `app_message`). Khác webhook đến (D48), vốn là tin của người sở hữu "qua
  <tên>". Thẻ đi qua cùng bộ kiểm tập con.

## D51. Quản trị chính sách (T-231, T-232, T-235, T-238, 2026-12-06)

- Quyền mới `chat.admin.policies.view` (quản trị tenant, cán bộ tuân thủ) và `chat.admin.policies.edit` (quản trị tenant).
- API `api/v1/admin/policies`: liệt kê theo loại, tạo/sửa (tên + cài đặt), đặt mặc định tổ chức (một mặc định mỗi loại, chỉ
  mục unique có điều kiện), xoá (không xoá mặc định; người đang có nó về mặc định), gán cho người (thay chính sách cùng loại
  họ có), bỏ gán, xem chính sách hiệu lực của một người với mọi khoá đã điền. Mọi thay đổi ghi nhật ký kiểm toán (cũ/mới).
- Thứ tự áp dụng như trước (Teams: gán trực tiếp > nhóm > Global): gán trực tiếp > mặc định tổ chức > giá trị nền tảng.
  Gán theo nhóm chờ nhóm danh bạ BlueID (Z1/B3).
- Chỉ các loại đã có bộ cài đặt: Nhắn tin, Nhóm, Cuộc họp. Cài đặt được đọc chặt theo kiểu (khoá lạ → 400
  `policy_settings_invalid`) và kiểm khoảng (cỡ tệp 1–250 000 MB, hạn bản ghi −1 hoặc 1–99 999, ≤ 200 tên miền tab). Chỉ lưu
  khoá được đặt: khoá vắng mặt là "theo nền tảng", nên nền tảng đổi giá trị mặc định thì chính sách không giữ giá trị cũ.
- Web: trang Quản trị hiện phần Chính sách cho người có quyền xem (sửa khi có quyền sửa); mỗi cài đặt có lựa chọn "Theo nền
  tảng".

## D52. Xem và xuất nhật ký kiểm toán (T-243, 2026-12-06)

- `GET api/v1/admin/audit` (quyền `chat.admin.audit.view`): hàng mới nhất trước, lọc theo tiền tố hành động, khoảng thời gian,
  người; phân trang theo id (`before`), tối đa 500 mỗi trang. `GET …/export`: CSV UTF-8 có BOM, cũ trước, tối đa 50 000 dòng;
  ô theo RFC 4180 và chặn chèn công thức (`CsvCells`, dùng chung với báo cáo điểm danh về sau). `GET …/verify` (đã có) kiểm
  chuỗi băm.
- Bảng `audit.audit_logs` không có bộ lọc tenant tự động (chuỗi băm nối mọi tenant), nên truy vấn luôn lọc `tenant_id` của
  người xem trong mã; test kiểm hàng của tổ chức khác không lộ.
- Web: phần "Nhật ký kiểm toán" trong trang Quản trị cho người có quyền xem: lọc, xem thêm, tải CSV, kiểm chuỗi.

## D53. Số liệu chất lượng cuộc gọi và bảng cho quản trị (spec §6.8, T-242, 2026-12-06)

- Web: vòng đo 2 giây (T-166) đọc thêm jitter và số gói âm thanh nhận, kiểu kết nối (cặp ứng viên được chọn: udp, tcp hay
  relay); `QualityWindow` gom 30 lần đo thành một bản tóm tắt mỗi phút (khứ hồi trung bình/lớn nhất, mất gói lên/xuống,
  jitter, số gói), phần còn lại gửi khi rời cuộc gọi. Gửi `POST /calls/{id}/quality`; mất thì thôi, không gửi lại.
- API: chỉ người đã vào cuộc gọi gửi được; tối đa 300 báo cáo mỗi người mỗi cuộc gọi; thời điểm theo đồng hồ trình duyệt
  được kẹp trong 24 giờ qua. Phân loại lúc nhận theo Microsoft Learn "Stream Classification in Call Quality Dashboard"
  (learn.microsoft.com/microsoftteams/stream-classification-in-call-quality-dashboard, cập nhật 2026-06-18, đọc
  2026-12-06): âm thanh **kém** khi trên 500 gói và một trong khứ hồi > 500 ms, mất gói > 0,1, jitter > 30 ms; ≤ 500 gói là
  **chưa phân loại**.
- Video (cùng trang, "Video Classifier", 2026-12-06): trình duyệt gửi thêm số gói video nhận, tỉ lệ khung hình không hiện
  (`framesDropped / framesReceived` của mọi luồng video nhận) và tỉ lệ mất gói video. Trên 500 gói thì theo "chỉ số đầu tiên
  có": mất khung > 50 % là kém; không có số khung thì mất gói > 0,15 (BlueChat không gửi FEC video nên đây là tỉ lệ sau FEC).
  Bỏ bước "Video Frame Rate Avg < 7": khe video của BlueChat lần lượt mang camera và màn hình chia sẻ, màn hình đứng yên chạy
  dưới 7 khung/giây là bình thường (bộ phân loại chia sẻ màn hình của Microsoft cũng chỉ xét mất khung ở chiều nhận). Kết quả
  video lưu riêng (`video_quality`), bảng quản trị có số phút video kém; báo cáo cũ là chưa phân loại.
- Quản trị (`chat.admin.reports.view`): `GET admin/reports/call-quality?from&to` (≤ 93 ngày): tổng số cuộc gọi/phút/phút kém,
  tỉ lệ kém theo kiểu kết nối, 50 cuộc gọi nhiều phút kém nhất; `…/calls/{id}` từng phút của từng người. Trang Quản trị có
  phần "Chất lượng cuộc gọi".
- Khách không tài khoản (D47) gửi bằng thẻ khách: `POST guest/calls/{id}/quality` với header `X-BC-Guest`; chỉ khi thẻ đúng
  cuộc họp và khách đã được cho vào cuộc gọi đó; báo cáo hiện tên khách đã nhập.
- Theo tuần (2026-12-07, đặc tả 10.2 "tổng hợp theo tuần"): bảng tổng hợp có `byWeek` — mỗi tuần từ thứ Hai 00:00 UTC
  (`date_trunc('week', …, 'UTC')`, gom trong cơ sở dữ liệu vì mỗi người mỗi phút một dòng): số cuộc gọi, phút, phút kém và tỉ lệ,
  phút video kém.
- Theo toà nhà (2026-12-07, "theo vị trí"): quản trị viên (`tenant.edit`) tải tệp dữ liệu toà nhà theo đúng bố cục Microsoft Learn
  "Upload tenant and building data in Call Quality Dashboard" (cập nhật 2026-07-22, đọc 2026-12-07): không dòng tiêu đề, phẩy hoặc TAB,
  16 cột NetworkIP, NetworkName, NetworkRange, BuildingName, …, InsideCorp, ExpressRoute, VPN, PublicIP (14–16 cột). Tệp thay cả danh
  sách (`admin.network_sites`); dòng sai hoặc dải chồng lấn ("checked for any overlapping ranges") → không lưu gì, trả từng dòng lỗi.
  Mỗi phút báo cáo ghép theo **địa chỉ API nhìn thấy** (sau proxy tin cậy `BC_TRUSTED_PROXIES`): trình duyệt không lộ địa chỉ nội bộ
  (ứng viên mDNS), nên khác CQD (dùng mạng con của máy). Khớp dải hẹp nhất, nếu không khớp thì đúng một mạng có PublicIP trùng
  (người đi ra internet qua NAT của toà nhà). Tên toà nhà lưu vào báo cáo lúc ghi (`building`); bảng tổng hợp có `byBuilding`.
- Theo loại mạng (2026-12-07, "dây/Wi-Fi/di động"): trình duyệt gửi `network` = wired/wifi/mobile/vpn khi biết. Nguồn: trường
  `networkType` của ứng viên cục bộ đang dùng (Chromium có, không chuẩn: "ethernet", "wifi", "cellular", "vpn", "unknown"; thử bằng
  Playwright 2026-12-07: Chromium có trường, Firefox không), rồi `navigator.connection.type` (Network Information API, thử nghiệm;
  Chromium desktop không có `type`). Firefox/Safari: không rõ → nhóm "unknown", không đoán. Bảng tổng hợp có `byNetwork`; từng phút
  hiện mạng và toà nhà.
- Đứng hình (2026-12-07, "đóng băng khung hình theo người"): mỗi phút trình duyệt gửi số lần và tổng thời gian video nhận được bị
  đứng (`freezeCount`, `totalFreezesDuration` của webrtc-stats; thử Playwright 2026-12-07: Chromium và Firefox đều có). Không đưa vào
  phân loại tốt/kém (bộ phân loại của Microsoft không dùng); hiện theo từng người từng phút và cộng theo cuộc gọi, cuộc gọi có đứng
  hình cũng vào danh sách cần xem.
- Phía nút media (2026-12-13): mỗi giây nút đã tính tỉ lệ mất và jitter của từng luồng gửi lên cho báo cáo nhận RTCP (RFC 3550
  §6.4); các giây có âm thanh (bỏ giây tắt tiếng) vào cửa sổ 60 giây theo người (`UplinkWindow`), nút ghi mỗi 5 s vào
  `bc:media:uplink:{callId}:{node}` (hết hạn 15 s). Khi trình duyệt gửi phút của mình, API gắn kèm `NodeLossUpAvg`/`NodeJitterUpMsAvg`
  (cột "Tại máy chủ" ở bảng từng phút). Chỉ để xem đối chiếu, không vào phân loại tốt/kém (ngưỡng của Microsoft dựa trên số đo phía
  thiết bị); không có nút hay Valkey thì để trống, báo cáo của trình duyệt vẫn lưu.

## D54. Báo cáo sử dụng (T-241, 2026-12-06)

- `GET admin/reports/usage?from&to` (≤ 93 ngày, quyền `chat.admin.reports.view`) và `…/usage/export` (CSV UTF-8 có BOM, ô an
  toàn): mọi người đang hoạt động của tổ chức (cả người không làm gì), với hoạt động gần nhất (tin hoặc vào cuộc gọi), số tin
  trong chat, số tin trong kênh (bài và trả lời), số lần vào cuộc gọi, số cuộc họp đã tổ chức (tạo trong khoảng), số cuộc họp
  đã dự (phòng họp đã vào), số phút trong cuộc gọi (theo điểm danh của nút media, cắt ở cuối khoảng); tổng số người có hoạt
  động. Chỉ tin người viết (không tính tin hệ thống).
- Excel đọc thẳng CSV này; không làm tệp .xlsx riêng.
- Trang Quản trị có phần "Báo cáo sử dụng" (7/30/90 ngày, tải CSV).
- Thiết bị (2026-12-07; Learn "Microsoft Teams device usage report", cập nhật 2026-06-15, đọc 2026-12-07: mỗi người, có "active
  in the Teams desktop client on a Windows-based computer", "in the Teams web client", iOS, Android…): heartbeat hiện diện mang
  `platform` (`windows` = ứng dụng Windows WebView2, `android`/`ios` = ứng dụng web trên điện thoại, nhận theo User-Agent và màn
  cảm ứng của iPadOS, `web` = trình duyệt trên máy tính). Khi người dùng đang hoạt động, máy chủ ghi `admin.device_activity` một
  dòng mỗi người/ngày UTC/loại (`ON CONFLICT DO NOTHING`, bộ nhớ đệm để không ghi mỗi 30 giây). Báo cáo thêm các loại đã dùng
  trong khoảng cho từng người, số người theo loại, và cột Windows/Web/Android/iOS trong CSV. BlueChat không có ứng dụng Mac/Linux/
  ChromeOS riêng: dùng trên các máy đó tính là Web. Loại do máy khách tự báo (như mọi báo cáo dùng thiết bị), chỉ dùng thống kê.

## D55. Quản trị nhóm (T-230, 2026-12-06)

- Quyền mới `chat.admin.teams.view/edit` (quản trị tenant). `api/v1/admin/teams`: tìm nhóm, lọc nhóm không còn chủ, nhóm đã
  xoá trong 30 ngày (Microsoft 365 giữ nhóm đã xoá 30 ngày); xem thành viên; thêm người làm chủ/thành viên hoặc đổi vai trò,
  gỡ người; lưu trữ/bỏ lưu trữ; xoá; khôi phục.
- Không viết lại luật: lệnh quản trị bật chế độ "hành động như quản trị" của `TeamAccess` cho yêu cầu đó rồi gọi đúng lệnh của
  chủ nhóm (giới hạn số chủ/thành viên, không hạ chủ cuối cùng, không đổi vai trò khách, gỡ khỏi kênh riêng và thẻ…). Quản trị
  viên không trở thành thành viên (hàng thành viên giả, không lưu). Mỗi hành động ghi nhật ký kiểm toán (`team.*`).
- Trang Quản trị có phần "Nhóm".

## D56. Chính sách cuộc gọi (T-233, 2026-12-06)

- Nguồn: Microsoft Learn "Set-CsTeamsCallingPolicy" (learn.microsoft.com/powershell/module/teams/set-csteamscallingpolicy,
  cập nhật 2026-10-15, đọc 2026-12-06).
- `CallingPolicySettings` cho cuộc gọi trong chat (cuộc họp theo chính sách họp): `allowPrivateCalling` ("turn off all calling
  functionality"; trang không nói mặc định, BlueChat để bật) — tắt thì không bắt đầu, không nhận vé (không trả lời được),
  không bị gọi tới; `busyOnBusy` Enabled/Disabled ("New or incoming calls will be rejected with a busy signal" khi đang trong
  cuộc gọi) — người bận không đổ chuông, ghi nhỡ trong cuộc gọi nhóm; nếu không ai trong chat nhận được thì người gọi nhận 409
  `call_nobody_available`. Chưa làm "Unanswered" và "UserOverride" (cần cài đặt cuộc gọi của người dùng), nhạc chờ (BlueChat
  chưa phát nhạc khi giữ máy).
- Quản trị viên đặt và gán như các loại khác (D51); trang chính sách có loại "Cuộc gọi".

## D57. Lưu giữ và giữ pháp lý (T-250, T-251, 2026-12-06)

- Nguồn: Microsoft Learn "Learn about retention for Microsoft Teams" (learn.microsoft.com/purview/retention-policies-teams,
  cập nhật 2026-06-25, đọc 2026-12-06): vị trí "Teams chats" và "channel messages" (kênh riêng tư theo kênh; kênh chia sẻ theo
  nhóm cha); hành động giữ, xoá, giữ rồi xoá; thời hạn "based on when they were created"; tin bị xoá "no longer visible in the
  Teams app … for all users"; giữ pháp lý/eDiscovery chặn xoá vĩnh viễn; tệp và bản ghi không thuộc vị trí Teams.
- BlueChat: chính sách lưu giữ của tổ chức (vị trí: chat, tin kênh; hành động; 1–36 500 ngày). Mốc xoá của một vị trí =
  max(thời hạn xoá nhỏ nhất, thời hạn giữ lớn nhất) — giữ thắng xoá. Vòng quét mỗi giờ (Purview chạy 1–7 ngày một lần) xoá vĩnh
  viễn trong kho tin (`IMessageStore.PurgeAsync`, giữ quy ước chỉ kho tin ghi bảng tin): thân, thẻ, nhắc tên, bản chuyển tiếp và
  mọi phiên bản cũ; dòng giữ lại (dãy số liên tục) với `purged_at` + xoá; người đọc thấy "đã bị xoá theo chính sách lưu giữ",
  không khôi phục được (409 `message_purged`). Tin đã bị người dùng xoá cũng thuộc diện (đến hạn thì mất hẳn); trước hạn, xoá
  của người dùng chỉ là xoá mềm nên "giữ" luôn được đáp ứng.
- Giữ pháp lý: theo người (mọi chat người đó đang hoặc đã ở) và theo nhóm (mọi kênh của nhóm); đang giữ thì không gì bị xoá
  vĩnh viễn; gỡ giữ thì chính sách áp lại. Quyền `chat.admin.compliance.view/edit` (quản trị tenant, cán bộ tuân thủ); mọi thay
  đổi ghi kiểm toán. API có xem trước số tin sẽ bị xoá; giao diện hỏi xác nhận trước khi thêm chính sách.
- Tệp (2026-12-06): Microsoft giữ tệp chia sẻ trong chat ở OneDrive của người gửi, tệp trong kênh ở site SharePoint của nhóm —
  hai vị trí riêng ngoài vị trí Teams. BlueChat làm tương ứng hai vị trí riêng trong cùng chính sách: "Tệp trong chat"
  (`ChatFiles` = 4) và "Tệp trong kênh" (`ChannelFiles` = 8), cùng quy tắc giữ thắng xoá, cùng phạm vi (người/nhóm) và giữ pháp
  lý như tin. Đến hạn thì dòng tệp bị đánh dấu xoá trước (không ai được trao tệp nữa) rồi xoá byte trong kho đối tượng; tin
  mang tệp vẫn còn (tin là vị trí khác). Xem trước có thêm số tệp.
- Người dùng xoá tệp đang bị giữ (2026-12-26, BUG-341): tệp biến mất với mọi người như thường, nhưng dòng tệp mang trạng thái `Kept` và dữ liệu ở lại
  kho, kể cả các phiên bản trước và tệp đã tải lên mà chưa gửi. Bị giữ hay không tính như tin: chat có người bị giữ đang hoặc đã ở, kênh của nhóm bị giữ.
  Hết giữ và hết 30 ngày trễ (T-964) thì `FileCleanup` xoá. Không cần cột mới. Xoá bài, thư mục, kênh hay nhóm chỉ là xoá mềm nên không mất dữ liệu.
  Hai ngoại lệ: xoá cả tổ chức theo BlueID (hợp đồng 7.2) xoá tất cả; bản ghi cuộc họp vẫn hết hạn theo D46, không xét giữ pháp lý.
- Tệp đưa thẳng vào tab Tệp không thuộc tin nào nên tìm và xuất eDiscovery (D58) chưa thấy; dữ liệu bị giữ thì vẫn còn trong kho.
- Chưa làm: bản ghi (đã có hạn riêng, D46), báo cho ứng dụng đang mở (tin bị xoá hiện ra ở lần tải sau).

## D58. eDiscovery: tìm và xuất kèm kê khai SHA-256 (T-252, 2026-12-06)

- Quyền riêng `chat.admin.ediscovery.run`, chỉ cho vai trò tuân thủ (BlueID `Chat.ComplianceReader`): quản trị tenant không tự
  có quyền đọc tin của mọi người (tách nhiệm vụ như vai trò eDiscovery Manager của Microsoft Purview).
- Tìm (`POST admin/compliance/ediscovery/search`): từ khoá (bỏ dấu, không phân biệt hoa thường như mọi tìm kiếm của BlueChat;
  `%`, `_` khớp đúng ký tự), người gửi, khoảng thời gian, vị trí (chat, tin kênh). Gồm tin người dùng đã xoá và các phiên bản
  trước (sửa tin không giấu được từ), và những gì tin mang theo (BUG-301): bản chuyển tiếp (chữ, tên người viết, tiêu đề), lựa chọn
  thăm dò, chữ trên thẻ, tiêu đề bài đăng, tên tệp; mỗi kết quả hiện các phần đó. Không gồm chữ bên trong tệp; không gồm tin đã bị lưu giữ xoá vĩnh viễn (D57). Trả tổng và 100 tin mới nhất.
- Xuất (`…/export`): ZIP gồm `messages.jsonl` (mỗi dòng một tin: chỗ, người gửi, thời điểm, sửa/xoá, văn bản, HTML, thẻ, mọi
  phiên bản trước, tin chuyển tiếp, thăm dò) và `manifest.json` (thời điểm, người xuất, truy vấn, số tin, có bị cắt ở 50 000 không, SHA-256 và cỡ của
  `messages.jsonl`). Mỗi lần tìm và xuất ghi nhật ký kiểm toán (kèm SHA-256).

## D59. Rào thông tin và ngăn rò rỉ dữ liệu, mức cơ bản (T-253, T-254, 2026-12-06)

- Nguồn: Microsoft Learn "Information barriers in Microsoft Teams" (learn.microsoft.com/purview/information-barriers-teams,
  cập nhật 2026-11-16) và "Learn about data loss prevention in Microsoft Teams" (learn.microsoft.com/purview/dlp-microsoft-teams,
  cập nhật 2026-08-28), đọc 2026-12-06.
- Rào thông tin: phân đoạn (danh sách người) và rào giữa hai phân đoạn, chặn **hai chiều** (trang không nói chiều; BlueChat
  chọn hai chiều — một chiều chỉ làm được bằng cách gom hai phân đoạn khác). Hiệu lực: không thấy nhau trong tìm người và tìm
  kiếm chung ("aren't visible in the people picker"); không mở chat 1-1 hay nhóm có cặp bị chặn ("the conversation isn't
  started"); không thêm người vào chat có người bị chặn với họ; chat cũ giữa họ đọc được nhưng không gửi, không gọi ("existing
  chat conversations become read-only", "the voice call is blocked"). Không vào được phòng gọi/họp đang có người bị chặn.
- Áp vào cái đã có (2026-12-06, cùng trang, `updated_at` 2026-11-16): lưu phân đoạn hoặc thêm rào thì `BarrierEnforcement` gỡ
  người vi phạm khỏi chat nhóm ("removes the users who are affected by the policy from group chat … They can still see old
  conversations") — kèm thông báo hệ thống "đã xoá", lịch sử tới thông báo đó vẫn đọc được — và khỏi nhóm ("removes the
  non-compliant users from the group and team", rời kênh riêng, bỏ thẻ, đóng bài như khi bị xoá). Trang không nói chọn ai:
  BlueChat lấy thành viên theo thứ tự vào (cùng lúc thì người tạo chat trước; ở nhóm thì chủ nhóm trước), ai bị chặn với người
  đã giữ thì bị gỡ — cố định, không đoán.
- DLP: chính sách với loại dữ liệu (số thẻ tín dụng 13–19 chữ số qua kiểm Luhn; số CCCD 12 chữ số có mã tỉnh 001–096) và từ
  khoá (nguyên từ, bỏ dấu, không phân biệt hoa thường), vị trí chat/tin kênh. Tin vi phạm bị chặn **trước khi đăng** khi gửi
  và khi sửa (422 `dlp_blocked`, người gửi thấy lý do; người nhận không nhận được gì). Regex có giới hạn thời gian.
- Gửi đè có lý do (T-254, "block with override"): chính sách có `allowOverride`; khi mọi chính sách bị chạm đều cho phép, máy
  chủ trả 422 `dlp_override_needed` và nhận lại với `dlpOverrideReason` (1–500 ký tự), ghi kiểm toán `dlp.override` kèm
  chính sách và lý do. Áp dụng như nhau cho gửi và sửa tin chat, tạo bài, trả lời và sửa trong kênh (2026-12-06); web hỏi lý
  do ở mọi chỗ đó (`withDlpReason`).
- Báo cho cán bộ tuân thủ (2026-12-06): Learn "dlp-microsoft-teams" (`updated_at` 2026-08-28) nói Teams không gửi thư cho người
  dùng, chỉ gắn cờ tin; "dlp-policy-reference" (2026-11-25) mô tả cảnh báo cho "compliance officer" trên bảng DLP Alerts. BlueChat:
  mỗi lần chặn ghi kiểm toán `dlp.blocked` (người, chat/kênh, các chính sách — không ghi nội dung nhạy cảm) trên kết nối riêng để
  còn lại dù yêu cầu bị huỷ; trang Quản trị → Rào thông tin và DLP có "Lần khớp DLP gần đây" (chặn và gửi đè kèm lý do) cho ai có
  quyền xem kiểm toán. Không gửi thư (BlueChat chưa gửi thư cảnh báo cho quản trị).
- Thêm 2026-12-07: loại IBAN (mẫu + mod 97, ISO 13616); tệp văn bản thuần gửi kèm (text/*, JSON, XML, CSV, theo kiểu hoặc đuôi)
  được đọc tối đa 1 MB mỗi tệp cùng tên tệp và xét chung với nội dung tin (chỉ khi tổ chức có chính sách DLP bật).
- Thêm 2026-12-07: tệp Word/Excel/PowerPoint (Office Open XML, ECMA-376: .docx/.xlsx/.pptx và bản có macro, tối đa 25 MB) được mở
  bằng `System.IO.Compression` + `XmlReader` của .NET (không thêm thư viện): chữ trong `w:t` (thân, đầu/chân trang, chú thích,
  ghi chú), `a:t` (trang chiếu, ghi chú trang chiếu), chuỗi dùng chung và giá trị ô của Excel (trừ chỉ số chuỗi). Run nối liền
  trong một đoạn (số bị Word tách qua nhiều run vẫn khớp), đoạn xuống dòng. Chống tệp độc: không tin kích thước khai trong ZIP,
  đọc tối đa 32 MB XML mỗi tệp rồi dừng, cấm DTD, phần hỏng thì bỏ qua; lấy tối đa 1 triệu ký tự. Office nhị phân cũ
  (.doc/.xls/.ppt), PDF và ảnh vẫn chưa mở.
- Chưa làm: tệp Office/PDF/ảnh (cần trích văn bản), các loại dữ liệu khác.
- Quản trị: quyền tuân thủ (D57); mọi thay đổi ghi kiểm toán; trang Quản trị có phần riêng.

## D60. Webinar, lát 1: đăng ký (T-185, T-186, T-188 phần đăng ký, 2026-12-06)

- Nguồn: Microsoft Support "Get started with Microsoft Teams webinars" (đọc 2026-12-06, trang không ghi ngày) và Learn
  "Manage who can schedule and attend events" (learn.microsoft.com/microsoftteams/set-up-webinars, cập nhật 2026-11-07):
  "Anyone can register for a public webinar. Members of an organizer's org can register for private webinars"; "capacity
  limits, manual registration approval, and waitlists"; "custom questions"; người dự nhận thư "containing webinar info and the
  link to join it"; người dự "have limited audio and video permissions"; webinar tới 1 000 người.
- Webinar là cuộc họp loại `Webinar` (tận dụng phòng, lịch, thư mời, điểm danh): người trình bày được mời đích danh; tuỳ chọn
  mặc định: chỉ người tổ chức và người trình bày trình bày, người dự không mic, không camera. Cài đặt đăng ký: công khai/riêng
  tư, sức chứa 1–1 000, duyệt tay, danh sách chờ (khi có sức chứa), tối đa 10 câu hỏi (bắt buộc hay không), mở/đóng.
- Trang đăng ký theo mã cuộc họp (duy nhất toàn hệ thống): công khai — ai có liên kết cũng xem và đăng ký bằng tên + email;
  riêng tư — chỉ người của tổ chức đã đăng nhập, đăng ký chính mình. Một email chỉ một đăng ký còn hiệu lực. Trạng thái: đã
  đăng ký / chờ duyệt / danh sách chờ / bị từ chối / đã huỷ. Huỷ (bằng liên kết riêng hoặc người tổ chức) giải phóng chỗ và
  người đầu danh sách chờ được lên.
- Đã đăng ký → thư mời (iCalendar) với **liên kết vào riêng** `/webinar/{mã}?t={bí mật}` thay cho mã và mật mã của cuộc họp
  (lưu SHA-256 của bí mật); người của tổ chức còn được thêm làm khách mời (lịch, chat). Người tổ chức xem, duyệt/từ chối/huỷ,
  xuất CSV danh sách đăng ký kèm câu trả lời.
- Lát 2 (cùng ngày): **vào bằng liên kết riêng** — `POST guest/meetings/{mã}/join` nhận `webinarToken` thay cho tên và mật
  mã; người dự là cùng một khách (mã đăng ký) với tên đã đăng ký, qua phòng chờ như khách D47. **Thư nhắc** 1 ngày và 1 giờ
  trước giờ bắt đầu (worker 5 phút), mỗi người một lần mỗi mốc, mang cùng liên kết riêng (bí mật được niêm phong bằng Data
  Protection để gửi lại; chỉ SHA-256 dùng để so). Đăng ký sau một mốc thì không nhận thư của mốc đó. **Thư huỷ** (iTIP CANCEL)
  khi người dự huỷ, bị người tổ chức huỷ, hoặc cả webinar bị huỷ; liên kết của webinar đã huỷ không vào được nữa.
- Web (cùng ngày): trang `/webinar/{mã}` (đăng nhập hay không): chi tiết, chỗ còn lại, đăng ký (tên, email, câu hỏi — đã
  đăng nhập thì đăng ký chính mình); mở bằng liên kết riêng (`?t=`) thì có "Vào webinar" (trang khách, bỏ qua tên/mật mã) và
  "Huỷ đăng ký của tôi". Lịch: "Webinar mới" (người trình bày, công khai/riêng tư, sức chứa, danh sách chờ, duyệt tay, câu
  hỏi) và với người tổ chức nút "Đăng ký" (liên kết chia sẻ, danh sách kèm câu trả lời, duyệt/từ chối/huỷ, đóng/mở, CSV).
- Rà an ninh (2026-12-06): biểu mẫu đăng ký công khai gửi thư tới địa chỉ người điền — có thể bị dùng để dội thư hoặc lấp
  đầy webinar. Giới hạn trong Valkey (mọi nút API dùng chung): mỗi địa chỉ máy khách 10 lần/giờ, mỗi email 3 lần/ngày; quá thì
  429 `rate_limited`. Người đăng nhập của tổ chức không bị giới hạn này.
- Báo cáo (T-188): danh sách đăng ký (web và CSV) kèm thời gian đã dự, cộng mọi cuộc gọi của webinar; người của tổ chức theo
  tài khoản, người ngoài theo khách mà liên kết riêng tạo ra (mã đăng ký).

## D61. Town hall, lát 1: một nút (T-189, T-190, 2026-12-06)

- Nguồn: Learn "Plan for Teams events" (learn.microsoft.com/microsoftteams/plan-events, cập nhật 2026-11-04), "Manage Q&A"
  (cập nhật 2026-07-09), "Meetings, webinars and town halls feature comparison" (cập nhật 2026-09-17): "Host events for up to
  10,000 attendees in a view-only experience, with Q&A"; "attendees can't turn on their microphones and cameras";
  "Only presenters and organizers can use their audio and video"; "Presenters are limited to 100"; "Others are hidden from
  view"; "Lobby: not available"; organisers dùng phòng xanh rồi bắt đầu sự kiện; Hỏi & Đáp có thể kiểm duyệt.
- Town hall là cuộc họp loại `TownHall`: người trình bày được mời đích danh (≤ 100); tuỳ chọn ép người dự không mic/camera
  (lưu tuỳ chọn khác cũng không mở được), Hỏi & Đáp kiểm duyệt bật sẵn. Liên kết là đường vào, **không mật mã** (sự kiện phát
  rộng); "riêng tư" = người trong tổ chức, "công khai" = cả người không tài khoản (vẫn theo chính sách khách D47).
- **Phòng xanh**: trước khi người tổ chức bấm Bắt đầu (`EventStartedAt`), người tổ chức và người trình bày vào phòng được;
  người dự (cả khách) chờ ở trạng thái phòng chờ. Bắt đầu: mọi người đang chờ được cho vào cùng lúc; sau đó vào thẳng.
- **Người dự không thấy nhau**: `GET call` và sự kiện `call.changed` gửi cho người dự chỉ có người tổ chức/trình bày, chính họ
  và số người đang xem (`audience`); một payload chung cho cả khán giả (trừ người đang chờ/vừa được cho vào cần dòng của
  mình). Người tổ chức/trình bày thấy đủ.
- Lát 2: ghép tầng SFU để vượt một nút (Z7: 300 người tương tác/nút), đo số người xem đạt được.

## D62. Ghép tầng SFU giữa các nút media (Phase 12, T-189, 2026-12-06)

- Mục tiêu: một town hall vượt sức một nút (Z7: ~300 người/nút). Kiểu ghép: **gốc → biên, một chiều**. Nút host cuộc gọi
  (gốc) giữ người tổ chức và người trình bày; khán giả, khi gốc đã dùng ≥ 80 % sức chứa, vào nút live có nhiều chỗ nhất
  (biên). Họp thường và người trình bày không bao giờ sang biên (họp tương tác nhiều nút để sau).
- **Vé** (sửa sau rà an ninh 2026-12-06, BUG-076): vé của người xem là vé thường cho nút biên. Nơi relay và **vé Relay** (vé
  cho nút gốc với quyền mới `Relay`, sống 12 giờ vì dùng lại khi nối lại) đi từ API tới nút biên qua **Valkey** (lệnh
  `Upstream` trên kênh điều khiển của nút, D38), không bao giờ qua trình duyệt; mỗi người xem mới được đặt vào biên thì API gửi
  vé mới. Gốc chỉ nhận vé đúng tên nút và có quyền Relay; một tap cho mỗi vé (nối lại thay tap cũ). Caddy công khai trả 404
  cho `/media/relay` và `/media/record` (chỉ dùng trong mạng nội bộ).
- **Kết nối**: biên mở **một WebSocket mỗi cuộc gọi** tới gốc khi người xem đầu tiên đến; vé người xem sau làm mới vé dùng
  khi nối lại (lùi 0,5–5 s). Gói ở dạng của phòng (đã giải mã, xoá phần mở rộng tiêu đề, PT âm thanh chuẩn hoá) nên phòng của
  biên chuyển tiếp như gói của người gửi tại chỗ: slot, Last-N âm thanh theo mức âm (gửi kèm), đổi lớp simulcast ở khung
  khoá. Nhị phân v1: `[1][cờ: khung khoá, video][mức âm][người gửi 16 octet][RTP]`; văn bản: publish (trước gói đầu của mỗi
  luồng), leave, roster, hands, states, spotlight, reaction; chiều lên: keyframe (gộp theo luồng), layers (lớp khán giả biên
  dùng — gốc giữ lại lớp không ai ở biên xem và tính các lớp biên dùng vào yêu cầu lớp gửi cho trình duyệt), reaction.
- Thông điệp từ biên được kiểm: `layers` chỉ cho người đang gửi ở gốc, cảm xúc chỉ trong bộ của BlueChat và tối đa một
  lần mỗi 300 ms mỗi người. Người chỉ xem (không mic, camera, màn hình) nhận roster gồm người có thể gửi và chính họ, không
  thấy nhau (cả ở gốc lẫn biên).
- Mất relay: người của gốc rời phòng biên tới khi nối lại. Hàng đợi gửi của gốc có giới hạn, đầy thì bỏ gói cũ nhất (như
  đường truyền nghẽn). TCP giữa hai nút trong mạng nội bộ: không mất gói, độ trễ thêm ~1 RTT nội bộ.
- **API**: số người và danh sách người của một cuộc gọi giờ ghi **theo nút** (`bc:media:call:{call}:{node}`,
  `bc:media:people:{call}:{node}`), API cộng/gộp qua các nút live (điểm danh, kết thúc khi trống). Lệnh điều khiển (tắt mic,
  quyền, mời ra, kết thúc) gửi tới mọi nút live; nút không có cuộc gọi/người đó bỏ qua.
- Đo lại sau sửa an ninh: 6 và 8 người xem đạt; lượt đầu ngay sau khi khởi động lab đôi khi có 1–2 lần đứng hình ở vài người
  xem (vẫn ≥ 119 khung/10 s), các lượt sau 0 lần.
- **Đo (2026-12-06)**, `tests/phase0/cascade-browsers.mjs`, hai CallLab trên cùng máy (gốc, biên dùng chung khoá ký),
  Chromium thật: người trình bày (1280×720, simulcast 3 lớp) ở gốc, người xem ở biên. 4, 8, 12, 24 và **40 người xem**: tất
  cả giải mã video người trình bày (≥ 200 khung/10 s) và nhận tiếng, 0 lần đứng hình; gốc chỉ thấy một relay và không thấy
  người xem. Người xem xin lớp nhỏ (LAYER=0): gốc giữ lại hai lớp lớn, gói qua relay 1 028 so với 2 905 khi xin lớp đầy.
  Giới hạn đo là máy chạy trình duyệt (khoảng 15 trang mỗi tiến trình Chromium, RAM), không phải nút: con số mục tiêu
  (Teams 10 000 người xem) cần nhiều máy tải; ghi lại khi có (cùng phép thử 50 người của Phase 7, D39).
- **Người xem tổng hợp (2026-12-08)**, `tools/ViewerLoad`: mỗi người xem là đúng cái trình duyệt với vé chỉ xem là đối với nút —
  WebSocket + offer (ba phần âm thanh và một phần video chỉ nhận, BUNDLE, rtcp-mux), ICE phía điều khiển (nút là ICE-lite), DTLS
  client (OpenSSL như nút), SRTP của BlueChat; xem người trên sân khấu, xin khung khoá bằng PLI khi lỡ khung đầu, đếm gói giải mã được
  theo loại, khung khoá VP8, khoảng trống dài nhất giữa hai gói video (> 500 ms tính là đứng hình). Không giải mã hình/tiếng. Người
  trình bày là Chromium thật (`cascade-browsers.mjs` với `CALL=` cố định, simulcast). Một máy (16 luồng, ~3 GB RAM trống), gốc + N
  nút biên + trình duyệt + bộ tạo tải cùng chạy, lớp nhỏ nhất, 30 s:

  | Người xem | Nút biên | Kết nối | Có hình + tiếng | Đứng hình | Kết nối p50/p99 | Khoảng trống p50/p99 |
  |---|---|---|---|---|---|---|
  | 100 | 1 | 100 | 100 | 0 | 78 / 340 ms | 108 / 108 ms |
  | 300 | 1 | 300 | 300 | 0 | 163 / 335 ms | 95 / 96 ms |
  | 600 | 1 | 481 | 481 | 0 | 230 / 18 327 ms | — (quá sức một nút: 81 không có answer, 36 hết giờ DTLS) |
  | 600 | 3 | 600 | 600 | 0 | 105 / 500 ms | 129 / 155 ms |
  | 900 | 3 | 900 | 900 | 0 (lần đầu 89 người trống 0,5 s) | 124 / 506 ms | 115 / 313 ms |
  | 1 200 | 4 | 1 200 | 1 200 | 0 | 124 / 448 ms | 125 / 196 ms |
  | 2 000 | 4 | 2 000 | 2 000 | 0 | 234 / 5 398 ms | 194 / 343 ms |

  Lúc 900 người, mỗi nút biên (300 người) dùng ~0,55 lõi, bộ tạo tải ~2 lõi; máy ~70 %. Lỗi BUG-140 (gói RTX thăm dò bị chuyển tiếp
  lại) tìm ra nhờ phép đo này. 10 000 người vẫn cần nhiều máy (≈ 34 nút biên ở mức 300/nút của Z7, và bộ tạo tải trên máy khác).

## D63. Chính sách sự kiện: webinar và town hall (T-234, 2026-12-06)

- Nguồn: Learn "Set-CsTeamsEventsPolicy" (learn.microsoft.com/powershell/module/microsoftteams/set-csteamseventspolicy, cập
  nhật 2026-08-05) và "Set up webinars and town halls" (learn.microsoft.com/microsoftteams/set-up-events, cập nhật 2026-11-07):
  AllowWebinars, AllowTownhalls ("Enabled (Default)"), EventAccessType / TownhallEventAttendeeAccess ("By default … Everyone"),
  RecordingForWebinar / RecordingForTownhall (mặc định Enabled); "If you change the value to Off after a user schedules an
  event, they can't run or start the event". Hai trang lệch nhau về mặc định và tên giá trị: BlueChat theo trang hướng dẫn.
- Lưu ở loại chính sách `LiveEvents` (đã có trong enum), theo **người tổ chức** (gán riêng → mặc định tổ chức → giá trị nền).
  Giá trị truy cập: `Everyone` / `EveryoneInCompanyExcludingGuests` cho cả webinar và town hall (BlueChat chưa có khách mời
  B2B nên "tổ chức và khách" của Teams gộp vào "chỉ tổ chức"; xem lại ở T-240).
- Áp dụng: tạo webinar/town hall (403 `webinars_disabled`, `townhalls_disabled`); webinar công khai / town hall công khai khi
  chính sách chỉ cho tổ chức (403 `webinar_public_disabled`, `townhall_public_disabled`, cả khi lưu cài đặt webinar); webinar
  công khai tạo trước khi đổi chính sách không còn hiện với người ngoài, không nhận đăng ký ẩn danh, khách không vào được;
  bắt đầu town hall khi đã bị tắt (403); ghi hình webinar/town hall theo chính sách sự kiện (thêm vào chính sách họp).
- Giao diện (2026-12-08): `/me` mang `webinars`, `townHalls`, `publicWebinars`, `publicTownHalls`; lịch không có "Webinar mới" /
  "Town hall mới" khi bị tắt, và hai hộp thoại không có lựa chọn công khai khi chính sách chỉ cho tổ chức (webinar mặc định chỉ
  tổ chức) (BUG-145).

## D64. Thiết lập truy cập của khách (T-236, 2026-12-06)

- Nguồn: Learn "Configure guest access in Microsoft Teams" (learn.microsoft.com/microsoftteams/set-up-guests, cập nhật
  2026-08-07) và "Guest experience" (2026-02-04): "an organization-wide setting"; tắt thì "existing guests lose access" (vẫn
  giữ, bật lại thì có lại); các mục Make private calls, Video conferencing, Screen sharing (Not enabled / Single application /
  Entire screen), Meet now in channels, Edit/Delete sent messages, Chat. Microsoft không ghi mặc định: BlueChat để bật.
- Khách là tài khoản BlueID `acct = guest` (đã có `users.is_guest`). Thiết lập lưu ở loại chính sách `Guest` có sẵn: chính
  sách mặc định của tổ chức là thiết lập toàn tổ chức (vẫn gán riêng được). Chỉ áp cho khách; với thành viên `GuestAsync` là null.
- Áp dụng: tắt truy cập → mọi yêu cầu và kết nối thời gian thực của khách bị 403 `guest_access_disabled` (kết quả nhớ 30 s mỗi
  khách); gọi riêng → gộp vào chính sách gọi; sửa/xoá tin → gộp vào chính sách nhắn tin; camera và chia sẻ màn hình → bỏ khỏi
  quyền trên vé cuộc gọi (Single application coi như cho phép: trình duyệt cho người dùng chọn cửa sổ, BlueChat không ép được);
  họp ngay trong kênh → 403; Chat tắt → khách không gửi tin trong chat (vẫn đăng trong kênh của nhóm mình).
- Giao diện (2026-12-08): "Họp ngay" của khách gộp vào chính sách họp nên `/me.meetNow` của khách theo thiết lập khách, kênh không
  còn nút "Họp ngay" (BUG-148); sửa/xoá tin và gọi điện đã đi qua `/me` từ trước.
- Giphy, meme, sticker, immersive reader: BlueChat không có các tính năng đó nên không có mục tương ứng.

## D65. Khách mời: giới hạn trải nghiệm (T-240 phần không cần BlueID, 2026-12-06)

- Nguồn: Learn "Guest experience in Teams" (learn.microsoft.com/microsoftteams/guest-experience, cập nhật 2026-02-04): khách
  không "Create a team", "Discover and join a public team", "Create meetings or access schedules", "Add apps (tabs, bots, or
  connectors)", không làm chủ nhóm; khách vẫn đăng, sửa, xoá bài trong kênh.
- BlueChat (khách = `acct = guest`): 403 `guest_not_allowed` khi khách tạo nhóm, vào nhóm công khai, tạo cuộc họp (cả webinar,
  town hall), tạo webhook đến, thêm tab; tìm nhóm công khai trả rỗng. Đã có trước: không vào nhóm bằng mã, không làm chủ, danh
  bạ giới hạn, không ghim tin. Web ẩn nút tạo/vào nhóm và tạo cuộc họp với khách.
- Còn lại của T-240: **mời khách** từ BlueChat cần BlueID cho sản phẩm gọi lời mời bằng thẻ người dùng (yêu cầu R1, Z1);
  hiện khách do quản trị BlueID mời rồi chủ nhóm thêm vào nhóm như thành viên.

## D66. Chat và kênh gộp chung hoặc tách riêng (T-015, 2026-12-06)

- Nguồn: Microsoft Support "Explore the new chat and channels experience in Microsoft Teams"
  (support.microsoft.com/office/the-new-chat-and-channels-experience-in-microsoft-teams-c6f38016-d59c-4226-b0f3-caef4e60f91e,
  đọc 2026-12-06): danh sách chat có "Customize view" chọn **Combined** hoặc **Separate**; kiểu gộp có mục "Teams and channels"
  xếp kênh theo nhóm.
- BlueChat: thiết lập cá nhân `chatLayout` = `separate` (mặc định, như trước) hoặc `combined`. Gộp: danh sách Chat thêm mục
  "Nhóm và kênh" (nhóm chưa lưu trữ, mỗi nhóm với các kênh); bấm một kênh mở kênh đó ở màn nhóm; thanh ứng dụng bỏ mục Nhóm
  (đường `/teams` vẫn dùng để hiện kênh). Đổi trong Cài đặt, mục thời gian và hiển thị.
- Kênh mở ngay trong khung chat (2026-12-07): `TeamsPage` có chế độ nhúng (`embedded`) chỉ hiện nội dung kênh (bài đăng, tệp,
  ghi chú, tab), trang Chat đặt nó vào khung chính thay cho chat; các bảng quản lý nhóm/kênh vẫn ở màn nhóm.
- Bộ lọc danh sách: tất cả, chưa đọc, chat, cuộc họp, tắt tiếng, và "Kênh" khi gộp. Chưa có: tuỳ chọn "chỉ tên kênh".

## D67. Quyền của khách trong nhóm (T-060, 2026-12-06)

- Nguồn: Microsoft Support "Change team settings in Microsoft Teams" (đọc 2026-12-06): mục **Guest permissions** — "Allow guests
  to create and update channels", "Allow guests to delete channels", mặc định tắt; Learn "Private channels": "Guests can't
  create them".
- Thiết lập nhóm thêm `GuestsCanCreateUpdateChannels`, `GuestsCanDeleteChannels` (mặc định tắt, chủ nhóm bật trong Cài đặt
  nhóm › Quyền của khách). Quy tắc kênh đọc quyền của khách như quyền thành viên (`ForGuests`): khách không bao giờ tạo kênh
  riêng tư/chia sẻ, thẻ hay tab. Tài khoản khách luôn mang vai trò Guest trong nhóm (BUG-071).
- Trang Nhóm của khách đọc hai thiết lập đó: bật thì có nút thêm kênh (chỉ kênh chuẩn), xoá kênh khi được xoá (BUG-147, 2026-12-08).

## D68. Phép thử tải chat, lần đo đầu (Phase 12, 2026-12-06)

- `ChatLoadTests` (chạy khi `BC_LOAD=1`; `LOAD_PEOPLE`, `LOAD_MESSAGES`, `LOAD_PARALLEL`): người dùng thật theo cặp chat 1-1,
  gửi qua API (PostgreSQL 16 và Valkey thật trong container, API chạy trong tiến trình phép thử), mỗi sự kiện
  `chat.message.created` của người nhận được nghe trên Valkey như Gateway nghe. Đo tin/giây, độ trễ gửi và độ trễ tới người
  nhận, số giao dịch CSDL mỗi tin (`pg_stat_database.xact_commit`, gồm cả các worker nền).
- **Số đo trên máy phát triển** (Windows, Docker Desktop, API + phép thử + PostgreSQL + Valkey chung một máy):
  1 người gửi tuần tự: 34 ms/tin (p50), 28 tin/s. 200 người × 50 tin, 64 yêu cầu song song: **301 tin/s**, gửi p50 205 ms /
  p99 295 ms, tới người nhận p50 198 ms / p99 287 ms; 10 000/10 000 tin tới đủ người nhận, 0 lỗi.
- Thấy và sửa: mỗi truy vấn EF mượn một kết nối từ pool và Npgsql gửi `DISCARD ALL` khi trả lại → thêm một vòng tới CSDL mỗi
  truy vấn. BlueChat không giữ trạng thái phiên nên đặt `No Reset On Close` (trừ khi chuỗi kết nối tự đặt); gửi tin không có
  bản nháp không còn mở giao dịch + khoá. Số giao dịch mỗi tin 26 → 15; độ trễ gần như không đổi, nên chi phí chính không ở số
  vòng mà ở xử lý trong API (kiểm tuân thủ, nạp lại tin để trả về) và việc mọi thứ chạy chung máy.
- Bước 2 (cùng ngày): tin vừa ghi không còn nạp lại cảm xúc (chưa thể có), tệp và thăm dò khi yêu cầu không mang chúng. Bản
  Release: 1 người gửi 30 ms/tin, 12,8 giao dịch/tin; 64 song song **339 tin/s**, tới người nhận p50 178 ms / p99 264 ms. Một
  vòng tới PostgreSQL từ tiến trình API đo được 0,95 ms (Docker Desktop): khoảng hai phần ba thời gian một tin là các vòng
  tuần tự, phần còn lại là xử lý trong API.
- **Gateway** (`GatewayLoadTests`, `BC_LOAD=1`, `GW_CONNECTIONS`, `GW_ROUNDS`): hai nút Gateway thật (Kestrel, SignalR qua
  WebSocket) và client trong cùng tiến trình, mỗi người một kết nối, mỗi đợt mỗi người một sự kiện qua Valkey. 10 000 kết nối
  trong 18,5 s (542 kết nối/s, gồm cấp tài khoản lần đầu), ~131 KB mỗi kết nối tính **cả hai đầu** (client và máy chủ chung
  tiến trình), 5 đợt × 10 000 sự kiện: 50 000/50 000 tới, p50 164 ms / p99 378 ms tính từ lúc đẩy cả đợt. Ước lượng Z7
  (50 000 kết nối/nút, 20–40 KB/kết nối phía máy chủ) cần đo bằng client ở máy khác.
- **Chưa đạt ước lượng Z7** (2 000 tin/s trên máy 8 nhân riêng): cần đo lại với API chạy riêng (container, Release) và
  PostgreSQL trên máy riêng; bước tối ưu tiếp theo: bỏ các truy vấn nạp lại tin vừa tạo (cảm xúc, tệp, thăm dò rỗng) và gộp
  các kiểm tra trước khi ghi.

## D69. Ứng dụng desktop bọc web, Windows (Phase 13, 2026-12-06)

- **Kiểu bọc**: cửa sổ WinForms (.NET 10) với WebView2 mở chính trang web của tổ chức. Đăng nhập đi qua đăng nhập web (BFF,
  D32): API giữ thẻ, WebView2 chỉ giữ cookie phiên trong thư mục dữ liệu riêng (%LOCALAPPDATA%\BlueChat\WebView2). Vì vậy
  ứng dụng **không cần** client BlueID riêng (loopback RFC 8252, R3) — chỉ cần khi sau này có client gốc không qua web.
- **Cầu nối web ↔ ứng dụng** (`BlueChat.Desktop.Core.BridgeMessage`, web `src/desktop/bridge.ts`), chỉ nhận từ trang của đúng
  máy chủ: web → `notify` (thông báo Windows, chỉ hiện khi cửa sổ không ở trước; bấm mở đúng trang), `badge` (số chưa đọc ở
  tiêu đề và khay); ứng dụng → `navigate` (đường dẫn trên máy chủ, không tải lại trang), `toggleMute`.
- **Khay**: đóng cửa sổ = ẩn xuống khay (vẫn nhận thông báo); menu Mở, Khởi động cùng Windows, Kiểm tra cập nhật, Thoát.
  **Tự khởi động**: HKCU\…\Run (`--background`). **Liên kết `bluechat:`**: HKCU\Software\Classes\bluechat, đăng ký lại mỗi
  lần chạy; `bluechat://chat?c=…` → `/chat?c=…` trên máy chủ đã cấu hình, không bao giờ ra máy chủ khác; một bản chạy duy
  nhất (mutex), bản sau trao liên kết qua named pipe của người dùng. Không cần quyền quản trị.
- **Phím tắt toàn cục tắt mic**: RegisterHotKey, mặc định Ctrl+Alt+M (đặt được trong desktop.json), gửi `toggleMute` cho
  màn cuộc gọi (chỉ khi có quyền mic). Bị ứng dụng khác chiếm thì báo ở khay.
- **Tự cập nhật có kiểm chữ ký** (mật mã .NET): máy chủ phục vụ `/desktop/windows-x64.json` (tệp kê) và gói zip; tệp kê ký
  ECDSA P-256/SHA-256 trên văn bản chuẩn của mọi trường (sản phẩm, nền tảng, phiên bản, URL https, SHA-256, kích thước). Ứng
  dụng mang khoá công khai (`src/BlueChat.Desktop.Windows/release-key.pem`); kiểm chữ ký → đúng sản phẩm/nền tảng → mới hơn →
  tải → đúng kích thước và SHA-256 → giải nén qua thư mục tạm vào %LOCALAPPDATA%\BlueChat\app\{phiên bản} → `current.txt`. Lần
  chạy sau, bản cũ khởi động bản mới nhất. Giữ hai bản gần nhất. Khoá bí mật **không ở trong kho**: tạo ngày 2026-12-06 tại
  %APPDATA%\BlueChat-release\release-key.private.pem trên máy phát triển; chủ sản phẩm giữ bản sao an toàn (mất khoá thì phát
  hành bản mới với khoá mới bằng tay).
- Phát hành: `scripts/desktop-release.sh <phiên bản> <https://…/desktop/>` (publish win-x64 self-contained, zip,
  `tools/DesktopRelease` ký) vào `deploy/desktop` — container web phục vụ thư mục này ở `/desktop/` (`BC_DESKTOP_DIR`).
- Thử: `BlueChat.Desktop.Tests` (liên kết, chữ ký, cài đặt bản cập nhật kể cả gói bị sửa/khóa khác), Vitest `bridge.test.ts`;
  chạy thật trên Windows 11 với WebView2 Runtime: trang web hiện, bản thứ hai trao liên kết cho bản đang chạy, scheme đăng
  ký đúng. Lỗi tìm thấy khi chạy thật: `Main` cần `[STAThread]` cho WebView2.
- Biểu tượng ứng dụng, khay và thông báo: dấu riêng của BlueChat (`app.ico` 16–256 px dựng từ `web/public/icons/bluechat-512.png`).
- **Chưa làm**: macOS (WKWebView, .NET for macOS) cần máy Mac để build và thử; trình cài đặt (hiện chạy thẳng thư mục publish).

## D70. Dữ liệu mẫu (đặc tả 14.2, 2026-12-06)

- `BlueChat.TestSupport.SampleData`: nạp **qua API, như chính những người dùng** (không ghi thẳng CSDL, nên mọi luật nghiệp vụ,
  sự kiện, chỉ mục tìm kiếm đều như thật). Người dùng đến từ bộ phát thẻ thử (TestBlueId) — với BlueID thật, người dùng
  phải có trong danh bạ BlueID nên dữ liệu mẫu chỉ dành cho stack thử/trình diễn.
- Nội dung: hai tổ chức — "Northwind Labs" (tiếng Anh, Europe/London) và "Công ty Sao Mai" (tiếng Việt, Asia/Ho_Chi_Minh),
  mỗi tổ chức 20 người tên nhiều nước không trùng (tổng 40); ba nhóm mỗi tổ chức (toàn công ty, dự án, kinh doanh) với kênh
  chuẩn và kênh riêng tư, bài và trả lời; 8 chat 1-1 và 3 chat nhóm có lịch sử nhiều ngôn ngữ (Anh, Việt, Ý, Nhật, Tây Ban
  Nha, Đức, Pháp, Thái), cảm xúc, một tệp, một thăm dò có phiếu; cuộc họp ngày mai, một cuộc họp lặp hằng tuần, một cuộc họp
  của kênh. Thời gian tính từ lúc nạp, không tin nào ở tương lai.
- Chạy: `scripts/dev-up.sh --test --sample` (bộ phát thẻ thử nạp khi API sẵn sàng); người mẫu đăng nhập web bằng login hint
  là tên đăng nhập (ví dụ `amara.okafor`, `nguyen.thi.lan`). Chạy lại không nạp thêm. Phép thử: `SampleDataTests`.
- Chưa có: bản ghi hình mẫu (cần một cuộc họp có media thật qua bộ ghi).

## D71. Hiệu năng tải trang web (Phase 14, 2026-12-06)

- Đo bản build: trang đầu (kể cả trang đăng nhập) tải sẵn gói `calls` 916 KB (296 KB gzip) gồm màn cuộc gọi, trình soạn
  TipTap/ProseMirror, highlight.js và DOMPurify — vì `CallProvider` (bọc mọi trang) nhập `CallView` tĩnh.
- Sửa: `CallView` tải lười khi một cuộc gọi bắt đầu (`React.lazy`). Trình soạn (`RichEditor`, 214 KB gzip) và `SafeHtml` giờ
  nằm ở gói riêng, chỉ tải khi mở chat/kênh/cuộc gọi. Tổng JS tải sẵn của trang đầu ~700 KB → ~400 KB gzip.
- Bước 2: hộp phím tắt (antd Table kéo theo rc-table/tree/select) và hộp lời nhắn trạng thái (Select, Input, Modal) tải khi mở.
  Tổng JS tải sẵn của trang đầu (đo gzip mọi tệp `modulepreload` + `index`): **333 KB** (trước các bước ~700 KB).

## D72. Rà an ninh Phase 14 (2026-12-06)

- Ba lượt rà độc lập (agent chỉ đọc mã, kết quả kiểm lại trước khi sửa): ghép tầng SFU và ứng dụng desktop (BUG-076, BUG-077),
  các endpoint không cần đăng nhập (BUG-078), quyền và cách ly tổ chức của các tính năng từ Phase 8 (BUG-079). Mỗi lỗi có
  phép thử hỏng trên mã cũ và đạt sau khi sửa.
- Thay đổi chính sách: sửa lưu giữ, giữ pháp lý, rào chắn thông tin và DLP chỉ cho vai trò tuân thủ (`Chat.ComplianceReader`);
  quản trị viên tổ chức vẫn xem được (tách vai trò như Purview, sửa D57/D59). Khán giả town hall/webinar là thành viên chat
  vai trò `Audience` chỉ để vào cuộc gọi (D61).
- Ghi nhận không sửa (đủ nhỏ, có giới hạn): trả 409 khi email đã đăng ký webinar; ảnh https trong thẻ của webhook đến có
  thể dùng đếm người xem (chỉ người có bí mật webhook đăng được).

## D73. Chính sách ứng dụng (T-237, 2026-12-06)

- Nguồn: Microsoft Learn "Manage app permission policies in Microsoft Teams" (cập nhật 2026-02-27) và "Manage agents and app
  setup policies in Microsoft Teams" (2026-08-18), đọc 2026-12-06: quyền ứng dụng kiểm soát "on a per-user and per-app basis";
  "A user can't interact with any functionality of an app that the user isn't allowed to use".
- BlueChat chỉ có ứng dụng của chính nó (webhook đến, webhook đi, tab trang web, thăm dò), nên chính sách là một danh sách
  `blockedApps` ("chặn ứng dụng cụ thể, cho phép phần còn lại"); giá trị nền: không chặn gì. Tên lạ bị từ chối khi lưu.
- Áp ở máy chủ tại chỗ tạo (thêm webhook, thêm tab, tạo thăm dò → 403 `app_blocked`); thứ đã có vẫn chạy (người khác dùng).
- Ứng dụng tab của tổ chức (D87) cũng chặn được (2026-12-08): mục `app:<mã ứng dụng>` trong `blockedApps` (trang quản trị liệt kê
  ứng dụng của tổ chức cạnh ứng dụng sẵn có). Người bị chặn không thấy tab của ứng dụng trong kênh và chat, không có nó trong danh
  sách thêm tab, không thêm được (`app_blocked`) và không lấy được thẻ; người khác vẫn dùng như cũ.
  `/me` trả `blockedApps` để web ẩn lối vào; trang Ứng dụng liệt kê ứng dụng và đánh dấu "Bị chặn".
- Chính sách thiết lập ứng dụng (2026-12-07; Learn "Manage agents and app setup policies in Microsoft Teams", cập nhật 2026-08-18,
  đọc 2026-12-07): loại `AppSetup` có `pinnedApps` (các mục của thanh ứng dụng BlueChat — activity, chat, teams, calendar, calls,
  files, apps — theo thứ tự quản trị đặt; nền: tất cả, thứ tự của BlueChat; tên lạ/trùng bị từ chối) và `userPinning` (nền: bật).
  `/me` trả `appSetup`; mục không ghim nằm dưới nút "Ứng dụng khác" trên thanh. Khi `userPinning` bật, mỗi người lưu trong cài đặt
  `pinnedApps` (ghim thêm, thứ tự của mình, hiện dưới các ghim của quản trị — "display below those pinned by the admins") và
  `unpinnedApps` (bỏ ghim mục của quản trị — "can unpin … if user pinning is allowed"); tắt thì chỉ còn ghim của quản trị
  ("only the agents and apps pinned by the admins"). Khác Microsoft: ghim riêng không bị xoá khi tắt mà chỉ bị bỏ qua (bật lại thì
  có lại); áp ngay ở lần tải `/me` kế tiếp thay vì "a few hours". Tải ứng dụng tuỳ chỉnh để duyệt: `uploadCustomApps` (T-214).
- Cài sẵn (2026-12-13): `installedBots` (tối đa 100 bot của tổ chức, không trùng). Learn teams-app-setup-policies (cập nhật
  2026-08-18, đọc 2026-12-13): "Setup policies let you add the allowed agents and apps on behalf of users when they use Teams";
  "Users can't remove an agent or app from their client if an admin adds it". BlueChat cài ở lần mở `/me` kế tiếp (trừ khách): bot
  được cài cá nhân, có chat riêng với người đó và nhận `installationUpdate` như khi người đó tự mở; bot tắt thì bỏ qua; hai lần mở
  cùng lúc vẫn chỉ cài một lần (chỉ mục duy nhất). Người dùng không có lối gỡ bot cá nhân nên "không gỡ được" giữ đúng. Bỏ bot khỏi
  chính sách không gỡ bản đã cài (Learn không nói). Tab trang cá nhân của ứng dụng tuỳ chỉnh chưa có nên chưa cài sẵn được.

## D74. Chính sách họp: quyền lên lịch và tuỳ chọn mặc định (T-232, 2026-12-06)

- Nguồn: Set-CsTeamsMeetingPolicy (learn.microsoft.com/powershell/module/microsoftteams/set-csteamsmeetingpolicy, cập nhật
  2026-12-02, đọc 2026-12-06): `AllowMeetNow` "whether a user can start ad-hoc meetings", `AllowPrivateMeetingScheduling`,
  `AllowChannelMeetingScheduling`, `AutoAdmittedUsers`, `DesignatedPresenterRoleMode`.
- BlueChat lấy các giá trị không cần tổ chức liên kết: ai vào thẳng `OrganizerOnly | InvitedUsers | EveryoneInCompany | Everyone`,
  ai trình bày `OrganizerOnlyUserOverride | EveryoneInCompanyUserOverride | EveryoneUserOverride`. Giá trị nền giữ hành vi cũ
  (người trong tổ chức vào thẳng, mọi người trình bày); trang Microsoft ghi mặc định không nhất quán nên không theo nó.
- Chính sách của **người tổ chức** đặt tuỳ chọn ban đầu của cuộc họp mới (lên lịch, họp ngay trong kênh); người tổ chức vẫn
  đổi được trong tuỳ chọn cuộc họp ("UserOverride"). Không lên lịch được → 403 `meeting_scheduling_disabled` /
  `channel_meeting_scheduling_disabled`; không họp ngay → 403 `meet_now_disabled`.

## D75. Chính sách nhóm: tạo kênh riêng và kênh chia sẻ (T-235, 2026-12-06)

- Nguồn: Set-CsTeamsChannelsPolicy (learn.microsoft.com/powershell/module/microsoftteams/set-csteamschannelspolicy, cập nhật
  2026-08-20, đọc 2026-12-06): `AllowPrivateChannelCreation` "whether a user is allowed to create a private channel",
  `AllowSharedChannelCreation`. Trang không nêu mặc định; giá trị nền của BlueChat cho phép cả hai (như trước).
- Áp theo chính sách của người tạo, trước luật của nhóm (thành viên được tạo kênh riêng, chỉ chủ nhóm tạo kênh chia sẻ):
  403 `private_channel_creation_disabled` / `shared_channel_creation_disabled`. Kênh đã có không bị ảnh hưởng.
- Giao diện (2026-12-08): `/me` mang `createTeams`, `privateChannels`, `sharedChannels`; trang Nhóm không có "Tạo nhóm" và các
  lựa chọn kênh Riêng tư / Chia sẻ khi chính sách tắt (BUG-146).
- `AllowOrgWideTeamCreation`, `EnablePrivateTeamDiscovery` không áp dụng: BlueChat không có nhóm toàn tổ chức, không cho tìm
  nhóm riêng.

## D76. Quản trị viên quản lý kênh của nhóm (T-230, 2026-12-06)

- Quản trị viên (`teams.view` / `teams.edit`) xem mọi kênh của một nhóm, kể cả kênh riêng/chia sẻ (tên, loại, số người và chủ
  của chính kênh đó, kênh đã xoá trong 30 ngày), đổi tên và mô tả, xoá (trừ General), khôi phục. Không cần là thành viên;
  không đọc được tin của kênh riêng từ đây. Mỗi thay đổi ghi nhật ký kiểm toán (`channel.update|delete|restore`).
- Cùng luật tên kênh như chủ nhóm (không trùng tên còn giữ 30 ngày, không đổi tên General).

## D77. Tự ghi hình cuộc họp (T-148, 2026-12-06)

- Tuỳ chọn "Tự ghi" của cuộc họp: lần đầu một người được phép ghi (người tổ chức, đồng tổ chức, người trình bày) lấy vé
  vào phòng, máy chủ bắt đầu ghi như người đó bấm Ghi — cùng chính sách (ghi hình của người đó và người tổ chức, sự kiện).
  Người dự vào trước không làm bắt đầu ghi. Cuộc gọi đã từng có bản ghi thì không tự ghi lại (ai đó đã dừng thì giữ dừng).
- Không có bộ ghi hay chính sách tắt: cuộc họp không được ghi, người vào vẫn vào (ghi nhật ký thông tin).
- Vé được cấp ngay trước khi người đó tới nút media, nên bộ ghi thử kết nối lại mỗi giây trong 20 s khi nút chưa có phòng
  (trước đây thất bại ngay).

## D78. Phạm vi của chính sách lưu giữ (T-250, 2026-12-06)

- Một chính sách lưu giữ có thể nêu người (áp cho chat họ đang hoặc đã ở) và nhóm (áp cho tin trong kênh của nhóm), như
  "included users/teams" của phạm vi tĩnh Purview; không nêu ai là toàn tổ chức (như trước).
- Lượt quét lập các "việc": phần không chính sách có phạm vi nào chạm tới đi theo chính sách toàn tổ chức; mỗi nhóm cuộc trò
  chuyện cùng một tập chính sách có phạm vi đi theo tập đó cộng chính sách toàn tổ chức. Trong mỗi tập, giữ lại vẫn thắng xoá
  (nguyên tắc đầu tiên của Purview). Giữ pháp lý vẫn chặn mọi việc.
- Xem trước đếm theo cùng các việc; thời hạn hiện ở xem trước là của chính sách toàn tổ chức.

## D79. Hỏi & Đáp: câu hỏi ẩn danh (T-172, 2026-12-06)

- Nguồn: Microsoft Support "Q&A in Microsoft Teams" (support.microsoft.com/en-us/teams/meetings/q-a-in-microsoft-teams, đọc
  2026-12-06): công tắc "Anonymous posts"; "A posted question or comment isn't associated with the attendee and can't be tracked
  by the organization"; "Replies and reactions to anonymous questions aren't anonymous"; câu hỏi ẩn danh vẫn kiểm duyệt được;
  tắt sau thì "previous anonymous questions … remain anonymous". Trang không tả giao diện người hỏi.
- BlueChat: tuỳ chọn cuộc họp `qaAnonymousPosts` (mặc định tắt, chỉ người tổ chức đổi); khi bật, người hỏi đánh dấu "Hỏi ẩn danh"
  (tắt thì 400 `qa_anonymous_off`). Câu hỏi ẩn danh không mang tên/id với **mọi người, kể cả người tổ chức**; người hỏi thấy
  "Ẩn danh (bạn)" (`mine`). Trả lời vẫn mang tên. Cờ nằm trên câu hỏi nên tắt tuỳ chọn không làm lộ câu đã hỏi.
- Khác biệt có chủ ý: máy chủ vẫn giữ người hỏi trên dòng dữ liệu, chỉ để áp giới hạn 50 câu/người (BUG-086) và cho người hỏi
  thấy câu của mình đang chờ duyệt; không API, xuất, báo cáo hay kiểm toán nào trả nó ra. "Anonymous comments" không làm (BlueChat
  không có bình luận riêng ngoài trả lời).

## D80. Phòng nhóm: người dự tự chọn phòng (T-168, 2026-12-06)

- Nguồn: Microsoft Support "Join a breakout room in Microsoft Teams" (support.microsoft.com/en-us/office/join-a-breakout-room-in-
  microsoft-teams-428e95a6-bd4d-49ba-bbeb-ed62098ee0f9) và "Manage breakout rooms in Microsoft Teams", đọc 2026-12-06: "If you can
  self-select a room, you'll be able to view the list of open rooms and join from there. You'll also be able to switch between open
  rooms while breakout rooms are in session"; chuyển phòng thì lịch sử chat phòng cũ còn xem được nhưng không gửi/nhận tin mới;
  người tổ chức chọn cách xếp khi tạo phòng.
- BlueChat: khi tạo phòng, người tổ chức chọn "Để mọi người tự chọn phòng" (`selfSelect`, lưu trên từng phòng của bộ phòng); không
  ai được xếp sẵn. Khi phòng mở, người của cuộc họp (thành viên chat cuộc họp, không phải người điều hành) thấy các phòng đang mở và
  `PUT /meetings/{id}/breakouts/mine` để vào, chuyển (rời phòng cũ: thôi là thành viên chat phòng đó, lịch sử vẫn ở lại) hoặc về
  phòng chính (`roomId: null`). Bộ phòng xếp sẵn: 403 `breakout_choose_denied`; phòng chưa mở: 409 `breakout_closed`. Cuộc gọi đi
  theo sự kiện "meeting.breakout" như khi người tổ chức xếp. Người tổ chức vẫn xếp/chuyển người bằng tay được.


## D81. Hợp đồng quản trị của BlueAdmin `/blueadmin/v1` (2026-12-07)

BlueAdmin (trung tâm quản trị chung của bộ Blue) yêu cầu P-CHAT-01…11 (`BlueAdmin docs/yeu-cau/P-chat.md`) theo hợp đồng quản trị sản
phẩm 1.0 (`BlueAdmin docs/05-hop-dong-quan-tri.md`). BlueChat cài dưới `{API}/blueadmin/v1`, theo cách BlueMail đã làm.

- Thẻ (P-CHAT-01): thẻ uỷ quyền phạm vi `chat.admin` (BlueID hợp đồng 1.23, B-04) chỉ mở `/blueadmin`, không mở API của BlueChat; ngược
  lại thẻ của BlueChat và phiên web không mở `/blueadmin` → `403 insufficient_scope`. Thẻ ứng dụng của BlueAdmin (`idtyp = app`, vai trò
  `AdminCenter.Read`, B-06) chỉ đọc summary/health/báo cáo của tenant `tid` (không tạo tenant mới). Người gọi qua BlueAdmin cần quyền
  BlueChat như ở trang quản trị riêng (Chat.Admin) — hoặc là quản trị viên toàn cục của tenant ở BlueID (`bid_admin_roles` có
  `GLOBAL_ADMIN`, chỉ tính qua BlueAdmin). Phiên hỗ trợ (`act`) chỉ đọc (`support_session_read_only`).
- Mọi trả lời dưới `/blueadmin` (cả lỗi) có `BlueAdmin-Contract: 1.0` và khuôn của hợp đồng (`errors: [{code, field}]`, không phải
  problem+json). Chuỗi hiện ra là cặp khoá + chữ theo `Accept-Language`, lấy từ tệp dịch của API.
- summary: người hoạt động 7 ngày (như báo cáo sử dụng), số nhóm, kênh, cuộc họp đã diễn ra hôm nay (cuộc gọi của cuộc họp bắt đầu từ
  0 giờ UTC); việc cần làm: nhóm không có chủ (`CHAT_TEAMS_OWNERLESS`), máy chủ media đầy ≥ 90 % (`CHAT_MEDIA_NODES_BUSY`).
- health: `messaging` (PostgreSQL + Valkey, đường tin tới gateway), `calls` (nút media còn sống: không có → INTERRUPTED, tất cả đầy →
  DEGRADED), `recording` (máy ghi còn sống). TURN không báo về đâu mà API đọc được nên không liệt kê. Không lộ tên máy, địa chỉ.
  Bản cài không chạy máy ghi (`BC_RECORDING_DEPLOYED=false`) thì bỏ `recording`, trừ khi vẫn có máy ghi trả lời (P-CHAT-22).
- links: `admin_center`, `reports` (trang `/admin` của web). `user_settings`: BlueChat không có trang quản trị theo từng người — không trả.
- Thẻ người (P-CHAT-04): `chính sách nhắn tin`, `chính sách họp` (enum: `default` = mặc định của tổ chức, hoặc mã một chính sách; sửa được
  khi người gọi có `policies.edit` và không phải phiên hỗ trợ), `ghi hình` và `chia sẻ màn hình` theo chính sách họp đang áp (chỉ đọc),
  `nhóm đang làm chủ` (`list`, chỉ đọc). ETag là băm của hai chính sách đã gán; PATCH kiểm hết rồi mới ghi (khoá lạ `field_unknown`, khoá
  chỉ đọc `field_read_only`, giá trị sai `field_invalid`), mỗi lần đổi ghi `policy.assign`/`policy.unassign` vào nhật ký như trang quản
  trị riêng. BlueChat chỉ biết một người từ lần đăng nhập đầu và không tra từng người ở danh bạ BlueID: người chưa gặp → `PENDING`
  (khác hợp đồng: `sub` lạ/khác tenant không trả 404 được vì không phân biệt với người chưa đăng nhập; không lộ gì vì thẻ rỗng).
- Nghỉ việc (P-CHAT-05): `transferTeamOwnership` (tham số `newOwners`, `users`, đề xuất là quản lý của người đó) — mỗi người được chọn
  thành chủ sở hữu của từng nhóm người nghỉ đang làm chủ; `removeFromTeams` — đưa ra khỏi mọi nhóm (tin và tệp ở lại). Chạy giao trước
  rồi mới gỡ; mỗi thay đổi đi qua lệnh quản trị nhóm sẵn có nên vào nhật ký (`team.member.role`/`add`/`remove`). Cả hai nhanh → luôn
  200, `operation: null`; `dryRun` chỉ kiểm (`WOULD_SUCCEED`/`WOULD_FAIL`); `requestId` nhớ 24 giờ ở Valkey. Thao tác dài (P-CHAT-11):
  BlueChat không có, `GET /operations/{id}` luôn 404 `operation_not_found`.
  Người chưa từng vào BlueChat: `GET` trả `steps` rỗng, `POST` vẫn 404 (P-CHAT-23); nhật ký theo người đó rỗng (P-CHAT-20).
- Báo cáo (P-CHAT-07): `activeUsers` (người viết tin hoặc vào cuộc gọi trong ngày), `chatActivity` (tin trong chat / trong kênh),
  `meetingActivity` (số cuộc họp có người ở trong phòng, số phút người dự — tính vào ngày vào phòng), ngày UTC, `to` = hôm qua, kỳ
  D7/D30/D90/D180; `userActivity` theo người (như báo cáo sử dụng riêng, chỉ tới D90 vì báo cáo đó đọc tối đa 93 ngày). Phân trang `top`
  (≤ 500) + `cursor` mờ; `Accept: text/csv` → cả kỳ, BOM, cột người là địa chỉ đăng nhập. Thẻ ứng dụng của BlueAdmin đọc được.
- Điểm áp dụng (P-CHAT-12, hợp đồng 10.3, 2026-12-07): `adoption` theo người, kỳ D7/D30, mỗi cột là **số ngày** trong kỳ có hoạt động:
  `communication` = viết tin trong chat (không tính kênh), `meetings` = vào phòng của một cuộc họp hoặc tạo cuộc họp (người tổ chức, tính
  ngày tạo), `teamwork` = bài hoặc trả lời trong kênh nhóm, `mobility` = dùng BlueChat trên Android/iOS (`admin.device_activity`, T-241).
  `lastActivityDate` (P-CHAT-19, 2026-12-25) = ngày cuối cùng trong kỳ có hoạt động ở bất kỳ hạng mục nào (UTC).
  Chỉ người có ít nhất một hạng mục > 0, xếp theo tên. Cuộc gọi thường không tính là họp (hợp đồng chỉ nói cuộc họp).
- Chất lượng kết nối (P-CHAT-13, hợp đồng 10.4, 2026-12-08): `experience` theo ngày, kỳ D7/D30, cột `sessions`, `poorSessions`. Một
  phiên là một người trong một cuộc gọi hay cuộc họp mà trình duyệt đã báo chất lượng (T-242, D53) có ít nhất một phút được phân loại;
  tính vào ngày của phút đầu tiên. Phiên kém khi có phút nào âm thanh hoặc video nhận được kém theo ngưỡng của Call Quality Dashboard
  (`CallQualityRules`: trễ khứ hồi > 500 ms, mất gói > 10 %, dao động > 30 ms; video theo khung hình mất). Rớt kết nối chưa được đo riêng.
  Không có tên người, không có địa chỉ IP.
- Thiết bị sử dụng (P-CHAT-16, 2026-12-24): `deviceUsage` theo ngày, mọi kỳ, cột `users`, `web`, `desktop`, `mobile` từ `admin.device_activity`
  (T-241). Người dùng hai loại được tính ở cả hai, và một lần ở `users`; Android và iOS gộp vào `mobile`.
- Chất lượng theo dải mạng (P-CHAT-17, 2026-12-24): `experience?groupBy=network` thêm cột `network` (`/24` IPv4, `/48` IPv6), một dòng cho mỗi ngày và
  dải có phiên; phiên tính ở dải lúc bắt đầu. `call_quality_reports.network_range` chỉ giữ dải, không giữ địa chỉ; số đo trước 2026-12-24 không có dải.
  Dải chỉ có **một người** dùng trong kỳ gộp vào `network: null`, vì đó thường là mạng nhà của người ấy. `groupBy` khác hoặc báo cáo khác: `400 group_by_unsupported`.
- Góp ý về sản phẩm (P-CHAT-14, hợp đồng 11.1, 2026-12-08): người dùng gửi từ menu tài khoản › "Góp ý" (Learn "Manage feedback
  policies in Teams", cập nhật 2026-08-28: "Settings and more (...) > Feedback > Report a problem"): loại (khen, báo lỗi, đề xuất), đánh
  giá 1–5 tuỳ chọn, phần (chat, nhóm, họp, gọi, tệp, thông báo, lịch, ứng dụng, khác), nội dung ≤ 4000 ký tự, và ô "quản trị viên được
  liên hệ" (mặc định tắt). Góp ý chỉ đến quản trị viên của tổ chức (BlueAdmin `GET /feedback`, quyền xem báo cáo). Không đồng ý liên
  hệ thì hàng `admin.product_feedback` không giữ gì dẫn về người gửi, kể cả `created_by` (ghi bằng INSERT riêng, không qua dấu tự
  động); giới hạn 10 góp ý mỗi người mỗi giờ đếm trong Valkey (`429 feedback_too_many`). `platform` của ứng dụng Windows là `desktop`;
  `appVersion` là phiên bản trong `web/package.json`. Không có ảnh chụp màn hình, tệp hay nhật ký máy. Chính sách nhắn tin có
  `allowUserFeedback` (Learn "Allow users to submit feedback", mặc định bật): tắt thì web ẩn "Góp ý", máy chủ trả `403 feedback_disabled` (qua giao diện thật ở hai cỡ, `accept/admin.mjs` hàng T-231, 2026-12-08).
- Nhật ký (P-CHAT-09): `GET /audit` đọc nhật ký kiểm toán sẵn có của tổ chức (chuỗi băm, D52), mới trước, `from`/`to` bắt buộc ≤ 90 ngày
  (`range_too_large`), lọc `actor` (sub), `action` (tiền tố), `target` (sub của người hoặc id nhóm/kênh/chính sách), `q` (tên người làm,
  tên đối tượng hiện tại, tên hành động), trang bằng `cursor` = id dòng cuối (`a_<id>`). `details` = các giá trị phẳng cấp đầu của giá trị
  mới. Để BlueAdmin thấy đủ "tạo/xoá nhóm, đổi chủ sở hữu", việc chủ nhóm tự tạo nhóm, xoá nhóm và đổi vai trò thành viên nay cũng được ghi
  nhật ký (`team.create`, `team.delete`, `team.member.role`; thao tác của quản trị viên vẫn do lệnh quản trị ghi, không ghi đôi).
- Cài đặt (P-CHAT-08): BlueChat giữ cài đặt cấp tổ chức trong **chính sách mặc định** từng loại, nên `GET|PATCH /settings` đọc/ghi chính
  sách mặc định khách (`guestAccess`, `security`) và họp (`meetingRecording`, `recordingExpirationDays` −1 hoặc 1–99999,
  `anonymousJoin`, `security`); chưa có chính sách loại đó thì tạo "Mặc định của tổ chức" (thành mặc định). Ghi qua lệnh sửa chính sách
  sẵn có → nhật ký `policy.update`/`policy.create`, có hiệu lực với mọi người không có chính sách riêng. Chỉ đọc: `externalAccess`
  (`BLOCKED` — chưa có, T-239) và `messageRetentionDays` (kỳ ngắn nhất của chính sách lưu giữ toàn tổ chức xoá tin chat; `null` = giữ).
  ETag = băm id + cài đặt của các chính sách mặc định; nguyên tử như thẻ người. Thẻ ứng dụng đọc được, `editable: false`.
- Bản ghi DNS (P-CHAT-06): BlueChat không cần bản ghi nào cho tên miền của tổ chức → luôn `items: []` (không trả `domain_not_found`, vì
  BlueChat không giữ danh sách tên miền; BlueID giữ).

## D82. Kho sticker riêng của tổ chức (2026-12-07)

- Microsoft chỉ ghi công tắc chính sách: "Stickers in conversations: If you turn this ON, users can include Stickers in chat
  conversations with other people" (learn.microsoft.com/microsoftteams/messaging-policies-in-teams, cập nhật 2026-02-04, đọc
  2026-12-07); Set-CsTeamsMessagingPolicy `AllowStickers` "access and post stickers" (cập nhật 2025-11-06). Sticker có sẵn của Teams
  là hình của Microsoft — không chép. Chủ sản phẩm chọn (2026-12-07): kho sticker **do người trong tổ chức tự tải lên**, như emoji riêng
  (T-062). GIF (Giphy) không làm: gửi dữ liệu ra dịch vụ ngoài.
- Bảng `chat.stickers` (tên 1–40 ký tự, duy nhất trong tổ chức; ảnh PNG/GIF/JPEG/WebP nhận theo byte, tối đa 512 KB; tối đa 1 000 mỗi
  tổ chức — giới hạn của BlueChat). Chính sách nhắn tin: `allowStickers` (mặc định bật; tắt thì không thấy kho, không tải lên, không gửi)
  và `allowUploadStickers` (mặc định bật). Gỡ: người đã thêm, hoặc quản trị viên có quyền gỡ emoji của tổ chức
  (`chat.admin.emojis.delete`), có nhật ký `sticker.delete`; sticker đã gỡ rời kho nhưng tin cũ vẫn hiện ảnh.
- Gửi: chọn trong bảng sticker của khung soạn là gửi ngay một tin chỉ có sticker,
  `<span data-type="sticker" data-id="sticker:<id>">tên</span>` (chữ = tên, dùng cho xem trước, tìm kiếm, trình đọc màn hình); trả lời,
  chuyển tiếp, lưu giữ như tin thường. Mỗi tin một sticker (cái thứ hai còn lại là chữ). Máy chủ kiểm chính sách và sticker còn trong kho
  khi gửi/sửa (`sticker_invalid`). Gửi sticker không xoá bản nháp đang gõ (như chuyển tiếp tin).

## D83. Bản sao danh bạ BlueID của từng tổ chức (2026-12-07)

**Bối cảnh.** "Chat mới", nhóm toàn tổ chức, quản lý trực tiếp chỉ thấy người đã đăng nhập BlueChat ít nhất một lần. BlueID 1.19–1.25
đã có danh bạ máy-với-máy cho sản phẩm (hợp đồng 3.4, 8.5): `GET /internal/v1/tenants` (tenant BlueChat phục vụ) và
`users/delta` của từng tenant bằng client credentials với `tenant=<tid>`.

**Quyết định.**
- Gói `BlueID.AspNetCore` 1.19 → **1.25**. `DirectorySync` đọc một vòng `users/delta` của một tổ chức, ghi vào `org.users_cache`:
  tên, địa chỉ (`mail`, không có thì `userPrincipalName`), phòng ban, chức danh, quản lý (`managerId` → id của người trong bản sao), khách
  (`accountType = GUEST`), khoá (`DISABLED` / `accountEnabled = false`), xoá (`@removed`, `DELETED`). Tài khoản tài nguyên (phòng,
  hộp thư chung) không phải người của BlueChat: bỏ qua. Vòng đầy đủ (lần đầu, hoặc token hết hạn/mất) = cả danh bạ còn sống: người
  BlueChat giữ mà vòng không có → xoá. Người được xoá chỉ đổi `status`, dữ liệu của họ ở lại như khi BlueID gửi `user.deleted`.
- Token delta giữ trong Valkey `bc:directory:users:{tenant}` (25 ngày, BlueID giữ 30); mất thì chỉ chậm hơn (vòng đầy đủ). Khoá
  `bc:directory:lock:{tenant}` để hai nút không chạy cùng lúc; nút gặp khoá đặt `bc:directory:again:{tenant}` và nút đang chạy làm thêm
  một vòng, nên thay đổi xảy ra giữa vòng không phải đợi lượt sau.
- Khi nào chạy: `DirectorySyncWorker` mỗi `BC_DIRECTORY_SYNC_SECONDS` (mặc định 900, 0 = tắt) cho mọi tenant BlueID nói BlueChat phục vụ
  **và** đã có hàng ở BlueChat (có người đăng nhập một lần, hàng tenant được tạo lúc đó — không tự tạo tenant từ danh sách); và ngay
  khi BlueID gửi sự kiện `user.*` (trừ `sessions_revoked`, `credentials_changed`). Đồng bộ lỗi chỉ ghi cảnh báo, không làm sự kiện
  bị gửi lại (vòng định kỳ làm lại).
- Đăng nhập lần đầu của người đã có trong bản sao dùng đúng hàng đó (khớp `sub`), nên chat đã mở với họ trước khi họ đăng nhập vẫn là của họ.
- Thử: `DirectorySyncTests` với bộ phát thẻ thử có thêm client credentials (`tenant=`), `/internal/v1/tenants` và `users/delta`
  (khuôn y hệt BlueID: phong bì `data`, `nextCursor`, `deltaToken`, `@removed`).

## D84. Nhóm toàn tổ chức (2026-12-07, T-053)

Theo Learn "Create an org-wide team" (learn.microsoft.com/microsoftteams/create-an-org-wide-team, cập nhật 2026-10-07, đọc 2026-12-07):

- Chỉ quản trị viên (quyền `chat.admin.teams.edit`) tạo: chọn "Toàn tổ chức" khi tạo nhóm từ đầu (không từ mẫu, không sao chép
  nhóm). Người khác → 403 `org_wide_admin_only`. Tối đa **5** mỗi tổ chức (`org_wide_teams_full`, đếm dưới khoá của tổ chức), tổ
  chức không quá **10 000** người (`org_wide_too_large`).
- Thành viên: mọi tài khoản thành viên đang hoạt động (bản sao danh bạ D83); khách và tài khoản tài nguyên không được thêm. Người tạo là
  chủ nhóm. Learn thêm mọi quản trị viên làm chủ; BlueChat không biết ai là quản trị viên khi họ chưa đăng nhập (vai trò đến trong thẻ),
  nên chủ nhóm thêm chủ khác bằng tay.
- Giữ theo tổ chức: `OrgWideTeams` (một `IDirectoryListener`) chạy sau mỗi vòng danh bạ, sau sự kiện `user.*` của BlueID và khi một
  người đăng nhập lần đầu. Người mới vào → thêm làm thành viên; người bị khoá/xoá → bỏ khỏi nhóm (kênh riêng, thẻ tag như khi bị xoá
  khỏi nhóm). Người **đã từng** có hàng trong nhóm (chủ nhóm xoá, hoặc bị bỏ lúc bị khoá) không được thêm lại tự động — như Learn
  ("team owners can manually add or remove users"; người bị khoá rồi mở lại "may need to be manually added").
- Thành viên không rời được (`org_wide_leave_invalid`); web ẩn nút "Rời nhóm". Learn khuyên chỉ chủ nhóm đăng trong kênh đầu và tắt
  @nhóm: để chủ nhóm tự chỉnh trong cài đặt nhóm, BlueChat không đổi mặc định.
- Thông báo (2026-12-08): Learn "When Teams automatically adds or removes someone, a notification is sent to the first created
  channel of the team". Mỗi vòng đồng bộ có người được thêm (hoặc bị bỏ) đăng một bài thông báo vào kênh đầu, tin hệ thống
  `members.autoAdded` / `members.autoRemoved` kèm danh sách người; lúc tạo nhóm thì không đăng (mọi người được thêm cùng lúc).
  Bài có người gửi là chủ nhóm lâu nhất còn hoạt động (tin nào cũng cần người gửi), ghi trong phạm vi DI riêng nên danh tính của
  yêu cầu đang chạy không đổi. Web vẽ bài này thành một dòng mờ, không có ô trả lời.
- Thử: `OrgWideTeamsTests`.

## D85. Chủ nhóm mời khách bằng e-mail (2026-12-07, T-240, BlueID R1)

BlueID 1.26 (hợp đồng 4.1 "Mời khách từ sản phẩm") làm xong R1; BlueChat nâng gói `BlueID.AspNetCore` lên **1.26.0**.

- `POST /api/v1/teams/{id}/guests` `{ email, displayName? }` — chỉ chủ nhóm (`team_owner_required`), nhóm chưa lưu trữ, không phải
  nhóm toàn tổ chức (`org_wide_no_guests`). Cài đặt "Truy cập của khách" của tổ chức tắt → `guest_access_disabled`.
- Máy chủ lấy thẻ BlueID của chính người mời (thẻ bearer, hoặc thẻ của phiên web — `UserAccessToken`, đặt khi kiểm cookie phiên), đổi
  (Token Exchange) lấy thẻ danh bạ `directory.guests.invite`, gọi `POST /directory/v1/guests/invitations`. BlueID kiểm chính sách mời
  khách, tên miền và cài đặt liên tenant **cho người mời**; mã từ chối của BlueID đi thẳng ra (`guest_invitations_disabled`,
  `guest_invitation_not_allowed`, `guest_domain_not_allowed`, `cross_tenant_blocked`), 409 `guest_is_member`, 429 →
  `guest_invitations_rate_limited`.
- BlueID trả `sub` của khách ngay lúc mời: BlueChat tạo bản sao người dùng (khách) và thêm vào nhóm với vai trò khách trước khi họ chấp
  nhận; lần đăng nhập đầu của họ khớp đúng bản sao đó (cùng `sub`) nên họ thấy nhóm ngay. Mời lại địa chỉ đã là khách → BlueID trả
  "existing", không gửi thư lần nữa; đã trong nhóm → `already_team_member`. Nhật ký kiểm tra `team.guest.invite`.
- Web: trong "Quản lý nhóm", chủ nhóm có ô "Thêm khách" (e-mail, tên không bắt buộc).
- Thử: `TeamGuestsTests` (bộ phát thẻ thử có Token Exchange tới `{issuer}/directory` và `/directory/v1/guests/invitations`).

## D86. Gán chính sách cho nhóm danh bạ (2026-12-07, T-238)

- Nguồn: Learn "Assign policies to users and groups" (learn.microsoft.com/microsoftteams/assign-policies-users-and-groups, cập nhật
  2026-10-09): "if a user is directly assigned a policy of a given type, that user won't inherit a policy of the same type from a
  group"; thứ hạng 1 cao nhất, tính riêng từng loại; không ghi thứ hạng thì xếp cuối; gỡ một mục thì các mục dưới dịch lên; muốn đổi
  thứ hạng phải gỡ rồi gán lại; chỉ thành viên trực tiếp ("aren't propagated to members of nested groups"); không gán được chính sách
  quyền ứng dụng cho nhóm.
- Nhóm và thành viên trực tiếp đồng bộ từ BlueID (`groups/delta`, hợp đồng 8.5) cùng vòng với người (D83), sau người để biết mã
  người; thành viên `type = group` bị bỏ qua. Vòng đầy đủ thay toàn bộ danh sách thành viên; nhóm bị xoá mất mọi chỗ gán của nó.
  Sự kiện `group.*` của BlueID chạy một vòng ngay.
- Bảng `org.directory_groups`, `org.directory_group_members`, `admin.policy_group_assignments` (một chỗ gán mỗi nhóm và loại, mã lỗi
  `policy_group_assigned`). Thứ hạng sửa dưới khoá tenant "policy-groups". Xoá chính sách gỡ luôn các chỗ gán cho nhóm.
- Chính sách hiệu lực: gán riêng → nhóm có thứ hạng cao nhất mà người đó là thành viên trực tiếp → mặc định tổ chức → giá trị nền.
  Không có bộ nhớ đệm nên thay đổi thành viên có hiệu lực ngay sau vòng đồng bộ (Microsoft: lan truyền nền, "might take some time").
  Xem chính sách của một người cho biết nguồn (`direct`/`group`/`default`) và tên nhóm.
- API: `GET|POST /api/v1/admin/policies/{id}/groups`, `GET /api/v1/admin/policies/groups?type=`, `DELETE …/groups/{assignmentId}`,
  `GET …/directory-groups?q=`; nhật ký `policy.group.assign`, `policy.group.unassign`. Web: mục "Nhóm" trong từng loại chính sách.
- Thử: `PolicyGroupsTests` (bộ phát thẻ thử có `groups/delta`), Vitest `PoliciesAdmin.test.tsx`.

## D87. Ứng dụng tab của tổ chức có SSO (2026-12-07, T-213, T-086; BlueID R2, hợp đồng 9.1)

- Nguồn: Learn "Enable SSO for tab app" (learn.microsoft.com/microsoftteams/platform/tabs/how-to/authentication/tab-sso-overview,
  cập nhật 2026-07-22) và "tab-sso-code" (2026-07-13): tab là trang web gọi `getAuthToken()`, Teams lấy thẻ và "caches" tới khi hết
  hạn, thẻ có `scp = access_as_user`; "Don't cache or store the access token in your app's client-side code", gửi thẻ về máy chủ của
  ứng dụng; "fails for anonymous users". Context: "Building tabs with the Teams JavaScript client library" (2026-11-24): người dùng,
  nhóm, kênh, ngôn ngữ; giao diện sáng/tối qua sự kiện riêng. Manifest: `validDomains` liệt kê các máy mà tab tải nội dung, có wildcard
  (`*.example.com`, `*` đứng cho cả một nhãn), máy của `contentUrl` được tin sẵn (tóm tắt kết quả tìm kiếm trên learn.microsoft.com,
  2026-12-07; trang thuộc tính không mở được).
- Quản trị viên (quyền chính sách) thêm ứng dụng: tên, mô tả, mã ứng dụng BlueID (`api://{mã}`), trang https của tab, tối đa 100 miền
  hợp lệ; tắt ứng dụng thì tab của nó ẩn, không thêm được, không lấy được thẻ (như chặn ứng dụng toàn tổ chức của Teams); xoá thì tab
  đi theo. Bảng `admin.apps`; `team.channel_tabs.app_id`. Nhật ký `app.create/update/delete`.
- Tab kênh loại ứng dụng nằm cùng thanh tab với Bài đăng/Tệp/Ghi chú, khung `iframe` có sandbox (`allow-scripts allow-same-origin
  allow-forms allow-popups allow-popups-to-escape-sandbox allow-downloads`, không `allow-top-navigation`). Tab trang web (D31) vẫn mở
  ở thẻ trình duyệt mới.
- Cầu nối `postMessage` (SDK `/sdk/bluechat-tabs.js`: `BlueChatTabs.getContext()`, `getAuthToken()`): BlueChat chỉ trả lời đúng khung
  của tab, khi origin là https và thuộc máy của trang hoặc miền hợp lệ; câu trả lời gửi về đúng origin đó, trang khác không nhận gì.
  Context gồm tên người, gợi ý đăng nhập, tên tổ chức, nhóm/kênh (mã của BlueChat), ứng dụng, ngôn ngữ, giao diện; danh tính tin cậy
  là thẻ.
- Thẻ: `POST /api/v1/apps/{id}/token` (`no-store`) → Token Exchange bằng thẻ của chính người đó, `resource = api://{mã}`, không gửi
  `scope` (hợp đồng 9.1). Máy chủ giữ thẻ theo (thẻ người dùng, ứng dụng) tới 1 phút trước khi hết hạn; `app.preauthorization_changed`
  xoá thẻ đang giữ của ứng dụng ở nút nhận sự kiện (nút khác: thẻ hết hạn trong ≤ 15 phút). BlueID từ chối `invalid_target` →
  `app_sso_not_configured`, lỗi khác → `app_sso_denied`.
- Tab ứng dụng trong chat (2026-12-08): thành viên không phải khách thêm tab của ứng dụng vào chat (`chat.tabs.app_id`, `POST
  /api/v1/chats/{id}/tabs` với `appId`), mở trong khung ngay trong chat thay cho vùng tin nhắn (ô soạn tin vẫn giữ chữ đang gõ);
  context có `chat` (mã, tên) thay cho nhóm/kênh. Tắt ứng dụng thì tab ẩn (đang mở thì về Trò chuyện), sửa trang thì tab theo, xoá thì
  tab đi theo, số tab của ứng dụng gồm cả tab chat. Khi chính sách không cho tab trang web, tab ứng dụng vẫn thêm/đổi tên/gỡ được.
- Chặn từng ứng dụng cho từng người: chính sách quyền ứng dụng (D73, 2026-12-08).
- Sự kiện đổi giao diện (2026-12-08; Learn "Building tabs with the Teams JavaScript client library": giao diện đổi qua một sự kiện
  riêng): `BlueChatTabs.onThemeChange(handler)` báo cho khung biết trang muốn nghe (trả về giao diện hiện tại); khi người dùng đổi
  sáng/tối/tương phản cao, BlueChat gửi `{event: "themeChange", theme}` tới đúng origin đã hỏi, chỉ khi ứng dụng còn liệt kê origin đó.
- **Gửi ứng dụng tuỳ chỉnh để duyệt** (2026-12-08, T-214; Learn "Use the Teams App Submission API to submit and approve your custom
  apps", cập nhật 2026-06-01, đọc 2026-12-08: bản gửi "doesn't publish the app to your organization's app store yet"; quản trị viên
  thấy ở "Pending approval" rồi **Publish**; "If you reject the update, the earlier version of the app remains published"; khi một bản
  đang chờ, "only the developer who submitted it can submit an update"). Chính sách thiết lập ứng dụng có `uploadCustomApps` (mặc định
  tắt, như "Upload custom apps"). Người được phép gửi ở trang Ứng dụng → "Ứng dụng tuỳ chỉnh của bạn" (`POST /api/v1/apps/submissions`,
  cùng các trường như quản trị viên thêm; `appId` = bản cập nhật của ứng dụng đã xuất bản), xem trạng thái/lý do (`GET …/submissions`).
  Bản gửi nằm ở `admin.app_submissions`, chưa ai dùng được. Quản trị viên (quyền chính sách) thấy "Chờ duyệt" ở trang Ứng dụng của quản
  trị (`GET /api/v1/admin/apps/submissions`, người gửi), **Xuất bản** (đi qua đúng đường lưu như khi quản trị viên tự sửa: tên duy nhất,
  tab đi theo trang mới, giữ bật/tắt của bản cũ) hoặc **Từ chối** kèm lý do (bản đang xuất bản giữ nguyên). Gửi lại khi bản của mình đang
  chờ thì thay bản đó; bản của người khác đang chờ → 409 `app_submission_pending`; quyết hai lần → 409 `app_submission_decided`. Mỗi bước
  ghi nhật ký kiểm toán. Learn không nói người gửi được báo; BlueChat chỉ hiện trạng thái ở danh sách của họ.
- **Ứng dụng nhiều tenant** (đọc lại hợp đồng 9.1, 2026-12-08): BlueID đã cho đổi thẻ tới ứng dụng của tổ chức khác khi ứng dụng đó
  là nhiều tenant và tổ chức này đã thêm nó ở BlueID (`POST /admin/v1/applications/external`; "ứng dụng của chính tenant, hoặc ứng dụng
  nhiều tenant tenant đã thêm"). BlueChat không cần gì riêng: quản trị viên thêm ứng dụng bằng mã client của nó như mọi ứng dụng,
  BlueID quyết; `app.preauthorization_changed` (phát ở tổ chức chủ của ứng dụng) bỏ thẻ đang giữ của ứng dụng đó ở **mọi** tổ chức
  (`AppTabTokens.Forget` theo mã client). Chưa thử thật: cần quản trị viên của một tenant dev thứ hai (bluemail.test thuộc BlueMail,
  mật khẩu chattest không có trong kho).
- Thử: `AppTabsTests` (bộ phát thẻ thử có Token Exchange `api://…` và uỷ quyền trước), `AppRulesTests`, Vitest `AppTabFrame.test.tsx`,
  `AppsAdmin.test.tsx`, `ChannelView.test.tsx`.

## D88. Chat với người tổ chức khác — truy cập bên ngoài (2026-12-07, T-239; BlueID R6, hợp đồng 4.6)

- Nguồn: Learn "Manage external meetings and chat with people and organizations using Microsoft identities"
  (learn.microsoft.com/microsoftteams/trusted-organizations-external-meetings-chat) và "Communicate with users from other
  organizations" (learn.microsoft.com/microsoftteams/communicate-with-users-from-other-organizations), cả hai cập nhật 2026-08-07,
  đọc 2026-12-07: người ngoài được chat 1:1 và nhóm, gọi, xem hiện diện; tìm "only by email address"; "Share files: No"; người ngoài
  không vào nhóm, kênh; bốn lựa chọn của quản trị (cho tất cả / chỉ miền cho phép / chặn miền / chặn tất cả); "the organizations that
  you trust must also trust your organization"; "both the organization setting and a user policy must allow it".
- Quyền do BlueID quyết (hợp đồng 4.6): `GET /directory/v1/crossTenantAccess/{đối tác}` và `GET /directory/v1/external/users/by-address`
  bằng thẻ thư mục của chính tổ chức (`directory.read.all`, `tenant=<tid>`). Câu trả lời giữ 5 phút ở mỗi nút; `tenant.cross_tenant_changed`
  xoá ngay. Chưa đặt = tắt; một trong hai tổ chức bị tạm dừng = tắt.
- **Mỗi tổ chức giữ bản chat của riêng mình** (giống cách liên kết tổ chức lưu chat ở hộp thư của từng bên): mọi bảng vẫn lọc theo
  `tenant_id`, một đơn vị công việc không bao giờ ghi vào hai tổ chức. Người bên kia có **bản ghi đại diện** trong `org.users_cache`
  (`external_tenant_id` = tổ chức của họ): không hiện trong tìm người, nhóm toàn tổ chức, báo cáo sử dụng, gán chính sách. Hai bản
  chat chung `chat.conversations.federation_id`.
- Bắt đầu: `POST /api/v1/chats/external {address}` → BlueID tìm người theo e-mail (403 `cross_tenant_blocked` → `external_access_blocked`;
  404 → `external_user_not_found`). Tổ chức của họ phải dùng BlueChat ở đây (`external_org_not_served`) và tài khoản họ đã có qua đồng bộ
  danh bạ. Khách và bản ghi đại diện không bắt đầu được. Bản của bên kia được tạo trong một phạm vi riêng, đóng vai chính người đó.
- Chuyển: gửi, sửa, xoá/khôi phục, cảm xúc của người trong tổ chức xếp vào `chat.federation_outbox` (tenant_id = nơi xảy ra); worker
  làm lại ở bản bên kia bằng **đúng các yêu cầu người dùng gửi**, với vai bản ghi đại diện, nên chính sách, DLP, lưu giữ, giữ pháp lý
  của bên kia áp cho bản của họ. Hai bản chung `client_message_id` (gửi lại không tạo bản sao; trả lời trích dẫn ánh xạ theo nó). Sửa,
  xoá, cảm xúc đến trước tin được thử lại (tối đa 8 lần, lùi dần ≤ 5 phút); bên kia từ chối (ví dụ DLP) là kết thúc. Bản ghi đại diện
  làm thì không chuyển ngược lại.
- Trước khi gửi, sửa, thả cảm xúc: hai tổ chức phải còn cho (`external_access_blocked`); tệp đính kèm và thẻ không đi
  (`external_files_unsupported`). Xoá tin của chính mình không bị chặn. Chat cũ vẫn đọc được khi bị tắt. Tiêu đề chat có nhãn
  "(Bên ngoài)".
- Hiện diện (2026-12-08): hỏi hiện diện của bản ghi đại diện thì BlueChat đọc ở tổ chức của người đó, với vai chính họ (cài đặt,
  thiết bị, đang gọi/họp), khi hai tổ chức còn cho; chỉ trả trạng thái, hoạt động và cờ vắng mặt, không trả ghi chú/lời nhắn vắng mặt.
  Thay đổi bên kia không đẩy sang: ứng dụng hỏi lại mỗi phút. Tắt truy cập thì không trả gì.
- Đã đọc (2026-12-08): khi người đọc (đã bật xác nhận) đọc tới đâu, tin văn bản cuối cùng đã đọc được xếp `read` vào hàng chuyển;
  bản bên kia đánh dấu bản ghi đại diện đã đọc tới đúng tin đó (theo `client_message_id`), theo chính sách xác nhận của bên kia.
- Đang gõ (2026-12-08): không lưu nên không xếp hàng; gửi ngay sự kiện `chat.typing` tới người của bản bên kia, với bản ghi đại diện
  là người gõ, khi hai tổ chức còn cho.
- Chính sách theo người (2026-12-08): loại `ExternalAccess` (`allowExternalChat`, mặc định bật) — "both the organization setting
  and a user policy must allow it". Bắt đầu, gửi/sửa/cảm xúc, đang gõ, hiện diện đều cần cả hai tổ chức và **cả hai người** được phép;
  chính sách của người bên kia đọc ở tổ chức của họ (một phạm vi riêng, đóng vai họ). Xoá tin của mình vẫn được.
- Yêu cầu chat và chặn (2026-12-08; Microsoft Support "Accept or block a message request in a one-on-one chat", đọc 2026-12-08:
  "When you accept, the sender can send you messages"; "When you block a person, they can't send you messages in Teams. They also
  can't view your status"; Learn: "Users in your organization can accept or block incoming chats from people outside the
  organization"). `chat.conversation_members.external_state` (None / Pending / Blocked). Chat do người ngoài mở là **Pending** ở bản
  của người nhận: tin vẫn hiện (xem trước), người nhận chưa trả lời được (409 `external_request_pending`), việc đọc không báo sang;
  web thay ô soạn bằng thanh Chấp nhận / Chặn. `PUT /api/v1/chats/{id}/external-request {blocked}`: false chấp nhận hoặc bỏ chặn,
  true chặn. Bị chặn: người kia không gửi/mở lại chat được, không thấy hiện diện (403 `external_access_blocked`); người chặn cũng
  không viết cho tới khi bỏ chặn, và cũng không thấy hiện diện của người bị chặn.
- Gọi (2026-12-08): cuộc gọi nằm ở bản chat của người gọi; bắt đầu (và tham gia cuộc gọi đang chạy) cần đúng các điều kiện như gửi tin
  (`external_access_blocked`, `external_request_pending`). Mọi sự kiện cuộc gọi (`call.ringing`, `call.changed`, `call.ended`) tới bản
  ghi đại diện được gửi tới **tài khoản của chính người đó ở tổ chức nhà**, kèm `hostId` và `meId` (họ ở bên kia là ai); thông báo đẩy
  cuộc gọi đến thiết bị của họ (mở `/calls`). Họ đọc cuộc gọi, lấy vé, từ chối, gửi chất lượng **qua tổ chức chủ** (`X-BlueChat-Host`;
  với các đường của cuộc gọi, truy cập bên ngoài là đủ, không cần direct connect); phần còn lại đi thẳng tới nút media. Web: `callsApi`
  nhớ `callId → hostId` từ sự kiện; `CallProvider` nhận ra mình bằng `meId`. Kết thúc/mời/điều hành cuộc gọi không mở qua tổ chức chủ.
- Chat nhóm (2026-12-08): thêm người của tổ chức khác vào chat nhóm bằng địa chỉ e-mail (`POST /chats/{id}/external-members`),
  cùng điều kiện như chat 1:1; **một tổ chức khác cho mỗi chat nhóm** (`external_group_one_organisation`), vì tổ chức thứ ba cần cả hai
  bên kia cho phép nhau. Mỗi bên giữ bản chat nhóm của mình (cùng `FederationId`); ngoài tin nhắn, bộ chuyển tiếp mang thêm loại
  `roster`: mỗi bên gửi danh sách người **của mình** đang trong chat, tiêu đề, và người của bên kia được thêm/gỡ ở đây. Bên nhận giữ bản
  ghi đại diện đúng bằng danh sách đó (người rời ở bên này thì bản ghi đại diện ở bên kia cũng rời), người của mình chỉ được thêm khi bên
  kia mời và chỉ bị gỡ khi bên kia gỡ; bản `roster` đầu tiên tạo bản chat của bên nhận. Thêm/gỡ/rời/đổi tên đều gửi `roster`. Bản ghi
  đại diện không thêm được vào nhóm bằng id (chỉ qua địa chỉ).
- Họp có lịch (2026-12-08): người được mời bằng địa chỉ e-mail mà BlueID trả về là người của một tổ chức truy cập bên ngoài cho phép (cả hai
  phía, cả chính sách của người tổ chức lẫn của họ) được mời **là chính họ**: bản ghi đại diện ở tổ chức chủ thay cho địa chỉ (lời mời
  hoạt động tới tài khoản nhà của họ, thư ICS vẫn gửi). Địa chỉ đã mời từ trước giữ nguyên; ai không tra được vẫn là khách ẩn danh theo
  liên kết. Ở nhà: `GET /api/v1/external-meetings` (chỉ khi truy cập bên ngoài còn cho phép) và mục "Cuộc họp của tổ chức khác" trong
  Lịch; qua tổ chức chủ họ đọc cuộc họp, trả lời, bắt đầu/tham gia cuộc gọi của chat cuộc họp (`POST /chats/{id}/calls`, chỉ khi chat
  đó là phòng họp) và lấy vé — không đọc chat, tuỳ chọn hay điều hành cuộc họp.
- Thử: `ExternalChatsTests` (cả `A_group_chat_takes_people_of_one_other_organisation…`, `A_meeting_invites_someone_of_another_organisation…`; bộ phát thẻ thử có `crossTenantAccess`, `external/users/by-address`), Vitest `ChatPeople.test.tsx`, `PoliciesAdmin.test.tsx`.

## D89. API công khai theo phạm vi uỷ quyền (2026-12-07, T-215 phần 1; BlueID R4, hợp đồng 3.1 bản 1.26)

- Nguồn: Microsoft Graph "permissions reference" (learn.microsoft.com/graph/permissions-reference, cập nhật 2026-12-03, đọc
  2026-12-07): mỗi quyền mở một loại dữ liệu, `ReadWrite` gồm cả đọc; ứng dụng chỉ làm được trong quyền của người dùng và quyền đã
  được cấp. Danh sách phạm vi là của BlueChat (R4).
- Thẻ người dùng của **ứng dụng khác** (`client_id`/`azp` không phải BlueChat — `BC_BLUEID_CLIENT_ID`, thêm `BC_BLUEID_FIRST_PARTY_CLIENTS`)
  chỉ gọi được API công khai (`PublicApi.Required`): `GET /me` (mọi phạm vi); `people` đọc; `chats/**` đọc `chat.read`|`chat.write`, ghi
  `chat.write` (trừ tab, ảnh); `teams/**` đọc `channel.read`|`team.manage`, ghi `team.manage`; `…/channels/{c}/posts/**` đọc
  `channel.messages.read`, ghi `channel.messages.send`; `meetings/**` `meetings.readwrite`, tóm tắt `meetings.artifacts.read`; `presence`
  đọc `presence.read`. Ngoài bảng (quản trị, tệp, cài đặt, webhook, tab, khách, mã nhóm, realtime `/hubs`, thẻ ứng dụng) → 403
  `insufficient_scope`, kể cả khi người dùng là quản trị viên. Quyền của người dùng vẫn áp như mọi yêu cầu.
- Ứng dụng của chính BlueChat (BFF web, vỏ desktop) giữ toàn bộ API theo `chat.read`/`chat.write` như trước.
- Chưa có: thẻ ứng dụng (`idtyp=app`) với vai trò `*.All`, đăng ký nhận thay đổi (webhook tới ứng dụng), Bot API (`Chat.Bot`).
  Sau đó (2026-12-13, BlueID R7): đăng ký và đọc tin bằng `Chat.Messages.Read.All` / `Channel.Messages.Read.All` (D90);
  `Presence.Read.All` — `GET /api/v1/presence?ids=` cho người của chính tổ chức, không theo dõi thay đổi, không người tổ chức khác
  (Graph getPresencesByUserId với quyền ứng dụng Presence.Read.All). Ứng dụng tổ chức đi qua `OrganisationApps`, mỗi vai trò mở đúng
  các đường đó. `Team.Read.All` (Graph Team.ReadBasic.All "all teams in an organization", Channel.ReadBasic.All, TeamMember.Read.All,
  ChannelMember.Read.All): `GET /api/v1/teams` (mọi nhóm của tổ chức, kể cả đã lưu trữ, mỗi nhóm kèm mọi kênh kể cả riêng tư và chia
  sẻ), `/teams/{id}`, `/teams/{id}/members`, `/teams/{id}/channels/{id}/members` (kênh riêng tư/chia sẻ); dạng riêng
  `OrganisationTeamDto` không có vai trò, thứ tự, tuỳ chọn hay mã tham gia của ai. Không đọc bài kênh (vai trò khác), không ghi.
  `Chat.Create.All` (Graph chat-post với quyền ứng dụng Chat.Create, learn.microsoft.com/graph/api/chat-post, cập nhật 2025-12-03, đọc
  2026-12-13: "Every user who will participate in the chat … must be specified", một-một đã có thì "returns the existing chat", tên chỉ cho
  chat nhóm): `POST /api/v1/chats` `{chatType: 0|1, topic, members}` — một-một đúng 2 người, nhóm 3 người trở lên và phải có tên (chat nhóm
  của BlueChat luôn có tên; `chat_topic_invalid`); người của chính tổ chức đang hoạt động (không người tổ chức khác, không bot); rào cản
  thông tin áp như khi người tạo; mọi thành viên chat nhóm là chủ (khách là khách) như Graph; ứng dụng **không** là thành viên và không
  đọc/gửi tin trong đó. Trả `OrganisationChatDto` (id, loại, tên, thành viên). Cùng địa chỉ cho người dùng (thẻ uỷ quyền, `chat.write`):
  danh sách phải có chính họ, rồi đi như `/chats/direct` hay `/chats/group`.
  `Team.Manage.All` (Graph team-post với Team.Create, cập nhật 2026-12-05: "When issuing a request with application permissions, a user must
  be specified in the members collection"; channel-post, cập nhật 2026-04-22; TeamMember.ReadWrite.All, ChannelMember.ReadWrite.All,
  TeamSettings.ReadWrite.All; đọc 2026-12-13): `POST /api/v1/teams` phải có `ownerId` (người đang hoạt động của tổ chức, không khách;
  `team_owner_invalid`) — nhóm được tạo như chính người đó tạo (chính sách nhóm của họ, tên họ là người tạo) và trả `OrganisationTeamDto`;
  `PUT /teams/{id}`, `PUT …/settings`, `POST …/archive|unarchive`, thành viên nhóm (`POST …/members`, `PUT|DELETE …/members/{u}`), tạo kênh
  (`POST …/channels`; kênh riêng tư/chia sẻ phải có `ownerId` là thành viên nhóm, `channel_owner_required`), thành viên kênh. Các thay đổi
  này chạy dưới **người dùng của ứng dụng** (`users_cache.application_client_id`, tên lấy từ thẻ, tạo lần đầu dùng; như bot, không là
  thành viên tổ chức: không có trong tìm người, chính sách, báo cáo, không thêm được vào nhóm/chat) và luật nhóm coi nó như quản trị viên —
  chủ của mọi nhóm mà không là thành viên (`TeamAccess.ActingAsAdmin`). Không xoá nhóm, không sửa/xoá kênh (Graph cần quyền khác), không
  đăng bài. Vai trò này cũng đọc như `Team.Read.All` (ReadWrite gồm đọc).
  `Meetings.ReadWrite.All` (Graph `/users/{userId}/onlineMeetings` với OnlineMeetings.ReadWrite.All — application-post-onlinemeetings và
  onlinemeeting-delete cập nhật 2026-10-28, onlinemeeting-update cập nhật 2026-11-17, đọc 2026-12-13: ứng dụng tạo/sửa/xoá họp "on behalf of
  that user (with user ID specified in the request path)", quản trị viên phải cấp chính sách truy cập ứng dụng): `POST /api/v1/users/{id}/meetings`,
  `GET|PUT|DELETE …/meetings/{id}` (DELETE huỷ họp và báo người được mời). Yêu cầu chạy **như chính người tổ chức** (người đang hoạt động của
  tổ chức, không khách — luật, lời mời, thông báo của họ); chỉ họp người đó tổ chức (được mời thôi → 404). Việc quản trị viên tenant cấp vai
  trò này cho ứng dụng thay cho chính sách truy cập ứng dụng của Graph, áp cho cả tổ chức (Graph cũng cho phép chính sách toàn tenant).
  Thẻ người dùng không vào được đường này. Đủ các vai trò ứng dụng của bảng trên (2026-12-13).
  Báo cáo điểm danh (Graph meetingattendancereport-list/get, đọc 2026-12-13, "Each time an online meeting ends, an attendance report is
  generated for that session"; quyền ứng dụng OnlineMeetingArtifact.Read.All, ở BlueChat gộp vào `Meetings.ReadWrite.All` vì BlueID không
  có vai trò riêng): `GET …/users/{id}/meetings/{m}/attendance-reports[/{callId}]`, mỗi lần họp một báo cáo như người tổ chức xem (T-176).
  Thử: `MeetingRoomTests.Attendance_follows…`.
  Bản ghi (Graph onlinemeeting-list-recordings, đọc 2026-12-13, OnlineMeetingRecording.Read.All, gộp vào `Meetings.ReadWrite.All`):
  `GET …/users/{id}/meetings/{m}/recordings[/{r}[/files/{tệp}]]` — đúng địa chỉ thông báo bản ghi sẵn sàng nêu; tệp phát theo khoảng byte
  như màn hình xem (T-175). Cuộc gọi ngoài họp (Graph adhoccall-list-recordings): `GET …/users/{id}/adhoc-calls/{c}/recordings[/{r}[/files/{tệp}]]`,
  chỉ bản ghi người đó bắt đầu (đúng địa chỉ thông báo `/users/{id}/adhocCalls/…`). Thử: `…A_ready_meeting_recording…`.
  Nghiệm thu với BlueID dev (2026-12-13, `tests/phase0/accept/org-apps.mjs`, chỉ API — chỉ có máy chủ, không có giao diện): admin@acme.test
  đăng ký ứng dụng bí mật, BlueID gán được cả `Chat.Create.All`, `Team.Read.All`, `Team.Manage.All`, `Meetings.ReadWrite.All`,
  `Presence.Read.All`; thẻ `client_credentials` mang đủ năm vai trò; tạo chat, quản lý nhóm (chủ nhóm chỉ định, kênh riêng tư có chủ kênh,
  lưu trữ; xoá nhóm bị từ chối), đặt/đổi/huỷ họp thay người tổ chức, đọc hiện diện và nhóm: 4/4 đạt. Tên ứng dụng chưa có trong thẻ (R8). Chạy lại cùng ngày sau T-324..T-329 và P-CHAT-15 (main 2b4a4a3): vẫn 4/4.
- Delta tin nhắn chat của một người (2026-12-13; Graph chatmessage-delta, cập nhật 2025-11-01, đọc 2026-12-13:
  `GET /users/{id}/chats/getAllMessages/delta`, chỉ quyền ứng dụng Chat.Read.All, "$top … upper limit is 50", "$filter … only
  lastModifiedDateTime … gt", "within the last eight months"): `GET /api/v1/users/{id}/chats/messages/delta` cho ứng dụng có
  `Chat.Messages.Read.All`, nhận `$top`, `$filter=lastModifiedDateTime gt …`, `$skiptoken`, `$deltatoken`; trả `value` (như GET tin),
  `nextLink` hoặc `deltaLink` (cuối vòng). Con trỏ (thời điểm sửa + id, người) nằm trong liên kết, máy chủ không giữ gì; liên kết của người
  này không dùng cho người khác (400 `delta_token_invalid`). Mỗi vòng dừng trước hiện tại 5 giây để thay đổi đang lưu không bị lọt (nó vào
  vòng sau). Chỉ tin người đó được đọc trong từng chat (kể cả chat đã rời, trong khoảng đọc được); tin đã xoá trả về cùng trạng thái xoá;
  tin đã bị xoá vĩnh viễn theo lưu giữ không trả. Thử: `ChangeSubscriptionsTests.The_organisations_application_pages…`.
  Danh sách thường (Graph chats-getallmessages, cập nhật 2026-11-07, và channel-getallmessages, cập nhật 2026-09-05, đọc 2026-12-13; cả
  hai chỉ quyền ứng dụng, `$filter` khoảng `lastModifiedDateTime gt … and … lt …`): `GET /api/v1/users/{id}/chats/messages` (vai trò
  `Chat.Messages.Read.All`, mọi tin trong các chat người đó ở, kể cả tin hệ thống) và `GET /api/v1/teams/{id}/channels/messages` (vai trò
  `Channel.Messages.Read.All`, "all the messages in all the public and private channels", gồm trả lời; kênh chia sẻ của nhóm cũng có).
  Trang tối đa 50, `nextLink`, không có `deltaLink`. Bộ lọc khác → 400 `delta_filter_invalid`. Một kênh:
  `GET /api/v1/teams/{t}/channels/{c}/messages` (Graph channel-list-messages với ChannelMessage.Read.All), cùng cách phân trang, gồm cả trả lời.
  Delta một kênh `GET /api/v1/teams/{t}/channels/{c}/messages/delta` (Graph chatmessage-delta cho kênh: "without the replies"): chỉ bài
  đăng gốc, cùng cách như delta chat (8 tháng, `gt`, trễ 5 giây, `deltaLink`); thay đổi của trả lời đến qua thông báo thay đổi. Trả lời của một bài:
  `GET /api/v1/teams/{t}/channels/{c}/posts/{p}/replies` (Graph chatmessage-list-replies), phân trang như trên.
- Ảnh trong tin (2026-12-13; Graph chatMessageHostedContent, đọc 2026-12-13: "images and code snippets that are hosted in a chat message",
  đọc bằng quyền đọc tin): `GET …/chats/{c}/messages/{m}/hosted-contents[/{id}/value]` và
  `…/teams/{t}/channels/{c}/posts/{p}/messages/{m}/hosted-contents[/{id}/value]` cho ai đọc được tin (người có `chat.read`/
  `channel.messages.read`, ứng dụng có `Chat.Messages.Read.All`/`Channel.Messages.Read.All`). Chỉ ảnh hiện trong tin (`Inline`); tệp gửi
  kèm vẫn ngoài API công khai (như Graph cần quyền Files cho tệp). Thử: `…The_images_inside_a_message…`.
- Chat của tổ chức (2026-12-13; Graph chat-list `GET /users/{id}/chats`, chat-get, chat-list-members, quyền ứng dụng, đọc 2026-12-13):
  với vai trò `Chat.Messages.Read.All`, `GET /api/v1/users/{id}/chats` (chat người đó đang ở, mới nhất trước), `GET /api/v1/chats/{id}` và
  `GET /api/v1/chats/{id}/members` — dạng như khi ứng dụng tạo chat (loại, tiêu đề, thời điểm tạo, thành viên hiện tại), không có trạng thái
  riêng của ai. Bài đăng kênh không phải chat. Tin được ghim `GET /api/v1/chats/{id}/pinned-message` (Graph chat-list-pinnedmessages,
  quyền ứng dụng ChatMessage.Read.All), đọc trọn không theo cửa sổ lịch sử của ai. Thử: `…The_organisations_application_lists_a_persons_chats…`.
- Thử: `PublicApiTests`.

## D90. Đăng ký nhận thay đổi của tin nhắn (2026-12-07, T-215 phần 2)

- Thành viên chat (2026-12-13; Graph teams-changenotifications-chatmembership, cập nhật 2026-04-03, đọc 2026-12-13: `/chats/{id}/members`
  với Chat.Read uỷ quyền, `/chats/getAllMembers` chỉ quyền ứng dụng như Chat.Read.All, "changes (create and delete)", có thể kèm nội dung):
  `/chats/{id}/members` cho người trong chat (`chat.read`), `/chats/getAllMembers` cho ứng dụng tổ chức có `Chat.Messages.Read.All`; không
  nhận `$search`/`$filter`. Lấy từ tin hệ thống của chat: thêm người (cả tự đồng bộ) → `created`, gỡ/rời → `deleted`, mỗi người một thông
  báo `resource = /chats/{c}/members/{userId}`, `resourceData.id = userId`; nội dung mã hoá (nếu xin) là thành viên kiểu
  aadUserConversationMember (`id`, `userId`, `displayName`, `email`, `roles`, `visibleHistoryStartDateTime`). Người đăng ký bị gỡ khỏi chat
  thì đăng ký bị bỏ như với tin nhắn. Thử: `ChangeSubscriptionsTests.Chat_membership_notifies…`.
- Thành viên nhóm (2026-12-13; Graph teams-changenotifications-teammembership, cập nhật 2025-08-06, đọc 2026-12-13: `/teams/{id}/members`
  uỷ quyền TeamMember.Read.All, `/teams/getAllMembers` chỉ quyền ứng dụng; thành viên "added, removed, or updated"): `/teams/{id}/members` cho
  thành viên nhóm có `channel.read` hoặc `team.manage`, `/teams/getAllMembers` cho ứng dụng có `Team.Read.All` hoặc `Team.Manage.All`.
  Thêm → created, đổi vai trò → updated, gỡ/rời → deleted; ghi ngay trong lần lưu thay đổi (interceptor `TeamChangeNotifications`,
  mọi đường: thêm, mã nhóm, đồng bộ toàn tổ chức, rào cản…). Nội dung mã hoá: `id`, `userId`, `displayName`, `email`, `roles`. Chưa có:
  Thử: `ChangeSubscriptionsTests.Team_membership_notifies…`.
- Thành viên kênh riêng tư/chia sẻ (2026-12-13; Graph teams-changenotifications-channelmembership, cập nhật 2026-04-03, đọc 2026-12-13:
  `/teams/{id}/channels/getAllMembers` uỷ quyền ChannelMember.Read.All, `/teams/getAllChannels/getAllMembers` chỉ ứng dụng): người trong
  nhóm (`channel.read`/`team.manage`) chỉ được báo về kênh mình ở trong (hoặc về chính mình), ứng dụng có `Team.Read.All`/`Team.Manage.All`
  thấy mọi kênh. Thêm → created, đổi vai trò → updated, gỡ/rời → deleted; `resource = /teams/{t}/channels/{c}/members/{u}`. Chưa có:
  thành viên gián tiếp của kênh chia sẻ (`notifyOnIndirectMembershipUpdate`). Thử: `…Private_channel_membership_notifies…`.
  `/teams/{id}/channels/{id}/sharedWithTeams` (cùng trang; người đọc được kênh hoặc ứng dụng, chỉ kênh chia sẻ): chia sẻ thành hiệu lực
  (với nhóm trong tổ chức hoặc nhóm tổ chức khác) → created, hết chia sẻ → deleted; nội dung `id`, `displayName`, `isHostTeam`, `tenantId`.
  Ứng dụng (`Team.Read.All`) đọc danh sách ở `GET /api/v1/teams/{t}/channels/{c}/shares` (Graph sharedwithchannelteaminfo-list).
  Nhóm của một người: `GET /api/v1/users/{id}/teams` (Graph user-list-joinedteams với Team.ReadBasic.All, đọc 2026-12-13), vai trò `Team.Read.All`.
  Thử: `…A_shared_channel_tells…`.
- Sự kiện cuộc gọi của cuộc họp (2026-12-13; Graph changenotifications-for-onlinemeeting, cập nhật 2026-03-04, đọc 2026-12-13):
  `communications/onlineMeetings(joinWebUrl='{joinWebUrl mã hoá URL}')/meetingCallEvents`, chỉ quyền ứng dụng (Graph OnlineMeetings.Read.All,
  ở BlueChat `Meetings.ReadWrite.All`), chỉ `updated`, tối đa ba ngày. Họp tìm theo mã trong đường dẫn tham gia `…/meet/{mã}` (nhận cả mã
  hoá hai lần như ví dụ "park a subscription" của Graph; trùng → 409). Sự kiện: `callStarted` khi cuộc gọi bắt đầu trong chat của họp,
  `callEnded` khi kết thúc, `rosterUpdated` khi có người vào phòng, rời phòng (`removedState.reason` "Participant has left the meeting
  call.") hoặc chờ ở sảnh (`isInLobby`; bị từ chối hay rút đăng ký khỏi sảnh → `removedState` "Participant has entered an inactive state in
  the roster."; người được cho vào báo khi vào phòng), theo `participants@delta` với `info.identity.user` (`id`, `displayName`, `tenantId`). Nội dung
  chốt lúc xảy ra (cột `event_data`), kèm `callId`. Thử: `…A_meetings_call_events…`.
- Hiện diện (2026-12-13; Graph changenotifications-for-presence, cập nhật 2026-08-15, đọc 2026-12-13): `/communications/presences/{id}` và
  `/communications/presences?$filter=id in ('…','…')` (tối đa 650 người), chỉ uỷ quyền (`presence.read`; ứng dụng → 403), chỉ `updated`,
  tối đa 1 giờ kể cả có địa chỉ vòng đời, một đăng ký hiện diện cho mỗi người với mỗi ứng dụng (409). Hiện diện tự đổi (máy rảnh, cuộc gọi,
  hết hạn trạng thái) nên `PresenceChangeWatch` xem 5 giây một lần những người được theo dõi, so với lần báo trước (`presence_seen`, lấy
  mốc khi đăng ký) và chỉ báo khi availability/activity đổi. Nội dung mã hoá: `id`, `availability`, `activity` theo tên của Graph
  (InACall, InAMeeting, Presenting, OutOfOffice khi vắng/ngoại tuyến trong thời gian nghỉ). Thử: `…Presence_notifies…`.
- Chính chat (2026-12-13; Graph teams-changenotifications-chat, cập nhật 2026-04-03, đọc 2026-12-13: `/chats` chỉ ứng dụng, `/chats/{id}` và
  `/users/{id}/chats` uỷ quyền; "create and update"): `/chats` cho ứng dụng có `Chat.Messages.Read.All` (BlueID không có vai trò
  Chat.ReadBasic.All riêng), `/chats/{id}` cho thành viên, `/users/{id}/chats` chỉ cho chính mình (`chat.read`/`chat.write`). Chat mới →
  created, đổi tên/ảnh → updated (interceptor `TeamChangeNotifications`, không tính kênh); người chỉ được báo về chat mình đang ở. Nội dung
  mã hoá: `id`, `topic`, `createdDateTime`, `lastUpdatedDateTime`, `chatType`, `tenantId`. `?notifyOnUserSpecificProperties=true` trên
  `/chats/{id}` hoặc `/users/{id}/chats` (chỉ của người): thêm `viewpoint` {`isHidden`, `lastMessageReadDateTime` = thời điểm tin đã đọc
  cuối} và báo updated khi người đó ẩn chat hoặc đọc thêm (như Graph, bỏ ẩn không báo). Chưa có: `installedToChats`. Thử: `…Chats_notify…`,
  `…A_persons_own_view_of_a_chat…`.
- Bản ghi cuộc họp/cuộc gọi (2026-12-13; Graph teams-changenotifications-callrecording-and-calltranscript, cập nhật 2026-06-29, đọc
  2026-12-13): `/communications/onlineMeetings/getAllRecordings`, `/communications/adhocCalls/getAllRecordings` (chỉ ứng dụng),
  `/communications/onlineMeetings/{id}/recordings` (người tổ chức hoặc người trong cuộc họp), `/users/{id}/onlineMeetings/getAllRecordings`,
  `/users/{id}/adhocCalls/getAllRecordings` (chính mình; ứng dụng: bất kỳ ai). Quyền: `meetings.artifacts.read` cho người, vai trò
  `Meetings.ReadWrite.All` cho ứng dụng (BlueID không có OnlineMeetingRecording.Read.All riêng). Bản ghi sẵn sàng → created, resource
  `/users/{tổ chức}/onlineMeetings/{họp}/recordings/{id}` (cuộc gọi ngoài họp: `adhocCalls/{cuộc gọi}`, người tổ chức là người bắt đầu); người
  chỉ được báo bản ghi mình được xem (người của chat cuộc gọi). Nội dung mã hoá: `id`, `meetingId`, `callId`, `createdDateTime`,
  `endDateTime`, `recordingContentUrl`, `meetingOrganizer`. Bản chép lời ngoài phạm vi (T-301). Thử: `…A_ready_meeting_recording…`.
- Kênh (2026-12-13; Graph teams-changenotifications-team-and-channel, cập nhật 2025-08-06, đọc 2026-12-13: `/teams/{id}/channels` uỷ quyền
  Channel.ReadBasic.All, `/teams/getAllChannels` chỉ ứng dụng; "only the authorized users will receive notifications for private/shared
  channels"): `/teams/{id}/channels` cho thành viên nhóm (`channel.read`/`team.manage`), `/teams/getAllChannels` cho ứng dụng có
  `Team.Read.All`/`Team.Manage.All`. Tạo (hoặc khôi phục) → created, đổi tên/mô tả → updated, xoá → deleted; kênh riêng tư/chia sẻ chỉ báo
  người trong kênh (ứng dụng thấy mọi kênh). Nội dung mã hoá: `id`, `createdDateTime`, `displayName`, `description`, `membershipType`.
  Cùng interceptor (`TeamChangeNotifications`). Thử: `ChangeSubscriptionsTests.Channels_notify…`.
- Nhóm (cùng trang Graph): `/teams/{id}` cho thành viên nhóm (`channel.read`/`team.manage`), `/teams` cho ứng dụng có `Team.Read.All`/
  `Team.Manage.All`. Tạo → created (chỉ `/teams`), đổi tên/mô tả/công khai/cài đặt/lưu trữ → updated, xoá → deleted. Nội dung mã hoá:
  `id`, `createdDateTime`, `displayName`, `description`, `visibility`, `isArchived`. Thử: `ChangeSubscriptionsTests.Teams_notify…`.

- Nguồn: Graph "Get change notifications for chats and channel messages" (learn.microsoft.com/graph/teams-changenotifications-chatmessage,
  cập nhật 2026-04-03) và "Receive change notifications through webhooks" (learn.microsoft.com/graph/change-notifications-delivery-webhooks,
  cập nhật 2026-04-22), đọc 2026-12-07: đăng ký theo `/chats/{id}/messages` (Chat.Read) hay `/teams/{id}/channels/{id}/messages`
  (ChannelMessage.Read.All); kiểm địa chỉ bằng POST `?validationToken=` phải trả 200 `text/plain` đúng chuỗi đã giải mã trong 10 giây;
  quá 1 giờ thì phải có thông báo vòng đời; gia hạn bằng `PATCH expirationDateTime`; thông báo `{value:[{subscriptionId, changeType,
  clientState, subscriptionExpirationDateTime, resource, resourceData, tenantId}]}`; người nhận trả 2xx; lỗi thì gửi lại tới 4 giờ;
  "Dropped notifications can't be recovered".
- BlueChat: `POST/GET /api/v1/subscriptions`, `PATCH|DELETE /api/v1/subscriptions/{id}`; mỗi đăng ký của một người và một ứng dụng
  (`client_id`); tối đa 1 giờ (không có thông báo vòng đời), 25 đăng ký đang sống mỗi người. Chat cần `chat.read`|`chat.write` và người
  đó là thành viên; kênh cần `channel.messages.read` và người đó đọc được kênh. Ứng dụng của BlueChat được cả hai.
- `changeType`: `created`, `updated` (sửa, cảm xúc, khôi phục), `deleted`. Không kèm nội dung tin (`resourceData` chỉ có `id`); ứng dụng
  đọc tin qua API công khai bằng thẻ của nó. `resource` là đường dẫn API của tin (kênh: kèm bài đăng).
- Hàng đợi `chat.change_notifications`, gửi bằng bộ gửi của webhook đi (chỉ địa chỉ công khai, kiểm lúc kết nối), 10 giây mỗi lần;
  lỗi thì đợi 20 s, 40 s… tới 30 phút, sau 4 giờ thì bỏ. Mỗi lần gửi kiểm lại: đăng ký còn hạn, người còn hoạt động và còn đọc được nơi
  đó, nếu không thì bỏ thông báo.
- Thông báo vòng đời (2026-12-13). Nguồn: Graph "Reduce missing subscriptions and change notifications"
  (learn.microsoft.com/graph/change-notifications-lifecycle-events, cập nhật 2026-04-07) và tài nguyên subscription
  (learn.microsoft.com/graph/api/resources/subscription, cập nhật 2026-09-17), đọc 2026-12-13. `lifecycleNotificationUrl` chỉ đặt khi
  tạo (cũng bắt tay validationToken, được trùng địa chỉ chính); có nó thì hạn tối đa 4.320 phút (3 ngày), không có thì 1 giờ.
  `reauthorizationRequired`: Graph không nói trước bao lâu ("Don't assume the frequency"); BlueChat gửi trong giờ cuối trước khi hết
  hạn, 15 phút một lần, tới khi gia hạn hoặc gọi `POST /subscriptions/{id}/reauthorize` (204; kiểm lại thẻ và quyền đọc của người
  đó, không đổi hạn). `subscriptionRemoved`: khi một lần gửi thấy người đó không còn đọc được nơi đăng ký (rời chat, mất quyền
  kênh, tài khoản tắt), đăng ký bị bỏ và báo; trước đây đăng ký vẫn sống mà thông báo bị bỏ. `missed` không áp cho chatMessage (Graph).
  Dạng thông báo: `{value:[{subscriptionId, subscriptionExpirationDateTime, tenantId, clientState, lifecycleEvent}]}`, không có
  resource. Gửi qua cùng hàng đợi (`change_type = lifecycle`, cột `lifecycle_event`), cùng quy tắc thử lại.
- Mọi chat của một người (2026-12-13): `/users/{id}/chats/getAllMessages`, Graph cho uỷ quyền với Chat.Read/Chat.ReadWrite
  (teams-changenotifications-chatmessage, cập nhật 2026-04-03, đọc 2026-12-13). Thẻ uỷ quyền chỉ thấy chat của người đó nên id phải
  là người gọi (`subscription_user_not_self`). Mỗi thay đổi xét người đó có ở chat lúc ấy không: chat tạo sau khi đăng ký cũng tính,
  chat đã rời thì bỏ thông báo nhưng đăng ký vẫn còn (chỉ bỏ đăng ký khi tài khoản tắt). Không gồm bài kênh.
- Lọc (2026-12-13, cùng trang Graph): `?$search=từ` cho chat, kênh và mọi chat của một người — tin có chuỗi đó, không phân biệt hoa
  thường (Graph nói "keyword-based search", không nói cách khớp); `?$filter=mentions/any(u: u/mentioned/user/id eq '<id>')` cho chat
  và kênh — tin @nhắc đúng người đó. Một tham số mỗi đăng ký; tham số khác thì `validation_failed`. Xét lúc thay đổi xảy ra.
- Kèm nội dung (2026-12-13). Nguồn: Graph "Set up change notifications that include resource data"
  (learn.microsoft.com/graph/change-notifications-with-resource-data, cập nhật 2026-04-17) và trang chatMessage (cập nhật 2026-04-03),
  đọc 2026-12-13. `includeResourceData: true` cần `encryptionCertificate` (X.509 base64, chỉ khoá công khai, RSA 2.048–4.096 bit, không
  kiểm nơi cấp) và `encryptionCertificateId` (≤ 128 ký tự, trả lại khi tạo; chứng chỉ thì không); thiếu/sai → 400
  `subscription_certificate_invalid` (Graph không nói rõ lỗi). Đổi khoá bằng `PATCH` kèm chứng chỉ và mã mới. Mỗi thông báo có
  `encryptedContent {data, dataSignature, dataKey, encryptionCertificateId, encryptionCertificateThumbprint}`: khoá AES-256 dùng một lần,
  AES-CBC PKCS7 với IV là 16 byte đầu của khoá, khoá bọc bằng RSA-OAEP SHA-1 (mẫu C#/Java của Graph giải bằng SHA-1), `dataSignature` =
  HMAC-SHA256 của dữ liệu đã mã hoá bằng khoá đó; `resourceData {id}` vẫn có. Nội dung là tin như `GET` của API trả (MessageDto), đọc
  lúc gửi, trong cửa sổ lịch sử của người đó; tin đã xoá ra `isDeleted` không có chữ. Không có `validationTokens` (JWT của Microsoft
  identity platform, không có tương đương ở BlueID): ứng dụng kiểm bằng `clientState` và chữ ký HMAC.
- Cấp tổ chức (2026-12-13). Nguồn: Graph "Create subscription" (learn.microsoft.com/graph/api/subscription-post-subscriptions, cập
  nhật 2026-12-11, đọc 2026-12-13): `/chats/getAllMessages` cần Chat.Read.All, `/teams/getAllMessages` cần ChannelMessage.Read.All, cả
  hai chỉ quyền ứng dụng (uỷ quyền "Not supported"); "Duplicate subscriptions aren't allowed" → 409. BlueChat: thẻ ứng dụng BlueID
  (`idtyp = app`, BlueID R7, hợp đồng 1.36) của tổ chức với vai trò `Chat.Messages.Read.All` (mọi chat, kể cả chat họp; không gồm bài
  kênh) hoặc `Channel.Messages.Read.All` (mọi kênh của tổ chức) chỉ mở `/api/v1/subscriptions` (`OrganisationApps`), không đường nào
  khác (2026-12-13: cộng `GET` một tin, xem dưới); thẻ người tới hai tài nguyên này → 403 `insufficient_scope`, ứng dụng tới tài nguyên của một người/chat/kênh cũng 403. Đăng ký
  không thuộc người nào (`user_id` rỗng), của ứng dụng (`client_id`) trong tổ chức; trùng tài nguyên và loại thay đổi → 409
  `subscription_duplicate`; 25 đăng ký sống mỗi ứng dụng; không nhận `$search`/`$filter` (Graph không ghi cho hai tài nguyên này).
  Hạn, vòng đời, kèm nội dung như trên; `reauthorize` kiểm lại vai trò. Gửi: tổ chức còn hoạt động, nội dung đọc toàn bộ (không có
  cửa sổ lịch sử của người nào). Chỉ tổ chức của chính ứng dụng (`tid` của thẻ).
- Đọc một tin theo địa chỉ của thông báo (2026-12-13): `GET /api/v1/chats/{c}/messages/{m}` (Graph `GET /chats/{id}/messages/{id}`) và
  `GET /api/v1/teams/{t}/channels/{c}/posts/{p}/messages/{m}`, ra MessageDto như danh sách tin. Người: trong cửa sổ lịch sử của mình (chat
  đã rời vẫn đọc tới lúc rời), kênh thì phải đọc được kênh; tin đã xoá ra `isDeleted` không có chữ; tin của chat khác → 404. Ứng dụng của
  tổ chức (`OrganisationApps`): `Chat.Messages.Read.All` đọc mọi chat của tổ chức, `Channel.Messages.Read.All` mọi bài kênh — chỉ đúng
  hai đường này cộng đăng ký, không danh sách tin, không đường nào khác; tổ chức khác → 404.
- Chưa có: Graph cho quyền ứng dụng đăng ký cả chat/kênh riêng (`/chats/{id}/messages` với Chat.Read.All) — BlueChat chỉ cho ứng dụng
  hai tài nguyên cấp tổ chức.
- Thử: `ChangeSubscriptionsTests`.

## D91. Bot API (2026-12-07, T-212)

Nguồn hành vi Teams (đọc 2026-12-07): learn.microsoft.com/microsoftteams/platform/bots/how-to/conversations/conversation-basics
(cập nhật 2026-12-04), channel-and-group-conversations (2026-11-24), send-proactive-messages (2026-12-03). Các câu dùng: "agents in group
chats and channels only receive messages when they're directly @mentioned"; "the app … must be first installed in that location";
"Create the conversation only once"; cập nhật/xoá bằng `PUT/DELETE …/activities/{id}`; "An agent can't update or delete messages sent by the user".

- **Đăng ký**: quản trị viên (quyền chính sách) thêm bot ở trang quản trị (`admin.bots`): tên, mô tả, mã client BlueID, địa chỉ nhận tin
  https. Khoá HMAC sinh ở BlueChat, niêm phong bằng Data Protection, hiện **một lần** (đổi được). Mỗi bot có một người dùng riêng
  (`users.bot_id`) không thuộc danh bạ: không có trong tìm người, nhóm toàn tổ chức, báo cáo sử dụng, gán chính sách.
- **Cài đặt** (`chat.bot_installations`): cá nhân — mở chat với bot (`POST /api/v1/bots/{id}/chat`) là cài; nhóm — chủ nhóm, và
  thành viên khi nhóm bật "Thêm và gỡ ứng dụng" (`MembersCanAddRemoveApps`, mặc định bật; khách không bao giờ; không được thì
  `team_permission_denied`, 2026-12-12). Microsoft: bảng "Team owner, member, and guest capabilities" cho chủ nhóm và thành viên
  "Add apps (such as tabs, bots, or connectors)", khách không (support.microsoft.com/…/d03fdf5b-1a6e-48e4-8e07-b13e1350ec7b, đọc
  2026-12-12); Graph `teamMemberSettings.allowAddRemoveApps` "members can add and remove apps" (learn.microsoft.com, cập nhật
  2024-11-23, đọc 2026-12-12). Cài/gỡ gửi `installationUpdate` (`action` add/remove).
- **Bot nghe gì**: mọi tin người gửi trong chat cá nhân với bot; trong nhóm đã cài chỉ bài/trả lời **@nhắc tên bot** (luật
  `OutgoingWebhookRules.Mentions`). Không gửi lại tin của chính bot, tin qua webhook/bot khác (`Via`). Hoạt động dạng Bot Framework
  (`type`, `id`, `text`, `from`, `recipient`, `conversation{id, conversationType}`, `channelData{tenant, team, channel}`), xếp hàng ở
  `chat.bot_activities` và gửi **một lần** (lỗi ghi lại), ký `Authorization: HMAC base64(HMACSHA256(key, body))` như webhook đi (D50).
- **Bot gọi BlueChat**: thẻ ứng dụng BlueID (`idtyp = app`, vai trò `Chat.Bot`, `client_id` = client đã đăng ký, `tid` = tổ chức) chỉ
  dùng được ở `/api/v1/bot/*`; đường này không nhận thẻ người (403 `insufficient_scope`). Lệnh: gửi tin/thẻ vào hội thoại
  (`POST conversations/{id}/activities`), sửa (`PUT …/{messageId}`), xoá (`DELETE`), lấy chat cá nhân để nhắn chủ động
  (`POST conversations {userId}` — chỉ với người đã cài, nếu không 403 `bot_not_installed`), bài mới trong kênh
  (`POST teams/{t}/channels/{c}/posts`). Chỉ sửa/xoá được tin của chính mình (kho tin chỉ cho người gửi sửa).
- **Thông báo vào dòng Hoạt động** (T-090, 2026-12-13): `POST /api/v1/bot/notifications {userId, text, preview?, conversationId?}`
  tạo mục `AppNotification` (người làm = người dùng của bot, lý do ở `detail`, xem trước ở cột mới `activity.items.preview`).
  Microsoft Graph "Send activity feed notifications" (cập nhật 2026-11-26, đọc 2026-12-13): "The Teams app must be installed for the
  recipient, either personally or in a team or chat they're part of"; `previewText`: "Microsoft Teams shows the first 150
  characters". Nên: không có `conversationId` thì người nhận phải đã cài bot cá nhân và mục mở chat với bot (403
  `bot_not_installed`); có thì bot phải ở chat/kênh đó (như khi gửi tin) và người nhận phải đọc được nó (403
  `bot_recipient_not_here`), mục mở đúng chat hoặc bài. Lý do 1–64 ký tự (giới hạn cột `detail` của BlueChat; Graph không nêu),
  xem trước cắt còn 150. Chỉ có loại tự do như `systemDefault`: ứng dụng của BlueChat không có manifest khai `activityTypes`.
  Người nhận như Graph (2026-12-13): một người `userId`; `userIds` tối đa 100 (sendActivityNotificationToRecipients "up to 100 users at
  a time"), ai bot không tới được thì bỏ qua; `allMembers` cùng `conversationId` = mọi người trong chat/kênh đó
  (chat/channelMembersNotificationRecipient). Chọn đúng một kiểu, sai → 400 `bot_recipients_invalid`. `chainId` ("Used to override a
  previous notification"): mục cũ cùng ứng dụng, cùng chain của người nhận bị thay bằng mục mới (cột `activity.items.chain_id`).
  Mục vẫn theo luật hiện của dòng hoạt động (giữ 30 ngày, ẩn khi người nhận rời chat/kênh), có đẩy, bật lên trong ứng dụng và vào
  thư tóm tắt. Cài đặt › Thông báo liệt kê ứng dụng đã gửi thông báo trong 30 ngày (Microsoft: "Notification settings become
  available after the app sends its first notification") kèm công tắc từng ứng dụng (`mutedApps` trong cài đặt người dùng,
  `GET /api/v1/me/notifying-apps`); đã tắt thì thông báo không vào dòng hoạt động, bot vẫn nhận thành công.
- **Kênh có điều tiết** (T-081, 2026-12-12): người điều tiết chọn "Ứng dụng (bot) được đăng" và "Webhook đến được đăng"
  (`BotsCanPost`, `ConnectorsCanPost` trong `channels.moderation`) theo "Allow or disallow bots / connectors to submit channel
  messages" (support.microsoft.com/office/6ac54758-3440-4f6a-9bd5-cebf97cb7ea6, đọc 2026-12-12) và Graph
  `allowNewMessageFromBots` / `allowNewMessageFromConnectors` (cập nhật 2025-12-03). Tin của ứng dụng theo công tắc đó, không
  theo luật người (ai bắt đầu bài, có được trả lời) dù nó ghi dưới tên người cài: bot và câu trả lời của webhook đi (`by_app`)
  là bot, webhook đến (`Via`, không `by_app`) là connector. Microsoft không nêu mặc định: cả hai mặc định cho phép, như trước
  khi bật điều tiết. Bị chặn: 403 `channel_bots_moderated` / `channel_connectors_moderated`.
- **Trong kênh**: tin của bot lưu dưới người đã cài (chủ nhóm hoặc thành viên) (`Via` = tên bot, `by_app`) — cùng cách webhook đi (D50): giữ nguyên quyền
  kênh, DLP, kiểm duyệt của người đó, hiện tên bot kèm "Ứng dụng"; chủ nhóm không sửa/xoá tin của bot, bot chỉ sửa/xoá tin nó viết
  (không đụng tin riêng của chủ nhóm), sửa/xoá trong kênh đi qua đường của kênh (BUG-139); gỡ bot khỏi nhóm thì bot hết quyền viết ở đó.
- Thẻ: Adaptive Card qua `AdaptiveCards.Check` (D49). Thẻ **của bot** (2026-12-08) có thêm ô nhập (Input.Text/Number/Date/Toggle/
  ChoiceSet, cần `id`) và `Action.Execute` (`verb`, `data`) / `Action.Submit` (`data`, ≤ 8 000 ký tự); thẻ webhook vẫn từ chối hai hành
  động này (Learn "Card actions", cập nhật 2026-12-04: webhook đến hỗ trợ mọi phần "except Action.Submit"; không có bot đứng sau webhook
  nên BlueChat để cả Execute cho bot). Người dùng bấm: web gom giá trị mọi ô nhập của thẻ (trừ `associatedInputs: none`), ô bắt buộc để
  trống thì báo, rồi `POST /api/v1/chats/{c}/messages/{m}/card-actions {type, verb, data, inputs}` (cả hội thoại của bài kênh; người
  phải đọc được chat/kênh). Bot là người gửi thẻ (chat cá nhân) hoặc bot cùng tên đã cài trong nhóm (`by_app`, kênh); thẻ khác →
  400 `card_action_unsupported`. Execute đến bot dạng `invoke` `name: adaptiveCard/action`, `value.action {type, verb, data}` với ô nhập
  gộp vào `data` ("the input values merged with the action data"); Submit dạng `message` có `value`, không `text`; cả hai có
  `replyToId` = tin chứa thẻ. Hàng đợi như mọi hoạt động (gửi một lần); bot trả lời bằng cách đăng hoặc sửa tin của nó.
- **Chat nhóm** (2026-12-08): thành viên bất kỳ thêm/gỡ bot (`GET/POST /api/v1/chats/{c}/bots`, `DELETE …/bots/{botId}`; chỉ chat nhóm,
  `group_chat_only`), web có mục "Bot" trong menu của chat nhóm. Bot chỉ nghe tin **@nhắc** tên nó (`conversationType: groupChat`) và
  trả lời như trong kênh: lưu dưới người đã thêm (người đó phải còn trong chat), `Via` = tên bot, `by_app`; sửa/xoá tin của nó, không
  đụng tin của người; hành động thẻ của nó về đúng bot.

## D92. Kênh chia sẻ liên tổ chức (2026-12-07, T-073; BlueID R6, hợp đồng 4.6 `directConnect`)

- Hành vi Teams (Learn "Shared channels in Microsoft Teams" và "Collaborate with external participants in a channel", đọc 2026-12-07):
  chủ kênh chia sẻ thêm người tổ chức khác; họ dùng tài khoản của chính mình (B2B direct connect), cả hai tổ chức phải cho phép; kênh và
  nội dung ở tổ chức chủ; người ngoài không làm chủ kênh.
- **Kênh ở lại tổ chức chủ** (khác D88 chép hai bản): người ngoài có bản ghi đại diện (`users.external_tenant_id`) là thành viên kênh
  chia sẻ (`chat.channel_members`). Chỉ chủ kênh của tổ chức chủ thêm được, bằng e-mail: `POST …/channels/{c}/external-members`
  (BlueID tìm người; cần `directConnect.outbound`, chỉ kênh `Shared` → `external_channel_not_shared`). Thêm theo mã người
  (`…/members`) không nhận bản ghi đại diện, bot. Không đặt người ngoài làm chủ kênh (`external_member_not_owner`).
- **Người ngoài vào kênh**: `GET /api/v1/external-channels` (đọc liên tổ chức, không ghi) liệt kê kênh họ là thành viên, khi hai tổ
  chức còn cho phép. Client gọi API bài đăng của kênh kèm header `X-BlueChat-Host: <mã tổ chức chủ>`. Middleware (`SharedChannelGuests`) chỉ
  nhận client của BlueChat, thẻ người (không khách), chỉ đường `/teams/{t}/channels/{c}/posts…` (không tệp) và đọc `…/members`; kiểm
  `directConnect.inbound` của tổ chức chủ (giữ 5 phút, `tenant.cross_tenant_changed` xoá ngay), rồi đóng vai bản ghi đại diện ở tổ chức
  chủ. Quyền đọc/viết vẫn do luật kênh (`ChannelReaders`) quyết nên chính sách, DLP, kiểm duyệt, lưu giữ của tổ chức chủ áp dụng.
- Web: nút "Tổ chức khác (n)" ở trang Nhóm mở danh sách kênh, bài, trả lời, bài mới. Chủ kênh có ô "Thêm người của tổ chức khác" trong danh sách thành viên; người ngoài có nhãn "(Bên ngoài)".
- Thời gian thực (2026-12-08): hoạt động của kênh (`ChannelPostAccess.PublishAsync`) đến người ngoài ở **tổ chức của họ**, với chính
  tài khoản của họ (tìm theo `sub` của bản ghi đại diện): `channel.external.activity {hostId, teamId, channelId, postId}`; web làm mới
  kênh đang mở ngay, và vẫn hỏi lại mỗi phút phòng khi kết nối lỡ một sự kiện. Chỉ báo có hoạt động (nội dung vẫn đọc qua tổ chức chủ).
- Giao diện của người ngoài (2026-12-08): danh sách kênh trả `meId` (bản ghi đại diện của họ ở tổ chức chủ); mỗi tin có nút thích
  (👍, đếm), tin của chính họ có Sửa/Xoá — qua đúng các đường API của kênh, với tiêu đề `X-BlueChat-Host`.
- Thông báo (2026-12-08): mục hoạt động (@nhắc, trả lời…) vẫn của bản ghi đại diện ở tổ chức chủ; người ngoài đọc và đánh dấu đã đọc
  qua `X-BlueChat-Host` (chỉ `GET /api/v1/activity`, `POST …/activity/{id}/read|unread`, `POST …/activity/channels/{c}/read`).
  Khi có mục mới, tài khoản của họ ở tổ chức nhà nhận `activity.external {hostId, id, kind, teamId, channelId, banner}`; web hiện số
  mục chưa đọc ở từng kênh, mở kênh thì xoá. Thông báo đẩy của mục đó đến **thiết bị của chính họ** (đăng ký đẩy, giờ yên lặng, Không
  làm phiền, đang dùng ở tổ chức nhà), liên kết `/teams?external=1` mở danh sách kênh của tổ chức khác (`PushSender.RecipientAsync`).
  Chưa có: mục trong trang Hoạt động của tổ chức nhà.
- Tệp (2026-12-08): qua tổ chức chủ, người ngoài xem danh sách tệp của kênh, tải tệp lên cho kênh (tus: tạo, HEAD, PATCH; tải vào chat
  bị từ chối `upload_invalid`), đính kèm vào bài/trả lời, mở tệp (quy tắc đọc tệp như mọi người). Không xoá/đổi tên/phiên bản. Web
  tải lên và mở tệp kèm `X-BlueChat-Host` (tải bằng fetch rồi blob, vì liên kết không gửi được tiêu đề).
- Họp kênh (2026-12-08): người ngoài vào họp từ bài họp (`join-meeting`) và lấy vé phòng (`POST /api/v1/calls/{id}/ticket`) qua tổ chức
  chủ, như bản ghi đại diện; phần còn lại đi thẳng tới nút media như khách (gửi chất lượng kết nối qua `…/quality`). Không kết thúc,
  mời hay điều hành cuộc gọi. Web: nút "Tham gia cuộc họp" ở bài họp đang diễn ra (`ExternalMeeting.tsx`). Chưa thử với hai trình
  duyệt thật ở hai tổ chức.
- Chia sẻ với cả nhóm của tổ chức khác (2026-12-08; Microsoft Support "Share a channel with a team", đọc 2026-12-08: "with teams inside or
  outside your organization", "type in the email of the team owner"; chủ nhóm chấp nhận trong 14 ngày, chủ kênh duyệt trong 14 ngày):
  bảng `team.channel_external_shares` (kênh, tổ chức đối tác, `sub` và tên chủ nhóm được mời, nhóm của họ sau khi chấp nhận, trạng thái,
  hạn). Chủ kênh mời qua email (`POST …/external-shares`), xem/duyệt/gỡ (`GET`, `…/{id}/approve`, `DELETE …/{id}`). Lúc mời, chủ nhóm có
  bản ghi đại diện ở tổ chức chủ; ở nhà họ thấy lời mời (`GET /api/v1/external-channel-invites`, đọc chéo) và trả lời **qua tổ chức chủ**
  (`…/{id}/accept {teamId}` | `…/decline` với `X-BlueChat-Host`), chỉ với nhóm họ đang là chủ ở nhà (`team_owner_required`).
  Người của nhóm đó vào kênh như bản ghi đại diện, thành viên kênh gắn `external_share_id`: `ExternalTeamShares.SyncAsync` đồng bộ
  theo nhóm họ đang ở **mỗi lần** họ đi qua tổ chức chủ (bộ chặn đặt tổ chức chủ cho đơn vị công việc rồi mới đóng vai), khi họ liệt kê
  kênh của tổ chức khác (mỗi tổ chức chủ một phạm vi riêng, vì ghi chéo tổ chức bị cấm), và khi duyệt. Rời nhóm ở nhà: mất kênh ở lần kế
  tiếp; gỡ chia sẻ: xoá ngay các thành viên đó. Người đọc phía chủ (thông báo) đổi theo lần đồng bộ, không tức thì khi họ rời nhóm.
- Web: bảng thành viên của kênh chia sẻ có mục "Nhóm của tổ chức khác" cho chủ kênh (`ExternalTeamShares.tsx`); lời mời cho nhóm mình
  hiện trong "Tổ chức khác (n)" với ô chọn nhóm.
- Thử: `CrossTenantChannelsTests`, Vitest `ExternalChannelsPanel.test.tsx`.

## D93. Vai trò quản trị CHAT_ADMIN của BlueID (2026-12-07, BlueID 1.27, hợp đồng 13.3)

- BlueID 1.27 thêm vai trò quản trị `CHAT_ADMIN` (chỉ gán cho người, cho cả tenant, có trong `bid_admin_roles` của thẻ truy cập và
  thẻ định danh, không cho quyền nào ở BlueID). BlueChat coi nó như vai trò ứng dụng `Chat.Admin`: quản trị viên của tổ chức
  (`AdminRole.TenantAdmin`), cộng với vai trò gán ở trung tâm quản trị của BlueChat. Vai trò quản trị khác của BlueID không cho gì.
- Gói `BlueID.AspNetCore` vẫn ở 1.26.0: chỉ đọc thêm một giá trị của claim đã có. Thử: `BlueIDs_CHAT_ADMIN_admin_role_gives_…`.

## D94. Lời nhắc trên tin nhắn (2026-12-13, T-046)

- Nguồn: Microsoft Support "Set reminders for messages in Microsoft Teams"
  (https://support.microsoft.com/en-us/teams/notifications-settings/set-reminders-messages, đọc 2026-12-13): "More options" >
  "Remind me" với "Now", "Later today", "Tomorrow", "Next week", "Custom"; danh sách ở "Chat > Quick views > Reminders", "organized by
  status" Due / Upcoming / Completed; "a badge appears next to Reminders" khi đến hạn; "Edit reminder", "Remove reminder" ("doesn't
  delete the original message"), "Complete"; báo qua "the Activity feed, a banner, or both", tắt báo không xoá lời nhắc. Microsoft 365
  roadmap 565869 (sửa 2026-11-04): "Reminders are private to each user and include message context", tin chat và tin kênh.
- Bảng `chat.message_reminders` (một lời nhắc cho mỗi người, mỗi tin; `due_at`, `notified_at`, `completed_at`). Đặt lại giờ thì lời
  nhắc lại "chưa báo", "chưa xong". Giờ hợp lệ: từ 5 phút trước đến 366 ngày tới; tối đa 500 lời nhắc chưa xong mỗi người (mã
  `reminder_time_invalid`, `reminder_limit`).
- Chỉ đặt được trên tin văn bản người đó đang đọc được: tin chat trong khoảng lịch sử của mình (kể cả chat đã rời, như Đã lưu), tin kênh
  khi đang đọc được kênh. Danh sách và lúc báo đều kiểm lại: tin bị xoá hoặc ngoài tầm thì không hiện, không báo (đánh dấu đã báo).
- `MessageReminderWorker` mỗi 10 giây lấy lời nhắc đến hạn; mỗi lời nhắc được khoá `FOR UPDATE SKIP LOCKED` và xử lý trong phạm vi của
  chính người đó (`JobIdentity.ActAsAsync`), nên nhiều nút API chạy cùng lúc vẫn báo đúng một lần. Báo theo cài đặt
  `reminderNotifications`: "both" (mặc định), "feed" (mục `ActivityKind.Reminder` trong Hoạt động, không pop-up), "banner" (push
  `PushKind.Reminder` + sự kiện `reminder.due` cho pop-up trong ứng dụng).
- API: `GET /api/v1/me/reminders[?status=Due|Upcoming|Completed]`, `PUT /me/reminders/{messageId}` `{ dueAt }`,
  `PUT|DELETE /me/reminders/{messageId}/completed`, `DELETE /me/reminders/{messageId}`; sự kiện `reminders.changed` cho các phiên khác.
- Web: nút đồng hồ "Nhắc tôi" trên tin chat và "Nhắc tôi" trên bài/trả lời kênh; "Cuối ngày hôm nay" = 2 giờ sau (chỉ khi còn trong
  ngày), "Ngày mai" 9:00, "Tuần sau" thứ Hai 9:00 (giờ máy người dùng), "Chọn ngày giờ". Mục "Lời nhắc" cạnh "Đã lưu" trong danh sách
  chat, có số đến hạn; nhóm Đến hạn / Sắp tới / Đã xong; Xong, Đổi giờ, Gỡ, mở tin. Cài đặt > Thông báo > "Lời nhắc tin nhắn".
- Khác Teams: không có ẩn/hiện mục Lời nhắc theo cài đặt Quick views; Microsoft không nói giới hạn số lượng hay thời gian, BlueChat đặt
  500 / 366 ngày. Thử: `MessageReminderTests`, `Reminders.test.tsx`.

## D95. Xem nhanh trong danh sách chat (2026-12-13, T-047)

- Nguồn: Microsoft Support "Explore the new chat and channels experience in Microsoft Teams"
  (https://support.microsoft.com/en-us/topic/d1036ef9-8295-41e4-848a-cb92e3431912, đọc 2026-12-13): Quick views "help you find messages
  that need your attention, such as @mentions or Followed threads"; mỗi mục "Always" / "When unread" / "Hide"; "Drag sections in Quick
  views to rearrange". MC1234574 (đăng 2026-02-18, sửa 2026-05-28) và roadmap RM567301 (GA 2026-08): mặc định một mục chỉ hiện "when a
  user has at least one message associated with that view" (Mentions, Followed threads, Tag mentions); "Saved" luôn hiện hoặc ẩn; phần
  Quick views thu gọn được, tiêu đề đậm khi có mục chưa đọc.
- Mục của BlueChat: @Nhắc tới tôi, Nhắc theo nhãn, Bài đang theo dõi, Bản nháp (T-029), Đã lưu (T-027), Lời nhắc (T-046). Cài đặt người
  dùng: `quickViews` (mỗi mục `auto` = khi có tin, mặc định; `always`; `unread`; `hide`), `quickViewOrder`, `quickViewsCollapsed`; máy chủ
  từ chối mục hoặc chế độ lạ, thứ tự trùng (`settings_invalid`). Đã lưu chỉ có Luôn hiện/Ẩn; Bản nháp không có "Khi có tin chưa đọc".
- Nguồn dữ liệu: nhắc tên lấy từ dòng hoạt động (chưa đọc = mục chưa đọc); "Bài đang theo dõi" là API mới `GET /api/v1/me/followed-posts`
  (bài có `post_follows.following`, trong kênh đang đọc được, mới hoạt động trước; số trả lời chưa đọc = mục Trả lời/Trả lời trong bài
  chưa đọc của dòng hoạt động); lời nhắc đến hạn tính là chưa đọc.
- Khác Teams: đổi thứ tự bằng nút lên/xuống (bàn phím dùng được) thay cho kéo thả; chưa có mục "Meeting chats" lọc riêng (đã có bộ lọc
  Họp ở danh sách). Thử: `QuickViewTests`, `QuickViews.test.tsx`.

## D96. Chat riêng trong khung chat cuộc họp (2026-12-13, T-048)

- Nguồn: MC1523090 "Initiate side conversations within the meeting chat window" (tạo 2026-10-24, sửa 2026-12-02; bản xem trước từ đầu
  12/2026, GA từ đầu 01/2027; đọc 2026-12-13 qua app.cloudscout.one): "start one-to-one or small-group side conversations within the meeting
  chat window, preserving chat history"; "conversations remain part of the user's regular Teams chat history"; "does not introduce a new chat
  surface, admin policy, or meeting option"; "Users can turn off the side-chat tab experience".
- BlueChat: nút "Chat riêng" trong khung chat của cuộc gọi; chọn người đang trong cuộc gọi: một người mở chat một-một sẵn có (hoặc tạo mới),
  nhiều người tạo chat nhóm mới mang tên những người đó. Mỗi chat là một thẻ cạnh "Chat cuộc họp", đọc/gửi như chat thường và vẫn nằm trong
  Trò chuyện sau cuộc họp. Không có chính sách quản trị; người dùng tắt bằng cài đặt `meetingSideChats` (Cài đặt > Thông báo).
- Khác/chưa rõ: Microsoft không nói cách bắt đầu, giới hạn số người, ai thấy; BlueChat chỉ cho chọn người đang trong cuộc gọi (đã vào),
  thẻ mất khi đóng khung chat (chat vẫn còn). Thử: `CallChat.test.tsx`.

## D97. Gõ ":tên" để chèn emoji (2026-12-13, T-049)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục August-September 2026, đọc 2026-12-13): "Express yourself with emoji shortcuts" — gõ một từ sau dấu hai chấm trong ô soạn tin để tìm
  và chèn emoji.
- Ô soạn (TipTap): phần mở rộng `emojiShortcuts` dùng `@tiptap/suggestion` với ký tự ":"; từ 2 chữ trở lên, liệt kê tối đa 8 emoji có một từ
  trong tên tiếng Anh hoặc tên/từ khoá tiếng Việt (CLDR, không dấu cũng được) bắt đầu bằng chữ đã gõ, tên bắt đầu bằng chữ đó đứng trước.
  Mũi tên chọn, Enter/Tab chèn emoji thay cho ":tên", Esc đóng. Chỉ bật sau khoảng trắng hoặc đầu dòng nên "10:30" không bị đụng.
  Danh sách dùng chung cách hiển thị với gợi ý @tên. Thử: `EmojiShortcuts.test.tsx`.

## D98. Nhóm "Chat cuộc họp" và ô tìm phím tắt (2026-12-13, T-311)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  đọc 2026-12-13): tháng 6/2026 "Better chat organization" — chat đã tắt tiếng và chat cuộc họp gom vào nhóm riêng; tháng 7/2026 "Search for
  keyboard shortcuts" — hộp phím tắt có ô tìm.
- Danh sách chat (bộ lọc "Tất cả", không tìm): chat cuộc họp chưa tắt tiếng vào nhóm "Chat cuộc họp" dưới "Trò chuyện"; chat cuộc họp đã tắt
  tiếng vẫn ở "Đã tắt tiếng" (T-011). Hộp phím tắt (Ctrl+.) có ô tìm theo tên việc hoặc phím. Thử: `ChatWorkspace.test.tsx`,
  `ShortcutsDialog.test.tsx`.

## D99. Bộ lọc khi tìm trong chat: người gửi, ngày, loại tệp (2026-12-13, T-312)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục June 2026 "Find files faster", đọc 2026-12-13): tìm trong chat và kênh "with filters for file type, sender and date", mở bằng Ctrl+F.
- API `GET /api/v1/chats/{id}/search` thêm `senderId`, `from` (gồm), `to` (không gồm), `fileType` (`image`, `video`, `audio` theo kiểu nội
  dung đã nhận dạng; `pdf` theo kiểu hoặc đuôi; `document` .doc(x)/.odt/.rtf/.txt/.md, `spreadsheet` .xls(x)/.ods/.csv, `presentation`
  .ppt(x)/.odp theo đuôi tên). Có bộ lọc thì từ khoá được để trống; loại lạ hoặc `from` ≥ `to` là 400 `search_invalid`.
- Web: hàng bộ lọc dưới ô tìm (Người gửi, Loại tệp, Từ ngày, Đến ngày — ngày theo giờ máy người dùng, cả hai ngày đều tính), nút "Xoá bộ
  lọc". Chưa làm cho tìm trong kênh. Thử: `ChatPagingAndSearchTests.Search_keeps_messages_of_one_sender…`, `ChatWorkspace.test.tsx`.

## D100. Quay lại chat như lúc rời đi (2026-12-13, T-313)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục June 2026 "Return to where you left off", đọc 2026-12-13): bố cục chat và các khung đang mở được giữ khi chuyển giữa các cuộc trò chuyện.
- Web: mỗi chat nhớ thẻ đang mở (Chat, Tệp, Ảnh, thẻ ứng dụng) và khung Mọi người có đang mở không, trong phiên làm việc; chọn lại chat thì
  mở đúng như vậy (trước đây luôn về thẻ Chat, đóng khung Mọi người). Ô tìm trong chat và tin đang trả lời vẫn đóng khi đổi chat. Thử:
  `ChatPage.test.tsx` (T-313).

## D101. Gửi tệp chạy nền (2026-12-13, T-314)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục August-September 2026 "Keep conversations moving while files upload", đọc 2026-12-13): tệp tải lên ở nền trong chat, kênh và cuộc họp;
  tệp hiện trong cuộc trò chuyện "as soon as they're ready".
- Web, chat: gửi tin có tệp thì ô soạn trống và dùng được ngay; tin chờ ở dải "Đang gửi … %" trên ô soạn (theo từng chat), được gửi khi tệp
  đã lên hết. Mã tin phía máy khách cố định từ lúc bấm gửi, tệp đã lên không tải lại, nên "Thử lại" sau lỗi không gửi trùng; "Bỏ" huỷ tin
  chờ. Tin chờ sống trong phiên trang (tải lại trang thì mất, như bản nháp chưa gửi). Kênh và khung chat cuộc họp chưa đổi. Thử:
  `ChatPage.test.tsx` (T-314).
- Ghi chú mã: D98–D101 lúc đầu mang T-050…T-053, trùng các mục nhóm 8.2; đã đổi thành T-311…T-314 (thông điệp commit a5405e4, 5435ff6,
  5f582cf, 3dfc254 vẫn ghi mã cũ).
- Kênh (2026-12-13, T-315): tệp đính kèm bài đăng và trả lời dạng luồng bắt đầu tải ngay khi chọn; nút Đăng không còn khoá khi đang tải —
  bấm Đăng thì bài chờ tệp đang tải xong rồi mang đủ tệp; tệp lỗi được báo và bỏ ra. Thử: `ChannelPosts.test.tsx` (T-315).

## D102. Số dòng cho khối mã trong tin nhắn (2026-12-13, T-316)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục May 2026 "Clearer code sharing in Teams chat", đọc 2026-12-13): mã chia sẻ trong chat tự định dạng kèm số dòng.
- Web: khối mã từ hai dòng trở lên (chat, kênh, mọi nơi dùng `SafeHtml`) có cột số dòng bên trái. Cột được dựng khi hiển thị, không lấy từ
  HTML người gửi; `aria-hidden` và `user-select: none` nên trình đọc màn hình và việc chép mã không lấy số. Khối một dòng và mã trong dòng
  giữ nguyên. Thử: `SafeHtmlCode.test.tsx`.

## D103. Trình xem ảnh trong chat (2026-12-13, T-317)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục March 2026 "Enhanced image viewing", đọc 2026-12-13): Lightbox cho cuộn qua các ảnh trong chat; "Show message" về tin chứa ảnh.
- Web: bấm ảnh trong tin chat mở trình xem toàn cửa sổ (tên, người gửi, "n / tổng"), Ảnh trước/Ảnh sau và phím mũi tên đi qua mọi ảnh của
  các tin đã tải theo thứ tự chat, "Hiện tin nhắn" đóng trình xem và cuộn tới tin, tải xuống, Esc để đóng. Ảnh tải bằng phiên người dùng như
  ảnh trong tin. Kênh và danh sách tệp vẫn hiện ảnh như cũ. Thử: `Lightbox.test.tsx`.

## D104. Ghim cửa sổ app desktop lên trên cùng (2026-12-13, T-318)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục January 2026 "Keep your Teams window in view", đọc 2026-12-13): Settings and more > Pin window on top.
- App Windows (`src/BlueChat.Desktop.Windows`): mục đánh dấu "Ghim cửa sổ lên trên cùng" trong menu khay; bật thì cửa sổ ở trên các cửa sổ
  khác (`TopMost`), lưu ở `desktop.json` (`KeepOnTop`, mặc định tắt) và giữ qua các lần mở. Chỉ build được kiểm; chưa chạy thử app (chạy
  thử ghi HKCU và %APPDATA%, xem CLAUDE.md). Mục trong menu của trang web chưa có (cần thông điệp cầu nối mới).
- Chạy thử trong app 2026-12-13 (bản Debug, trỏ tới Vite 5391): khởi động với `KeepOnTop` tắt → cửa sổ không có WS_EX_TOPMOST; đặt
  `"KeepOnTop": true` trong desktop.json rồi mở lại → cửa sổ có WS_EX_TOPMOST (đọc bằng GetWindowLong). Bật/tắt từ menu khay chưa bấm thử
  (cần thao tác chuột thật trên khay). Đã trả desktop.json về như cũ và xoá `HKCU\Software\Classes\bluechat`, `%LOCALAPPDATA%\BlueChat` do lần chạy tạo.

## D105. Đánh dấu mọi chat đã đọc (2026-12-13, T-319)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục March 2026 "Keyboard shortcut to mark chat and channel messages as read", đọc 2026-12-13): Shift+Enter đánh dấu tất cả đã đọc.
- API `POST /api/v1/chats/read-all` → `{ changed }`: mọi chat người gọi còn là thành viên mà có tin chưa đọc hoặc bị "đánh dấu chưa đọc",
  tối đa 200 chat mỗi lần; từng chat đi qua `MarkConversationRead` nên xác nhận đã xem, các phiên khác và chat liên tổ chức như khi mở chat.
- Web: nút ✓ cạnh tiêu đề danh sách chat và Shift+Enter khi tiêu điểm ở danh sách (không phải lúc đang gõ trong ô); có trong hộp phím tắt.
  Thử: `ReadAllTests`, `ChatWorkspace.test.tsx` (T-319).
- Kênh (2026-12-13): `POST /api/v1/activity/channels/read-all` đọc hết @nhắc và trả lời luồng theo dõi chưa đọc ở mọi kênh (như mở từng kênh),
  huy hiệu Teams về 0; màn Teams có nút "Đánh dấu tất cả đã đọc" và Shift+Enter trong danh sách. Thử: `ActivityTests`, `TeamsWorkspace.test.tsx`.
- Kênh (2026-12-13): bài đăng và trả lời đang hiện cũng mở trình xem ảnh; trước/sau đi qua ảnh của bài và trả lời theo thứ tự thời gian,
  "Hiện tin nhắn" cuộn tới tin chứa ảnh. Thử: `ChannelPosts.test.tsx` (T-317).

## D106. Xem tệp dạng lưới (2026-12-13, T-320)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục February 2026 "View file search results in grid view", đọc 2026-12-13): Files > View all files, chuyển sang Grid view.
- Web, màn Tệp: nút chọn Dạng danh sách / Dạng lưới cạnh ô sắp xếp; lưới là các thẻ (biểu tượng, tên, nơi gửi, cỡ, ngày), cùng bộ lọc và
  sắp xếp; lựa chọn nhớ trên thiết bị (`localStorage` `bc.files.layout`). Chưa có ảnh thu nhỏ trong thẻ. Thử: `FilesWorkspace.test.tsx`.

## D107. Thanh chia giữa nội dung chia sẻ và video (2026-12-13, T-321)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục April 2026 "Control the size of shared content in a meeting", đọc 2026-12-13): kéo thanh chia giữa nội dung chia sẻ và lưới video.
- Web, màn cuộc gọi: thanh chia (`role="separator"`) ngay dưới màn hình đang chia sẻ; kéo chuột hoặc phím ↑/↓ (bước 5%), Home/End đổi chiều
  cao màn hình chia sẻ trong 25–85% cửa sổ; nhấp đúp về cỡ mặc định của bố cục. Chỉ ở máy người xem, không gửi đi. Đã kéo thử trong Chromium
  trên `preview.html?call&share` (2026-12-13): màn hình chia sẻ 516 → 361 px, lưới video lớn theo; lần đầu thanh rơi sang cột khung bên (rộng 0)
  và có màu trong suốt, đã sửa (`grid-column: 1`, màu riêng của màn cuộc gọi). Thử: `CallView.test.tsx`.

## D108. Dấu @ cho chat có tin chưa đọc nhắc tên mình (2026-12-13, T-322)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục May 2026 "Special badging for relevant chat updates", đọc 2026-12-13): chỉ báo riêng cho chat cần chú ý vì có @nhắc, gắn thẻ, luồng theo dõi.
- API: `ConversationDto.mentionedUnread` — có tin chưa đọc (trong khoảng lịch sử người đọc thấy, không phải của chính mình) mà `Mentions`
  jsonb có người đọc (`EF.Functions.JsonContains`, như bộ lọc "nhắc tôi" của tìm kiếm). Web: dấu "@" màu nhấn cạnh chat trong danh sách,
  tắt khi đọc; @mọi người trong chat nhóm cũng tính (@nhóm/@kênh/@thẻ chỉ có ở bài kênh). Chưa gồm luồng kênh theo dõi (đã có trong Xem nhanh, T-047). Thử: `ReadAllTests`, `ChatWorkspace.test.tsx`.
- Bảng đối chiếu: T-318 (ghim cửa sổ) ghi "Đã làm" thay vì "Xong" vì app WinForms chưa có test tự động (CodeScanTests đòi test cho "Xong").

## D109. Trình quản lý tải xuống (2026-12-13, T-323)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục June 2026 "Improved downloads", đọc 2026-12-13): trình quản lý tải xuống ở thanh tiêu đề hoặc mở bằng phím tắt để theo dõi khi làm việc.
- Web: nút Tải xuống ở cuối thanh trên cùng (hoặc Ctrl+Alt+D, phím của BlueChat; Esc đóng): các tệp đã tải trong phiên, mới nhất trước,
  trạng thái Đang tải / Đã tải xong / Lỗi và giờ; Thử lại, Tải lại, bỏ khỏi danh sách, Xoá danh sách (giữ cái đang tải); tối đa 30 mục,
  mất khi tải lại trang. Mọi chỗ tải tệp (đính kèm chat/kênh, trình xem ảnh, màn Tệp, phiên bản tệp) đi qua `store/downloads.ts`; các bản
  xuất CSV/zip của quản trị không vào danh sách. Chưa xem bằng mắt trong trình duyệt (trang xem thử ẩn thanh trên cùng). Thử: `DownloadsButton.test.tsx`.
- Xem bằng mắt 2026-12-13 ở `preview.html` (trang xem thử giờ hiện nút với ba tệp mẫu: xong, lỗi, đang tải), 1280×860 và 375×812, mở bằng Ctrl+Alt+D:
  bảng nằm dưới nút, đủ chỗ ở cả hai cỡ.

## D110. Báo cáo tin nhắn đáng ngờ (2026-12-13, T-324)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục January 2026 "Keep Teams safe from suspicious messages", đọc 2026-12-13): người dùng đánh dấu tin nhắn đáng ngờ.
- Bảng `chat.message_reports` (người báo, tin, người gửi, lý do Spam/Phishing/Harmful/Other, ghi chú ≤ 500, bản sao nội dung ≤ 4000 ký tự lúc
  báo, trạng thái Open/Dismissed/Actioned, người và lúc xét, ghi chú xét). Một người báo một tin một lần; báo lại thì cập nhật lý do và mở lại.
- API: `POST /api/v1/chats/{id}/messages/{messageId}/report` (tin người đó đọc được — chat trong khoảng lịch sử, bài kênh với người đọc kênh;
  không báo tin của chính mình: 400 `report_own_message`). `GET /api/v1/admin/message-reports?status=` (quyền compliance.view: quản trị viên và
  cán bộ tuân thủ), `POST …/{id}/review` (compliance.edit: chỉ cán bộ tuân thủ, như tách quyền ở BUG-079), có ghi audit `message_report.review`.
- Web: nút cờ trên tin của người khác (lý do, ghi chú, "người gửi không được báo"); trang Quản trị có mục "Tin nhắn bị báo cáo". Teams còn cho
  xác nhận tin bị Teams tự đánh dấu là an toàn: BlueChat không tự đánh dấu tin, nên phần đó không có. Bài đăng và trả lời trong kênh cũng có nút (2026-12-13). Xem bằng mắt ở `preview.html` (1280 và 375 px): khung mở về phía còn chỗ, neo theo thanh thao tác của tin (lần đầu neo theo nút cờ nên bị cắt).
  Thử: `MessageReportTests`, `ReportMessage.test.tsx`, `MessageReportsAdmin.test.tsx`.

## D111. Chỉ báo cuộc họp đang diễn ra trong danh sách kênh (2026-12-13, T-326)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục March 2026 "Live meeting indicator for threaded channels", đọc 2026-12-13): thấy và vào cuộc họp kênh đang diễn ra từ chỉ báo.
- API: `ChannelDto.meetingLive` trong `GET /api/v1/teams` — có cuộc gọi chưa kết thúc trong một bài đăng của kênh (cùng cách bài đăng tính
  `meetingLive`, T-146). Web: biểu tượng máy quay cạnh tên kênh trong màn Teams; danh sách làm mới khi có `channel.activity` (bắt đầu/kết thúc
  họp đều phát). Vào họp vẫn từ bài đăng (nút Tham gia). Cũng có trong danh sách kết hợp chat+kênh (T-015). Xem bằng mắt ở `preview.html` (kênh "Ý tưởng"), 2026-12-13. Thử: `ChannelMeetingTests`, `TeamsWorkspace.test.tsx`, `TeamsAndChannels.test.tsx`.
- Ghi chú: lệnh "/" đổi trạng thái và hẹn gửi (mục May 2026 "Create workflows with slash commands") đã có từ trước (/available … /offline,
  /schedulemessage), không cần làm thêm.

## D112. Phím tắt một ký tự trên tin nhắn (2026-12-13, T-327)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục August-September 2026 "Use single-character shortcuts in Teams chat", đọc 2026-12-13): phím một ký tự cho sửa, xoá, trả lời.
- Mỗi tin chat nhận focus bàn phím (Tab); trên tin đang chọn: R trả lời, E sửa (tin của mình), Delete xoá (tin của mình), S lưu, F chuyển tiếp,
  ↑/↓ sang tin trước/sau. Chỉ bắt phím khi chính tin có focus (không bắt khi gõ trong nút, ô sửa) và không có Ctrl/Alt/⌘. Có trong hộp phím tắt.
- Bài đăng và trả lời trong kênh: E, Delete, S, ↑/↓ (trả lời là ô của luồng nên không có R); xem bằng mắt ở `preview.html`, 2026-12-13.
- Khác Teams: bộ phím cố định, chưa cho người dùng tự đặt ("predefine"). Thử: `MessageShortcuts.test.tsx`, `ChannelPosts.test.tsx`.

## D113. Báo cáo cuộc gọi đáng ngờ (2026-12-13, T-328)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục May 2026 và June 2026 "Report suspicious calls", đọc 2026-12-13): chọn Report call trong tuỳ chọn cuộc gọi để báo hoạt động không mong muốn.
- Dùng chung hàng đợi D110: `chat.message_reports` thêm `call_id` (khi đó `message_id` rỗng; một người báo một cuộc gọi một lần, chỉ mục duy nhất
  riêng). `POST /api/v1/calls/{id}/report` {reason, note}: người được mời hoặc đã vào cuộc gọi (không thì 404 `call_not_found`); người bắt đầu cuộc gọi
  là người bị báo, tự báo cuộc gọi của mình: 400 `report_own_call`.
- Web: nút cờ trên thanh cuộc gọi khi người khác bắt đầu cuộc gọi; khung báo cáo là bảng trên thanh (xem bằng mắt `preview.html?call` 1366×768
  và 375×812). Trang Quản trị: dòng cuộc gọi ghi "Một cuộc gọi". Chưa có: chặn người gọi (BlueChat chỉ chặn ở chat bên ngoài, T-239), cảnh báo
  giả mạo thương hiệu. Thử: `MessageReportTests`, `CallView.test.tsx`.

## D114. Nhãn tin cậy cạnh khách và người tổ chức khác (2026-12-13, T-329)

- Nguồn: Microsoft Support "What's new in Microsoft Teams" (https://support.microsoft.com/en-us/office/d7092a6d-c896-424c-b362-a472d5f105de,
  mục February 2026 "Keep collaborations secure with Trust Indicators", đọc 2026-12-13): nhãn cạnh người bên ngoài cho biết quan hệ với tổ chức.
- BlueChat có hai quan hệ: khách trong tổ chức (`users.is_guest`) và người tổ chức khác qua truy cập bên ngoài (`users.external_tenant_id`,
  T-239). `ConversationMemberDto.external` mới; web: nhãn "Khách"/"Bên ngoài" (có tooltip) cạnh tên người gửi tin và trong bảng thành viên chat
  nhóm. Nhãn chữ của BlueChat, không dùng biểu tượng của Teams. Xem bằng mắt ở `preview.html`, 2026-12-13.
- Kênh: nhãn "Khách" cạnh tên khách của nhóm trong bài đăng và trả lời (vai trò Guest của nhóm). Cuộc gọi: `CallParticipantDto.trust` (1 khách,
  2 tổ chức khác) và nhãn trong bảng Người tham gia, cạnh "chưa xác minh" của khách vào bằng liên kết. Kênh dùng chung: bài của người tổ chức khác có tên lấy từ
  người của kênh và nhãn "Bên ngoài" (`PrivateChannelMemberDto.external`, D92). Thử: `ExternalChatsTests`, `TrustBadge.test.tsx`, `ChannelPosts.test.tsx`, `CallView.test.tsx`, `TeamsPage.trust.test.tsx`.

## D115. Ô ứng dụng tuỳ chỉnh của tổ chức từ BlueAdmin (2026-12-13, P-CHAT-15)

- Yêu cầu: BlueAdmin `docs/yeu-cau/P-chat.md` P-CHAT-15, hợp đồng quản trị 2.5 (BlueAdmin main 5e03429), BlueID 1.38 mục 3.5.
- Máy chủ: `OrganisationTiles` đổi thẻ của người đang đăng nhập (Token Exchange, ứng dụng first-party của BlueChat) lấy thẻ cho
  `BC_BLUEADMIN_RESOURCE` với `launcher.read`, gọi `GET {BC_BLUEADMIN_URL}/api/launcher/tiles` (5 s), đọc `items` (trần hoặc trong `data`), giữ ô
  https có tên, tối đa 24, biểu tượng không phải https thì bỏ biểu tượng. Đệm 1 giờ theo tổ chức; bị từ chối/lỗi thì đệm "không" 5 phút theo
  người. Khách (BlueID không cấp `launcher.read`) không bao giờ đọc bộ đệm của tổ chức — phép thử đã bắt lỗi này ở lần chạy đầu.
  Không cấu hình, BlueAdmin không trả lời, thẻ bị từ chối → danh sách rỗng, không báo lỗi. API: `GET /api/v1/me/organisation-tiles`.
- Web: trang Ứng dụng có mục "Ứng dụng của tổ chức" (liên kết mở thẻ mới, `noopener noreferrer`, ảnh `no-referrer`); rỗng/lỗi thì không hiện.
- Kiểm: `OrganisationTilesTests` (BlueID giả cấp `launcher.read` và đứng thay BlueAdmin ở `/fake-blueadmin`; chạy đỏ với dịch vụ tắt rồi xanh),
  `OrganisationTiles.test.tsx`. Gói vẫn là BlueID.AspNetCore 1.26: phép đổi thẻ nhận phạm vi bất kỳ nên chưa cần 1.38; khi 1.38.0 phát hành
  thì nâng gói và chạy thật với BlueAdmin + BlueID dev (đặt `BC_BLUEADMIN_URL`, `BC_BLUEADMIN_RESOURCE=https://api.admin.blue.test`).
- Chạy thật 2026-12-13 06:53Z (BlueID dev 1.38, BlueAdmin dev, gói BlueID.AspNetCore 1.26 vì 1.38.0 chưa phát hành):
  `tests/phase0/accept/org-tiles.mjs` 5/5 — admin@acme.test qua BFF, BlueAdmin trả 2 ô thử do phiên BlueAdmin thêm rồi gỡ. Lần chạy phát
  hiện BlueAdmin dev dùng gốc Caddy riêng, không phải gốc BlueID: thêm `BC_BLUEADMIN_CA_FILE` (gốc lấy bằng
  `docker cp blueadmin-caddy-1:/data/caddy/pki/authorities/local/root.crt`, để ngoài repo).

## D116. Cảnh báo mạo danh ở lời mời chat từ tổ chức khác (2026-12-13, T-330)

- Nguồn: Microsoft Support "Prevent spam or phishing attempts from external chats in Microsoft Teams"
  (https://support.microsoft.com/en-us/teams/chat/prevent-spam-or-phishing-attempts-from-external-chats-in-microsoft-teams, đọc 2026-12-13):
  khi người ngoài nhắn lần đầu mà Teams nghi giả danh, màn Chấp nhận/Chặn có cảnh báo rủi ro cao; nên kiểm tên, địa chỉ e-mail, đọc
  tin trước khi chấp nhận. Teams dùng bộ phát hiện riêng; BlueChat dùng quy tắc tự kiểm chứng được.
- Máy chủ: khi lời mời được tạo (`StartExternalChat`, bản sao của người nhận), `ExternalPeople.ImpersonationSuspectedAsync` đánh dấu
  `conversation_members.impersonation_suspected` nếu tên người gửi trùng tên một người trong tổ chức nhận (không phân biệt hoa
  thường) hoặc chứa tên tổ chức nhận như một từ (bỏ dấu, ≥3 ký tự; khi BlueChat chưa biết tên tổ chức thì là mã tổ chức). Xét một lần
  lúc tạo, không xét lại. `ConversationDto.impersonationSuspected`.
- Web: `ExternalRequestBar` — cảnh báo đỏ (`role=alert`); bấm Chấp nhận phải xác nhận lần hai ("Vẫn chấp nhận", kèm lời nhắc không gửi
  mật khẩu/mã/thanh toán); Chặn vẫn một bước và trở thành nút chính.
- Cuộc gọi (Microsoft Support "Protect against impersonation attempts in Microsoft Teams calling", đọc 2026-12-13): cuộc gọi đến từ
  người có lời mời chat bị đánh dấu và chưa trả lời mang `scamSuspected` trong `call.ringing` gửi về nhà; màn cuộc gọi đến ghi "Nghi lừa
  đảo" kèm lời nhắc. Cuộc họp: `CallParticipantDto.scamSuspected` cho người tổ chức khác mà một lời mời chat của họ tới người
  của tổ chức chủ trì đang bị đánh dấu và chưa trả lời; bảng Người tham gia ghi "Nghi lừa đảo" cạnh tên, mọi người trong cuộc họp đều thấy.
  Báo cáo: lời mời bị đánh dấu có "Chặn và báo cáo" thay cho Chặn — tin gần nhất của người đó vào danh sách báo cáo của tổ chức
  (T-324, lý do lừa đảo) rồi chặn; khi họ chưa viết gì thì chỉ còn Chặn.
- Thử: `ExternalChatsTests.A_request_from_someone_named_like_the_organisation…`, `ExternalRequestBar.test.tsx`, `IncomingCall.test.tsx`, `CallView.test.tsx`.

## D117. Giới hạn của phòng nhóm: cuộc họp tối đa 1.000 người, không có ở town hall (2026-12-13, T-331)

- Nguồn: Learn "Limits and specifications for Microsoft Teams", mục Meetings and calls (https://learn.microsoft.com/en-us/microsoftteams/limits-specifications-teams,
  cập nhật 2026-12-09, đọc 2026-12-13): "Breakout rooms can only be created in meetings or events with up to 1,000 attendees", "creating
  breakout rooms in a meeting or event automatically limits the number of attendees to 1,000", không có ở sự kiện cho khán giả lớn.
  Số phòng: "What's new in Microsoft Teams" tháng 8–9/2026 "up to 1,000 participants across 100 rooms" (mới hơn trang "Manage breakout
  rooms", vẫn ghi 50): `Breakouts.MaxRooms` 50 → 100.
- Máy chủ: `Breakouts.MaxMeetingSize = 1000`. Tạo phòng nhóm bị từ chối ở town hall (400 `breakout_in_town_hall`) và khi cuộc gọi của
  cuộc họp đang có hơn 1.000 người (400 `breakout_meeting_too_large`). Cuộc họp đã có phòng nhóm: người mới lấy vé khi trong phòng đã có
  1.000 người bị từ chối (409 `meeting_full`); người đã ở trong vẫn lấy lại vé được.
- Web: nút Phòng nhóm không hiện ở town hall.
- Thử: `BreakoutRoomTests.Breakout_rooms_need_a_meeting_of_up_to_a_thousand_people…` (999 người ghi thẳng vào cơ sở dữ liệu), `CallView.test.tsx`.

## D118. Đối chiếu giới hạn số với Learn "Limits and specifications" (2026-12-13, T-332)

- Nguồn: https://learn.microsoft.com/en-us/microsoftteams/limits-specifications-teams (cập nhật 2026-12-09, đọc 2026-12-13).
- Đã khớp từ trước: 250 người trong chat nhóm (200 người thêm một lần), 25.000 thành viên nhóm, 100 chủ nhóm, 1.000 kênh mỗi nhóm (tính
  cả kênh đã xoá), 5.000 người trong kênh riêng/dùng chung, nhóm toàn tổ chức 10.000 người và 5 nhóm mỗi tổ chức, 10 tệp đính kèm mỗi tin,
  ký tự và từ cấm trong tên kênh, 50 phòng nhóm, 1.000 người khi có phòng nhóm (D117).
- Thêm:
  - Một kênh dùng chung chia sẻ với tối đa 50 nhóm, không kể nhóm của nó, gồm cả nhóm trong tổ chức và nhóm tổ chức khác (đã chia sẻ hoặc
    lời mời còn hạn): `ChannelSharing.MaxTeams`, 409 `channel_shares_full`. Chia sẻ lại với nhóm đã có vẫn được.
  - Cuộc gọi từ chat (không phải cuộc họp) tối đa 20 người: người mới lấy vé khi đã có 20 người bị từ chối 409 `call_full` (gợi ý mở cuộc
    họp); người đã ở trong lấy lại vé được. Cuộc họp và cuộc họp kênh không bị giới hạn này.
  - Mỗi người ở tối đa 1.000 nhóm (`TeamLimits.MaxTeamsPerPerson`): tạo nhóm, thêm thành viên, thêm khách, tham gia nhóm công khai, mã
    tham gia, duyệt yêu cầu bị từ chối 409 `teams_per_person_full`; sao chép nhóm và nhóm toàn tổ chức bỏ qua người đã đủ.
- Kích thước tin: Teams "khoảng 100 KB mỗi tin"; BlueChat giới hạn HTML 100.000 ký tự (`MessageContent.MaxHtmlLength`), chữ thuần 20.000 ký tự — coi là khớp (đếm theo ký tự, không theo byte).
- Thử: `SharedChannelsTests.A_channel_is_shared_with_at_most_fifty_teams…`, `CallsTests.A_call_from_a_group_chat_holds_twenty_people`,
  `TeamsTests.A_person_is_in_at_most_a_thousand_teams`.

## D119. Chỉ báo mức micro trong cuộc gọi (2026-12-13, T-333)

- Nguồn: Microsoft Support "What's new in Microsoft Teams Public Preview & Targeted Release", 15/04/2025 (đọc 2026-12-13): "The new mic
  volume indicator in Teams meetings helps you see your audio levels in real time".
- Web: `CallConnection.onMicLevel` báo mức micro của chính mình 10 lần mỗi giây từ bộ phân tích âm thanh sẵn có (cũng dùng cho "đang nói khi
  tắt mic"), ngoài state của React để màn cuộc gọi không vẽ lại; `MicLevel` là thanh nhỏ dưới nút mic, chỉ hiện khi mic bật. Mức = căn bậc hai
  của RMS×5, chặn ở 1.
- Thử: `MicLevel.test.tsx`; xem bằng mắt ở `preview.html?call` (kết nối giả báo mức 0,6).

## D120. Người điều khiển town hall (2026-12-13, T-334)

- Nguồn: Microsoft Support "What's new in Microsoft Teams", tháng 8–9/2026 ("Designate who can start and end an event and manage what
  attendees see"); "Control town hall production tools in Microsoft Teams" (đọc 2026-12-13): ô "Who has control of production tools" với
  "Organizer and co-organizers", "Organizer, co-organizers, and presenters", "Specific people" (người đã được thêm vào town hall); đổi trong
  sự kiện "take effect immediately". Bài không nêu mặc định: BlueChat giữ "người tổ chức và đồng tổ chức".
- Máy chủ: `MeetingOptionsDto.ProductionControl` (Organizers/Presenters/Specific) và `ProducerIds` (tối đa 10; người trình bày hoặc người
  được mời, nếu không 400 `meeting_producer_not_invited`); cuộc họp thường luôn là Organizers. `Organizers.Produces` cho phép bắt đầu town hall
  và kết thúc cho mọi người; đổi vai trò, sửa tuỳ chọn vẫn chỉ người tổ chức/đồng tổ chức. Đọc từ tuỳ chọn mỗi lần nên đổi có hiệu lực ngay.
- Web: hộp Tuỳ chọn cuộc họp của town hall có ô chọn ba mức và danh sách người cụ thể; trong cuộc gọi, người điều khiển thấy "Bắt đầu town
  hall" ở phòng chờ và nút kết thúc cho mọi người.
- "Manage what attendees see" (Microsoft Support "Manage what attendees see in Microsoft Teams", đọc 2026-12-13: "Bring participant on
  screen", tắt khỏi màn hình thì "mics won't be muted automatically"; "Teams displays up to seven presenters at a time"): vé gọi của người
  điều khiển có quyền mới `CallPermissions.Produce` (128). Nút media nhận `{"type":"onscreen","participants":[…]}` (tối đa 7, null = mọi
  người trên sân khấu) từ người có Moderate hoặc Produce, báo `onscreen` cho mọi người, lọc danh sách sân khấu của khán giả chỉ xem (nên ô hình
  của họ đổi theo); tiếng không đổi. Nút biên nhận qua relay (`onscreen` với `shown`). Web: nút mắt trên ô của người trình bày, thanh báo
  "Khán giả chỉ thấy…" với "Hiện mọi người trình bày".
- Khác Teams: Teams bật sẵn chế độ này cho town hall; BlueChat để mọi người trên sân khấu hiện cho tới khi người điều khiển chọn (không ai bị
  ẩn bất ngờ). Chưa có: tuỳ biến màn sự kiện, phát video OneDrive.
- Ba mức "Manage what attendees see" (`MeetingOptionsDto.AttendeeView`: On mặc định, Preview, Off; chỉ town hall). Off: vé không còn
  `Produce`, web ẩn các nút. Preview ("queue up presenters … before attendees see the changes live"; người điều khiển "cannot see each
  other's preview queue"): hàng chờ nằm ở trình duyệt của từng người điều khiển, nút mắt chỉ sửa hàng chờ, "Đưa lên trực tiếp" gửi một lệnh
  `onscreen`, "Bỏ" huỷ hàng chờ.
- Nội dung chia sẻ ("Shared screens first appear in Manage screen as a preview"): khi đã chọn, khán giả chỉ thấy màn hình chia sẻ có
  `screen:<id>` trong danh sách; người điều khiển bật/tắt bằng nút mắt trên khung chia sẻ. Kèm sửa lỗi cũ: người vào muộn trước đây không được
  báo `screens` cho tới khi có người bắt đầu/dừng chia sẻ; nay nút media gửi ngay khi vào.
- Thử: `TownHallTests.Someone_given_production_control_starts_and_ends_the_town_hall_but_changes_no_roles`, `ModerationTests.A_producer_chooses_which_presenters_the_audience_sees_and_can_show_everyone_again`, `…A_shared_screen_reaches_people_arriving_later_and_the_audience_only_once_a_producer_shows_it`, `CascadeTests` (qua nút biên), `CallView.test.tsx`.

## D121. Đính kèm tệp đã có trong BlueChat (2026-12-13, T-335)

- Nguồn: Microsoft Support "What's new in Microsoft Teams", tháng 8–9/2026, "Find and share files faster" (đọc 2026-12-13): "Select Attach
  files in a Teams compose box to quickly browse and share cloud-based files".
- Máy chủ: `POST /api/v1/chats/{id}/files/copy {fileId}` chép một tệp người gọi đọc được (quy tắc đọc tệp sẵn có) thành tệp mới của họ trong
  chat này, sẵn sàng (`Ready`), rồi gửi như tệp tự tải lên. Chép theo phần 8 MB qua multipart của kho đối tượng, không giữ cả tệp trong bộ
  nhớ; giới hạn cỡ tệp theo chính sách của người gửi; chỉ vào chat mình đang ở.
- Khác Teams: Teams chia sẻ liên kết tới tệp OneDrive/SharePoint gốc. BlueChat chép, vì quyền đọc tệp gắn với cuộc trò chuyện nơi nó được gửi:
  người nhận đọc bản chép, không đọc được bản gốc; xoá ở chat này không ảnh hưởng chat kia; lưu giữ/DLP áp cho tin mới như mọi tệp.
- Web: nút đám mây cạnh nút đính kèm trong khung soạn chat mở "Đính kèm tệp trong BlueChat" (tệp gần đây, mỗi tệp một dòng, lọc theo tên,
  tối đa 10 tệp mỗi tin tính cả tệp từ máy); gửi chạy nền như tệp tải lên (chép xong thì gửi). Chưa có ở khung soạn bài đăng kênh.
- Thử: `FileUploadTests.A_file_someone_may_read_is_copied_into_another_chat_and_sent_from_there`, `ChatComposer.test.tsx`.

## D122. Tô nền chữ, đọc rõ ở chế độ tối và tương phản cao (2026-12-13, T-336)

- Nguồn: Microsoft Support "What's new in Microsoft Teams", tháng 8–9/2026, "Read highlighted text more easily" (đọc 2026-12-13):
  "Improvements to text highlighting in dark and high-contrast modes help your content stand out more clearly".
- Web: ô "Tô nền chữ" trong thanh định dạng (vàng, xanh lá, xanh dương, hồng, bỏ tô) dùng `BackgroundColor` của TipTap có sẵn; máy chủ đã
  giữ `background-color` (chuẩn hoá thành rgba). Màu tô ở `theme/tokens.ts` (`highlights`), chữ trên nền tô luôn `onHighlight`, phép thử bảo
  đảm ≥ 7:1 với mọi màu tô.
- Đọc rõ: trong tin và khung soạn, chữ nằm trên nền tô luôn tối (`!important`, kể cả khi người gửi đặt màu chữ sáng), nên ở giao diện tối và
  tương phản cao không bị chữ sáng trên nền sáng. Khi hệ điều hành bật màu bắt buộc (`forced-colors`), nền tô thành `Mark`/`MarkText` thay vì
  bị trình duyệt xoá. Đã xem ảnh chụp ở giao diện tối, tương phản cao và forced colors.

## D123. Giao diện sự kiện: banner, logo, màu chủ đề (2026-12-13, T-337)

- Nguồn: Microsoft Support "Customize a town hall in Microsoft Teams" (đọc 2026-12-13): "Banner image", "Logo", "Theme color" để
  "customize event buttons, icons, and email links sent to attendees"; banner "at least 920x230px", logo "at least 280x280px"; banner hiện
  "across town hall emails leading up to the event". Bài không nói bố cục, nền hay thẻ tên trong sự kiện, nên BlueChat không làm những thứ đó.
- Máy chủ: `Meeting.BannerFileId`, `LogoFileId`, `ThemeColor` (migration `EventTheming`), chỉ webinar và town hall
  (400 `event_theming_not_event`). `PUT/GET /api/v1/meetings/{id}/theming` cho người tổ chức/đồng tổ chức; ảnh là tệp của họ tải vào chat của
  sự kiện, ảnh hiển thị được, tối đa 5 MB (400 `event_image_invalid`); màu `#rrggbb` mà chữ trắng đạt 4,5:1 (400 `event_theme_color_invalid`).
  Ảnh phục vụ ẩn danh ở `GET /api/v1/events/{code}/banner|logo` (ai có mã sự kiện, như trang đăng ký và email gửi người ngoài). Dọn tệp không
  xoá ảnh đang dùng làm giao diện.
- Email mời/nhắc của sự kiện: banner ở đầu, nút "Tham gia" theo màu chủ đề. Trang đăng ký webinar: banner, logo, nút chính theo màu.
- Kích thước khuyến nghị chỉ là lời nhắc (như Teams gọi là "tip"): web cảnh báo khi ảnh nhỏ hơn, không chặn.
- Thử: `WebinarTests.An_event_is_themed_with_a_banner_a_logo_and_a_readable_colour_on_its_page_and_in_its_mails` (email đọc lại qua Mailpit),
  `Webinars.test.tsx`.

## D124. "Đính kèm tệp" từ đám mây trong bài đăng kênh (2026-12-13, T-338)

- Nguồn như D121 (T-335): Microsoft Support "What's new in Microsoft Teams" (tháng 8-9/2026): "Select Attach files in a Teams compose box to
  quickly browse and share cloud-based files" — ô soạn nào của Teams cũng có, nên bài đăng và trả lời trong kênh cũng có.
- `POST /api/v1/teams/{teamId}/channels/{channelId}/files/copy {fileId}`: tệp người gọi đọc được (bản hiện hành, đã xong) được sao thành tệp
  mới của họ trong kênh (`ChannelId` đặt như tải lên kênh), cùng kiểm tra như tải lên kênh (đọc được kênh, nhóm chưa lưu trữ, giới hạn cỡ).
  `FileUploads.CopyIntoAsync` và `CopyIntoChannelAsync` dùng chung phần sao chép.
- Web: nút "Tệp trên BlueChat" cạnh "Đính kèm" trong ô soạn bài và ô soạn của bố cục luồng; tệp chọn được sao nền như tệp đang tải lên
  (T-315): gửi bài chờ sao xong. Tối đa 10 tệp như chat.
- Thử: `ChannelPostsTests.A_file_already_in_BlueChat_is_copied_into_a_channel_post`, `ChannelPosts.test.tsx`.

## D125. Chọn việc của phím Enter khi soạn tin (2026-12-13, T-339)

- Nguồn: Microsoft Support "What's new in Microsoft Teams", tháng 3/2026 (đọc 2026-12-13): "Customize the Enter key function in Teams chat" —
  chọn trong Settings Enter gửi tin hay xuống dòng.
- Cài đặt người dùng `enterKey`: `send` (mặc định, như trước: Enter gửi, Shift+Enter xuống dòng) hoặc `newline` (Enter xuống dòng, Ctrl/Cmd+Enter
  gửi); giá trị khác 400 `settings_invalid`. Trang Cài đặt có ô chọn "Phím Enter".
- Áp ở `RichEditor`, nên mọi ô soạn dùng nó (chat, bài và trả lời kênh, luồng) theo cùng một lựa chọn; ô soạn mở rộng vẫn chỉ gửi bằng Ctrl+Enter.
- Thử: `MessageReminderTests` (lưu và kiểm giá trị), Playwright `rich-editor.spec.ts` (Enter thêm dòng, Ctrl+Enter gửi, trình duyệt thật).

## D126. Xoá nội dung tổng kết cuộc họp (2026-12-13, T-340)

- Nguồn: Microsoft Support "Recap in Microsoft Teams" (đọc 2026-12-13): "Meeting organizers and co-organizers can delete a recap and its
  contents, such as the meeting recording, transcript"; "Selective deletion of recap contents isn't currently available"; "This action
  permanently deletes supported recap contents and can't be undone"; "Shared files will stay in their original locations"; đường đi "More
  options > Delete recap content". "What's new" tháng 5/2026: "Delete a meeting recording, summary, and notes in one place."
- `DELETE /api/v1/meetings/{id}/recap` (người tổ chức và đồng tổ chức): mọi bản ghi của cuộc họp (Ready/Failed) bị xoá tệp khỏi kho và
  chuyển trạng thái mới `RecordingStatus.Deleted` (giữ hàng để thông báo trong chat và trình phát nói "đã xoá"); ghi chú bị làm trống và tăng
  phiên bản (trình soạn đang mở lưu sẽ bị báo xung đột). BlueChat không lưu bản chép lời hay tóm tắt AI nên không có gì thêm để xoá. Chat, tệp
  trong chat, Hỏi & đáp, thăm dò, điểm danh giữ nguyên. Đang ghi hình thì từ chối 409 `recap_recording_in_progress`.
- Phần xoá tệp bản ghi dùng chung với hết hạn (`RecordingExpiry.DeleteFilesAsync`).
- Web: hộp Tổng kết có "Thêm tuỳ chọn > Xoá nội dung tổng kết" cho người tổ chức, hỏi xác nhận (không hoàn tác, chat và tệp được giữ).
  Teams không ghi bước xác nhận; BlueChat hỏi vì việc xoá là vĩnh viễn.
- Thử: `RecordingTests.Organisers_delete_a_meetings_recap_content_its_recordings_and_notes_while_the_chat_stays`, `RecapDialog.test.tsx`.

## D127. Biểu cảm thương hiệu trong cuộc họp (2026-12-13, T-341)

- Nguồn: Microsoft Support "What's new in Microsoft Teams", tháng 6/2026: "Express yourself with organization-branded reactions during
  meetings"; "Use meeting themes in Microsoft Teams" (đọc 2026-12-13): "select React in the meeting controls to open the branded reactions
  alongside the regular Teams reactions"; "If your IT admin uploaded branded reactions, they'll be available for you to use automatically".
  Số lượng, định dạng, cỡ ảnh không được nêu; quy tắc dưới đây là của BlueChat.
- Bảng `meeting.branded_reactions` (tenant_id, tên, ảnh trong kho tệp). Quản trị viên có quyền `chat.admin.policies.edit` thêm/xoá
  (`POST/DELETE /api/v1/admin/meeting-reactions`), tối đa 10 mỗi tổ chức, ảnh PNG/GIF/JPEG/WebP ≤ 256 KB nhận dạng theo byte, tên như emoji
  riêng (2–32 ký tự). Mọi người trong tổ chức đọc danh sách và ảnh (`GET /api/v1/meeting-reactions`, `…/{id}/image`); tổ chức khác không thấy.
- Trong cuộc gọi biểu cảm thương hiệu đi bằng id (32 chữ số hex): nút media nhận tên của BlueChat hoặc chuỗi hex 32 ký tự (`Signals.IsReaction`),
  không cần biết danh sách của tổ chức; client chỉ vẽ ảnh của tổ chức mình, cái không tải được (khách, đã xoá) hiện ngôi sao kèm tên người.
  Giới hạn một biểu cảm mỗi 300 ms giữ nguyên; đi qua nút biên như cũ.
- Web: thanh cảm xúc trong cuộc gọi có thêm ảnh của tổ chức sau 5 biểu cảm của BlueChat; Quản trị > mục "Biểu cảm thương hiệu trong cuộc họp".
- Thử: `BrandedReactionsTests`, `ModerationTests.Reactions_…` (nút media), `CallView.test.tsx`, `BrandedReactionsAdmin.test.tsx`.

## D128. Báo mạng yếu trong cuộc gọi, gợi ý tắt video (2026-12-13, T-342)

- Nguồn: Microsoft Support "What's new in Microsoft Teams", tháng 2/2026 (đọc 2026-12-13): "Network strength indicator in Teams meetings" —
  thông báo khi kết nối yếu, kèm gợi ý như tắt video.
- Dựa trên chỉ báo chất lượng T-166 (đọc getStats mỗi 2 giây): khi chất lượng "kém" liên tục 6 giây (ba lần đọc), cuộc gọi hiện thông báo;
  camera đang bật thì có nút "Tắt camera" (gửi âm thanh qua mạng yếu quan trọng hơn hình). Bấm đóng thì không hiện lại cho tới khi mạng tốt
  lại một lần, để không làm phiền khi mạng chập chờn. Chỉ ở phía người dùng, không cần máy chủ.
- Thử: `CallView.test.tsx` ("says so after a while on a weak network").

## D129. Chỉ báo cuộc họp đang diễn ra trong kênh dạng luồng (2026-12-13, T-343)

- Nguồn: Microsoft Support "What's new in Microsoft Teams", tháng 3/2026 (đọc 2026-12-13): "Live meeting indicator for threaded channels" —
  hiện cuộc họp đang diễn ra trong kênh dạng luồng để vào ngay.
- Bố cục bài đăng đã có dòng "Cuộc họp đang diễn ra / đã kết thúc" kèm nút Tham gia (T-088); bố cục luồng (T-078) chưa có. Nay bố cục luồng
  có dải "Cuộc họp đang diễn ra" ở đầu cuộc trò chuyện (một dòng mỗi cuộc họp, chấm đỏ, "Mở luồng", "Tham gia"), và gốc luồng của cuộc họp
  cũng mang dòng trạng thái như bố cục bài đăng. Dùng dữ liệu sẵn có (`meetingLive` của bài), không đổi máy chủ.
- Thử: `ChannelPosts.test.tsx` ("shows meetings on now above a threads channel").

## D130. Thẻ hồ sơ người dùng (2026-12-13, T-344)

- Đặc tả 8.5 (hiện diện) và cách dùng Teams: bấm tên một người để xem thẻ của họ (trạng thái, lời nhắn, email) và nhắn tin hoặc gọi ngay.
  Microsoft Support "What's new" tháng 3/2026 nói thẻ hồ sơ có sơ đồ tổ chức; BlueID chưa có quan hệ quản lý nên BlueChat chưa có phần đó.
- `GET /api/v1/people/{userId}`: một người của tổ chức (tên, email, khách hay không) theo cùng luật với ô chọn người — khách không gọi được,
  không qua rào chắn thông tin, không người tổ chức khác, ứng dụng hay bot (404 `person_not_found`).
- Web: `presence/PersonCard.tsx` — `PersonCardProvider` (trang cung cấp cách tải, nhắn tin, gọi) và `PersonName` (tên người gửi trong chat
  thành nút mở thẻ; không có provider thì là chữ thường). Thẻ: chữ cái đầu, chấm hiện diện, trạng thái, lời nhắn trạng thái, vắng mặt kèm
  lời nhắn, email (mailto, sao chép), "Nhắn tin", "Gọi", "Gọi video" (mở/tạo chat 1-1 rồi chuyển tới hoặc gọi). Escape đóng thẻ.
- Mở từ tên người gửi trong chat, tên tác giả bài và trả lời trong kênh, và danh sách thành viên chat (không cho chính mình). Cách hành động
  dùng chung ở `presence/usePersonActions.ts`.
- Người được @nhắc trong tin nhắn (không phải @everyone) cũng mở thẻ: `SafeHtml` gắn vai trò nút cho thẻ nhắc khi trang có thẻ hồ sơ, bấm hoặc Enter.
- Thử: `BarriersAndDlpTests` (rào chắn chặn cả thẻ), `PersonCard.test.tsx`, `ChannelPosts.test.tsx`; trang xem thử có thẻ của "Minh".

## D131. Liên kết đã chia sẻ trong chat và kênh (2026-12-13, T-345)

- Microsoft Support "What's new in Microsoft Teams", tháng 1/2026 (đọc 2026-12-13): thẻ Files của kênh thành "Shared", liệt kê tệp
  và liên kết đã chia sẻ. BlueChat giữ thẻ Tệp và thêm thẻ "Liên kết" cạnh Tệp/Ảnh của chat và thẻ của kênh.
- `GET /api/v1/chats/{id}/links` (thành viên, trong phần lịch sử họ được xem) và `GET /api/v1/teams/{teamId}/channels/{channelId}/links`
  (người đọc được kênh, cả kênh riêng): đọc 500 tin văn bản gần nhất có liên kết, lấy `href` http(s) trong HTML và địa chỉ gõ thành chữ,
  mỗi địa chỉ một lần (lần chia sẻ mới nhất), mới nhất trước, tối đa 100. Không lưu bảng riêng: tin bị xoá thì liên kết biến mất theo.
- Web: `modules/chat/LinksPanel.tsx` — tên miền là liên kết (mở thẻ mới, `noopener`), địa chỉ đầy đủ, ai gửi và khi nào, "Xem tin nhắn"
  (chat: về thẻ Trò chuyện và nhảy tới tin; kênh: về thẻ Bài đăng, mở bài với mọi trả lời và cuộn tới tin).
- Thử: `ChannelPostsTests.Links_shared_in_a_channel_and_in_a_chat…`, `FilesPanel.test.tsx`; trang xem thử có thẻ Liên kết.

## D132. Danh sách tổng kết cuộc họp đã qua (2026-12-13, T-346)

- Microsoft Support "What's new in Microsoft Teams", tháng 7/2026 (đọc 2026-12-13): ứng dụng Meeting Recaps để "review past meetings in one
  place", lọc được. BlueChat: nút "Tổng kết cuộc họp" ở Lịch họp mở danh sách; mỗi dòng mở hộp tổng kết sẵn có (T-177).
- `GET /api/v1/meetings/recaps?q=&attended=&recorded=&before=&limit=`: cuộc họp chưa huỷ đã từng họp (có cuộc gọi trong chat của nó), của
  mình theo đúng luật xem tổng kết (người tổ chức, người được mời, thành viên chat), mới nhất trước theo lần họp gần nhất; cờ "đã dự"
  (có điểm danh của mình), "có bản ghi" (bản ghi Ready), "có ghi chú"; `before` để lật trang. Không có bảng mới.
- Thử: `MeetingQaTests.My_past_meetings_are_listed…`, `RecapsDialog.test.tsx`.

## D133. Lịch rảnh khi đặt cuộc họp (2026-12-13, T-347)

- Microsoft Support "Schedule a meeting in Microsoft Teams" (đọc 2026-12-13), mục Scheduler: "The Scheduler grid will show each attendee's
  schedule. Shaded areas show when attendees are busy or have tentative meetings. Unshaded areas show when attendees are free."
- `POST /api/v1/meetings/availability` `{ userIds, from, to }` (1–20 người, tối đa 14 ngày, lỗi `availability_invalid`): chỉ giờ, không
  tên cuộc họp hay người cùng họp. Bận: cuộc họp mình tổ chức hoặc đã nhận; tạm thời: trả lời "tạm thời" hoặc chưa trả lời; từ chối và
  đã huỷ thì rảnh; chuỗi lặp được trải ra (lần dời theo giờ mới, lần huỷ bỏ đi). Chỉ người của tổ chức mình, không qua rào chắn thông
  tin (người khác coi như không biết); khách không gọi được.
- Web: `modules/calendar/Scheduler.tsx` trong hộp "Cuộc họp mới" khi đã mời ít nhất một người của tổ chức: hàng cho mình và từng người,
  ô nửa giờ 07:00–20:00 theo múi giờ của cuộc họp; chọn một ô dời giờ bắt đầu tới đó; dòng trạng thái nói mọi người rảnh hay có người
  bận. Trang xem thử `preview.html?scheduler`.
- Dời một lần họp: form dời cũng có lưới cho người tổ chức và người được mời chưa từ chối; `except` bỏ chính cuộc họp đó ra để giờ cũ
  không làm họ trông như bận (Microsoft cùng trang: "You'll be notified of invitees' availability before you update the meeting time").
- Thử: `MeetingsTests.The_scheduler_shows_when_people_are_busy_or_tentative_and_nothing_else`, `Scheduler.test.tsx`.

## D134. "Hiện là" của từng người cho mỗi cuộc họp (2026-12-13, T-349)

- Microsoft Support "Schedule a meeting in Microsoft Teams" (đọc 2026-12-13), mục Show As: giá trị "Show As" mặc định cho mọi cuộc
  họp là "Busy".
- Bảng `meeting.show_as` (tenant_id, meeting_id, user_id, show_as: Busy / Free / Tentative / OutOfOffice); không có dòng là Busy. Mỗi
  người chỉ đặt của mình (người tổ chức hoặc người được mời; người khác 404/403): `PUT /api/v1/meetings/{id}/show-as`; `MeetingDto.myShowAs`.
- Lịch rảnh (D133) theo lựa chọn này khi có: Rảnh bỏ cuộc họp ra khỏi lịch bận, Vắng mặt là loại thứ ba (`kind` 2, tô màu riêng), còn lại
  theo trả lời lời mời như trước.
- Web: ô "Hiện là" ở từng cuộc họp trong Lịch họp. Thử: `MeetingsTests.The_scheduler_shows…`, `CalendarWorkspace.test.tsx`, `Scheduler.test.tsx`.

## D135. Báo cuộc họp sắp bắt đầu (2026-12-13, T-350)

- Hành vi quen thuộc của Teams desktop (báo khi cuộc họp sắp hoặc đã bắt đầu, kèm nút tham gia); chưa tìm được trang Microsoft mô tả
  thời điểm báo, nên BlueChat chọn 5 phút trước và ghi "chưa đối chiếu".
- Chỉ phía web, không thêm bảng hay worker: `notify/MeetingStartAlerts.tsx` (trong AppShell, không cho khách) xem lịch của mình mỗi phút
  (`GET /api/v1/meetings` khoảng sắp tới), báo cuộc họp bắt đầu trong 5 phút tới hoặc vừa bắt đầu chưa tới 1 phút; bỏ cuộc họp đã huỷ,
  đã từ chối, "Hiện là" Rảnh (D134), và cuộc họp mà mình đang ở trong cuộc gọi của nó. Mỗi lần họp báo một lần mỗi phiên trình duyệt
  (sessionStorage). Thông báo có tiếng chuông (theo cài đặt) và nút "Tham gia" mở `/meet/{mã}`; ứng dụng desktop nhận qua `notifyHost`.
- Hạn chế: chỉ khi BlueChat đang mở (không đẩy push khi đóng).
- Thử: `MeetingStartAlerts.test.tsx`.

## D136. Tiếng Anh là ngôn ngữ mặc định (2026-12-14)

- Ngôn ngữ mặc định là tiếng Anh cho mọi app Blue (yêu cầu của chủ sản phẩm 2026-12-14, chuyển qua phiên tổng hợp).
- Web: khi người dùng chưa chọn ngôn ngữ trong Cài đặt thì dùng `DEFAULT_LANGUAGE` = `en` (`web/src/i18n/index.ts`), không còn lấy theo
  trình duyệt; mục đầu của ô chọn đổi thành "Mặc định (English)". Bản dịch tiếng Việt giữ nguyên, chọn được trong Cài đặt.
- App desktop: chữ của chính app (menu khay, hộp thoại) là tiếng Anh, chuyển sang tiếng Việt khi trang báo ngôn ngữ đã chọn
  (bridge `language`, lưu `Language` trong desktop.json, áp dụng từ lần mở sau); không còn theo ngôn ngữ của Windows.
- Máy chủ: thư và thông báo đẩy dùng ngôn ngữ người dùng chọn, rồi `Tenant.DefaultLocale` (mặc định `en`, không có chỗ nào tự đặt `vi`).
- Rà chuỗi tiếng Việt viết cứng trong `web/src` (ngoài locales, test, chú thích): không còn, chỉ có hàm bỏ dấu cho tìm kiếm.

## D137. Đo bố cục mọi màn ở bốn cỡ, sáng và tối (2026-12-14)

- Yêu cầu của chủ sản phẩm (qua phiên tổng hợp): không cuộn ngang, chữ/nút không tràn hay chồng nhau, menu và thanh bên thu gọn ở cỡ hẹp.
- Đo: `tests/phase0/layout-all.mjs` (Vite 5391, trang xem thử) — Hoạt động, Trò chuyện, Nhóm, Lịch họp, Cuộc gọi, Tệp, Ứng dụng, Cài đặt,
  màn cuộc họp và màn chia sẻ, ở 375×812, 768×1024, 1366×768, 1920×1080, sáng và tối = 80 lần đo. Báo: trang rộng hơn cửa sổ, phần tử vượt
  mép (ngoài vùng tự cuộn), chữ bị cắt trong nút/liên kết/tab/tiêu đề và nhãn thanh ứng dụng, khung bị đẩy ngang (`scrollLeft` > 0 khi không cuộn).
- Lỗi đã sửa (3): (1) thanh đáy điện thoại chen 7 app + "Ứng dụng khác" nên nhãn thành "Hoạt độ…", "Trò chuy…" → bốn app và "Thêm",
  phần còn lại trong menu (`barFor` trong `layout/apps.tsx`); (2) nút "Ứng dụng khác" là `button` không có kiểu của thanh, nên ô trắng;
  (3) đầu trang Lịch họp ở 768 bóp tiêu đề thành ba dòng và chữ "Lịch họp" đè lên khoảng ngày → tiêu đề giữ nguyên, nút xuống dòng, nhóm
  Hôm nay/‹/› không tách rời; ở điện thoại ô tìm chiếm cả dòng.
- Thử: `apps.test.tsx` (chia thanh đáy); `layout-all.mjs` chạy tay trước khi sửa giao diện (không có CI trong repo).
- Lần đo 2026-12-16 (sau T-695…T-701, cuộc họp ở 375×812 và 1366×768 chụp thêm bằng tay): sửa thêm (4) cửa sổ họp thu nhỏ đè thanh
  ứng dụng ở đáy điện thoại → nâng lên trên thanh; (5) dải "Bạn đang chia sẻ màn hình" (z-index 5) che đầu khung bên (chat, ghi chú,
  Tình trạng cuộc gọi…) và khung "Đang chờ vào" → ở màn hẹp khung bên nằm trên dải, khung chờ xuống dưới dải; (6) chữ của dải bị bóp
  thành cột hẹp → chữ một dòng, nút xuống dòng dưới. Cả ba chỉ ở `@media (max-width: 720px)` trong `media/calls.css`.

## D138. Cuộc gọi 1-1 mã hoá đầu cuối (2026-12-20, T-790)

- Bật được khi chính sách gọi `CallingEndtoEndEncryptionEnabledType = DisabledUserOverride` và cả hai người đã bật "End-to-end encrypted calls" ở
  Cài đặt > Quyền riêng tư; chỉ cuộc gọi trong chat 1-1, gọi thẳng người kia (không chuyển tiếp, không đổ chuông nhóm, không hộp thư thoại).
- Khoá: mỗi bên một cặp ECDH P-256 cho mỗi cuộc gọi (khoá riêng không xuất được), khoá công khai SPKI base64 qua `PUT calls/{id}/e2ee`
  (`CallParticipant.E2eeKey`, gửi đi bằng `call.changed`). Khoá chung: HKDF-SHA-256 (salt = id cuộc gọi) → AES-GCM 128.
- Khung: `[phần rõ][bản mã + tag][IV 12 byte][độ dài phần rõ]`, phần rõ là dữ liệu bổ sung (AAD). Phần rõ: VP8 10 byte ở khung khoá, 3 byte ở
  khung khác (nút đọc bit khung khoá ở byte đầu, `Vp8Descriptor.cs`), Opus 1 byte (TOC). Nút media không đổi: nó vẫn chuyển tiếp RTP, chọn lớp
  simulcast và nhận khung khoá như cũ.
- RED tắt trong cuộc gọi E2EE: nút viết lại tiêu đề khối RED và bóc khối chính cho người nhận không có RED (`CallSession.cs`), việc không làm được
  trong khung đã mã hoá. Lần chạy đầu không tắt RED thì hình qua nhưng tiếng câm.
- Mã bảo mật: SHA-256 của hai khoá công khai (xếp thứ tự), 5 nhóm 4 chữ số; hai người đọc cho nhau để biết không ai đứng giữa.
- Thử thật: CallLab + Vite 5391, `cd tests/phase0 && node e2ee-lab.mjs` (Chromium 159 dùng RTCRtpScriptTransform trong worker): chưa trao khoá
  thì không giải mã được khung nào; trao xong thì hai bên giải mã hình, nghe tiếng, cùng mã bảo mật.
- Cuộc họp (T-791): tuỳ chọn `EndToEndEncryption`, chính sách họp `MeetingEndToEndEncryption`. Khoá nhóm: người vào sớm nhất (JoinedAt rồi
  UserId) có khoá công khai làm "người giữ khoá", tạo khoá AES-128 ngẫu nhiên và bọc cho từng người bằng AES-GCM với khoá ECDH chung (HKDF info
  "bluechat e2ee wrap"), gửi `PUT calls/{id}/e2ee/group {epoch, keys}`; API chỉ nhận thế hệ lớn hơn hiện tại (`call_key_outdated`), xoá khoá bọc
  của người không có trong lần này. Tập người hay khoá đổi → thế hệ mới. Khung mang số thế hệ ở byte áp chót; nhận giữ 3 thế hệ.
- Khung (cả cuộc gọi 1-1 từ T-791): `[phần rõ][bản mã + tag][IV 12 byte][thế hệ][độ dài phần rõ]`; cuộc gọi 1-1 luôn là thế hệ 0.
- Thử thật: `node e2ee-meeting-lab.mjs` (ba Chromium, script đóng vai API): trước khoá không giải mã được; thế hệ 1 từ người đầu, cả ba
  giải mã hai người kia; người đầu rời → thế hệ 2 cho hai người còn lại, họ vẫn giải mã nhau; người đã rời không có khoá thế hệ 2.

## D139. Thông điệp của tổ chức từ BlueAdmin (2026-12-24, P-CHAT-18)

- Hợp đồng quản trị BlueAdmin mục 2.6; thẻ `launcher.read` như ô ứng dụng (D115). `OrganisationMessages` đọc `GET /api/launcher/messages?product=CHAT`,
  đệm 5 phút **theo từng người** và ngôn ngữ, tối đa 5 thông điệp; nút không phải https thì bỏ nút, giữ thông điệp; quá `endAt` thì thôi hiện. Khách, chưa
  cấu hình, BlueAdmin không trả lời: danh sách rỗng, không báo lỗi.
- API: `GET /api/v1/me/organisation-messages`, `POST /api/v1/me/organisation-messages/{id}/events` (`SHOWN`, `CLICKED`, `DISMISSED`); sự kiện gửi hỏng thì bỏ.
- Web và app máy tính: thẻ ở đầu trang, mỗi lần một thông điệp, chữ thuần; không hiện khi đang trong cuộc gọi hay ở cửa sổ tách; hỏi lại mỗi 30 phút;
  `SHOWN` chỉ gửi khi thẻ đang thấy được.
- Kiểm: `OrganisationMessagesTests` (BlueAdmin giả), `OrganisationMessageCard.test.tsx`. Chưa chạy với BlueAdmin thật: API đó chưa có ở dev.

Đã thử thật ngày 2026-12-24 với BlueAdmin dev và BlueID dev (`admin@acme.test`): thẻ hiện đúng bản en, API trả đúng bản vi, `SHOWN`, `CLICKED`,
`DISMISSED` được nhận, đóng rồi tải lại trang thì không hiện nữa. Máy chủ thật chưa khai `BC_BLUEADMIN_URL`: chờ BlueAdmin bản thật có phần này.

## D140. Bản ghi không mất khi có trục trặc (2026-12-25, BUG-232, BUG-233, BUG-234)

- Kết nối giữa bộ ghi và nút media đứt giữa chừng: giữ phần đã ghi (`Ready`) và, nếu đã ghi được ít nhất 10 giây, bản khác ghi tiếp khi cuộc gọi còn.
  Kho lưu trữ trả lỗi thì thử lại sau 2, 10, 30, 60 giây.
- Bộ ghi tắt (cập nhật máy chủ): dừng, tải tệp lên, báo `Ready` với `Continues`; compose cho nó 10 phút. API thử cho bản khác ghi tiếp trong 5 phút, chờ
  tới khi có bộ ghi và nút media.
- Lời báo của bộ ghi nằm trong `bc:recorder:reports` (id bản ghi → sự kiện) tới khi API xử lý xong; kênh `bc:recorder:events` chỉ để biết ngay. API xem lại
  mỗi 15 giây, mỗi bản ghi một API xử lý tại một thời điểm.
- `RecorderInfo.Ids`: các bản bộ ghi đang giữ. Bản ghi vắng mặt hai lần liền (cách nhau một phút) khỏi danh sách của mọi bộ ghi còn sống thì thành `Failed`
  (`recorder_lost`) và bản khác ghi tiếp; nếu sau đó bộ ghi báo `Ready` thì tính là có.
- Thư mục tạm nằm trên đĩa (volume `recorderwork`, thay tmpfs của D44): tmpfs tính vào giới hạn 1 GB bộ nhớ của container. Mỗi bộ ghi một thư mục con, xoá
  khi khởi động. Chưa cứu phần đã ghi của một bộ ghi bị sập.
- Kiểm: `RecorderJobTests`, `RecordingTests`. Chưa thử tắt bộ ghi trong container thật.

## D141. Nhận câu trả lời lời mời họp từ nút của ứng dụng lịch (2026-12-26, T-977, BUG-270)

- **Địa chỉ trả lời.** Ứng dụng lịch gửi câu trả lời (iMIP `METHOD:REPLY`) tới ORGANIZER của lời mời. Khi có `BC_MEETING_REPLY_DOMAIN` và
  `BC_INBOUND_MAIL_SECRET`, ORGANIZER và `Reply-To` trong thư của mỗi người là địa chỉ riêng của họ: `r-<mã người được mời>-<96 bit ngẫu nhiên>@<miền>`.
  Tên hiển thị vẫn là người tổ chức. Thiếu một trong hai biến: thư mời y như trước. Cái giá: lịch của người được mời hiện địa chỉ này thay cho địa chỉ
  thư của người tổ chức.
- **Không dùng lại token của liên kết trả lời** (T-144): token Data Protection dài hơn 64 ký tự cho phép trước dấu @, phân biệt hoa thường và hết hạn.
  Mã ngẫu nhiên nằm ở `meeting.invitees.reply_token`, có cùng ý nghĩa: ai giữ thư mời của một người thì trả lời được thay người đó. So sánh trong thời gian cố định.
- **Địa chỉ không đổi giữa chừng.** Ứng dụng lịch chỉ nhận bản cập nhật từ đúng ORGANIZER nó đã biết. Địa chỉ được chọn ở thư mời đầu tiên; người đã được
  mời trước khi khai miền giữ địa chỉ cũ. Vì thế cũng đừng đổi hay bỏ miền khi còn cuộc họp sắp tới.
- **Giao thư.** Hệ thống thư gọi `POST /api/v1/inbound/meeting-reply?to=<người nhận trong phong bì>`, thân là thư thô, cùng khoá với thư vào kênh (T-754), tối đa
  1 MB. Trả 4xx thì hệ thống thư trả thư lại cho người gửi; đã nhận nhưng không ghi (`Duplicate`, `Outdated`, `Cancelled`) vẫn là 200.
- **Ai trả lời.** Chỉ địa chỉ nhận quyết định; `From` không được tin và không được xét. ATTENDEE phải đúng là người được mời: người được chuyển tiếp thư mời bị
  từ chối, không bị tính thành câu trả lời của người được mời.
- **Thư nào còn tính** (RFC 5546 mục 2.1.5): SEQUENCE thấp hơn thư mời mới nhất đã gửi cho người đó về đúng cuộc họp hoặc buổi đó thì bỏ. Không so với SEQUENCE của
  cuộc họp, vì đổi một buổi làm số đó tăng mà các buổi khác không đổi. DTSTAMP (`replied_at`) xếp thứ tự các câu trả lời của một người: thư lặp hoặc đến trễ không
  đè câu mới hơn; đồng hồ người gửi chạy trước quá 1 giờ thì tính là bây giờ. Thứ tự này chỉ giữa các thư với nhau, không so với câu trả lời trong ứng dụng. Hai
  thư của một người được xử lý đúng cùng lúc thì không có khoá: thư ghi sau thắng.
- **Một buổi của chuỗi** theo RECURRENCE-ID: người trong tổ chức thì ghi vào `meeting.occurrence_responses`. Bảng đó theo người dùng, nên khách ngoài không có chỗ
  ghi: thư bị trả lại chứ không tính cho cả chuỗi. TZID lạ (Outlook dùng tên hiển thị) thì đọc theo múi giờ của cuộc họp.
- **Ghi câu trả lời** ở một chỗ (`InvitationAnswers`) cho cả liên kết và thư: người trong tổ chức đi qua đúng lệnh trả lời trong ứng dụng (BUG-270).
- Kiểm bằng thư tự viết theo hình dạng của Outlook (MS-OXCICAL) và Google Calendar (Google không công bố, viết theo hiểu biết). **Chưa thử với Outlook, Gmail
  hay mail server thật.**

## D142. Lưới lớn: cỡ trang tự động và khe video (2026-12-26, T-978)

- Giao thức không đổi: máy khách thêm phần video chỉ nhận rồi gửi offer mới (D33). Máy khách cũ chạy với nút mới như trước.
- Cỡ trang 4, 9, 16, 49. Tự động: 9 từ cửa sổ 640×400, 16 từ 960×480, 49 từ 1540×800 (và từ 10 camera bật, thiết bị từ 4 lõi, không mã hoá đầu cuối);
  không lớn hơn mức cần cho số người. Người dùng chọn thì đó là mức tối đa: 9 từ 480×300, 16 từ 640×360, 49 từ 900×500; nhỏ hơn thì hạ xuống, nên
  điện thoại luôn 4. Đang chia sẻ màn hình, bố cục khác lưới, chế độ tiết kiệm: tự động giữ 4. Cửa sổ thu nhỏ: luôn 4.
- Khe: tự động chỉ đếm camera đang bật, theo bậc 4, 10, 17, 50 (một khe dành cho màn hình) để không phải offer lại với mỗi camera. Người tắt camera
  không chiếm khe khi thiếu. Khe chỉ tăng; khe thừa để trống, không tốn băng thông.
- Lớp simulcast: tới 4 ô như cũ; trang lớn hơn dùng lớp ¼, hoặc lớp ½ khi ô rộng từ 480 px. Bộ chia băng thông (D35) vẫn hạ hoặc tạm dừng ô khi thiếu.
- Khe giữ người đang phát (BUG-276), nên người rời phòng không làm các ô khác chờ khung khoá.
- Đo (2026-12-26), `tests/phase0/web-grid-lab.mjs`, CallLab và Chromium thật trên một máy 4 lõi: 12 camera giả (128–320 px, không simulcast) và một người
  xem 1366×768. 12 ô đều chạy khoảng 20 khung/giây, đúng hình của từng người; có người rời, tối đa 9 và lật trang, cỡ điện thoại, nối lại, màn hình
  chia sẻ, người chỉ xem ở nút biên (D62) đều đạt. Cuộc họp mã hoá đầu cuối ba người: tăng lên 17 khe vẫn giải mã nhau.
- Chưa đo: 49 camera thật, camera 720p có simulcast trên trang lớn, mạng xấu với trang lớn, tải của nút khi nhiều người cùng xem trang lớn, Firefox.

## D143. Theo dõi mọi bài đăng mới của kênh: tính khi đọc (2026-12-26, T-981)

- Kênh có thể có 25.000 người, nên bài mới không ghi một dòng theo dõi cho mỗi người. `team.channel_preferences.follow_new_posts_since` giữ lúc bật (rỗng
  là tắt). Bài được theo dõi theo kênh = bài tạo từ lúc đó trở đi mà người đó chưa có dòng `team.post_follows` nào; có dòng thì dòng đó quyết định, nên
  bỏ theo dõi một bài luôn thắng. Luật nằm ở `PostFollowing`; danh sách, số trên nút Nhóm, bài trong kênh và Khám phá cùng dùng.
- Dòng Hoạt động chỉ xét `team.post_follows` như trước, nên cài đặt này không thêm mục Hoạt động, thông báo hay thư, và người không bật không đổi gì.
- Bài theo kênh không có mục Hoạt động để đánh dấu đã đọc: trả lời chưa đọc là trả lời của người khác sau lần cuối mở kênh. Tự đánh dấu đã đọc hoặc chưa
  đọc một bài thì ghi `team.post_read_marks` (một dòng mỗi người mỗi bài, chỉ khi bấm); lần mở kênh sau đó lại được tính thay.
- Tắt thì mọi bài theo kênh rời mục, bật lại thì tính từ lúc bật lại. Tắt tiếng kênh thì tạm ngừng, bỏ tắt tiếng thì có lại. Mất quyền đọc kênh thì bài không
  hiện (`ChannelReaders.Readable`).
- Sự kiện `channel.activity` gửi cho người bật cài đặt có thêm `followed: true`; chỉ những cửa sổ đó tải lại danh sách và số.
- Dữ liệu: bảng mới chỉ có mã và số thứ tự, không có nội dung. Tin bị xoá, kể cả do hạn lưu giữ, không còn được đếm; xoá tổ chức thì xoá theo `tenant_id`.
- Kiểm: `FollowNewPostsTests`. Chưa đo tốc độ với kênh rất lớn.

## D144. Nhắc tên và danh sách việc trong ghi chú cuộc họp (2026-12-26, T-982, BUG-295)

- Không có bảng hay cột mới. Danh sách việc nằm trong HTML của ghi chú: `<ul data-type="taskList"><li data-type="taskItem" data-checked data-id>`. Bộ lọc
  có bản riêng cho ghi chú; tin nhắn vẫn không nhận các thuộc tính này. Máy chủ cấp `data-id` cho mục chưa có hoặc bị trùng khi lưu. Bản chữ thường ghi
  "☑ " hoặc "☐ " trước mỗi mục.
- Đánh dấu: `PUT /meetings/{id}/notes/items/{itemId}` sửa đúng một mục trên bản hiện tại, dưới cùng khoá với việc lưu, nên không cần phiên bản gốc và hai
  người đánh dấu cùng lúc đều được giữ. Mỗi lần đổi tăng phiên bản.
- Người đang soạn mà có người khác đánh dấu: web so hai bản đã lưu; chỉ khác dấu thì đưa dấu vào chữ đang soạn rồi lưu tiếp từ bản mới, khác chữ thì
  vẫn là trùng (`note_changed`) như trước.
- Ai nhắc được: `GET /meetings/{id}/notes/people`, đúng những người `MeetingAccess` cho mở (người tổ chức, người được mời, người trong chat họp), trừ
  bot và tài khoản đã khoá hoặc xoá. Cả cuộc họp đọc chung một trang, nên webinar, town hall và cuộc họp ẩn tên chỉ cho nhắc người tổ chức và người
  trình bày. Ẩn tên bật sau khi đã nhắc thì lời nhắc cũ còn tới lần lưu sau, và khi đó tên vẫn ở lại dạng chữ thường.
- Báo cho người được nhắc: dùng lại `ActivityKind.Mention`, có `MeetingId` và không có tin nhắn, nên bộ lọc "Lượt nhắc" và thiết lập thông báo áp dụng như
  cũ. "Một lần cho mỗi lời nhắc": so số lần nhắc từng người trước và sau khi lưu, tăng thì báo một mục. Xoá nội dung tổng kết thì xoá luôn dòng trích trong
  các mục này.

## D145. Múi giờ của người dự khi đặt cuộc họp (2026-12-26, T-983)

- **Lấy từ đâu.** Múi giờ người đó chọn trong Cài đặt, không có thì múi giờ của giờ làm việc họ đặt (T-482). Cả hai đã hiện trên thẻ hồ sơ cho đúng những người
  gọi được `POST /api/v1/meetings/availability`: cùng tổ chức, không phải khách, không bị rào cản thông tin. Không thêm cột nào.
- **Không dùng múi giờ mặc định của tổ chức**, thẻ hồ sơ (T-480) cũng vậy từ BUG-303: chưa có chỗ nào đặt `DefaultTimeZone`, nên nó luôn là UTC và người để "tự động" sẽ
  hiện sai giờ. Ở đây sai giờ là mời nhầm lúc nửa đêm, nên ghi "Chưa biết múi giờ".
- **Không dùng múi giờ của riêng kế hoạch nơi làm việc** (T-479): thẻ hồ sơ không cho ai thấy múi giờ đó.
- **Tính ở trình duyệt** bằng `Intl` tại đúng thời điểm họp, nên đúng cả khi hai nơi đổi giờ khác ngày. Ban đêm là 22:00–07:00.

## D146. Nội dung chia sẻ ở cửa sổ riêng (2026-12-26, T-984)

- Cửa sổ mới là trang trống (`about:blank`) do trang cuộc họp vẽ vào (React portal, `childWindow.ts`, dùng chung với RTT, T-845). Nó phát đúng track đã
  nhận, nên không có kết nối, vé hay luồng thứ hai. Không chọn mở một trang BlueChat khác: trang đó phải vào phòng lần nữa.
- Lớp hình: màn hình chia sẻ chỉ có một cỡ (không simulcast), nên nút media luôn được xin lớp đầy đủ, cửa sổ to hay nhỏ. Người trong cửa sổ họp được
  xếp và xin lớp như khi không có nội dung, vì ô của họ to hơn; các màn hình ở cửa sổ riêng vẫn tính vào số khe.
- Mỗi người chia sẻ một cửa sổ. Người đó thôi chia sẻ (kể cả bị người khác thay) thì cửa sổ đóng, và lần chia sẻ sau bắt đầu ở cửa sổ họp. Mất mạng rồi
  nối lại thì cửa sổ giữ nguyên.
- Bảo vệ nội dung: hình mờ (T-596) vẽ cả ở cửa sổ mới. Cuộc họp ngăn chụp màn hình (T-592) chỉ cho xem hình trong app Windows; cửa sổ riêng ở đó cũng được chống chụp.
  Người xem của sự kiện "chỉ nội dung" (T-502) không vì thế mà thấy người trình bày.
- App Windows (từ 1.11.0, 2026-12-27): trang của máy chủ xin cửa sổ trống thì app trao cho nó một cửa sổ (`DrawnForm`, `NewWindow` của WebView2). Cửa sổ này
  không mở được trang nào, không được dùng micro, camera, và theo cùng luật chống chụp, ghim lên trên như các cửa sổ khác. App báo cho trang là mở được
  (`window.bluechatHost.drawnWindows`); app cũ không báo nên nút ẩn.
- Ẩn trên thiết bị chỉ có cảm ứng (`hover: none` và `pointer: coarse`).

## D153. Chat mới một bước, lần đầu dùng, web trên điện thoại (2026-12-26, T-993 đến T-996)

- **Chat mới (T-993).** Chat được tạo lúc gửi tin đầu, nên bỏ dở không để lại chat trống. Gửi lỗi sau khi nhóm đã tạo thì lần gửi lại vào đúng nhóm đó,
  không tạo nhóm thứ hai. Chữ đang viết giữ trong bộ nhớ của trang, đóng "Chat mới" rồi mở lại vẫn còn; tải lại trang thì mất.
- **Tìm chat đã có.** Chat một-một: có thì mở, kể cả đang ẩn. Chat nhóm: máy chủ không có câu hỏi "nhóm gồm đúng những người này", nên trang đọc thành viên
  của 30 nhóm mới nhất. Đặt tên nhóm nghĩa là muốn nhóm mới. Địa chỉ ngoài tổ chức chỉ máy chủ biết là ai, nên chat cũ hiện ra sau khi gửi.
- **Vào chat cũ khi chạm ô soạn tin**, không phải ngay khi chọn người: có thể người dùng còn chọn thêm người.
- **Số trên biểu tượng (T-996)** là số chat chưa đọc cộng số trên nút Nhóm. Không cộng Hoạt động, vì một lần nhắc tên sẽ bị đếm hai lần. Khi app đóng, service
  worker đếm lại lúc có thông báo đẩy; nó chỉ làm khi app đã cài từng mở và đang có người đăng nhập (dấu là bộ nhớ đệm `bc-installed`), để trình duyệt thường không
  phải đọc danh sách chat mỗi lần có thông báo. Không bật thông báo đẩy thì số chỉ đổi khi app đang mở.
- **Service worker nay được đăng ký ngay khi mở trang**, không chờ bật thông báo: khay chia sẻ cần nó. Không có nó, POST `/share` tới máy chủ tệp tĩnh và báo lỗi.
- **CSRF của `/share`.** Khay chia sẻ gửi một biểu mẫu POST không có tiêu đề `X-BlueChat-Csrf`, và trang web lạ cũng làm được như vậy. Nên yêu cầu này không bao giờ
  tới API: service worker giữ nó trong trình duyệt và chuyển sang trang chọn chat. Việc xấu nhất một trang lạ làm được là mở trang đó với nội dung của họ; muốn
  gửi, người dùng phải tự chọn chat rồi bấm Gửi. Yêu cầu có nguồn là trang khác thì bị từ chối (nguồn có thể bị giấu, nên đây chỉ là lớp phụ).
- **Nội dung chia sẻ** nằm trong bộ nhớ đệm `bc-shared`, mỗi lần một mã, tối đa năm lần gần nhất. Mã nằm trong địa chỉ nên đăng nhập xong quay lại đúng chỗ. Chọn chat thì
  chữ thành bản nháp của chat (lưu ở máy chủ như mọi bản nháp), tệp chờ trong trang tới khi bấm Gửi.
## D148. Hẹn giờ đăng bài trong kênh (2026-12-26, T-986)
- Dùng lại bảng `scheduled_messages` và `ScheduledSender` của chat (T-030): thêm `channel_id`, `team_id`. Bài mới giữ `conversation_id` là kênh, trả lời giữ
  mã của bài. Đường API của chat không chạm tới bài của kênh và ngược lại (404).
- Đến giờ, bài đi qua đúng lệnh đăng bài hoặc trả lời của người viết. Vì thế quyền vào kênh, lưu trữ, kiểm duyệt, DLP, rào chắn thông tin và @nhắc
  được xét ở lúc gửi, không phải lúc hẹn. Lúc hẹn cũng xét một lần để từ chối sớm điều chắc chắn không gửi được; DLP chỉ xét lúc gửi.
- Gửi đúng một lần khi có nhiều máy chủ: khoá dòng `FOR UPDATE SKIP LOCKED` và một `client_message_id` cố định. Máy chủ dừng giữa chừng thì lần sau thấy
  bài đã có và chỉ đánh dấu đã gửi, kể cả khi người viết đã rời nhóm.
- Bài không gửi được giữ lại với mã lỗi; người viết nhận `chat.scheduled.failed` và đọc lý do bằng ngôn ngữ của mình. Người đã mất quyền xem kênh
  vẫn thấy bài của mình trên danh sách nhóm nhưng không thấy tên nhóm, tên kênh.
- Tệp của bài đang chờ không bị dọn như tệp tải lên bỏ quên.
- Đăng nhiều kênh cùng lúc không hẹn giờ được: mỗi kênh có luật riêng, một nửa có thể bị từ chối khi người viết không còn ở đó để quyết định.
## D150. Chuyển và sao chép tệp, thư mục của kênh (2026-12-26, T-988, BUG-307)

- Không có bảng hay cột mới. `POST /api/v1/files/transfer` nhận tối đa 100 mục và làm trong 15 giây; mục chưa kịp trả về `Pending` để web gửi lại. Web gửi
  từng đợt 25 mục nên lượng lớn không hết giờ, dừng được giữa chừng, và mỗi mục có kết quả riêng.
- Chuyển thư mục trong cùng kênh chỉ đổi thư mục cha. Sang kênh khác, hoặc sao chép, thì dựng lại cây thư mục ở đích rồi trả về danh sách tệp để gửi tiếp;
  sau đó `POST /api/v1/files/transfer/empty-folders` xoá thư mục nguồn đã rỗng. Tệp nào không đi được thì ở lại cùng thư mục của nó. Tối đa 5000 tệp mỗi thư mục.
- Trùng tên: `Ask` để nguyên và báo trùng, `KeepBoth` đặt "Kế hoạch (1).docx". Không có "thay thế": lịch sử phiên bản của hai tệp khác nhau sẽ lẫn vào nhau.
- Chuyển giữ nguyên dòng dữ liệu: mã tệp, phiên bản, mục yêu thích, ngày tạo (nên thời hạn lưu giữ không tính lại). Sao chép chép dữ liệu thật trong
  kho, nên xoá bản gốc không ảnh hưởng.
- Quyền: đọc được kênh nguồn, đăng được ở kênh đích; chuyển thì cả hai kênh phải chưa lưu trữ. Tệp gửi trong bài đi theo bài (`file_in_post`).
- Tuân thủ: chuyển sang nhóm khác bị từ chối (`file_kept`) khi nhóm nguồn đang bị giữ pháp lý hoặc có chính sách lưu giữ mà nhóm đích không có, vì các quy
  tắc đó tính theo nhóm. SharePoint giữ một bản ở kho riêng; ở đây chọn không cho đi. Nhãn độ nhạy cấm chuyển tiếp thì tệp không rời nhóm. Rào cản thông tin
  xét mọi người đọc kênh đích. DLP xét khi đổi kênh; muốn nêu lý do thì gửi tệp trong một bài. Chuyển và sao chép khác kênh ghi nhật ký kiểm tra.
- BUG-307: thêm hoặc khôi phục phiên bản, đổi tên, xoá, sửa mô tả tệp trong kênh hay nhóm đã lưu trữ nay bị từ chối như các thay đổi khác.
## D152. Chương trình họp soạn khi đặt lịch (2026-12-26, T-991)

- **Chính là ghi chú chung của cuộc họp** (`meeting.notes`, D144), không có bảng hay cột mới. `POST /meetings` nhận `agendaHtml` và ghi ghi chú trong cùng lần lưu
  với cuộc họp, lời mời và hàng đợi thư; huỷ khi đang đặt thì chưa có gì được gửi đi. `PUT /meetings/{id}` nhận thêm `agendaVersion`: có người vừa lưu ghi chú
  thì cả lần sửa bị từ chối (`note_changed`), giờ họp không đổi và không ai nhận thư. Chỉ khác dấu trong danh sách việc thì web tự ghép rồi gửi lại.
- Cả chuỗi dùng chung một trang ghi chú, nên sửa riêng một buổi không có ô này.
- **Ai nhận trong thư:** chỉ tài khoản đang hoạt động của tổ chức, tức người mở được ghi chú. Người mời bằng địa chỉ email và người của tổ chức khác nhận thư như
  trước, không có chương trình và không có liên kết (tài liệu của Microsoft: "External attendees won't be able to access or edit meeting notes."). Webinar và
  town hall không gửi, vì ghi chú ở đó là của ban tổ chức.
- Cuộc họp "ngăn sao chép" (T-595, kể cả do nhãn hoặc mẫu đặt) chỉ gửi liên kết. Ẩn tên người dự thì chỉ nhắc được người tổ chức và người trình bày, như D144.
- Thư mang ghi chú **tại lúc gửi đi**. Sửa ghi chú sau đó không gửi thư; lần cập nhật cuộc họp kế tiếp mang bản mới.
- Tối đa khoảng 2.000 ký tự, cắt ở chỗ hết từ, kèm câu "còn tiếp" và liên kết `/calendar?notes=…`. Phần này nằm dưới thông tin tham gia để nút vào họp không bị đẩy
  xuống. Dấu của danh sách việc thành ☑/☐, lời nhắc thành chữ. Bản chữ thường và mô tả trong tệp lịch dùng cùng nội dung.
- Nhắc tên báo một lần, cùng giao dịch tạo cuộc họp; người vừa được mời trong chính lần gửi đó cũng nhắc được.
## D151. Làm sáng và làm mịn hình của mình (2026-12-26, T-989)

- **Đường đi của hình.** Camera → `MediaStreamTrackProcessor` → worker → `MediaStreamTrackGenerator` → cuộc gọi. Khung hình do camera đẩy tới, không theo
  hẹn giờ hay `requestAnimationFrame`, nên về lý thuyết không đứng khi thẻ cuộc họp ở nền (chưa đo). Chỉ Chromium có đủ hai API này; trình duyệt khác không hiện hai ô.
  Không chọn canvas trong trang: thẻ ở nền thì hình người khác thấy sẽ đứng.
- **Tính trên chính các mặt phẳng Y, U, V của camera, bằng CPU.** Bản đầu dùng WebGL: đúng hình nhưng máy không có card đồ hoạ chỉ còn 4–7 khung/giây, và màu phải đổi
  sang RGB rồi đổi lại. Bản này khoảng 21 ms CPU một khung 1280×720; đo với camera giả trong cuộc gọi thật qua CallLab: người nhận thấy 30 khung/giây khi tắt và 30 khi bật cả hai (máy đang bận nặng thì cả hai đều tụt).
- **Làm sáng.** Đo độ sáng ở 32×18 điểm, giữa khung nặng gấp ba mép, 8 khung một lần, đổi từ từ để hình không nháy. Dưới 0,42 thì nâng bằng đường cong mũ (mũ
  nhỏ nhất 0,5); đủ sáng thì khung gốc đi thẳng. Màu tăng theo độ sáng để hình không xám.
- **Làm mịn.** Bộ lọc có dẫn (guided filter) trên kênh sáng, hệ số tính ở nửa cỡ. Mức mịn theo độ sáng tại chỗ, nên da sẫm và da sáng được xử lý như nhau. Áp cho cả khung hình:
  tìm khuôn mặt cần mô hình học máy (ngoài phạm vi, như T-302).
- **Không ghép với nền mờ, nền ảo**: BlueChat không có hai thứ đó (T-302), nên không có đường xử lý nào để dùng chung.
- **Lỗi thì gửi hình gốc.** Worker hỏng, định dạng lạ, camera đổi: cuộc gọi quay về track của camera. Tắt cả hai thì không có worker nào chạy.
## Bảng từ dùng chung trong giao diện (2026-12-26, T-992)

Áp dụng cho `web/src/i18n/locales/{en,vi}.json` và `src/BlueChat.Infrastructure/Localization/Resources/{en,vi}.json`. Thêm chữ mới thì dùng đúng từ ở đây;
`web/src/conventions.test.ts` chặn các cách viết đã bỏ. Tiếng Anh viết theo kiểu Anh (organisation, organiser, colour, favourite); "email", không "e-mail".

| Tiếng Anh | Tiếng Việt | Không dùng |
|---|---|---|
| Chat (mục trên thanh ứng dụng, tab đầu của một chat) | Trò chuyện | |
| a chat, group chat, meeting chat | chat, chat nhóm, chat cuộc họp | cuộc trò chuyện, hội thoại, nhóm chat; "conversation" |
| 1-on-1 | 1-1 | 1:1, một-một |
| team, team owner | nhóm, chủ nhóm | chủ sở hữu |
| channel, private channel | kênh, kênh riêng tư | kênh riêng |
| post, reply, thread | bài đăng, trả lời, luồng | phản hồi, chuỗi (chuỗi chỉ dùng cho họp lặp lại) |
| tab / card / tag / sensitivity label | tab / thẻ / nhãn / nhãn độ nhạy | thẻ cho tab hay nhãn |
| reaction, emoji, sticker | cảm xúc, emoji, sticker | biểu cảm, nhãn dán |
| mention | nhắc tới | nhắc đến |
| mute a chat or channel | tắt thông báo, bật thông báo | tắt tiếng |
| mute, unmute (trong cuộc gọi); microphone | tắt micro, bật micro; micro | tắt tiếng, micrô, mic |
| banner (thông báo nổi) / banner image (sự kiện) | thông báo bật lên / ảnh bìa | biểu ngữ, banner |
| Activity | Hoạt động | "feed" |
| moderation, moderator | kiểm duyệt, người kiểm duyệt | điều tiết |
| meeting, occurrence, series | cuộc họp, buổi, chuỗi | lần họp |
| organiser, co-organiser, presenter, attendee, guest | người tổ chức, đồng tổ chức, người trình bày, người dự, khách | khán giả |
| lobby, green room, breakout room | phòng chờ, phòng chuẩn bị, phòng nhóm | phòng xanh, phòng nhóm nhỏ |
| Q&A | Hỏi đáp | Hỏi & Đáp |
| webinar, town hall | webinar, họp toàn thể (một buổi: buổi họp toàn thể) | hội thảo trực tuyến; để nguyên "town hall" |
| tentative (câu trả lời / tình trạng lịch) | Có thể / Chưa chắc | dự kiến |
| meeting theme (hình ảnh của tổ chức) | giao diện cuộc họp | chủ đề cuộc họp (dễ nhầm với nội dung họp) |
| hold / park a call | giữ máy / cho vào chỗ chờ | park |
| information barrier | rào chắn thông tin | rào |
| link, menu, organisation | liên kết, menu, tổ chức | link, trình đơn |
| optional | không bắt buộc | tuỳ chọn |

- Chính tả: xoá, khoá, hoá, huỷ, tuỳ, uỷ.
- Báo lỗi: câu đầu nói việc gì không được, câu sau nói làm gì tiếp ("Hãy thử lại.", "Hãy tải lại trang rồi thử lại.", "Hãy kiểm tra quyền của trình duyệt cho trang này."). Có dấu chấm cuối câu.
- Tiếng Anh có số đếm thì viết đủ số ít và số nhiều bằng `{count, plural, one {…} other {…}}`. Chữ của máy chủ không có số nhiều: viết "Tên việc: {0}".
## D154. Liên kết cuộc họp mang bí mật riêng (2026-12-26, T-1000, BUG-336, BUG-337, BUG-338)

- **Dạng**: `/meet/{mã 12 số}#k={bí mật}`, bí mật 32 chữ và số (khoảng 190 bit), không có `-` hay `_` để phần mềm thư không cắt liên kết. Phần
  sau `#` không được gửi tới máy chủ nào, nên không có trong log của proxy, log API hay Referer. Trang lấy nó ra và xoá khỏi thanh địa chỉ trước khi
  ứng dụng chạy, giữ trong `sessionStorage` của thẻ (qua được đăng nhập và tải lại), gửi trong thân POST. **Còn hở**: trình duyệt có thể đã ghi địa
  chỉ đầu tiên vào lịch sử của chính người mở; ai có thư mời hay liên kết thì dùng được, như với mật mã.
- **Chỉ thay việc nhập mật mã.** Kiểm khoá họp, danh sách bị từ chối, phòng chờ, chính sách khách ẩn danh, đồng ý ghi hình, CAPTCHA, xác minh email
  và ranh giới tổ chức chạy sau đó, không đổi. So sánh bằng thời gian cố định trên SHA-256.
- **Lưu**: cột `link_hash` (SHA-256) để kiểm, `sealed_join` (mật mã + bí mật, Data Protection, mục đích gắn với id cuộc họp) để hiện lại. Khoá
  nằm trong Valkey, nên chỉ có bản sao CSDL thì không dựng lại được liên kết. Mất khoá: liên kết đã gửi vẫn dùng (so bằng băm), nhưng không hiện lại
  được cho tới khi đổi. Mật mã không còn nằm chờ dạng rõ trong hàng đợi thư: đọc lúc gửi, chỉ cho người còn được mời, không có trong thư huỷ.
- **Ai nhận**: người tổ chức, đồng tổ chức được mã, mật mã, liên kết và quyền đổi; người được mời được liên kết, trừ khi tắt chuyển tiếp lời mời;
  người khác thấy được cuộc họp chỉ nhận liên kết thường. Webinar (sẽ bỏ qua đăng ký), town hall, phòng nhóm và họp ngay trong kênh không có bí mật.
- **Đổi** thay cả mã, mật mã và bí mật, gửi lời mời cập nhật, ghi nhật ký `meeting.link_renewed` không kèm giá trị. Người đang họp ở lại; khách không
  tài khoản bị rớt cần liên kết mới.
- **Cuộc họp có từ trước**: mật mã cũ còn dùng; liên kết được tạo khi cần lần đầu; mật mã không hiện lại được (chỉ có băm) cho tới khi đổi.
- **Giới hạn**: liên kết sai chỉ đếm theo địa chỉ, không đếm cho cuộc họp, vì bí mật không đoán được và liên kết cũ không nên khoá cuộc họp với người
  khác. Người đã đăng nhập: 10 mật mã sai trong 15 phút.

## D149. Bài đăng chỉ cho người viết và người điều tiết trả lời (2026-12-26, T-987)
- Lưu ở bài (`conversations.replies_limited`), chọn lúc đăng và không đổi sau đó. Mọi câu trả lời trong kênh đều đi qua một lệnh nên luật chỉ đặt ở đó;
  bài hẹn giờ xét thêm một lần lúc hẹn để từ chối sớm.
- Được trả lời: người viết bài, chủ nhóm, người điều tiết ghi trong kênh (kể cả khi kênh chưa bật điều tiết), và chủ kênh của kênh riêng tư hoặc dùng chung.
  Luật này chỉ siết thêm: kênh đã khoá trả lời thì người viết bài cũng không trả lời được.
- Quy trình trả lời thay chủ của nó nên có đúng quyền của người đó. Bot và webhook đi là người viết riêng dù tin lưu dưới tên người thêm nó: chỉ trả lời
  được dưới bài của chính nó. Nếu không, nhắc một webhook do chủ nhóm tạo sẽ là đường vòng qua luật.
- Thư gửi tới kênh và tin chuyển tiếp luôn thành bài mới nên không liên quan.

## D156. Nhóm chat của nhóm cộng tác BlueID (2026-12-27, P-CHAT-24)

- Mỗi nhóm `type = COLLABORATION` của BlueID (hợp đồng 1.84, 8.7) có đúng một nhóm trong BlueChat, tạo khi đồng bộ danh bạ thấy nhóm lần đầu, nhận
  ra nhau bằng id nhóm (duy nhất trong tổ chức, kể cả nhóm đã xoá). Nhóm bảo mật và nhóm phân phối không có nhóm chat.
- **Nhóm trong danh bạ quyết định** tên, riêng tư/công khai, thành viên và chủ nhóm. Sửa những thứ đó trong BlueChat bị từ chối với
  `team_managed_by_group`: thêm, xoá, đổi vai trò, rời, mời khách, mã và liên kết tham gia, xoá, khôi phục từ trang quản trị. Kênh, bài, mô tả, ảnh,
  quyền của thành viên và lưu trữ vẫn do chủ nhóm làm.
- Chủ nhóm không có trong `groups/delta` nên đọc riêng ở `GET groups/{id}/owners`, chỉ khi nhóm có đổi. Đọc lỗi thì giữ chủ nhóm cũ, lượt sau đọc
  lại. Chủ nhóm luôn ở trong nhóm chat dù không nằm trong danh sách thành viên. Khách luôn là khách, kể cả khi làm chủ nhóm ở BlueID.
- Xoá nhóm ở BlueID thì nhóm chat ẩn đi, dữ liệu giữ nguyên; khôi phục nhóm thì đúng nhóm chat đó trở lại.
- Các nhóm này không hết hạn theo chính sách của BlueChat, không hiện trong danh sách nhóm để tham gia, và không nằm trong bước bàn giao, gỡ
  thành viên của BlueAdmin (BlueID làm việc đó). Chính sách riêng tư của nhãn không đổi được nhóm này.
- Người đang bị khoá không ở trong nhóm chat, được thêm lại khi mở khoá (cả vào kênh riêng tư, D157). Chưa báo trong mục Hoạt động
  khi được thêm qua danh bạ.
- BlueAdmin (hợp đồng 5.4 và 10.6): `GET /blueadmin/v1/groups/{id}` trả `state` (`PENDING`, `PROVISIONED`, `CLOSED`) và liên kết mở nhóm chat; báo
  cáo `groupActivity` có một dòng mỗi nhóm chưa xoá: ngày cuối có người viết, số tin trong kênh, số người viết trong kỳ.

## D157. Khách trong nhóm cộng tác theo thiết lập chung của tổ chức (2026-12-27, hợp đồng BlueID 1.89)

- Tổ chức tắt quyền của khách ở mọi nhóm cộng tác thì khách ra khỏi các nhóm chat tương ứng: không thấy nhóm, không đọc được bài, tệp. Ở BlueID họ vẫn
  là thành viên, nên bật lại là vào lại ngay, cả các kênh riêng tư và thẻ nhắc tên đã có (người được mở khoá cũng vậy). Ai bị gỡ khỏi nhóm
  rồi được thêm lại thì phải được thêm lại vào kênh riêng tư, như Teams.
- Quyết theo `guestAccess` của từng nhóm, không theo `allowGuests` (chỉ nói có thêm khách mới được không). BlueID cũ hơn 1.89 không trả trường này: khách
  được xem.
- Thiết lập đổi mà không nhóm nào đổi, nên không có trong `groups/delta`: mỗi lượt đồng bộ đọc lại danh sách nhóm cộng tác, sự kiện
  `tenant.collaboration_groups_changed` gọi một lượt ngay. Không đọc được thì giữ kết quả lần trước.

## D158. Tua lại khi town hall đang phát (T-1020, 2026-12-27)

- Nguồn: Microsoft Support "Attend a town hall in Microsoft Teams" (không ghi ngày, đọc 2026-12-27): "Rewind to previous moments during a town hall
  or watch from the beginning if you join after it starts."; rê chuột hiện thanh tiến độ, chọn một điểm để xem từ đó, "Watch Live" để về trực tiếp;
  "Reactions and hand raising are only available when the event is live."; "The event chat and Q&A will always reflect live activity." Trang không
  nêu điều kiện về ghi hình hay giới hạn tua lui bao xa.
- Người tua lại không được thấy nhiều hơn người xem trực tiếp. Vì vậy không dùng bản ghi thường (chép mọi luồng, cả người chưa lên hình): nút media
  có đầu ghi thứ hai cho vé `Record | AsAudience`, lọc ngay tại nút bằng đúng luật của khán giả (T-334): camera của người trên sân khấu đang được đưa
  lên hình, màn hình chia sẻ đã được đưa lên, tiếng của mọi người trên sân khấu trừ người bị người tổ chức tắt tiếng. Gói không qua luật thì không rời nút.
  Tin `stage` cho biết camera của ai đang hiện, để trình phát không giữ khung hình cuối của người đã xuống. Chạy song song với bản ghi thường.
- Lát 1 (xong): đầu ghi ở nút media, `ModerationTests.cs`. Chưa ai gọi tới, nên người dùng chưa thấy gì.
- Lát 2 (xong): bộ ghi (`RewindJob`, lệnh có `PartSeconds`) cắt thành đoạn, mỗi đoạn là một bản ghi nhỏ tự đủ (`part-N/`), tải lên ngay khi đoạn kết
  thúc rồi ghi tên vào `index.json`; đoạn sau bắt đầu bằng trạng thái đang có (ai trên màn hình, ai chia sẻ, ai nói). Dừng, sự kiện hết hay đứt kết nối
  thì xoá mọi tệp, mục lục trước. Không lưu đoạn nào vào cơ sở dữ liệu. `RecorderJobTests.cs`.
- Lát 3 (xong): bảng `chat.rewinds` (một dòng cho mỗi lần sự kiện phát), `Rewinds.cs`: bắt đầu cùng sự kiện, vòng quét 5 giây bắt đầu bù khi phòng mở
  sau hoặc lúc đó chưa có bộ ghi; dừng khi khởi động lại hay kết thúc. Bộ ghi tự xoá tệp; sau 2 phút còn gì thì Api xoá theo mục lục rồi xoá dòng.
  Đọc: `calls/{id}/rewind` và `guest/calls/{id}/rewind`, chỉ người đang ở trong sự kiện và chỉ khi đang phát. Chính sách `recordingForTownhall` tắt thì
  không giữ (BlueChat chọn chặt hơn: trang của Microsoft không nói).
- Lát 4 (xong): `Rewind.tsx`: thanh tiến độ và trình phát từng đoạn, tải trước đoạn kế, giữ hình cuối khi chuyển đoạn. Tệp tải bằng `fetch` vì thẻ
  media không gửi được mã khách. Người trình bày được báo ở phòng chuẩn bị. Cần tiến trình ghi hình đang chạy; không có thì không có thanh tua.

## D159. Ghi chú viết cùng lúc: ghép ba bên ở máy người viết (T-1041, 2026-12-31)

- **Vấn đề:** ghi chú của cuộc họp, chat nhóm và kênh chỉ chống ghi đè: ai lưu sau thì bị từ chối (`note_changed`) và phải tải lại.
- **Chọn:** giữ nguyên API và bảng. Khung soạn tự lưu khoảng 2 giây một lần, mỗi lần nêu phiên bản nó bắt đầu từ đó. Có phiên bản mới của
  người khác thì khung soạn tính thay đổi giữa phiên bản chung và phiên bản mới, rồi làm lại đúng thay đổi đó trong bài đang viết
  (`web/src/modules/chat/noteMerge.ts`, bộ so sánh có sẵn trong ProseMirror). Máy chủ vẫn nhận từng lần lưu một nên mọi người về cùng một trang.
- **Khi đụng nhau:** không bao giờ bỏ chữ đang viết. Hai người cùng sửa một chỗ thì chữ của mình đứng trước, của người kia theo sau; người kia
  xoá đoạn mình đang sửa thì đoạn đó ở lại. Định dạng, tiêu đề và dấu tích của mục việc ghép riêng, không đụng tới chữ.
- **Không chọn CRDT (Yjs):** phải thêm thư viện, thêm kênh truyền riêng và lưu thêm trạng thái nhị phân cạnh HTML, trong khi bộ lọc HTML,
  @nhắc và dấu tích (T-982) đều dựa vào HTML ở máy chủ. Đổi lại, chữ người khác hiện theo lần lưu, và chưa có con trỏ của họ.
- **Giới hạn:** một lần lưu đang trên đường mà trang bị đóng đúng lúc đó thì chữ gõ sau lần lưu ấy (dưới 2 giây) có thể mất.
