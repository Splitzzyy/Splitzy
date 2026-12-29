#!/usr/bin/env bash
# OPS-5: owner-only dead-man's switch, run by .github/workflows/uptime.yml from outside the cluster.
# Covers what the in-cluster watchdog (OPS-4) can't see: the control plane or its network being down.
# Down = every attempt fails. Alerts by opening a GitHub issue assigned to the owner; closes it when back up.
# Needs GH_TOKEN/GH_REPO for gh, and UPTIME_OWNER. Test: bash .github/scripts/uptime.test.sh
set -euo pipefail

url="${UPTIME_URL:-https://splitzy.aarshiv.in/api/AppVersion/android}"
attempts="${UPTIME_ATTEMPTS:-3}"
delay="${UPTIME_RETRY_DELAY:-60}"
owner="${UPTIME_OWNER:?UPTIME_OWNER is not set}"
label=outage
now() { date -u '+%Y-%m-%d %H:%M UTC'; }

up=false
for ((i = 1; i <= attempts; i++)); do
  if curl -fsS --max-time 10 -o /dev/null "$url"; then
    up=true
    break
  fi
  if [ "$i" -lt "$attempts" ]; then sleep "$delay"; fi
done

open=$(gh issue list --label "$label" --state open --limit 1 --json number --jq '.[0].number // empty')
echo "up=$up open_issue=${open:-none}"

if [ "$up" = true ]; then
  if [ -n "$open" ]; then
    gh issue close "$open" --comment "Back up at $(now)."
  fi
elif [ -z "$open" ]; then
  gh label create "$label" --color B60205 --description "Splitzy is unreachable (uptime workflow)" --force
  gh issue create --title "Splitzy is down" --label "$label" --assignee "$owner" \
    --body "$url failed $attempts checks in a row (last at $(now)). Run: ${RUN_URL:-n/a}. This issue closes itself when Splitzy is back up."
fi
