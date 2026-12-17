#!/usr/bin/env bash
# Tests for uptime.sh (OPS-5). curl and gh are stubbed through PATH; no network, no GitHub calls.
# Run: bash .github/scripts/uptime.test.sh
set -euo pipefail

script="$(cd "$(dirname "$0")" && pwd)/uptime.sh"
stub="$(mktemp -d)"
trap 'rm -rf "$stub"' EXIT

# curl: each call takes the next result from curl_results ("ok" or "fail")
cat > "$stub/curl" <<'EOF'
#!/usr/bin/env bash
echo call >> "$STUB/curl.log"
read -r result rest < "$STUB/curl_results" || true
echo "$rest" > "$STUB/curl_results"
[ "$result" = ok ] || { echo "curl: (22) The requested URL returned error: 502" >&2; exit 22; }
EOF
# gh: logs every call; "issue list" prints the open outage issue number, if any
cat > "$stub/gh" <<'EOF'
#!/usr/bin/env bash
echo "$*" >> "$STUB/gh.log"
if [ "$1 $2" = "issue list" ]; then cat "$STUB/open_issue"; fi
EOF
chmod +x "$stub/curl" "$stub/gh"

failures=0
run() { # run <curl results> <open issue number or empty>
  printf '%s\n' "$1" > "$stub/curl_results"
  printf '%s' "$2" > "$stub/open_issue"
  : > "$stub/gh.log"
  : > "$stub/curl.log"
  STUB="$stub" PATH="$stub:$PATH" UPTIME_OWNER=owner UPTIME_RETRY_DELAY=0 RUN_URL=https://run \
    bash "$script" > "$stub/out" 2>&1 || { echo "  script failed:"; sed 's/^/    /' "$stub/out"; return 1; }
}
gh_calls() { grep -c -- "$1" "$stub/gh.log" || true; }
curl_calls() { wc -l < "$stub/curl.log" | tr -d ' '; }
check() { # check <name> <actual> <expected>
  if [ "$2" = "$3" ]; then echo "ok   $1"; else echo "FAIL $1: expected $3, got $2"; failures=$((failures + 1)); fi
}

echo "down, no open issue -> one issue, assigned to the owner"
run "fail fail fail" ""
check "3 attempts" "$(curl_calls)" 3
check "one issue created" "$(gh_calls '^issue create')" 1
check "assigned to owner" "$(gh_calls '^issue create .*--assignee owner')" 1
check "labelled outage" "$(gh_calls '^issue create .*--label outage')" 1
check "label ensured" "$(gh_calls '^label create outage')" 1
check "nothing closed" "$(gh_calls '^issue close')" 0

echo "down, issue already open -> nothing"
run "fail fail fail" "7"
check "no create" "$(gh_calls '^issue create')" 0
check "no comment" "$(gh_calls 'comment')" 0
check "no close" "$(gh_calls '^issue close')" 0

echo "up, issue open -> comment and close"
run "ok" "7"
check "closed #7 with a comment" "$(gh_calls '^issue close 7 --comment Back up at ')" 1
check "no create" "$(gh_calls '^issue create')" 0

echo "up, none open -> nothing"
run "ok" ""
check "1 attempt" "$(curl_calls)" 1
check "no create" "$(gh_calls '^issue create')" 0
check "no close" "$(gh_calls '^issue close')" 0

echo "two failures, then success -> up (no alert)"
run "fail fail ok" ""
check "3 attempts" "$(curl_calls)" 3
check "no create" "$(gh_calls '^issue create')" 0

echo "one failure, then success, with an open issue -> up (closed)"
run "fail ok" "7"
check "2 attempts" "$(curl_calls)" 2
check "closed" "$(gh_calls '^issue close 7')" 1

echo "owner not configured -> fails before probing or touching issues"
printf 'ok\n' > "$stub/curl_results"; : > "$stub/open_issue"; : > "$stub/gh.log"; : > "$stub/curl.log"
if STUB="$stub" PATH="$stub:$PATH" UPTIME_OWNER="" UPTIME_RETRY_DELAY=0 bash "$script" > "$stub/out" 2>&1; then status=0; else status=1; fi
check "exits non-zero" "$status" 1
check "says why" "$(grep -c 'UPTIME_OWNER is not set' "$stub/out")" 1
check "no probe" "$(curl_calls)" 0
check "no gh call" "$(wc -l < "$stub/gh.log" | tr -d ' ')" 0

if [ "$failures" -gt 0 ]; then echo "$failures check(s) failed"; exit 1; fi
echo "all checks passed"
