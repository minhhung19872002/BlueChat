---
name: bluechat-ui-preview-check
description: Use this skill when checking BlueChat web UI by eye or in real browsers — the call/meeting screen (CallView, PreJoin, lobby, people panel, layouts, screen share), the calendar, or any web/preview page — by starting Vite on port 5391, opening web/preview.html (?call, ?call&share, ?lab) and taking Playwright screenshots, or by running tests/phase0/web-meeting-lab.mjs against CallLab. Triggers: "chụp màn hình giao diện", "xem thử bố cục", "kiểm tra bằng mắt", "chạy web client với CallLab", "web-meeting-lab", "preview.html".
---

# BlueChat UI preview check

## Khi nào dùng
- Sau khi sửa giao diện web (CSS, bố cục, khung mới): Vitest/jsdom không dàn trang, nên chồng lấn, chữ bị cắt, ô tràn chỉ thấy khi chụp màn hình (BUG-064, bố cục người nói, khung Người tham gia).
- Khi tính năng họp đi qua nút media (giơ tay, cảm xúc, nổi bật, trạng thái mic/camera, kết nối lại): chạy web client thật với nút media thật.

## Quy trình

### A. Chụp màn hình trang xem thử (không cần máy chủ)
1. `cd web && npx vite --port 5391 --strictPort` chạy nền (cổng 5173 là của BlueMail/BlueChat dev).
2. Chọn trang:
   - `preview.html` — ứng dụng với dữ liệu mẫu (Trò chuyện, Nhóm, Lịch họp, …; nhãn tiếng Việt).
   - `preview.html?call` — màn hình cuộc họp mẫu (`web/preview/CallPreview.tsx`: 6 người, giơ tay, cảm xúc, phòng chờ).
   - `preview.html?call&share` — thêm màn hình chia sẻ (canvas) và trạng thái đang trình bày.
3. Chụp bằng [scripts/shot.mjs](scripts/shot.mjs): sao chép vào `web/` (để tìm thấy `playwright`), chạy
   `node shot.mjs <URL> <tệp.png> [nút cần bấm …]`, rồi xoá bản sao. Ảnh để trong scratchpad, đọc bằng Read.
4. Sửa CSS → chụp lại cho tới khi đúng. Xoá ảnh sau khi dùng.

### A2. Kiểm cỡ màn hình (T-202)
- Vite 5391 đang chạy → `cd tests/phase0 && node layout-sizes.mjs`: chat, `?call`, `?call&share` ở 1366×768 và 375×812; báo
  phần tử vượt mép màn hình, vị trí thanh ứng dụng, nút cuối thanh cuộc gọi (rời cuộc gọi) có chạm được không. Ảnh ở
  `tests/phase0/out/layout-sizes/` (đã gitignore) — xem bằng mắt, đừng chỉ tin `all good`.
- Thêm trang mới vào mảng `pages` của script khi làm màn mới.
- Đo toàn bộ (D137): `cd tests/phase0 && node layout-all.mjs` — 10 màn × 375×812, 768×1024, 1366×768, 1920×1080 × sáng/tối (80 lần),
  báo tràn ngang, vượt mép, chữ bị cắt, khung bị đẩy ngang. `ONLY=chat,calendar SIZES=375x812` để đo hẹp. Ảnh ở `out/layout-all/`.

### C. Trình phát bản ghi với bản ghi thật
- CallLab + Vite 5391 → `node record-browsers.mjs`: ghi hai trình duyệt (một người chia sẻ màn hình), rồi mở
  `preview.html?recording=rec-1` (API giả bằng `page.route` từ tệp vừa ghi) kiểm phát đồng bộ, tua, bố cục theo sự kiện.

### B. Web client thật với nút media thật (CallLab)
1. `BC_OPENSSL_DIR="C:/Program Files/Git/mingw64/bin" dotnet run --project tools/CallLab -- --ip 127.0.0.1` chạy nền (build trước nếu sửa).
2. Vite như bước A.1.
3. `cd tests/phase0 && node web-meeting-lab.mjs` → in `ok/FAIL` từng mục, `all good` khi đạt. Chạy 2–3 lần để loại chập chờn.
4. Dừng: PowerShell `Get-Process CallLab | Stop-Process -Force`; Vite: `Get-CimInstance Win32_Process | ? CommandLine -match 'vite' | ? CommandLine -match '5391' | % { Stop-Process -Id $_.ProcessId -Force }`.

## Template / Reference
- [scripts/shot.mjs](scripts/shot.mjs) — chụp một URL, có thể bấm một chuỗi nút theo tên trước khi chụp.
- `web/preview/LabCall.tsx` — trang `?lab` mà `web-meeting-lab.mjs` mở (tham số `signal`, `ticket`, `participant`, `call`, `name`, `perm`, `lab-url`).
- `tools/CallLab` — `/ticket?call=&name=&perm=moderate|listen&user=<id N>` (CORS mở, `user` để cấp lại vé cho cùng người khi kết nối lại).

## Lưu ý / Pitfalls
- Mỗi người một trình duyệt với một âm giả khác tần số (`--use-file-for-fake-audio-capture`): cùng một âm ở hai phía thì khử vọng (AEC) xoá luôn tiếng gần, mức micro tụt dưới ngưỡng.
- Chế độ offline của Chromium (`context.setOffline`) không cắt kết nối loopback: muốn thử mất mạng thì đóng `labConnection.ws` từ trang.
- Tên nút trong `preview.html` là tiếng Việt (`Người tham gia`, `Bố cục`, `Tháng`…); `web-meeting-lab.mjs` dựa vào class/icon, không dựa vào nhãn.
- Máy dev thiếu RAM làm phép thử nhiều trình duyệt dao động (docs/00 D39): so với một lần chạy đối chứng trước khi kết luận là hồi quy.
- Không có script `lint` trong `web/`: kiểm tra là `npx tsc --noEmit -p .` và `npx vitest run`.
