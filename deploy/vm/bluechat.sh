#!/bin/sh
# BlueChat on the shared BlueStar VM: images come from GHCR (.github/workflows/images.yml), never built here; the shared proxy-caddy
# serves chat.bluestar.com.vn. Run from the repository checkout on the VM (~/BlueChat).
#   deploy/vm/bluechat.sh env              once: write deploy/.env with fresh secrets (never overwrites one)
#   deploy/vm/bluechat.sh up <version>     pull and start that version (first 8 of the commit), check health,
#                                          go back to the previous version if unhealthy
#   deploy/vm/bluechat.sh init             once, after the first `up`: Garage layout, access key, buckets
#   deploy/vm/bluechat.sh ps | logs [service] | down
set -eu

env_file=deploy/.env
export COMPOSE_PROJECT_NAME=bluechat
compose() { docker compose --env-file "$env_file" -f deploy/docker-compose.yml -f deploy/vm/docker-compose.vm.yml "$@"; }

hex() { openssl rand -hex "$1"; }

# Pull from GHCR and tag with the names the compose file uses. A throw-away docker config: the VM's ~/.docker may hold
# another app's registry login, and the packages of this public repository are public.
pull() {
  cfg=$(mktemp -d)
  for image in server web; do
    docker --config "$cfg" pull -q "ghcr.io/minhhung19872002/bluechat-$image:$1"
    docker tag "ghcr.io/minhhung19872002/bluechat-$image:$1" "bluechat/$image:$1"
  done
  rm -rf "$cfg"
}

write_env() {
  [ -f "$env_file" ] && { echo "$env_file exists; not overwritten" >&2; exit 2; }
  umask 077
  cat > "$env_file" <<EOF
BC_VERSION=
BC_WEB_HOST=chat.bluestar.com.vn
BC_WEB_HOSTS=chat.bluestar.com.vn
BC_TLS=internal
BC_DB_USER=bluechat
BC_DB_PASSWORD=$(hex 24)
BC_S3_ACCESS_KEY=GK$(hex 12)
BC_S3_SECRET_KEY=$(hex 32)
BC_S3_RPC_SECRET=$(hex 32)
BC_S3_ADMIN_TOKEN=$(hex 24)
BC_BLUEID_AUTHORITY=https://id.bluestar.com.vn
BC_BLUEID_RESOURCE=https://api.chat.bluestar.com.vn
BC_BLUEID_CLIENT_ID=bluechat
BC_BLUEID_KEY_FILE=/run/secrets/bluechat.key.pem
BC_BLUEID_KEY_ID=bluechat-1
BC_BOOTSTRAP_ADMINS=admin@bluestar.com.vn
BC_MEDIA_PUBLIC_IP=14.225.83.93
BC_MEDIA_PORT=50000
EOF
  echo "wrote $env_file"
}

# Every deploy brings two images; only the one running and the one to go back to are kept. Only BlueChat's own names are looked at, and
# docker refuses to remove an image a container still uses.
prune() {
  docker images --format '{{.Repository}}:{{.Tag}}' | grep -E '^(ghcr\.io/minhhung19872002/bluechat-|bluechat/)(server|web):' \
    | grep -vE ":($1|${2:-$1})\$" | while read -r image; do docker rmi "$image" >/dev/null 2>&1 || true; done
}

healthy() {
  for _ in $(seq 1 60); do
    if compose exec -T api /usr/local/bin/bluechat healthcheck >/dev/null 2>&1; then
      return 0
    fi
    sleep 2
  done
  return 1
}

main() {
  case "${1:-}" in
    env) write_env; exit 0 ;;
  esac
  [ -f "$env_file" ] || { echo "$env_file is missing: run '$0 env' first" >&2; exit 2; }
  case "${1:-}" in
    up)
      version="${2:?usage: $0 up <version>}"
      case "$version" in *[!0-9a-z.-]*) echo "bad version" >&2; exit 2 ;; esac
      pull "$version"
      previous=$(grep '^BC_VERSION=' "$env_file" | cut -d= -f2-)
      sed -i "s/^BC_VERSION=.*/BC_VERSION=$version/" "$env_file"
      compose up -d --no-build --remove-orphans
      if ! healthy; then
        echo "BlueChat $version is not healthy; going back to ${previous:-nothing}" >&2
        if [ -n "$previous" ]; then
          sed -i "s/^BC_VERSION=.*/BC_VERSION=$previous/" "$env_file"
          compose up -d --no-build
        fi
        exit 1
      fi
      prune "$version" "$previous"
      echo "BlueChat $version is up (previous: ${previous:-none})."
      ;;
    init)
      compose up -d --no-build garage
      sh scripts/s3-init.sh deploy/docker-compose.yml "$env_file"
      ;;
    ps) compose ps ;;
    logs) shift; compose logs --tail 200 "$@" ;;
    down) compose down ;;
    *) sed -n '2,9p' "$0" >&2; exit 2 ;;
  esac
}

main "$@"
