#!/bin/sh
# Run BlueChat on the host against BlueID dev (BlueID docs/12), where client "bluechat" is registered with
# http://localhost:5173/signin-oidc: web (Vite) 5173, API 5180, Gateway 5181, media node 5182 (UDP/TCP 50000).
# Data: the dev stack's Postgres/Valkey/Garage (scripts/dev-up.sh). One process per call, each in its own terminal:
#   scripts/dev-blueid.sh api | gateway | media | web | recorder
# Start api first and the others once it answers: each `dotnet run` builds, and parallel builds lock each other's files.
# Needs: hosts line "127.0.0.1 id.blue.test", BlueID dev running, a BlueID clone at BC_BLUEID_REPO (default ../BlueID)
# holding deploy/dev/products/bluechat.key.pem (kid bluechat-1). Accounts: BlueID docs/12 section 5.
set -eu

main() {
  cd "$(dirname "$0")/.."
  mkdir -p .dev
  # Absolute paths in the OS's own form: dotnet run works in the project folder, and .NET on Windows reads D:/…, not /d/….
  here=$(pwd -W 2>/dev/null || pwd)
  repo=$(cd "${BC_BLUEID_REPO:-../BlueID}" && (pwd -W 2>/dev/null || pwd))
  # BlueID dev's Caddy CA, trusted only for BlueID (no certificate checks are turned off).
  if [ ! -s .dev/blueid-dev-root.crt ]; then
    MSYS_NO_PATHCONV=1 docker exec blueid-dev-caddy-1 cat /data/caddy/pki/authorities/local/root.crt > .dev/blueid-dev-root.crt
  fi

  # deploy/.env.dev is Compose syntax (unquoted spaces), so only the lines the host processes need are read.
  for name in BC_DB_CONNECTION BC_VALKEY BC_S3_ENDPOINT BC_S3_REGION BC_S3_ACCESS_KEY BC_S3_SECRET_KEY BC_BLUEID_RESOURCE \
    BC_BLUEID_CLIENT_ID BC_BOOTSTRAP_ADMINS BC_MEDIA_PUBLIC_IP; do
    value=$(grep "^$name=" deploy/.env.dev | head -1 | cut -d= -f2- | sed 's/^"//; s/"$//')
    export "$name=$value"
  done
  export BC_BLUEID_AUTHORITY=https://id.blue.test:54443
  export BC_BLUEID_KEY_FILE="$repo/deploy/dev/products/bluechat.key.pem"
  export BC_BLUEID_KEY_ID=bluechat-1
  export BC_BLUEID_CA_FILE="$here/.dev/blueid-dev-root.crt"
  export BC_WEB_URL=http://localhost:5173
  export ASPNETCORE_ENVIRONMENT=Development

  case "${1:-}" in
    # BC_API_URLS=http://0.0.0.0:5180 lets containers (BlueAdmin through host.docker.internal) reach the API.
    api) ASPNETCORE_URLS=${BC_API_URLS:-http://127.0.0.1:5180} exec dotnet run --no-launch-profile --project src/BlueChat.Api ;;
    gateway) ASPNETCORE_URLS=http://127.0.0.1:5181 exec dotnet run --no-launch-profile --project src/BlueChat.Gateway ;;
    media)
      # DTLS through the OS OpenSSL 3.x; on Windows Git for Windows ships one (CLAUDE.md).
      if [ -z "${BC_OPENSSL_DIR:-}" ] && [ -d "C:/Program Files/Git/mingw64/bin" ]; then export BC_OPENSSL_DIR="C:/Program Files/Git/mingw64/bin"; fi
      export BC_MEDIA_NODE_ID=media-dev BC_MEDIA_UDP_PORT=50000 BC_MEDIA_TCP_PORT=50000
      export BC_MEDIA_TICKET_KEYS_URL=http://127.0.0.1:5180/api/v1/calls/ticket-keys BC_MEDIA_SIGNAL_URL=ws://localhost:5173/media/ws
      ASPNETCORE_URLS=http://127.0.0.1:5182 exec dotnet run --no-launch-profile --project src/BlueChat.MediaNode ;;
    web) cd web && BC_DEV_BLUEID_AUTHORITY=$BC_BLUEID_AUTHORITY exec npx vite --host 127.0.0.1 ;;
    # Records calls (T-174) into the dev stack's Garage; the API commands it through Valkey, it reaches the node through Vite.
    recorder) export BC_RECORDER_ID=recorder-dev BC_RECORDER_DIR="$here/.dev/recorder"
      ASPNETCORE_URLS=http://127.0.0.1:5183 exec dotnet run --no-launch-profile --project src/BlueChat.Recorder ;;
    *) echo "usage: $0 api|gateway|media|web|recorder" >&2; exit 2 ;;
  esac
}

main "$@"
