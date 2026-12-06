#!/usr/bin/env bash
# Deploys Splitzy on the homelab server: rootless podman managed by systemd through Quadlet units.
# Used by the GitHub Actions workflows (self-hosted runner, user splitzy) and runnable by hand from a checkout.
#
#   deploy/deploy.sh api        build localhost/splitzy-api:latest,    restart splitzy-api.service
#   deploy/deploy.sh ui         build localhost/splitzy-ui:latest,     restart splitzy-ui.service
#   deploy/deploy.sh ui-dev     build localhost/splitzy-ui-dev:latest, restart splitzy-ui-dev.service
#   deploy/deploy.sh rollback api|ui|ui-dev   go back to the image that was live before the last deploy
#
# Each deploy installs the unit from deploy/quadlet/ (if it changed), builds the image, keeps the image that was
# running as :previous, restarts the service and checks it. If the new container is unhealthy, :previous is put
# back and the deploy fails.
#
# The API reads appsettings.Production.json from the podman secret "splitzy-appsettings" (see deploy/README.md).
#
# Environment variables:
#   SPLITZY_CONFIG_DIR   holds environment.prod.ts / environment.dev.ts for UI builds (default: ~/.config/splitzy)
#   SPLITZY_EDGE_NETWORK network used for health checks, shared by cloudflared, the UIs and the API (default: cloudflare)
#   SPLITZY_HEALTH_TIMEOUT seconds to wait for a new container to become healthy (default: 180). The API applies
#                        database migrations before it starts listening, so this must cover the slowest migration.
set -euo pipefail

CONFIG_DIR="${SPLITZY_CONFIG_DIR:-$HOME/.config/splitzy}"
EDGE_NETWORK="${SPLITZY_EDGE_NETWORK:-cloudflare}"
HEALTH_TIMEOUT="${SPLITZY_HEALTH_TIMEOUT:-180}"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
UNIT_DIR="${XDG_CONFIG_HOME:-$HOME/.config}/containers/systemd"

# systemctl --user needs the user's session bus. A login shell (machinectl shell) has it; the runner service may not.
export XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-/run/user/$(id -u)}"
export DBUS_SESSION_BUS_ADDRESS="${DBUS_SESSION_BUS_ADDRESS:-unix:path=$XDG_RUNTIME_DIR/bus}"

# The GitHub Actions runner kills processes still carrying its job's RUNNER_TRACKING_ID when the job ends.
# Containers are started by systemd here, but drop it anyway so nothing this script spawns is affected.
unset RUNNER_TRACKING_ID

log() { printf '\n==> %s\n' "$*"; }
die() { printf 'error: %s\n' "$*" >&2; exit 1; }

# Set by install_unit when this run replaced (or created) a unit, so a failed deploy can put it back.
UNIT_REPLACED=""

# Copies deploy/quadlet/<name>.container to the Quadlet directory when it differs, and reloads systemd.
install_unit() {
  local name="$1" src="$REPO_ROOT/deploy/quadlet/$1.container" dst="$UNIT_DIR/$1.container"
  [[ -f "$src" ]] || die "missing $src"
  if [[ -f "$dst" ]] && cmp -s "$src" "$dst"; then
    return 0
  fi
  log "Installing $dst"
  rm -f "$dst.bak"
  if [[ -f "$dst" ]]; then
    diff -u "$dst" "$src" || true
    cp "$dst" "$dst.bak"
  fi
  mkdir -p "$UNIT_DIR"
  cp "$src" "$dst"
  UNIT_REPLACED="$dst"
  systemctl --user daemon-reload
}

# Undoes install_unit of this run: restores the previous unit file (or removes a newly created one).
restore_unit() {
  [[ -n "$UNIT_REPLACED" ]] || return 0
  log "Restoring the previous $UNIT_REPLACED"
  if [[ -f "$UNIT_REPLACED.bak" ]]; then
    mv "$UNIT_REPLACED.bak" "$UNIT_REPLACED"
  else
    rm -f "$UNIT_REPLACED"
  fi
  systemctl --user daemon-reload
}

