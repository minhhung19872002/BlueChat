#!/bin/sh
# Restore a backup made by scripts/backup.sh (docs/03).
#   scripts/restore.sh <backup-dir> [env-file]
# Stops the BlueChat processes, replaces the database with the dump, copies the bucket contents back, starts again.
# Destroys the current data of that installation: run it on a fresh install, or after a failure.
set -eu

RCLONE_IMAGE="rclone/rclone:1.71.2"
BUCKETS="bc-files bc-recordings bc-exports"
APPS="api gateway web caddy"

main() {
  dir="${1:?usage: restore.sh <backup-dir> [env-file]}"
  env_file="${2:-deploy/.env}"
  compose="docker compose -f ${BC_COMPOSE_FILE:-deploy/docker-compose.yml} --env-file $env_file"
  value() { grep "^$1=" "$env_file" | cut -d= -f2-; }
  abs() { (cd "$1" && (pwd -W 2>/dev/null || pwd)); } # Windows path under Git Bash for docker -v
  [ -s "$dir/bluechat.dump" ] || { echo "no bluechat.dump in $dir" >&2; exit 1; }
  started=$(date +%s)
  user=$(value BC_DB_USER)

  echo "1/4 stopping BlueChat processes"
  $compose stop $APPS >/dev/null 2>&1 || true
  $compose up -d --wait postgres valkey garage
  sh "$(dirname "$0")/s3-init.sh" "${BC_COMPOSE_FILE:-deploy/docker-compose.yml}" "$env_file"

  echo "2/4 PostgreSQL <- $dir/bluechat.dump"
  $compose exec -T postgres psql -U "$user" -d postgres -v ON_ERROR_STOP=1 \
    -c "DROP DATABASE IF EXISTS bluechat WITH (FORCE)" -c "CREATE DATABASE bluechat"
  $compose exec -T postgres pg_restore -U "$user" -d bluechat --no-owner --exit-on-error < "$dir/bluechat.dump"

  echo "3/4 S3 buckets <- $dir/s3"
  network=$($compose ps -q garage | xargs docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{$k}}{{end}}' | head -1)
  for bucket in $BUCKETS; do
    [ -d "$dir/s3/$bucket" ] || continue
    MSYS_NO_PATHCONV=1 docker run --rm --network "$network" -v "$(abs "$dir/s3"):/backup:ro" \
      -e RCLONE_CONFIG_BC_TYPE=s3 -e RCLONE_CONFIG_BC_PROVIDER=Other -e RCLONE_CONFIG_BC_ENDPOINT=http://garage:3900 \
      -e RCLONE_CONFIG_BC_REGION=garage -e RCLONE_CONFIG_BC_ACCESS_KEY_ID="$(value BC_S3_ACCESS_KEY)" \
      -e RCLONE_CONFIG_BC_SECRET_ACCESS_KEY="$(value BC_S3_SECRET_KEY)" \
      "$RCLONE_IMAGE" sync "/backup/$bucket" "bc:$bucket" --fast-list --transfers 16 --checkers 32
  done

  echo "4/4 starting BlueChat"
  $compose up -d
  echo "restored $dir in $(( $(date +%s) - started )) s"
}

main "$@"
