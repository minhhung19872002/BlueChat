# 09 — Giấy phép thành phần (Component licences)

Mọi gói NuGet/npm và image chạy thật phải có trong bảng này trước khi dùng.

## Thư viện hệ thống gọi qua P/Invoke

| Thành phần | Phiên bản | Giấy phép | Dùng cho |
|---|---|---|---|
| OpenSSL (libssl, libcrypto) của hệ điều hành | ≥ 3.0 (đã thử 3.0.13, 3.2.3) | Apache-2.0 | Chỉ bắt tay DTLS và xuất khoá SRTP (docs/00 Z3). Bản cài Windows phải kèm DLL OpenSSL 3.x chính thức |

## Gói .NET

| Gói | Phiên bản | Giấy phép | Dùng ở |
|---|---|---|---|
| Microsoft.NET.Test.Sdk | 18.12.0 | MIT | kiểm thử |
| xunit, xunit.runner.visualstudio | 2.9.3 / 3.1.5 | Apache-2.0 | kiểm thử |
| FluentAssertions | 7.2.0 | Apache-2.0 (bản 7.x; không nâng lên 8 thương mại) | kiểm thử |

## Chỉ dùng trong kiểm thử (không có trong image chạy thật)

| Thành phần | Phiên bản | Giấy phép |
|---|---|---|
| Playwright (npm) | 1.65.1 | Apache-2.0 |
| Pion WebRTC (Go) | v4.2.29 | MIT |
| Pion rtp / rtcp / interceptor (Go) | v1.10.6 / v1.2.20 / v0.1.51 | MIT |
| Pion TURN (Go) | v4.1.4 | MIT |
| pylibsrtp (libsrtp) | 1.1.0 | BSD-3-Clause |
| Playwright image (WebKit trên Linux) | `mcr.microsoft.com/playwright:v1.65.1-noble` | Apache-2.0 |
| aiortc (Python) | 1.16.0 | BSD-3-Clause |
| coturn (Debian bookworm) | 4.6.1 | BSD-3-Clause |
| tshark / Wireshark (Debian bookworm) | 4.0.17 | GPL-2.0 |
| iproute2 (tc netem) | 6.1.0 | GPL-2.0 |
| netshoot (tc, socat cho rig netem cuộc gọi) | `nicolaka/netshoot:v0.13` | Apache-2.0 |

## Gói .NET của Phase 1 (máy chủ)

| Gói | Phiên bản | Giấy phép | Dùng ở |
|---|---|---|---|
| Microsoft.EntityFrameworkCore, Microsoft.EntityFrameworkCore.Relational, Microsoft.EntityFrameworkCore.Design | 10.0.16 | MIT | ORM |
| Npgsql, Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL License | Trình điều khiển PostgreSQL |
| EFCore.NamingConventions | 10.0.1 | Apache-2.0 | snake_case |
| MediatR | 12.5.0 | Apache-2.0 (bản 12.x; không nâng ≥ 13 thương mại) | CQRS |
| FluentValidation, FluentValidation.DependencyInjectionExtensions | 12.2.0 | Apache-2.0 | Kiểm dữ liệu vào |
| Serilog.AspNetCore, Serilog.Sinks.File | 10.0.0 / 7.0.0 | Apache-2.0 | Log JSON |
| StackExchange.Redis | 3.4.35 | MIT | Máy khách Valkey |
| BlueID.AspNetCore | 1.18.1 | Nội bộ (sản phẩm Blue, cùng chủ sở hữu; không phát hành công khai) | Kiểm thẻ BlueID theo hợp đồng 1.18, sự kiện thu hồi, danh bạ. Lấy từ GitHub Packages của chủ kho (`nuget.config`, token `GITHUB_PACKAGES_TOKEN`) |
| Microsoft.AspNetCore.Authentication.JwtBearer | 10.0.16 | MIT | Kiểm token BlueID |
| Microsoft.AspNetCore.Authentication.OpenIdConnect | 10.0.16 | MIT | Đăng nhập web qua API (BFF, docs/00 D32) |
| Microsoft.AspNetCore.DataProtection.StackExchangeRedis | 10.0.16 | MIT | Khoá Data Protection dùng chung giữa các nút API/Gateway (cookie phiên) |
| Microsoft.AspNetCore.SignalR.StackExchangeRedis | 10.0.16 | MIT | Backplane SignalR qua Valkey |
| Microsoft.Bcl.Cryptography | 10.0.16 | MIT | Gói gián tiếp (qua Microsoft.IdentityModel.Tokens), ghim bản có bản vá CVE-2026-128145 |
| Swashbuckle.AspNetCore | 10.3.1 | MIT | OpenAPI (chỉ môi trường phát triển) |
| HtmlSanitizer | 11.0.74 | MIT | Lọc HTML thân tin nhắn trên máy chủ (spec §1, thư viện bảo mật) |
| AngleSharp, AngleSharp.Css (phụ thuộc của HtmlSanitizer) | 1.11.0 / 1.6.0 | MIT | Bộ phân tích HTML/CSS cho HtmlSanitizer |
| Testcontainers, Testcontainers.PostgreSql | 4.17.0 | MIT | kiểm thử (image `postgres:16.16-alpine`, `postgres:16-alpine`, `valkey/valkey:8.1.12-alpine3.24`) |
| Microsoft.AspNetCore.Mvc.Testing, Microsoft.AspNetCore.SignalR.Client | 10.0.16 | MIT | kiểm thử |

