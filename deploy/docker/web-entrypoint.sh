#!/bin/sh
# Writes the SPA runtime configuration (/config.json), then serves the static files.
# An empty blueIdAuthority means BlueID is not configured: the web shows that instead of a sign-in button.
set -eu

json_value() {
  # Values are URLs or identifiers; refuse anything that would need JSON escaping instead of escaping it.
  case "$1" in
    *'"'* | *'\'* ) echo "web-entrypoint: $2 contains a quote or backslash" >&2; exit 1 ;;
  esac
  printf '%s' "$1"
}

main() {
  authority=$(json_value "${BC_BLUEID_AUTHORITY:-}" BC_BLUEID_AUTHORITY)
  client=$(json_value "${BC_BLUEID_CLIENT_ID:-bluechat-web}" BC_BLUEID_CLIENT_ID)
  api=$(json_value "${BC_WEB_API_URL:-}" BC_WEB_API_URL)
  gateway=$(json_value "${BC_WEB_GATEWAY_URL:-}" BC_WEB_GATEWAY_URL)
  mkdir -p /run/bluechat
  printf '{"blueIdAuthority":"%s","clientId":"%s","apiUrl":"%s","gatewayUrl":"%s"}\n' \
    "${authority%/}" "$client" "$api" "$gateway" > /run/bluechat/config.json
  if [ -z "$authority" ]; then
    echo "web-entrypoint: BC_BLUEID_AUTHORITY is not set; the web will show that BlueID is not configured" >&2
  fi
  exec caddy run --config /etc/caddy/Caddyfile --adapter caddyfile
}

main "$@"
