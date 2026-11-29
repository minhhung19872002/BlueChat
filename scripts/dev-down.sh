#!/bin/sh
# Stop the dev stack. Data volumes are kept; pass --volumes to delete them too.
set -eu

main() {
  cd "$(dirname "$0")/.."
  if [ "${1:-}" = "--volumes" ]; then
    docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.test.yml --env-file deploy/.env.dev down --volumes --remove-orphans
  else
    docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.test.yml --env-file deploy/.env.dev down --remove-orphans
  fi
}

main "$@"