## Gói .NET của ứng dụng desktop (Phase 13)

| Gói | Phiên bản | Giấy phép | Dùng ở |
|---|---|---|---|
| Microsoft.Web.WebView2 | 1.0.4370.26 | BSD-3-Clause (WebView2 SDK của Microsoft) | Khung web của ứng dụng Windows (đặc tả Phase 13 ghi rõ WebView2); trình duyệt dùng chung là WebView2 Runtime có sẵn trên Windows 10/11 |

## Gói npm của web (`web/package.json`)

| Gói | Phiên bản | Giấy phép | Dùng ở |
|---|---|---|---|
| react, react-dom | 18.3.1 | MIT | Giao diện |
| antd, @ant-design/icons | 5.29.3 / 5.6.1 | MIT | Thành phần giao diện |
| @tanstack/react-query | 5.108.3 | MIT | Tải và đệm dữ liệu |
| zustand | 5.1.0 | MIT | Trạng thái phiên |
| react-router-dom | 7.18.7 | MIT | Điều hướng |
| i18next, react-i18next, i18next-icu | 27.2.4 / 18.0.3 / 2.7.1 | MIT | Đa ngôn ngữ |
| intl-messageformat | 12.2.1 | BSD-3-Clause | Định dạng ICU cho i18next-icu |
| @microsoft/signalr | 11.0.0 | MIT | Kết nối Gateway |
| @tiptap/core, @tiptap/react, @tiptap/pm, @tiptap/starter-kit, @tiptap/extension-mention, @tiptap/extension-text-style, @tiptap/extension-table, @tiptap/extension-code-block-lowlight, @tiptap/extension-placeholder, @tiptap/suggestion | 3.35.1 | MIT | Khung soạn tin (spec §1: TipTap lõi MIT) |
| lowlight | 3.3.0 | MIT | Tô màu cú pháp khi soạn |
| highlight.js | 11.12.0 | BSD-3-Clause | Tô màu cú pháp khi hiển thị |
| dompurify | 3.5.0 | MPL-2.0 OR Apache-2.0 (dùng theo Apache-2.0) | Lọc HTML trong trình duyệt (spec §1) |
| vite, @vitejs/plugin-react | 8.3.8 / 6.3.0 | MIT | Dựng (chỉ lúc build) |
| typescript | 5.9.3 | Apache-2.0 | Biên dịch (chỉ lúc build) |
| vitest, @testing-library/react, jsdom, @playwright/test | 5.1.1 / 16.3.3 / 31.0.1 / 1.65.1 | MIT / MIT / MIT / Apache-2.0 | kiểm thử |

## Image chạy thật

| Thành phần | Phiên bản | Giấy phép | Lý do |
|---|---|---|---|
| PostgreSQL (`postgres:16.16-alpine`) | 16.16 | PostgreSQL License | CSDL |
| Valkey (`valkey/valkey:8.1.12-alpine3.24`) | 8.1.12 | BSD-3-Clause | Đệm, sự kiện, backplane |
| Garage (`dxflrs/garage:v2.5.0`) | 2.5.0 | AGPL-3.0 — chạy nguyên bản, dịch vụ riêng, không sửa (docs/00 Z5) | Kho S3 |
| Caddy (`caddy:2.10.2-alpine`) | 2.10.2 | Apache-2.0 | HTTPS |
| Dữ liệu emoji Unicode (`emoji-test.txt` 16.0) và tên tiếng Việt CLDR (`cldr-json` annotations, annotationsDerived `vi`) → `web/src/modules/chat/emojiData.json`, sinh bằng `scripts/gen-emoji-data.py` | 16.0 / CLDR hiện hành | Unicode License V3 (unicode.org/terms_of_use.html) | Danh sách, tên và từ khoá emoji cho bảng chọn |