# Tags the image the running container uses as IMAGE:previous.
remember_current() {
  local name="$1" image="$2" id
  if id="$(podman container inspect -f '{{.Image}}' "$name" 2>/dev/null)"; then
    podman tag "$id" "$image:previous"
  fi
}

# Polls an HTTP URL from inside the edge network until it answers 2xx. $1 container name, $2 URL
wait_for() {
  local name="$1" url="$2"
  local deadline=$((SECONDS + HEALTH_TIMEOUT))
  log "Waiting up to ${HEALTH_TIMEOUT}s for $name ($url)"
  while (( SECONDS < deadline )); do
    if podman run --rm --network "$EDGE_NETWORK" docker.io/library/busybox:stable \
        wget -q -T 3 -O /dev/null "$url" 2>/dev/null; then
      echo "$name is healthy"
      return 0
    fi
    sleep 2
  done
  journalctl --user -u "$name.service" -n 50 --no-pager || true
  return 1
}

health_url() {
  case "$1" in
    splitzy-api) echo "http://splitzy-api:8080/health" ;;  # also checks the database
    *)           echo "http://$1/" ;;
  esac
}

# Restarts NAME.service on IMAGE:latest; puts IMAGE:previous back if the new container is unhealthy.
restart_or_rollback() {
  local name="$1" image="$2"
  log "Restarting $name.service"
  if systemctl --user restart "$name.service" && wait_for "$name" "$(health_url "$name")"; then
    return 0
  fi
  log "New container is unhealthy, rolling back"
  restore_unit
  if podman image exists "$image:previous"; then
    podman tag "$image:previous" "$image:latest"
  fi
  if [[ -f "$UNIT_DIR/$name.container" ]]; then
    systemctl --user restart "$name.service" && wait_for "$name" "$(health_url "$name")" || true
  else
    systemctl --user stop "$name.service" 2>/dev/null || true
  fi
  die "deploy of $name failed"
}

# The Angular production build reads src/environments/environment.prod.ts (git-ignored).
prepare_ui_env() {
  local env_file="$1"
  [[ -f "$env_file" ]] || die "missing $env_file"
  cp "$env_file" "$REPO_ROOT/UI/src/environments/environment.prod.ts"
}

# $1 container/unit name, $2 build context
deploy() {
  local name="$1" context="$2" image="localhost/$1"
  log "Building $image:latest"
  remember_current "$name" "$image"
  podman build --pull=newer -t "$image:latest" "$context"
  # Only after a successful build: the unit may point at the image that was just built.
  install_unit "$name"
  restart_or_rollback "$name" "$image"
}

rollback() {
  local name="$1" image="localhost/$1"
  podman image exists "$image:previous" || die "no $image:previous to roll back to"
  podman tag "$image:previous" "$image:latest"
  log "Restarting $name.service on the previous image"
  systemctl --user restart "$name.service"
  wait_for "$name" "$(health_url "$name")" || die "previous image of $name is unhealthy too"
}

case "${1:-}" in
  api)
    deploy splitzy-api "$REPO_ROOT/backend/splitzy-dotnet"
    ;;
  ui)
    prepare_ui_env "$CONFIG_DIR/environment.prod.ts"
    deploy splitzy-ui "$REPO_ROOT/UI"
    ;;
  ui-dev)
    prepare_ui_env "$CONFIG_DIR/environment.dev.ts"
    deploy splitzy-ui-dev "$REPO_ROOT/UI"
    ;;
  rollback)
    case "${2:-}" in
      api|ui|ui-dev) rollback "splitzy-$2" ;;
      *) die "usage: $0 rollback api|ui|ui-dev" ;;
    esac
    ;;
  *)
    die "usage: $0 api|ui|ui-dev|rollback api|ui|ui-dev"
    ;;
esac

log "Removing dangling images"
podman image prune -f >/dev/null
podman ps --filter name=splitzy --format 'table {{.Names}}\t{{.Image}}\t{{.Status}}'
