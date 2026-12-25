# 03 — Sao lưu và phục hồi

Phạm vi hiện tại là dữ liệu PostgreSQL và các bucket S3 có nội dung người dùng: `bc-files`,
`bc-recordings`, `bc-exports`. Garage metadata, Valkey và cache không được sao lưu: chúng được tái tạo từ cấu hình,
PostgreSQL và các object S3. Việc phục hồi thay thế toàn bộ dữ liệu hiện có của một cài đặt.

## Điều kiện

- Stack Docker Compose đang chạy và `deploy/.env` có đủ `BC_DB_*`, `BC_S3_*` và `BC_BACKUP_KEEP`.
- Máy chạy lệnh có Docker; script dùng image `rclone/rclone:1.71.2` để truy cập Garage qua mạng Compose.
- Thư mục lưu backup nằm trên storage được mã hoá, có quyền chỉ cho người vận hành, và được sao chép ra ngoài máy chủ.
  File dump và object có thể chứa dữ liệu người dùng; không đưa vào kho mã hay log CI.

## Sao lưu

```sh
scripts/backup.sh
scripts/backup.sh deploy/.env /mnt/bluechat-backups
```

Mỗi lượt tạo thư mục thời điểm UTC gồm `bluechat.dump` (PostgreSQL custom format), thư mục `s3/` và
`manifest.txt`. Script dùng `pg_dump` trước, sau đó sao chép các object; vì vậy bản sao là khôi phục được nhưng không
phải snapshot nguyên tử giữa PostgreSQL và S3. Tác vụ giữ số bản mới nhất theo `BC_BACKUP_KEEP` (mặc định 7) trong
thư mục đích. Chỉ trỏ `target-dir` vào một nơi dành riêng cho backup vì các bản cũ sẽ bị xoá theo chính sách này.

Kiểm ngay sau khi sao lưu:

```sh
test -s /mnt/bluechat-backups/<utc>/bluechat.dump
cat /mnt/bluechat-backups/<utc>/manifest.txt
```

## Phục hồi

1. Chọn một bản backup đầy đủ, kiểm `bluechat.dump` đọc được tới cuối (`docker exec -i <postgres> pg_restore -f /dev/null < bluechat.dump` trả 0; `--list` không đủ) và xác nhận cài đặt đích được phép mất dữ liệu hiện tại.
2. Nếu cần giữ trạng thái đích, sao lưu nó trước bằng lệnh ở trên.
3. Chạy:

```sh
scripts/restore.sh /mnt/bluechat-backups/<utc>
```

Script dừng API, Gateway, web và Caddy; giữ PostgreSQL, Valkey và Garage chạy; xoá và tạo lại database `bluechat`,
phục hồi dump, đồng bộ ba bucket từ backup rồi khởi động lại stack. `rclone sync` cũng xoá object chỉ có ở đích để
bucket khớp bản sao.

Sau phục hồi, kiểm `docker compose --env-file deploy/.env ps`, truy cập `/health/ready` qua hostname công khai, và
đăng nhập/lấy một file bằng tài khoản kiểm thử khi BlueID đã được cấu hình. `restore.sh` khởi động lại bằng tệp compose
trong `BC_COMPOSE_FILE` (mặc định chỉ `deploy/docker-compose.yml`): cài đặt dùng thêm overlay thì chạy lại `up -d` với đủ
các tệp sau khi phục hồi.

## Nghiệm thu (Phase 14, 2026-12-06)

Stack đầy đủ (`scripts/dev-up.sh --test --sample`: api, gateway, media, recorder, web, caddy, PostgreSQL, Valkey, Garage)
với dữ liệu mẫu của đặc tả 14.2 (docs/00 D70):

| Bước | Kết quả |
|---|---|
| Trước khi sao lưu | 232 tin, 6 nhóm, 2 tệp, 42 người, 6 cuộc họp, 2 thăm dò |
| `scripts/backup.sh deploy/.env.dev <thư mục>` | 6 s; dump 422 647 byte; `objects_bc-files=2` |
| Phá dữ liệu | xoá mọi tin, xoá mềm mọi nhóm, xoá mọi đối tượng trong `bc-files` (còn 0) |
| `scripts/restore.sh <bản sao> deploy/.env.dev` | 29 s |
| Sau khi phục hồi (khởi động lại với overlay) | 232 tin, 6 nhóm còn sống, 2 tệp, 42 người, 6 cuộc họp, 2 thăm dò; `bc-files` có lại 2 đối tượng; `/health/ready` 200 qua Caddy |
