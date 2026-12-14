#!/bin/sh
# Canary: GET /v1/health?deep=1 on a chargehand server, which calls the intake model once and reads the runners, GitHub App,
# and push token the profile configures. Exits 1 when the server is down or any of them fails, and posts the
# reason to an ntfy topic when CHARGEHAND_CANARY_NTFY is set. The process can be up while every run fails (a retired
# gateway, a refused model id, a revoked token), so liveness alone does not catch it.
#
# The post is tried directly and then, when CHARGEHAND_CANARY_NTFY_SOCKS (host:port) is set, through that SOCKS5 proxy, for a
# machine whose route to the topic is down while a VPN is up. A failure that was not delivered is said on stderr and exits 2
# (a failure that was delivered exits 1), so a canary whose alert never left is not read as a quiet one.
#
# usage: CHARGEHAND_URL=http://127.0.0.1:4300 CHARGEHAND_API_KEY=<owner key> [CHARGEHAND_CANARY_NTFY=<topic url>] [CHARGEHAND_CANARY_NTFY_SOCKS=<host:port>] scripts/canary.sh [name]
set -u
name=${1:-chargehand}
url=${CHARGEHAND_URL:?CHARGEHAND_URL}
body=$(curl -s -m 90 -w '\n%{http_code}' -H "Authorization: Bearer ${CHARGEHAND_API_KEY:?CHARGEHAND_API_KEY}" "$url/v1/health?deep=1")
code=$(printf '%s' "$body" | tail -n1)
json=$(printf '%s' "$body" | sed '$d')
if [ "$code" = 200 ]; then
  echo "$name ok: $json"
  exit 0
fi
reason=${json:-no answer from $url}
echo "$name failing ($code): $reason" >&2
if [ -n "${CHARGEHAND_CANARY_NTFY:-}" ]; then
  post() { curl -fsS -m 10 -H "Title: $name canary failing" -H "Priority: 4" -H "Tags: warning" -d "HTTP $code: $reason" "$@" "$CHARGEHAND_CANARY_NTFY" > /dev/null; }
  if post || { [ -n "${CHARGEHAND_CANARY_NTFY_SOCKS:-}" ] && post --socks5-hostname "$CHARGEHAND_CANARY_NTFY_SOCKS"; }; then
    echo "$name alert delivered" >&2
  else
    echo "$name alert NOT delivered: the topic did not accept the post" >&2
    exit 2
  fi
fi
exit 1
