#!/bin/sh
# Start the dev stack (deploy/.env.dev, ports on 127.0.0.1, docs/04) and initialise S3. Idempotent.
#   scripts/dev-up.sh            # without BlueID (api/gateway stop with "BC_BLUEID_AUTHORITY is not set")
#   scripts/dev-up.sh --test     # with the test issuer overlay (CI/container verification only, docs/04)
set -eu

main() {
  cd "$(dirname "$0")/.."
  files="-f deploy/docker-compose.yml"
  if [ "${1:-}" = "--test" ]; then
    files="$files -f deploy/docker-compose.test.yml"
  fi
  # shellcheck disable=SC2086
  docker compose $files --env-file deploy/.env.dev up -d --build
  sh scripts/s3-init.sh deploy/docker-compose.yml deploy/.env.dev
  # shellcheck disable=SC2086
  docker compose $files --env-file deploy/.env.dev ps -a
}

main "$@"
