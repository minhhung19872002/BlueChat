#!/bin/sh
# Initialise a single-node Garage S3: layout, access key, buckets (spec §0.1). Idempotent: safe to run again.
#   scripts/s3-init.sh [compose-file] [env-file]   (defaults: deploy/docker-compose.yml, deploy/.env)
# The compose project is the file's "name:" (bluechat). For another stack, e.g. an isolated verification run, set
# COMPOSE_PROJECT_NAME first, or this initialises the default stack instead.
set -eu

BUCKETS="bc-files bc-recordings bc-exports bc-backups"

main() {
  compose_file="${1:-deploy/docker-compose.yml}"
  env_file="${2:-deploy/.env}"
  value() { grep "^$1=" "$env_file" | cut -d= -f2-; }
  access_key=$(value BC_S3_ACCESS_KEY)
  secret_key=$(value BC_S3_SECRET_KEY)
  compose="docker compose -f $compose_file --env-file $env_file"
  # Git Bash would turn the container path /garage into a Windows path: disable conversion for this command only.
  garage() { MSYS_NO_PATHCONV=1 $compose exec -T garage /garage "$@"; }

  node_id=""
  for _ in $(seq 1 30); do
    node_id=$(garage status 2>/dev/null | awk '/^[0-9a-f]{16}/ {print $1; exit}') || true
    [ -n "$node_id" ] && break
    sleep 2 2>/dev/null || true
  done
  if [ -z "$node_id" ]; then
    echo "Garage node not found; is the garage service running?" >&2
    exit 1
  fi

  if garage layout show 2>/dev/null | grep -q "No nodes currently have a role"; then
    garage layout assign -z dc1 -c 10G "$node_id"
    garage layout apply --version 1
  fi

  if ! garage key info "$access_key" >/dev/null 2>&1; then
    garage key import --yes -n bluechat "$access_key" "$secret_key"
  fi

  for bucket in $BUCKETS; do
    garage bucket info "$bucket" >/dev/null 2>&1 || garage bucket create "$bucket"
    garage bucket allow --read --write --owner "$bucket" --key "$access_key" >/dev/null
  done
  echo "S3 ready: buckets $BUCKETS"
}

main "$@"
