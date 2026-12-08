# Demo: one question, a plain answer and a checked answer

This is one real run of `scripts/demo.sh` (public-benchmark spec, decision 12). The question is about a public repository
pinned in `benchmarks/public/pin.json` (Apache-2.0). The checkout sits at that commit.

- Engine: Claude Code (`claude`, signed in with a subscription) for the plain answer and for the chargehand run, the
  `claude_code` runtime. No OpenCode or free model ran: the free pool was rate-limited when this was recorded.
- chargehand preset: `cheap`. Cost of the run: not measured.
- Run it yourself: `scripts/demo.sh <checkout> 893fa137d90ec0c67f6f9b43490d4275577517bb` with the checkout under a
  `repository_roots` directory of your profile; `--dry` prints the commands and calls nothing.

What it shows: the plain agent answers with citations and no check. chargehand keeps 8 claims whose cited text supports
them, moves 4 items to `open_questions` (2 are things the worker says it did not read, 2 are claims the support check found
only partly supported by their citation), and signs the result so `chargehand verify` can check it offline. The plain answer was not run through the support check, so
this run does not say whether it holds a failing claim. It is one run, not a measurement: the benchmark (`docs/specs/2026-09-30-public-benchmark-design.md`) is
the number.

```
== 1. A plain answer: one read-only agent, no chargehand ==

$ claude -p --allowedTools Read,Grep,Glob --add-dir <checkout> -- Where is the default timeout set, and what does it apply to? Cite path:line for each statement.
**Short answer:** the code sets no default timeout value. It only passes a timeout through when you configure one. The only number I found is in a commented-out line of `.env.example`.

**Where a timeout comes from**
- The per-cluster `timeout` config value is read first (`src/clients/__init__.py:82`).
- If that is unset, the `REQUEST_TIMEOUT` environment variable is used (`src/clients/__init__.py:83-84`).
- `_parse_timeout` turns a missing, empty or non-numeric value into `None` (`src/clients/__init__.py:51-57`).
- The result goes into the config dict as `"timeout"` (`src/clients/__init__.py:92`).

**What it applies to**
- **Elasticsearch client:** it is passed as `request_timeout` only if it is not `None` (`src/clients/base.py:64-65`).
- **OpenSearch client:** it is passed as `timeout` only if it is not `None` (`src/clients/base.py:79-80`).
- **General REST client:** it is passed in (`src/clients/base.py:99`), stored (`src/clients/base.py:194`), and set on the `httpx.Client` only if it is not `None` (`src/clients/base.py:206-207`).

**When nothing is set**
- The library's own default applies. The README says "uses client default if not set" (`README.md:76`).
- `.env.example:18-19` documents `REQUEST_TIMEOUT` and shows `5` in a commented-out line.
- The Helm chart sets `REQUEST_TIMEOUT` only if `requestTimeout` is non-empty (`helm/elasticsearch-mcp-server/templates/deployment.yaml:79-81` for OpenSearch, `:114-116` for Elasticsearch). Its default is the empty string (`helm/elasticsearch-mcp-server/values.yaml:58`, `:66`).

**Hardcoded timeouts that are not defaults**
- The health check in `src/server.py:113` uses `timeout=5.0`, and `src/server.py:115` catches the timeout.
- The e2e test config in `tests/e2e/containers/conftest.py:119` uses `"timeout": 30`.

== 2. The same question through chargehand (default preset, support check on, result signed) ==

$ CHARGEHAND_SIGNING_KEY_FILE=key.pem chargehand run < request.json > result.json
claims kept: 8
moved to open_questions: 4
 - I did not read src/clients/base.py around line 99 or lines 187-207 in full. The client type there, and whether it is httpx, is unverified.
 - I did not check which library defaults apply when the timeout is None. Those defaults live in the ES, OpenSearch and httpx packages, which are outside this repo.
 - Partly supported by its citation: The resolved timeout is placed in the config dict under the key 'timeout', which is how it reaches the clients. (Line 92 shows the 'timeout' key being set, but it doesn't show it is the config dict or that it reaches the clients.)
 - Partly supported by its citation: The Helm chart overrides the timeout through an optional requestTimeout value, which defaults to an empty string. It is rendered as the REQUEST_TIMEOUT env var for both opensearch and elasticsearch only when set. (Values default to empty string and the opensearch template renders REQUEST_TIMEOUT only when set, but the elasticsearch rendering is not shown.)

== 3. Verify the signed result offline ==

$ chargehand verify result.json --public-key key.pub.pem
valid: signed with key 5f6e94ebbb090fc0
exit 0
```
