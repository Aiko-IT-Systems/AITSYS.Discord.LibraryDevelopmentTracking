#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

follow_logs=true
if [[ ${1:-} == --no-follow ]]; then
	follow_logs=false
	shift
fi
if (( $# != 0 )); then
	printf 'Usage: %s [--no-follow]\n' "$0" >&2
	exit 2
fi

git pull --ff-only

compose=(docker compose -f docker-compose.yml)
services=(activity)
if [[ -n ${TRACKER_DOCS_SECRET:-} ]] || { [[ -f .env ]] && grep -Eq '^TRACKER_DOCS_SECRET=.+$' .env; }; then
	compose+=(-f docker-compose.docs.yml)
	services+=(tracker-docs)
fi

"${compose[@]}" config --quiet
"${compose[@]}" build "${services[@]}"
if (( ${#services[@]} > 1 )); then
	"${compose[@]}" up -d --no-deps --no-build --wait tracker-docs
fi
"${compose[@]}" up -d --no-build --wait activity
if "$follow_logs"; then
	"${compose[@]}" logs --follow "${services[@]}"
fi
