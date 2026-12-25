#!/bin/sh
# Backup of a BlueChat installation (docs/03): PostgreSQL (pg_dump, custom format), then the S3 buckets (rclone sync).
# Keeps the newest BC_BACKUP_KEEP backups (default 7) under the target directory.
#   scripts/backup.sh [env-file] [target-dir]          (defaults: deploy/.env, ./backups)
# Order: database first, then objects, so every object a dumped row refers to is already in the bucket copy.
set -eu

RCLONE_IMAGE="rclone/rclone:1.71.2"
BUCKETS="bc-files bc-recordings bc-exports"

main() {
  env_file="${1:-deploy/.env}"
  root="${2:-backups}"
  value() { grep "^$1=" "$env_file" | cut -d= -f2-; }
  keep="${BC_BACKUP_KEEP:-$(value BC_BACKUP_KEEP)}"
  keep="${keep:-7}"
  compose="docker compose -f ${BC_COMPOSE_FILE:-deploy/docker-compose.yml} --env-file $env_file"
  abs() { (cd "$1" && (pwd -W 2>/dev/null || pwd)); } # Windows path under Git Bash for docker -v

  stamp=$(date -u +%Y%m%dT%H%M%SZ)
  dir="$root/$stamp"
  mkdir -p "$dir/s3"
  started=$(date +%s)

  echo "1/3 PostgreSQL -> $dir/bluechat.dump"
  # On a busy machine the end of the stream can be lost on its way out of the container while the command still answers 0 (BUG-243), so the
  # dump is read back to its end; "pg_restore --list" would not do, its list stands at the start of the file.
  attempt=1
  until $compose exec -T postgres pg_dump -U "$(value BC_DB_USER)" -d bluechat -Fc -Z 6 > "$dir/bluechat.dump" \
      && [ -s "$dir/bluechat.dump" ] && $compose exec -T postgres pg_restore -f /dev/null < "$dir/bluechat.dump"; do
    if [ "$attempt" -ge 3 ]; then
      echo "the database dump is not complete after $attempt attempts; no backup was made" >&2
      rm -rf "$dir"
      exit 1
    fi
    echo "the database dump is not complete, dumping again" >&2
    attempt=$((attempt + 1))
  done

  echo "2/3 S3 buckets -> $dir/s3"
  network=$($compose ps -q garage | xargs docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{end}}' | head -1)
  for bucket in $BUCKETS; do
    MSYS_NO_PATHCONV=1 docker run --rm --network "$network" -v "$(abs "$dir/s3"):/backup" \
      -e RCLONE_CONFIG_BC_TYPE=s3 -e RCLONE_CONFIG_BC_PROVIDER=Other -e RCLONE_CONFIG_BC_ENDPOINT=http://garage:3900 \
      -e RCLONE_CONFIG_BC_REGION=garage -e RCLONE_CONFIG_BC_ACCESS_KEY_ID="$(value BC_S3_ACCESS_KEY)" \
      -e RCLONE_CONFIG_BC_SECRET_ACCESS_KEY="$(value BC_S3_SECRET_KEY)" \
      "$RCLONE_IMAGE" sync "bc:$bucket" "/backup/$bucket" --fast-list --transfers 16 --checkers 32
  done

  echo "3/3 manifest"
  {
    echo "created=$stamp"
    echo "version=$(value BC_VERSION)"
    echo "seconds=$(( $(date +%s) - started ))"
    echo "dump_bytes=$(wc -c < "$dir/bluechat.dump" | tr -d ' ')"
    for bucket in $BUCKETS; do
      echo "objects_$bucket=$(find "$dir/s3/$bucket" -type f 2>/dev/null | wc -l | tr -d ' ')"
    done
  } > "$dir/manifest.txt"
  cat "$dir/manifest.txt"

  ls -1d "$root"/*/ 2>/dev/null | sort -r | tail -n +"$((keep + 1))" | while read -r old; do
    echo "removing old backup $old"
    rm -rf "$old"
  done
}

main "$@"
