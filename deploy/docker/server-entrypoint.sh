#!/bin/bash
# Entry point of the bluechat/server image: starts the requested process.
set -eu

main() {
  case "${1:-}" in
    api) cd /app/api && exec dotnet BlueChat.Api.dll ;;
    gateway) cd /app/gateway && exec dotnet BlueChat.Gateway.dll ;;
    media) cd /app/media && exec dotnet BlueChat.MediaNode.dll ;;
    recorder) cd /app/recorder && exec dotnet BlueChat.Recorder.dll ;;
    healthcheck)
      # /health/ready of whichever process runs in this container (no curl in the image: bash /dev/tcp).
      exec 3<>/dev/tcp/127.0.0.1/8080 || exit 1
      printf 'GET /health/ready HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3
      head -n 1 <&3 | grep -q ' 200 ' ;;
    *)
      echo "usage: bluechat api|gateway|media|recorder|healthcheck" >&2
      exit 2 ;;
  esac
}

main "$@"
