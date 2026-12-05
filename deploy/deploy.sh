#!/usr/bin/env bash
# Builds and (re)starts Splitzy containers with rootless podman on the deploy server.
# Used by the GitHub Actions workflows and runnable by hand from a checkout of the repo.
#
#   deploy/deploy.sh api        build backend image, restart splitzy-api
#   deploy/deploy.sh ui         build web image (prod),  restart splitzy-ui
#   deploy/deploy.sh ui-dev     build web image (dev),   restart splitzy-ui-dev
#   deploy/deploy.sh rollback api|ui   restart the image that was live before the last deploy
#
# Configuration (environment variables):
#   SPLITZY_NETWORK      podman network shared with postgres, rabbitmq, cloudflared (default: splitzy)
#   SPLITZY_CONFIG_DIR   holds appsettings.Production.json and environment.prod.ts (default: ~/.config/splitzy)
#   SPLITZY_UI_PUBLISH   optional podman --publish value for splitzy-ui, e.g. 127.0.0.1:8081:80,
#                        only needed when cloudflared runs on the host instead of in the network
#   SPLITZY_UI_DEV_PUBLISH  same for splitzy-ui-dev
set -euo pipefail

NETWORK="${SPLITZY_NETWORK:-splitzy}"
CONFIG_DIR="${SPLITZY_CONFIG_DIR:-$HOME/.config/splitzy}"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

# The GitHub Actions runner kills every process still carrying its job's RUNNER_TRACKING_ID when the job
# ends. Podman's conmon (the parent of each container) inherits it, so without this the containers this
# script starts would be killed as soon as the deploy job finishes.
unset RUNNER_TRACKING_ID

log() { printf '\n==> %s\n' "$*"; }
die() { printf 'error: %s\n' "$*" >&2; exit 1; }

ensure_network() {
  podman network exists "$NETWORK" || podman network create "$NETWORK"
}

# Tags the image the running container uses as IMAGE:previous, so a failed or bad deploy can go back to it.
remember_current() {
  local name="$1" image="$2" id
  if id="$(podman container inspect -f '{{.Image}}' "$name" 2>/dev/null)"; then
    podman tag "$id" "$image:previous"
  fi
}

# Polls an HTTP URL from inside the network until it answers 2xx.
wait_for() {
  local name="$1" url="$2"
  log "Waiting for $name ($url)"
  for _ in $(seq 1 30); do
    if podman run --rm --network "$NETWORK" docker.io/library/busybox:stable \
        wget -q -T 3 -O /dev/null "$url" 2>/dev/null; then
      echo "$name is healthy"
      return 0
    fi
    sleep 2
  done
  podman logs --tail 50 "$name" || true
  return 1
}

# $1 image tag. The API's /health also checks the database.
start_api() {
  local tag="$1" settings="$CONFIG_DIR/appsettings.Production.json"
  [[ -f "$settings" ]] || die "missing $settings"
  podman rm -f splitzy-api >/dev/null 2>&1 || true
  podman run -d --name splitzy-api \
    --network "$NETWORK" \
    --restart=always \
    -v "$settings:/app/appsettings.Production.json:ro,Z" \
    "localhost/splitzy-api:$tag" >/dev/null
  wait_for splitzy-api http://splitzy-api:8080/health
}

# $1 image tag, $2 container name (the image is localhost/<name>), $3 optional publish spec
start_ui() {
  local tag="$1" name="$2" publish="${3:-}"
  local args=(-d --name "$name" --network "$NETWORK" --restart=always)
  if [[ -n "$publish" ]]; then args+=(--publish "$publish"); fi
  podman rm -f "$name" >/dev/null 2>&1 || true
  podman run "${args[@]}" "localhost/$name:$tag" >/dev/null
  wait_for "$name" "http://$name/"
}

# Starts the new image; if it does not become healthy, restarts the previous one and fails the deploy.
# $1 start function, $2 image, $3.. arguments after the tag
deploy_or_rollback() {
  local start="$1" image="$2"; shift 2
  if "$start" latest "$@"; then
    return 0
  fi
  if podman image exists "$image:previous"; then
    log "New image is unhealthy, rolling back to $image:previous"
    "$start" previous "$@" || true
  fi
  die "deploy failed"
}

# The Angular production build reads src/environments/environment.prod.ts (git-ignored).
prepare_ui_env() {
  local env_file="$1"
  [[ -f "$env_file" ]] || die "missing $env_file"
  cp "$env_file" "$REPO_ROOT/UI/src/environments/environment.prod.ts"
}

cmd="${1:-}"
case "$cmd" in
  api)
    ensure_network
    log "Building localhost/splitzy-api"
    podman build --pull=newer -t localhost/splitzy-api:latest "$REPO_ROOT/backend/splitzy-dotnet"
    remember_current splitzy-api localhost/splitzy-api
    log "Starting splitzy-api"
    deploy_or_rollback start_api localhost/splitzy-api
    ;;
  ui)
    ensure_network
    prepare_ui_env "$CONFIG_DIR/environment.prod.ts"
    log "Building localhost/splitzy-ui:latest"
    podman build --pull=newer -t localhost/splitzy-ui:latest "$REPO_ROOT/UI"
    remember_current splitzy-ui localhost/splitzy-ui
    log "Starting splitzy-ui"
    deploy_or_rollback start_ui localhost/splitzy-ui splitzy-ui "${SPLITZY_UI_PUBLISH:-}"
    ;;
  ui-dev)
    ensure_network
    prepare_ui_env "$CONFIG_DIR/environment.dev.ts"
    log "Building localhost/splitzy-ui-dev:latest"
    podman build --pull=newer -t localhost/splitzy-ui-dev:latest "$REPO_ROOT/UI"
    remember_current splitzy-ui-dev localhost/splitzy-ui-dev
    log "Starting splitzy-ui-dev"
    deploy_or_rollback start_ui localhost/splitzy-ui-dev splitzy-ui-dev "${SPLITZY_UI_DEV_PUBLISH:-}"
    ;;
  rollback)
    case "${2:-}" in
      api) start_api previous || die "previous API image is unhealthy too" ;;
      ui)  start_ui previous splitzy-ui "${SPLITZY_UI_PUBLISH:-}" || die "previous UI image is unhealthy too" ;;
      *)   die "usage: $0 rollback api|ui" ;;
    esac
    ;;
  *)
    die "usage: $0 api|ui|ui-dev|rollback api|ui"
    ;;
esac

log "Removing dangling images"
podman image prune -f >/dev/null
podman ps --filter name=splitzy --format 'table {{.Names}}\t{{.Image}}\t{{.Status}}'
