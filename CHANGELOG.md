# Changelog


## v0.29.4 (2026-12-31)

### Fixes
- **landing:** A required check runs even when a caller recorded a pass for it
- **landing:** Report empty or dangling required checks
- **prices:** Add GLM-5.4 and Kimi-K3.1-Pro list-price rows

### Other
- The quickstart writes the sample public key itself



## v0.29.3 (2026-12-28)

### Features
- **land:** A confined check writes only its own stage
- **gateway:** Add provider-neutral context policy and editing (#1457)
- **gateway:** Load context policies from toml files and record applied edits (#1458)
- **gateway:** Context editors selected by declared editing mode (#1464)
- **pool:** Canonical wait grammar and in-process wait probes (#1465)
- **landing:** Keep a green check's test counts, SKIP lines and build id in the ledger
- **runners:** No session starts above the walled slice's memory ceiling
- **pool:** Show what each worker does, why the rest waits and what finished

### Fixes
- **sandbox:** Tighten the macOS sandbox profile, add boundary tests (#1453)
- **landing:** Accept age-plugin-se recipients in a sealed env file

### Other
- Default the proof store and prover to loopback
- Each git history is built once per run and copied per case
- **landing:** The cases copy a seeded remote and repository instead of building them again
- The remaining cases copy git templates, and git init outside the helper is refused
- Run the price guard and the term check from Egoushka/ci
- Bump rust from `e7e97f5` to `47145dc` (#1460)
- Bump node in /images/session-mise (#1461)
- Bump Tomlyn from 2.11.2 to 2.11.6 (#1463)
- Start the CLI instead of reading Program.cs
- Show what chargehand opens up
- The review workflow has been released since v0.9.0
- Bump the console group in /web/console with 3 updates (#1462)
- Bump node from 26.15.0-bookworm-slim to 26.15.1-bookworm-slim (#1459)



## v0.29.2 (2026-12-26)

### Features
- **land:** The run on main is told which names failed with the change

### Fixes
- **admission:** The lease door goes by free cores and CPU pressure, and a front landing check goes first (#1452)

### Other
- **tests:** Order the usings in LandingServiceTests.Numbers (#1451)



## v0.29.1 (2026-12-26)

### Fixes
- **admit:** A restarted server takes back the leases of runs that go on (#1448)



## v0.29.0 (2026-12-25)

### Features
- **landing:** Hold lets running checks finish and starts no new one, so a restart loses no work

### Fixes
- **land:** A landing says whether a check ran a test, and an early stop excuses nothing (#1444)
- **land:** A failed check that is no test is judged by its own findings (#1445)
- **runners:** Every container chargehand starts runs under a walled cgroup slice (#1446)



## v0.28.0 (2026-12-25)

### Features
- **landing:** Units follow the scripts they run, and listed dispatchers stop the walk

### Fixes
- **lease:** The only landing check always starts, however busy the box is (#1442)

### Performance
- **landing:** Parse each script blob once and stop repeating tree-wide work per unit



## v0.27.0 (2026-12-25)

### Features
- **pool:** The pool answers the session that put a job, and keeps a finished branch whose tests fail (#1435)
- **lease:** A session drops to an equal share of the cores while others wait (#1438)
- **landing:** Skip a landing's checks only when every affected unit has a passing record

### Fixes
- **landing:** Keep a landing's statuses across a service restart and its run count on a refused push (#1434)
- **landing:** A forced landing does not wait behind a running one
- **landing:** A change that only deletes or renames a covered file runs its checks
- **landing:** A call to GitHub has a time limit (#1437)



## v0.26.0 (2026-12-25)

### Features
- **admission:** A landing that waits for cores goes before other heavy runs
- **admission:** A landing's check goes by CPU pressure and free cores, not by load average (#1431)

### Fixes
- **pool:** A running worker shows its live tokens, never a false 0 (#1429)
- **verify:** Run a check script in its own shell and let a CI test step build
- **pool:** Count every batch in the plan-use estimate, not only pool workers
- **server:** Keep the decoded run log and the parsed learning file instead of rebuilding them per read (#1432)



## v0.25.0 (2026-12-24)

### Features
- **landing:** Build and release machinery waits behind incidents and reverts, ahead of the rest (#1424)

### Fixes
- **landing:** A hung check is stopped at the repo's normal landing time, not its slowest ever (#1425)
- **batches:** Run the chain a stalled task is split into

### Other
- **audits:** Chargehand audit of 2026-12-24
- Run the fake agent and sandbox tests on a machine without ICU (#1423)
- Skip the review-script tests where curl is not installed



## v0.24.0 (2026-12-24)

### Features
- **stats:** Billed dollars, price-table dollars and subscription share per day, model and account (#1416)
- **runners:** Driven sessions in interactive.slice without a CPU quota (I5) (#1415)
- **server:** Origin, effects gate, allowed hosts and /v1/next for GUI callers (#1417)

### Fixes
- **landing:** Hold a landing none of whose checks could run (#1411)
- **landing:** A cancelled check ends everything it started (#1419)
- **intake:** Label an issue the pool already tried agent:tried instead of parking it on the owner (#1394)
- **landing:** End a detached check process whose main thread has ended (#1420)

### Other
- **stats:** Sort the imports in StatsReportTests (#1418)
- **deps:** Group the node image, SQLite, Coyote and console bumps (#1412)
- Git settings of the calling session no longer reach the tests (#1421)



## v0.23.1 (2026-12-24)

### Fixes
- **landing:** A service stop leaves running landings to run again, not cancelled (#1385)
- **console:** Keep dependency select within the phone width (#1386)
- **landing:** Say landed only when GitHub has the commit (#1387)
- **accounts:** Keep the free-model list when a provider table holds a boolean, decimal or array (#1392)
- **images:** Put the pinned .NET SDK in the session image and pin both CodeQL actions at one version (#1393)

### Other
- Add the question form, upgrade notes and clean-install workflow (#1383)
- Fix two dead links in the public guide (#1390)
- Bump docker from 29.10.1-cli to 29.10.2-cli (#1395)
- Bump the modelcontextprotocol group with 3 updates (#1399)

### Performance
- **ledger:** List runs from compact rows and decode only new log lines (#1391)



## v0.23.0 (2026-12-23)

### Features
- **pool:** Peak windows from the scheduling policy: background starts wait during peak pricing (#1381)

### Fixes
- **pool:** Keep a declared wait and its job alive when the worker's run ends (#1379)
- **landing:** Record pre-landing main as base on landed results (#1380)
- **release:** Retry ghcr image writes and recover a failed arm64 job (#1378)

## v0.22.0 (2026-12-22)

### Features
- **landing:** Look up signed proof records before running checks (#1350)
- **pool:** The owner's control of the pool (pause, ration, hold, priority, run now) (#1367)
- **console:** The Pool screen (pause, ration, hold, priority, run now) (#1368)
- **prices:** Add Claude Opus 5.6 and Sonnet 5.6 price rows (#1373)
- **prices:** Add Gemini 3.1 Pro, DeepSeek V4.1 Flash 1214 and Go Hy4 Flash rows (#1375)
- **pool:** Give every ask one job envelope that outlives its items (#1376)

### Fixes
- Authenticate GitHub intake fetches and surface run error text (#2372) (#1349)
- **landing:** Use a GitHub noreply address for the service committer (#1351)
- **guard:** Scan each paragraph block once in price-guard (#1370)
- **proof:** Accept workflow retirement tables in units.toml
- **proof:** Apply narrow unit paths from units.toml (#1372)

### Other
- Cut duplicate hosted Actions runs and jobs (#1348)
- **console:** Add periscope-test e2e script (#1352)
- Bump github/codeql-action/analyze from 4.39.5 to 4.39.6 (#1353)
- Bump dotnet-sdk from 11.0.100 to 11.0.101 (#1356)
- Bump github/codeql-action/upload-sarif from 4.39.5 to 4.39.6 (#1355)
- Bump docker from `4e60c31` to `960ff78` (#1357)
- Bump node in /images/session-mise (#1359)
- Bump Microsoft.Extensions.Hosting.Abstractions from 11.0.0 to 11.0.1 (#1363)
- Bump Microsoft.Extensions.Options from 11.0.0 to 11.0.1 (#1364)
- Bump Microsoft.NET.Test.Sdk from 18.12.0 to 18.13.0 (#1365)
- Bump Tomlyn from 2.11.0 to 2.11.2 (#1366)
- Add Keel estate manifest (#1369)
- Add testing policy to contributing guide (#1374)



## v0.21.0 (2026-12-16)

### Features
- **research:** Give workers the rule rows scoped to the task and record their ids in prompt_chain (#1332)
- **verify:** Run only the tests the diff affects, through a per-repo changed_tests command (rest of #1305) (#1341)
- **pool:** One live worker per repository, a start claims every queued area (#1307) (#1345)
- **prices:** Add DeepSeek gateway model rows (#1346)

### Fixes
- **docs:** Cite the rules loader as a path; a cites marker cannot sit inside a table row (#1333)
- **research:** Refuse a malformed rules scope instead of looping or widening the rule (#1336)
- **ci:** Run the build on docs/guide changes; claims check reads them (#1337)

### Other
- Record the ws ship scope line, fixed-delay and fetch-first gotchas (#1338)
- Record the pool window check and what it exempts (#1340)



## v0.20.0 (2026-12-15)

### Features
- **pool:** Verify outside the worker slot, on affected tests, with a timeout from history (#1319)

### Fixes
- **evals:** The gate reads items from evals/items and skips a cell with none, no Langfuse needed (#1324)
- **tests:** Seal LocalEvalItemsTests so the -warnaserror build passes (CA1816) (#1326)
- **pool:** Admit sweep items at the pool's pace, add /v1/pool/triage (#1325)

### Other
- **release:** Ws release owns the tags, drop release-please (#1322)


All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). The contract package
(`Chargehand.Contracts`) is versioned separately, by schema major.

## [0.19.64](https://github.com/Egoushka/chargehand/compare/v0.19.63...v0.19.64) (2026-12-15)


### Features

* **pool:** cancel a queued item and sweep stale ones ([#1315](https://github.com/Egoushka/chargehand/issues/1315)) ([9461e48](https://github.com/Egoushka/chargehand/commit/9461e48b92c0c6633e19ebce9066c834288605f0))

## [0.19.63](https://github.com/Egoushka/chargehand/compare/v0.19.62...v0.19.63) (2026-12-15)


### Features

* **landing:** a submitter-supplied derive step runs before the scan and checks, and what it commits lands with the change ([#1303](https://github.com/Egoushka/chargehand/issues/1303)) ([65e1936](https://github.com/Egoushka/chargehand/commit/65e193631c80b3ae692f795fbc14c4e999c444f3))
* **pool:** derive the subscription worker count from the forecast's headroom ([#1312](https://github.com/Egoushka/chargehand/issues/1312)) ([0f7b8c7](https://github.com/Egoushka/chargehand/commit/0f7b8c737d33173d8079e6be61ff641611e78134))

## [0.19.62](https://github.com/Egoushka/chargehand/compare/v0.19.61...v0.19.62) (2026-12-15)


### Bug Fixes

* **pool:** admit starts on measured busy cores and age waiting items ([#1299](https://github.com/Egoushka/chargehand/issues/1299)) ([0f0ffe7](https://github.com/Egoushka/chargehand/commit/0f0ffe735176bd3364a3ea329fcfb351f6e82658))
* **pool:** capacity reads real CPU use and throttles to one worker when none is live ([#1298](https://github.com/Egoushka/chargehand/issues/1298)) ([45e0c00](https://github.com/Egoushka/chargehand/commit/45e0c00411b7a79a9c8f0a7a74456225e83f8c50))

## [0.19.61](https://github.com/Egoushka/chargehand/compare/v0.19.60...v0.19.61) (2026-12-15)


### Bug Fixes

* **pool:** make the decisions valve opt-in so open decisions never idle the pool ([#1295](https://github.com/Egoushka/chargehand/issues/1295)) ([9505ce2](https://github.com/Egoushka/chargehand/commit/9505ce2b77daefe963068e908640861f7aa94d0c))
* **pool:** run one worker at a time under a window forecast, never none ([#1297](https://github.com/Egoushka/chargehand/issues/1297)) ([f4135a7](https://github.com/Egoushka/chargehand/commit/f4135a7af5f9d1c3da84486f664e5c07e1904dd6))

## [0.19.60](https://github.com/Egoushka/chargehand/compare/v0.19.59...v0.19.60) (2026-12-15)


### Features

* **pool:** start by live capacity, hold globally in one write, drop closed issues ([#1291](https://github.com/Egoushka/chargehand/issues/1291)) ([b8040ed](https://github.com/Egoushka/chargehand/commit/b8040ed87aac8f22737f1f9992394d10002efb6d))


### Bug Fixes

* **pool:** hold new workers while a subscription window is forecast to close before its reset ([#1292](https://github.com/Egoushka/chargehand/issues/1292)) ([0bab9a4](https://github.com/Egoushka/chargehand/commit/0bab9a4b4cd18f9af388b8a8ac8c54ff3cbc0670))
* **pool:** the held log line says why the starter refused ([#1287](https://github.com/Egoushka/chargehand/issues/1287)) ([f5a7a7b](https://github.com/Egoushka/chargehand/commit/f5a7a7b810b24c2709f472d65205a9e3af5d6410))

## [0.19.59](https://github.com/Egoushka/chargehand/compare/v0.19.58...v0.19.59) (2026-12-14)


### Features

* **landing:** a finished landing posts its status to the board item that triggered it ([#1283](https://github.com/Egoushka/chargehand/issues/1283)) ([673fbc8](https://github.com/Egoushka/chargehand/commit/673fbc8b5ed7cfaa36abe0b1fcdb2463746cdaa4))


### Bug Fixes

* **pool:** a worker on a read-only mount starts from the managed clone at a fresh commit ([#1285](https://github.com/Egoushka/chargehand/issues/1285)) ([857bd95](https://github.com/Egoushka/chargehand/commit/857bd95ff688f35fbe4ba759429fedc7b5457092))

## [0.19.58](https://github.com/Egoushka/chargehand/compare/v0.19.57...v0.19.58) (2026-12-14)


### Features

* **landing:** a check with no output and no CPU for longer than the repo's slowest landing is killed whole and rejected ([#1274](https://github.com/Egoushka/chargehand/issues/1274)) ([#1278](https://github.com/Egoushka/chargehand/issues/1278)) ([7f65924](https://github.com/Egoushka/chargehand/commit/7f659243583ed12dc65a8f6a9e7121ecc330792d))
* **landing:** a restart puts back every landing that had no verdict ([#1274](https://github.com/Egoushka/chargehand/issues/1274)) ([#1280](https://github.com/Egoushka/chargehand/issues/1280)) ([d8519ac](https://github.com/Egoushka/chargehand/commit/d8519ac36f9ef7dbca3f0147cbba361374077bef))
* **landing:** land cancel and land queue; a check runs in its own process group and a stop or cancel kills it whole ([#1274](https://github.com/Egoushka/chargehand/issues/1274)) ([#1277](https://github.com/Egoushka/chargehand/issues/1277)) ([eac8d39](https://github.com/Egoushka/chargehand/commit/eac8d396b51a029b22805de3560d5263b917b1eb))
* **landing:** the whole output of a failed check is kept in a file and the verdict names it ([#1274](https://github.com/Egoushka/chargehand/issues/1274)) ([#1279](https://github.com/Egoushka/chargehand/issues/1279)) ([4cc2775](https://github.com/Egoushka/chargehand/commit/4cc2775346ff81a40a299759637ceef385206798))


### Bug Fixes

* **landing:** a resource phrase in a check's output is infra only when no failed test is named ([#1275](https://github.com/Egoushka/chargehand/issues/1275)) ([ac96e9c](https://github.com/Egoushka/chargehand/commit/ac96e9c94ac9e0774e7768b27a5957a0b1bd463c))
* **landing:** the baseline run on main takes the change's scope ([#1282](https://github.com/Egoushka/chargehand/issues/1282)) ([661f16e](https://github.com/Egoushka/chargehand/commit/661f16e7e65851c457a0202eb3594832b995949f))
* **release:** publish the version tag once, as the multi-platform index ([#1281](https://github.com/Egoushka/chargehand/issues/1281)) ([5b67fea](https://github.com/Egoushka/chargehand/commit/5b67fead76716e79e4925be0d32da4be4407846b))

## [0.19.57](https://github.com/Egoushka/chargehand/compare/v0.19.56...v0.19.57) (2026-12-14)


### Bug Fixes

* **cli:** --version prints 'chargehand &lt;version&gt;'; doctor prints a redacted report ([#1205](https://github.com/Egoushka/chargehand/issues/1205)) ([#1233](https://github.com/Egoushka/chargehand/issues/1233)) ([1d23418](https://github.com/Egoushka/chargehand/commit/1d234185287857dac52b48300535ab3ff1177678))
* **cli:** the packed tool runs on a newer major .NET runtime ([#1270](https://github.com/Egoushka/chargehand/issues/1270)) ([e117cdf](https://github.com/Egoushka/chargehand/commit/e117cdf8a5b1288d06de09f9882460f0bd423b6c))

## [0.19.56](https://github.com/Egoushka/chargehand/compare/v0.19.55...v0.19.56) (2026-12-14)


### Features

* **pool:** a session item may name any repository, and its body reads back on request ([#1268](https://github.com/Egoushka/chargehand/issues/1268)) ([afd0bc5](https://github.com/Egoushka/chargehand/commit/afd0bc56d5351341351d9932b6fbc3f0d2e94bb1))

## [0.19.55](https://github.com/Egoushka/chargehand/compare/v0.19.54...v0.19.55) (2026-12-14)


### Bug Fixes

* **images:** a Dockerfile build stage on an older SDK than global.json pins fails a test, not the release ([#1266](https://github.com/Egoushka/chargehand/issues/1266)) ([4010b0b](https://github.com/Egoushka/chargehand/commit/4010b0b1885352b1bb27c89fc4ed3afc373ea4fc))

## [0.19.54](https://github.com/Egoushka/chargehand/compare/v0.19.53...v0.19.54) (2026-12-14)


### Features

* **pool:** items a named session runs and a done route ([#1261](https://github.com/Egoushka/chargehand/issues/1261)) ([3aa5707](https://github.com/Egoushka/chargehand/commit/3aa5707147565459d2d3962a00172d64227cd9fd))
* **server:** read-only cgroup answer on the admit peek and the cgroup bound on a child lease ([#1263](https://github.com/Egoushka/chargehand/issues/1263)) ([52e787d](https://github.com/Egoushka/chargehand/commit/52e787dcd9ed2e48194433f5c9f5064ccd3ee8a7))

## [0.19.53](https://github.com/Egoushka/chargehand/compare/v0.19.52...v0.19.53) (2026-12-14)


### Features

* **server:** keep the plan reading and rung data across a restart, with the reading's age ([#1259](https://github.com/Egoushka/chargehand/issues/1259)) ([51255a2](https://github.com/Egoushka/chargehand/commit/51255a288f60444ffb552e7be81f5a34fb3f4e85))

## [0.19.52](https://github.com/Egoushka/chargehand/compare/v0.19.51...v0.19.52) (2026-12-14)


### Features

* **admit:** a child refused inside a full parent is told when the earliest sibling lapses ([#1256](https://github.com/Egoushka/chargehand/issues/1256)) ([503a63c](https://github.com/Egoushka/chargehand/commit/503a63c73196e3921e25953685f7243bc9c99542))
* **admit:** caller cgroup reading and a bound field on the lease ask ([#1255](https://github.com/Egoushka/chargehand/issues/1255)) ([acfb872](https://github.com/Egoushka/chargehand/commit/acfb8728ec899e45a7abea5c520cf42fdf0ced61))
* **pool:** idempotency key, cancel and session on the queue door ([#1253](https://github.com/Egoushka/chargehand/issues/1253)) ([6de1b3c](https://github.com/Egoushka/chargehand/commit/6de1b3ce840b8c75969489b1dfc694693d959d97))
* **route:** the uploaded rung data decides every class, with a model share and engines beyond the ladder ([#1257](https://github.com/Egoushka/chargehand/issues/1257)) ([5016be5](https://github.com/Egoushka/chargehand/commit/5016be50eed49b081df8083d758e9da904c97152))


### Bug Fixes

* **gateway:** the dead-target test keeps its port bound so a parallel listener cannot take it ([#1258](https://github.com/Egoushka/chargehand/issues/1258)) ([c9fed1b](https://github.com/Egoushka/chargehand/commit/c9fed1b96988e15c5ae9950f3f9c70363060bffd))

## [0.19.51](https://github.com/Egoushka/chargehand/compare/v0.19.50...v0.19.51) (2026-12-14)


### Features

* **server:** POST /v1/admit/plan answers whether a start may spend plan window ([#1251](https://github.com/Egoushka/chargehand/issues/1251)) ([0adb684](https://github.com/Egoushka/chargehand/commit/0adb68446876af208b05338f607dd9e1f1886857))

## [0.19.50](https://github.com/Egoushka/chargehand/compare/v0.19.49...v0.19.50) (2026-12-14)


### Features

* **admit:** room from measured CPU time and leases inside a lease ([#1249](https://github.com/Egoushka/chargehand/issues/1249)) ([1874914](https://github.com/Egoushka/chargehand/commit/1874914af1fda9dc5b78f9e172865cfd0b1a1a83))

## [0.19.49](https://github.com/Egoushka/chargehand/compare/v0.19.48...v0.19.49) (2026-12-14)


### Features

* **pool:** read the line and a finished signal per item ([#1245](https://github.com/Egoushka/chargehand/issues/1245)) ([29810ad](https://github.com/Egoushka/chargehand/commit/29810ad7da23fb30ca0b932d7d7f302168c992e6))
* **route:** decide the engine rung in chargehand ([#1247](https://github.com/Egoushka/chargehand/issues/1247)) ([eecf82a](https://github.com/Egoushka/chargehand/commit/eecf82a86598433891bf640d7a29a3e7fbbd1e12))


### Bug Fixes

* **pool:** answer a task the pool refuses as invalid with 400, not 409 ([#1248](https://github.com/Egoushka/chargehand/issues/1248)) ([ffe907e](https://github.com/Egoushka/chargehand/commit/ffe907ec69fce627a8770dffbb9175a0e97bf257))

## [0.19.48](https://github.com/Egoushka/chargehand/compare/v0.19.47...v0.19.48) (2026-12-14)


### Features

* **server:** POST /v1/admit/leases, admission takes a claim ([#1243](https://github.com/Egoushka/chargehand/issues/1243)) ([53a2763](https://github.com/Egoushka/chargehand/commit/53a2763416c82d9b13dbf3eeae9c2707a573beee))

## [0.19.47](https://github.com/Egoushka/chargehand/compare/v0.19.46...v0.19.47) (2026-12-14)


### Features

* **server:** GET /v1/ledger, a door to the pool ledger ([#1242](https://github.com/Egoushka/chargehand/issues/1242)) ([f09bf34](https://github.com/Egoushka/chargehand/commit/f09bf3498180c470d7b39018fc81083c7718f416))
* **server:** GET /v1/route, a door to the budget router ([#1241](https://github.com/Egoushka/chargehand/issues/1241)) ([d1af0d9](https://github.com/Egoushka/chargehand/commit/d1af0d92e43ddc9c1eb16c400fc388a93e3bb8ce))
* **server:** POST /v1/pool/items, a door to the task pool ([#1239](https://github.com/Egoushka/chargehand/issues/1239)) ([326793f](https://github.com/Egoushka/chargehand/commit/326793f5ca2d8f4e5e5121ce77eb6237c45c9555))

## [0.19.46](https://github.com/Egoushka/chargehand/compare/v0.19.45...v0.19.46) (2026-12-14)


### Features

* **landing:** leases with heartbeats and a snapshot-verified worktree reaper (ADR 0102) ([#1158](https://github.com/Egoushka/chargehand/issues/1158)) ([7759ea6](https://github.com/Egoushka/chargehand/commit/7759ea6ef7772803402b65649d331fd300ac5102))
* **pool:** items wait on a result and a no-model waiter queues one continuation (ADR 0106) ([#1236](https://github.com/Egoushka/chargehand/issues/1236)) ([57241a2](https://github.com/Egoushka/chargehand/commit/57241a2dd625886d33af2e5fb576f5fd0a6ef459))
* **server:** GET /v1/admit, one admission answer from the live probes ([#1235](https://github.com/Egoushka/chargehand/issues/1235)) ([d0b2a41](https://github.com/Egoushka/chargehand/commit/d0b2a41c3fe6a289c2bd4fd7a363ebb99a71ffd5))


### Bug Fixes

* **landing:** a thrown landing holds one change, required checks are the service's, a check cannot hang the queue ([#1234](https://github.com/Egoushka/chargehand/issues/1234)) ([e2c1811](https://github.com/Egoushka/chargehand/commit/e2c181181d23f6fe27efc8eeec69c6a13971dba0))
* **ledger:** serve every price row with match and cache_write_1h (ADR 0110) ([#1238](https://github.com/Egoushka/chargehand/issues/1238)) ([20bdcc6](https://github.com/Egoushka/chargehand/commit/20bdcc6192cc7fbed47048f005c0329e13a23d8a))
* **server:** parse the admit mem bytes with the invariant culture ([#1237](https://github.com/Egoushka/chargehand/issues/1237)) ([a310d78](https://github.com/Egoushka/chargehand/commit/a310d7819fee1b84def4f22128283fe14456de7c))


### Performance Improvements

* **build:** skip analyzers in dev builds, keep them in the gate ([#1231](https://github.com/Egoushka/chargehand/issues/1231)) ([e64cc85](https://github.com/Egoushka/chargehand/commit/e64cc857a3e5b1e6dc79b48d912a71b0c24ee289))

## [0.19.45](https://github.com/Egoushka/chargehand/compare/v0.19.44...v0.19.45) (2026-12-13)


### Bug Fixes

* **landing:** check in stable per-repo checkout dirs ([#1221](https://github.com/Egoushka/chargehand/issues/1221)) ([a9b0544](https://github.com/Egoushka/chargehand/commit/a9b054484ce41035d967578d7abf07b34ccdc837))
* **landing:** serialise first-time store init per repo and finish a half-made store ([#1223](https://github.com/Egoushka/chargehand/issues/1223)) ([bdc1333](https://github.com/Egoushka/chargehand/commit/bdc13334f8234f05062890ea1084004c3d8ad214))
* **ledger:** stop re-decoding the run log on every poll; cpu-sample names work by source ([#1224](https://github.com/Egoushka/chargehand/issues/1224)) ([4ddcef5](https://github.com/Egoushka/chargehand/commit/4ddcef51fd389af2ca6ab16e2748494f9a2feac0))

## [0.19.44](https://github.com/Egoushka/chargehand/compare/v0.19.43...v0.19.44) (2026-12-13)


### Features

* **landing:** the service merges onto its own main, checks once per tree and saves to the mirror (ADR 0102) ([#1219](https://github.com/Egoushka/chargehand/issues/1219)) ([9adad6a](https://github.com/Egoushka/chargehand/commit/9adad6a21cb3421969fed612a130944a8098e280))
* **ledger:** refresh the price table from a live datasheet (ADR 0110) ([#1218](https://github.com/Egoushka/chargehand/issues/1218)) ([6dd7678](https://github.com/Egoushka/chargehand/commit/6dd76784ff133582bc06ffd693fdb81fe73113e7))
* **ledger:** speech engines in the price table (ADR 0110) ([#1216](https://github.com/Egoushka/chargehand/issues/1216)) ([680cfa9](https://github.com/Egoushka/chargehand/commit/680cfa900c7d0ea525e0166626027911b8ad2468))

## [0.19.43](https://github.com/Egoushka/chargehand/compare/v0.19.42...v0.19.43) (2026-12-13)


### Features

* **ledger:** one model price table served at GET /v1/prices (ADR 0110) ([#1214](https://github.com/Egoushka/chargehand/issues/1214)) ([631930a](https://github.com/Egoushka/chargehand/commit/631930afd48480e835029128222ebd0ee1276c14))

## [0.19.42](https://github.com/Egoushka/chargehand/compare/v0.19.41...v0.19.42) (2026-12-08)


### Features

* **batches:** journal the overspend stop and a running task's cancel (ADR 0107) ([#1180](https://github.com/Egoushka/chargehand/issues/1180)) ([da8f70d](https://github.com/Egoushka/chargehand/commit/da8f70de549e899aa70f9d61a22f1f616e87dbb9))
* **bench:** a text demo script with a dry run ([#1176](https://github.com/Egoushka/chargehand/issues/1176)) ([12ca868](https://github.com/Egoushka/chargehand/commit/12ca868085c9bfec037af59c9594547e7a149b5e))
* **bench:** pin the demo repository; demo.sh takes a model and preset from the environment ([#1177](https://github.com/Egoushka/chargehand/issues/1177)) ([5206e17](https://github.com/Egoushka/chargehand/commit/5206e1786a917ce2c9660fd891ddba3432196102))
* **bench:** pin the demo repository; demo.sh takes a model and preset from the environment ([#1183](https://github.com/Egoushka/chargehand/issues/1183)) ([a7328a2](https://github.com/Egoushka/chargehand/commit/a7328a2d20d3a5ae80eb7ceac79857c183d6604c))
* **kernel:** DiffScan in Rust behind a C# fallback ([#1185](https://github.com/Egoushka/chargehand/issues/1185)) ([#1187](https://github.com/Egoushka/chargehand/issues/1187)) ([9df90e8](https://github.com/Egoushka/chargehand/commit/9df90e8703a540a2e1c5529dc1b987ccf71e700b))
* **onboarding:** first-run path: report bundle, issue forms, get-started guide, outsider check ([#1198](https://github.com/Egoushka/chargehand/issues/1198)) ([f572d41](https://github.com/Egoushka/chargehand/commit/f572d41dbd993a037e5263f2251cc353e364da3f))
* **sessions:** Codex as a second driven agent on a subscription login ([#1202](https://github.com/Egoushka/chargehand/issues/1202)) ([cff1ed2](https://github.com/Egoushka/chargehand/commit/cff1ed2fd3ab7d802188b323dcf48d659d1bbf1c))

## [0.19.41](https://github.com/Egoushka/chargehand/compare/v0.19.40...v0.19.41) (2026-12-07)


### Features

* **driven:** register best-of-n in the host from driven.best_of_n ([#1157](https://github.com/Egoushka/chargehand/issues/1157)) ([dd92d5f](https://github.com/Egoushka/chargehand/commit/dd92d5fd5c794000e0f149b8b082625824190e3b))
* **intake:** record the issue as a request input on runs started for it ([#1161](https://github.com/Egoushka/chargehand/issues/1161)) ([356d93a](https://github.com/Egoushka/chargehand/commit/356d93ab713e1577287d6f3352e5c34cc07869fd))
* **server:** bound unfinished runs by live memory, not a count of 10 ([#1159](https://github.com/Egoushka/chargehand/issues/1159)) ([bd39958](https://github.com/Egoushka/chargehand/commit/bd3995876b904a23d59a53893b7d94b2b8e681de))

## [0.19.40](https://github.com/Egoushka/chargehand/compare/v0.19.39...v0.19.40) (2026-12-07)


### Features

* **admission:** derive run concurrency from live load ([#1148](https://github.com/Egoushka/chargehand/issues/1148)) ([e6a29c6](https://github.com/Egoushka/chargehand/commit/e6a29c6eefdfb74cb6886d3941650950f0f7699b))
* **cost:** cost report --since labels every run with issue, pr, task class and outcome ([#1152](https://github.com/Egoushka/chargehand/issues/1152)) ([e6f1959](https://github.com/Egoushka/chargehand/commit/e6f1959ce8d0e146451776488b66c24d45325428))
* **driven:** derive the continuation limit from learning records ([#1154](https://github.com/Egoushka/chargehand/issues/1154)) ([9897c44](https://github.com/Egoushka/chargehand/commit/9897c4427adeec4bfaed80709261bdd98be7b76e))
* **evaluation:** derive best-of-n attempts from live load ([#1153](https://github.com/Egoushka/chargehand/issues/1153)) ([b0a229b](https://github.com/Egoushka/chargehand/commit/b0a229b8eac42a697c9ff90ba8e5abe9b8258366))
* **evaluation:** wire best-of-n into the task runner (verify-only handover, per-task model, opt-in, decorator) ([#1156](https://github.com/Egoushka/chargehand/issues/1156)) ([3d87fd3](https://github.com/Egoushka/chargehand/commit/3d87fd3b915876df5065bb4d58914ff4ac2a88b6))
* **landing:** core of the landing service: landing/v1 and lease/v1, snapshot, merge-tree queue (ADR 0102) ([#1151](https://github.com/Egoushka/chargehand/issues/1151)) ([cb7bfd1](https://github.com/Egoushka/chargehand/commit/cb7bfd16e2b83c7f34d699942ee7cc908bb7a4cc))


### Bug Fixes

* **automation:** carry earlier allowed comments into a fresh issue goal ([#1147](https://github.com/Egoushka/chargehand/issues/1147)) ([c3a474a](https://github.com/Egoushka/chargehand/commit/c3a474aacb84e30ab4f530decb1ad145ce6ea20b))


### Performance Improvements

* pre-push format skips unchanged files; nuget cache in ci; tsc incremental ([#1150](https://github.com/Egoushka/chargehand/issues/1150)) ([2e25e05](https://github.com/Egoushka/chargehand/commit/2e25e05222c03fd8083a2f9d7d32753d926b3b4b))

## [0.19.39](https://github.com/Egoushka/chargehand/compare/v0.19.38...v0.19.39) (2026-12-06)


### Features

* **claude-code:** send the run id to a gateway as x-chargehand-run ([#1135](https://github.com/Egoushka/chargehand/issues/1135)) ([46f46b6](https://github.com/Egoushka/chargehand/commit/46f46b655906cf3e02b8c7adb8807ee94ca85941))


### Bug Fixes

* **runners:** let a session container get Claude Code's OTLP export variables ([#1138](https://github.com/Egoushka/chargehand/issues/1138)) ([e7dbec1](https://github.com/Egoushka/chargehand/commit/e7dbec10a6be013886c3d7a8ebedfebd25375a47))

## [0.19.38](https://github.com/Egoushka/chargehand/compare/v0.19.37...v0.19.38) (2026-12-01)


### Bug Fixes

* **pool:** settle a stopped process's workers before the host starts ([#1128](https://github.com/Egoushka/chargehand/issues/1128)) ([ba5bf98](https://github.com/Egoushka/chargehand/commit/ba5bf98bdea78f354dc5da01aa1ba6e8f803d56c))

## [0.19.37](https://github.com/Egoushka/chargehand/compare/v0.19.36...v0.19.37) (2026-11-30)


### Performance Improvements

* **pool:** stop a tick's tries once a starter refusal repeats ([#1126](https://github.com/Egoushka/chargehand/issues/1126)) ([32d65ba](https://github.com/Egoushka/chargehand/commit/32d65ba1cec9cd1267cb0f8a971b8f973fb1b6ce))

## [0.19.36](https://github.com/Egoushka/chargehand/compare/v0.19.35...v0.19.36) (2026-11-30)


### Features

* **bench:** replay selection draw, synthetic candidates and Harbor export ([#1124](https://github.com/Egoushka/chargehand/issues/1124)) ([0581c3a](https://github.com/Egoushka/chargehand/commit/0581c3a5414c4bbdb6d108bd90fb809569cb4180))
* **economics:** escalate a low-logprob turn one tier up, behind a flag, with a caught-vs-escalated report ([#1104](https://github.com/Egoushka/chargehand/issues/1104)) ([787ee70](https://github.com/Egoushka/chargehand/commit/787ee70dcd227f3669d65b1691fcdeca018cf0ed))
* **evals:** best-of-n on free models with a pass-rate-per-dollar report ([#1103](https://github.com/Egoushka/chargehand/issues/1103)) ([0f88140](https://github.com/Egoushka/chargehand/commit/0f88140d416949f21d4ddaf59e866bf49b93ba14))
* **free-first:** drain every eligible free model before paid, with a reason and a ledger row per call ([#1102](https://github.com/Egoushka/chargehand/issues/1102)) ([4c26afd](https://github.com/Egoushka/chargehand/commit/4c26afdb0025b56e2de6d2514878222b06c8dd0f))
* **handover:** blind tests from the issue alone ([#789](https://github.com/Egoushka/chargehand/issues/789)) ([#887](https://github.com/Egoushka/chargehand/issues/887)) ([f9141f4](https://github.com/Egoushka/chargehand/commit/f9141f4222decc7b113ce3eab3d554009462e86d))
* **signals:** check each closing thread against the owner's signals, off by default ([#969](https://github.com/Egoushka/chargehand/issues/969)) ([9c0c334](https://github.com/Egoushka/chargehand/commit/9c0c3343976674febcbdf6b56dd13e1cf1ef2f78))

## [0.19.35](https://github.com/Egoushka/chargehand/compare/v0.19.34...v0.19.35) (2026-11-30)


### Features

* **contracts:** add tier and route fields to the request/driven-task contract ([#1093](https://github.com/Egoushka/chargehand/issues/1093)) ([d9ba9ad](https://github.com/Egoushka/chargehand/commit/d9ba9ad79e14aa1ed6bcda272742a162ddb694d4))
* **intake:** read the work board and run approved items (CHARGEHAND-board) ([#1120](https://github.com/Egoushka/chargehand/issues/1120)) ([3aaf783](https://github.com/Egoushka/chargehand/commit/3aaf783c3777659a56c5934754e12a9dbff6146a))
* **opencode:** thread tier/route into worker sessions as provider options ([#1092](https://github.com/Egoushka/chargehand/issues/1092)) ([2b0ad70](https://github.com/Egoushka/chargehand/commit/2b0ad70522df5b4f23e233ebf63a4970f0989da0))


### Bug Fixes

* **intake:** resolve board repositories by checkout and fix the Automation build (CHARGEHAND-board) ([#1122](https://github.com/Egoushka/chargehand/issues/1122)) ([f66a43a](https://github.com/Egoushka/chargehand/commit/f66a43a737a75f4005bac5e236e5f58f6c8c0ea0))

## [0.19.34](https://github.com/Egoushka/chargehand/compare/v0.19.33...v0.19.34) (2026-11-30)


### Features

* **server:** log per-thread and per-process CPU and GC once a minute ([#1112](https://github.com/Egoushka/chargehand/issues/1112)) ([5be904b](https://github.com/Egoushka/chargehand/commit/5be904bd9e6e4536dee93ff50c4ae01e0a0d8402))

## [0.19.33](https://github.com/Egoushka/chargehand/compare/v0.19.32...v0.19.33) (2026-11-30)


### Features

* **automation:** construct the board producer from pool.board, so planned board items reach the pool ([#1107](https://github.com/Egoushka/chargehand/issues/1107)) ([b74dcbc](https://github.com/Egoushka/chargehand/commit/b74dcbc7b13628afa5d8be5ffcf81d71b5621f4b))


### Performance Improvements

* **ledger:** read the run log incrementally; hold review starts after a refusal ([#1110](https://github.com/Egoushka/chargehand/issues/1110)) ([117f771](https://github.com/Egoushka/chargehand/commit/117f77124a509b3263e46d7cd94a8919012feb81))

## [0.19.32](https://github.com/Egoushka/chargehand/compare/v0.19.31...v0.19.32) (2026-11-29)


### Features

* **automation:** board producer turns planned wheelhouse items into pool items (A7) ([#1082](https://github.com/Egoushka/chargehand/issues/1082)) ([d61f338](https://github.com/Egoushka/chargehand/commit/d61f338dd37c66616e6c484d4df514f02215e7d5)), closes [#1080](https://github.com/Egoushka/chargehand/issues/1080)

## [0.19.31](https://github.com/Egoushka/chargehand/compare/v0.19.30...v0.19.31) (2026-11-25)


### Features

* **landing:** stage 0 preconditions, results and stateless-token redaction ([#1074](https://github.com/Egoushka/chargehand/issues/1074)) ([7df182c](https://github.com/Egoushka/chargehand/commit/7df182c1a2aec3b667f8293fc35fed6678d8f931)), closes [#1071](https://github.com/Egoushka/chargehand/issues/1071)


### Bug Fixes

* **free-first:** a free usage limit is a rate limit, and a failed attempt records its error ([#1073](https://github.com/Egoushka/chargehand/issues/1073)) ([5b2f88d](https://github.com/Egoushka/chargehand/commit/5b2f88da42c9f1a326183236bd9808aaba24dd39))

## [0.19.30](https://github.com/Egoushka/chargehand/compare/v0.19.29...v0.19.30) (2026-11-25)


### Features

* **accounts:** third_party model accounts need a dollar cap and a repository list clear of work ([#1063](https://github.com/Egoushka/chargehand/issues/1063)) ([ed799d6](https://github.com/Egoushka/chargehand/commit/ed799d6be735408f45620553a1c691969b010755))
* **free-first:** runs try the free models of their task class, then the paid slot ([#1072](https://github.com/Egoushka/chargehand/issues/1072)) ([07fca3a](https://github.com/Egoushka/chargehand/commit/07fca3ac478729a85a073ad496b2be936bbc8dda))


### Bug Fixes

* **handover:** drop gitlinks from hand-overs and the stop snapshot ([#1049](https://github.com/Egoushka/chargehand/issues/1049)) ([83783d5](https://github.com/Egoushka/chargehand/commit/83783d5e5e4523ceaaf2500937e5bb011a43a53f))
* **pool:** count a lost run as a breaker failure ([#1047](https://github.com/Egoushka/chargehand/issues/1047)) ([adb40e1](https://github.com/Egoushka/chargehand/commit/adb40e1d92856b32848d60c152a8899e22205e4a))


### Performance Improvements

* **pool:** index items on (repository, issue) ([#1048](https://github.com/Egoushka/chargehand/issues/1048)) ([90bb935](https://github.com/Egoushka/chargehand/commit/90bb93511d8d04915b863d418de61b1b41b2a222))

## [0.19.29](https://github.com/Egoushka/chargehand/compare/v0.19.28...v0.19.29) (2026-11-16)


### Features

* **intake:** quiet review mode, a clean review clears a merge without a comment ([#975](https://github.com/Egoushka/chargehand/issues/975)) ([389c9da](https://github.com/Egoushka/chargehand/commit/389c9da7c9704f7ccf75eb93b23a3d95827d3e98))

## [0.19.28](https://github.com/Egoushka/chargehand/compare/v0.19.27...v0.19.28) (2026-11-16)


### Bug Fixes

* **sweep:** ship the split preset's prompt block ([#972](https://github.com/Egoushka/chargehand/issues/972)) ([3aca067](https://github.com/Egoushka/chargehand/commit/3aca067eaed98d85b25c5b78876e14c4655c420a))

## [0.19.27](https://github.com/Egoushka/chargehand/compare/v0.19.26...v0.19.27) (2026-11-16)


### Bug Fixes

* **sweep:** split an epic from the managed clone when the checkout is read-only ([#970](https://github.com/Egoushka/chargehand/issues/970)) ([128f87d](https://github.com/Egoushka/chargehand/commit/128f87d43bdc762d6932cc2ae3c0aa6613008bc4))

## [0.19.26](https://github.com/Egoushka/chargehand/compare/v0.19.25...v0.19.26) (2026-11-15)


### Features

* **accounts:** forecast subscription rate-limit windows ([#928](https://github.com/Egoushka/chargehand/issues/928)) ([31bea02](https://github.com/Egoushka/chargehand/commit/31bea02faface87c12beec1d3beccd8852b8f223))
* **intake:** ask subgate before a start and queue it on a hold ([#964](https://github.com/Egoushka/chargehand/issues/964)) ([1cbe472](https://github.com/Egoushka/chargehand/commit/1cbe472986dc2cd6cc9e8d2b559504575c20f124))
* **learning:** failure autopsy into the learning log ([#929](https://github.com/Egoushka/chargehand/issues/929)) ([d67fe38](https://github.com/Egoushka/chargehand/commit/d67fe38863274c4866ab124e510318106c985e2f))
* **oversight:** signals engine, plain-English watchers judged by a cheap model under a daily cap ([#966](https://github.com/Egoushka/chargehand/issues/966)) ([fc68c68](https://github.com/Egoushka/chargehand/commit/fc68c6880bdc4e62f0b437b1feea9d157522aba0))
* **sweep:** chargehand finds, sorts, does, reviews and merges issues on its own ([#949](https://github.com/Egoushka/chargehand/issues/949)) ([550fe9c](https://github.com/Egoushka/chargehand/commit/550fe9c2a41ada93d66dd1aec4bce228d23e2e0e))


### Bug Fixes

* **economics:** CanRoute honours weekly-cap pacing ([#941](https://github.com/Egoushka/chargehand/issues/941)) ([71ca3f8](https://github.com/Egoushka/chargehand/commit/71ca3f80afdd2c3ffcd1b116dae4295eb24fb3ff))

## [0.19.25](https://github.com/Egoushka/chargehand/compare/v0.19.24...v0.19.25) (2026-11-14)


### Features

* **events:** actor filter and an events MCP tool (D-147) ([#908](https://github.com/Egoushka/chargehand/issues/908)) ([3229553](https://github.com/Egoushka/chargehand/commit/3229553fea87e326d093aad4034ff166286afd0f))
* **events:** emit chargehand.run.* events into the log ([#899](https://github.com/Egoushka/chargehand/issues/899)) ([#906](https://github.com/Egoushka/chargehand/issues/906)) ([39a894e](https://github.com/Egoushka/chargehand/commit/39a894e08703006850056b854b6bbd4c4514457f))
* **forge:** carry Spec, Claim and Checks trailers into the squash commit ([#927](https://github.com/Egoushka/chargehand/issues/927)) ([7f498b5](https://github.com/Egoushka/chargehand/commit/7f498b59de548252acdbeddb7c58cd379a5501b9))
* **gateway:** repository context packs per commit ([#932](https://github.com/Egoushka/chargehand/issues/932)) ([2430780](https://github.com/Egoushka/chargehand/commit/24307801c03a2e22da42692a85632d046d550e24))
* **handover:** shape driven pull request titles as Conventional Commits ([#931](https://github.com/Egoushka/chargehand/issues/931)) ([0336313](https://github.com/Egoushka/chargehand/commit/0336313da8a905770e3797ba4d1978db875b551e))
* **intake:** tell intake which actions the preset allows ([#428](https://github.com/Egoushka/chargehand/issues/428)) ([#913](https://github.com/Egoushka/chargehand/issues/913)) ([fe152ac](https://github.com/Egoushka/chargehand/commit/fe152acc2d422c86b8aa67784353aa181261c82b))
* **memory:** recall a repository's environment facts at session start ([#434](https://github.com/Egoushka/chargehand/issues/434)) ([#934](https://github.com/Egoushka/chargehand/issues/934)) ([a17b676](https://github.com/Egoushka/chargehand/commit/a17b676ac6dc34b48a2f1b3e7a1292dc35cac6bd))
* **oversight:** learn from human edits to chargehand pull requests ([#930](https://github.com/Egoushka/chargehand/issues/930)) ([fc68a5b](https://github.com/Egoushka/chargehand/commit/fc68a5bc8be29608589e7cb9cef2a7b658e051a6))
* **oversight:** replay the learning log under a candidate governor policy ([#436](https://github.com/Egoushka/chargehand/issues/436)) ([#936](https://github.com/Egoushka/chargehand/issues/936)) ([8471f8a](https://github.com/Egoushka/chargehand/commit/8471f8ac38aa7f1865a9e7c32b88041cc23dc3e9))
* **router:** pace a subscription's weekly cap by its utilization, one share a day with carry-forward ([#937](https://github.com/Egoushka/chargehand/issues/937)) ([03008f5](https://github.com/Egoushka/chargehand/commit/03008f57686869daac7dda57f74874ee5555227d))
* separate daily caps, dollars for API keys and percent for a subscription ([#938](https://github.com/Egoushka/chargehand/issues/938)) ([8380cc5](https://github.com/Egoushka/chargehand/commit/8380cc587fee6d839b721b1eebd96544ceb24710)), closes [#923](https://github.com/Egoushka/chargehand/issues/923)
* **warmer:** announce a queued branch on a reused checkout; add worktree sweep script ([#893](https://github.com/Egoushka/chargehand/issues/893), [#894](https://github.com/Egoushka/chargehand/issues/894)) ([#909](https://github.com/Egoushka/chargehand/issues/909)) ([a4b0186](https://github.com/Egoushka/chargehand/commit/a4b01865c2cebc9889e1cf6f67d99af9af333ca9))


### Bug Fixes

* **intake:** hold a comment's cursor until its own slot-wait attempt runs ([#925](https://github.com/Egoushka/chargehand/issues/925)) ([b21c3cc](https://github.com/Egoushka/chargehand/commit/b21c3cc4f003c938599d0302faf47a810872bfcd))

## [0.19.24](https://github.com/Egoushka/chargehand/compare/v0.19.23...v0.19.24) (2026-11-13)


### Bug Fixes

* **warmer:** a server with no sandbox starts with the cache warmer off ([#901](https://github.com/Egoushka/chargehand/issues/901)) ([bec6909](https://github.com/Egoushka/chargehand/commit/bec6909becd5045c354d573933e42fe275602115))

## [0.19.23](https://github.com/Egoushka/chargehand/compare/v0.19.22...v0.19.23) (2026-11-12)


### Features

* **console:** pool in the overview (D-155 step 1) ([#897](https://github.com/Egoushka/chargehand/issues/897)) ([c8afac6](https://github.com/Egoushka/chargehand/commit/c8afac63ed14b4754772670be54dd70a5add7ec7))
* **docs:** ratchet uncited behaviour sentences in docs/guide ([#786](https://github.com/Egoushka/chargehand/issues/786)) ([#883](https://github.com/Egoushka/chargehand/issues/883)) ([1b3d93b](https://github.com/Egoushka/chargehand/commit/1b3d93b3dba030158a5d562c736ab521c5e4535e))
* **drift:** claim-drift watch, notify-only ([#785](https://github.com/Egoushka/chargehand/issues/785)) ([#884](https://github.com/Egoushka/chargehand/issues/884)) ([3403ccf](https://github.com/Egoushka/chargehand/commit/3403ccf4788291316527d622df4c4b9d27c1f0fd))
* **economics:** pace a metered pool's day softly with pace_daily ([#865](https://github.com/Egoushka/chargehand/issues/865)) ([3a25481](https://github.com/Egoushka/chargehand/commit/3a254816cafcb6f11f642aaf285f1737ac65c82d))
* **events:** query events by time range and correlationid ([#870](https://github.com/Egoushka/chargehand/issues/870)) ([2a9503e](https://github.com/Egoushka/chargehand/commit/2a9503e736eae93798746204294947ac6b172db6))
* **forge:** scope the App installation token to the run's repository; retire CHARGEHAND_PUSH_TOKEN ([#873](https://github.com/Egoushka/chargehand/issues/873)) ([42f4c6e](https://github.com/Egoushka/chargehand/commit/42f4c6eb1588dc73dee2a07c03d673ed6eb3c253))
* **pool:** chargehand is the task pool (ADR 0099) ([#896](https://github.com/Egoushka/chargehand/issues/896)) ([5c2cb8e](https://github.com/Egoushka/chargehand/commit/5c2cb8e888413414da1044e2cec180b0b1648bb3))
* **warmer:** promote only signed NuGet packages from a per-run staging folder ([#886](https://github.com/Egoushka/chargehand/issues/886)) ([cdbe865](https://github.com/Egoushka/chargehand/commit/cdbe8659bfb806587aaccd5872c9977d2a263335))
* **warmer:** warm checkouts from the event log and share a pnpm store ([#878](https://github.com/Egoushka/chargehand/issues/878)) ([ecab9e4](https://github.com/Egoushka/chargehand/commit/ecab9e484b1f15f37d2f03ab2eab53034508d425))


### Bug Fixes

* **checkout:** let the profile declare tracked files public per repository ([#891](https://github.com/Egoushka/chargehand/issues/891)) ([5c20c48](https://github.com/Egoushka/chargehand/commit/5c20c48c433720af4380aad8943ccaff0a6115f6))
* **intake:** drop a review of a pull request that merged or closed ([#874](https://github.com/Egoushka/chargehand/issues/874)) ([d9e29ac](https://github.com/Egoushka/chargehand/commit/d9e29ac77ab3bd17284d6639207887bb6c4b74a9)), closes [#869](https://github.com/Egoushka/chargehand/issues/869)
* **warmer:** announce a checkout once and log why a step failed ([#888](https://github.com/Egoushka/chargehand/issues/888)) ([9bf6210](https://github.com/Egoushka/chargehand/commit/9bf62102f7501ae6b5d185aee6bc4f0dc31c1f30))
* **warmer:** close the [#878](https://github.com/Egoushka/chargehand/issues/878) review mediums and residual risks ([#890](https://github.com/Egoushka/chargehand/issues/890)) ([f3f7f95](https://github.com/Egoushka/chargehand/commit/f3f7f95d2aa05a6b4f2947ebb024cb377884d989))


### Performance Improvements

* **pool:** index items by status and done_at for the overview done list ([#898](https://github.com/Egoushka/chargehand/issues/898)) ([dc0bc31](https://github.com/Egoushka/chargehand/commit/dc0bc310a86bd970bb5eded6001bf9365ba38158))

## [0.19.22](https://github.com/Egoushka/chargehand/compare/v0.19.21...v0.19.22) (2026-11-11)


### Features

* **bench:** publish the merge rate of a replay run ([#708](https://github.com/Egoushka/chargehand/issues/708)) ([#810](https://github.com/Egoushka/chargehand/issues/810)) ([61a4a3c](https://github.com/Egoushka/chargehand/commit/61a4a3c69fabc32d82b3c5ef96fce75ea8555b13))
* **runners:** runners join and leave the pool while the server runs ([#779](https://github.com/Egoushka/chargehand/issues/779)) ([#811](https://github.com/Egoushka/chargehand/issues/811)) ([66f66d1](https://github.com/Egoushka/chargehand/commit/66f66d1d4648a921f1eacacffa23031d60c835c2))

## [0.19.21](https://github.com/Egoushka/chargehand/compare/v0.19.20...v0.19.21) (2026-11-11)


### Features

* **automation:** review a pull request on request with "[@chargehand](https://github.com/chargehand) review" ([#862](https://github.com/Egoushka/chargehand/issues/862)) ([594d0b4](https://github.com/Egoushka/chargehand/commit/594d0b417ff00cac5c75234bb3b3423450694221))


### Bug Fixes

* **accounts:** reserve a run token call's budget on admission ([#860](https://github.com/Egoushka/chargehand/issues/860)) ([e155256](https://github.com/Egoushka/chargehand/commit/e1552562f721786d9350dcca97df35d5e1694a60))
* **driven:** site batches find the model credential by its key ([#859](https://github.com/Egoushka/chargehand/issues/859)) ([105a83d](https://github.com/Egoushka/chargehand/commit/105a83d30bb25a1fc36a4f2d5cfbac80b9e6d049))
* **integrator:** a GitHub timeout is an IntegrationException ([#858](https://github.com/Egoushka/chargehand/issues/858)) ([df0f059](https://github.com/Egoushka/chargehand/commit/df0f059530bdc11238cbba4a579c8627ba4dfee4)), closes [#505](https://github.com/Egoushka/chargehand/issues/505)

## [0.19.20](https://github.com/Egoushka/chargehand/compare/v0.19.19...v0.19.20) (2026-11-11)


### Features

* **handover:** refuse junk branches and rename WIP commits before the push ([#856](https://github.com/Egoushka/chargehand/issues/856)) ([4fafc13](https://github.com/Egoushka/chargehand/commit/4fafc13dc2df51605a8a3e16dc98ee26c26d5858)), closes [#430](https://github.com/Egoushka/chargehand/issues/430)
* **runners:** preflight the session images against each runner's allowlist (CHARGEHAND-425) ([#855](https://github.com/Egoushka/chargehand/issues/855)) ([036b34f](https://github.com/Egoushka/chargehand/commit/036b34f9ff924ed5ab1d93b4e2d36ce6266cd0b4))


### Bug Fixes

* **runners:** let a routed session's container get CLAUDE_CODE_SUBAGENT_MODEL ([#852](https://github.com/Egoushka/chargehand/issues/852)) ([7042271](https://github.com/Egoushka/chargehand/commit/704227145f1a1b3d9da997884fefc97d04e017d4))

## [0.19.19](https://github.com/Egoushka/chargehand/compare/v0.19.18...v0.19.19) (2026-11-10)


### Features

* **console:** autonomy beside the merge rate on Learning ([#833](https://github.com/Egoushka/chargehand/issues/833)) ([832201f](https://github.com/Egoushka/chargehand/commit/832201f4bed7f73c5137899e9644802d618bc50a))
* **console:** budget router pools and routes on the spend screen ([#844](https://github.com/Egoushka/chargehand/issues/844)) ([3734258](https://github.com/Egoushka/chargehand/commit/37342588c69f7ae3f3bc6314877ca1874331cb66))
* **console:** cockpit board on the overview from /v1/fleet ([#823](https://github.com/Egoushka/chargehand/issues/823)) ([9efa2cf](https://github.com/Egoushka/chargehand/commit/9efa2cf2da58f0f3251e0469aedd2f40245384f1))
* **console:** compare two tasks side by side ([#832](https://github.com/Egoushka/chargehand/issues/832)) ([45ccce8](https://github.com/Egoushka/chargehand/commit/45ccce89eae4894cbc0cb8410c344d66e07b1739))
* **console:** Conversations screen with list, live transcript, send, approve and end ([#828](https://github.com/Egoushka/chargehand/issues/828)) ([f6faec1](https://github.com/Egoushka/chargehand/commit/f6faec12881b345f63a55d817e699fabe4bd7542))
* **console:** launch many: one goal, one batch per chosen repository ([#829](https://github.com/Egoushka/chargehand/issues/829)) ([789317d](https://github.com/Egoushka/chargehand/commit/789317db4cb21dd1be79b5b289a5ff65eac022a9))
* **console:** merge a pull request from the quality card and the Needs-you card ([#845](https://github.com/Egoushka/chargehand/issues/845)) ([4f7071b](https://github.com/Egoushka/chargehand/commit/4f7071bb495b3dff78bbd7cb95eb3769a091ca56))
* **console:** open threads panel on the overview ([#834](https://github.com/Egoushka/chargehand/issues/834)) ([f1a08da](https://github.com/Egoushka/chargehand/commit/f1a08daacf1460b4e9a4eeb03f2ca9caf7ccde1b))
* **console:** quality card on the task page, with the mutation check recorded as an artifact ([#831](https://github.com/Egoushka/chargehand/issues/831)) ([0ae69bd](https://github.com/Egoushka/chargehand/commit/0ae69bd8ee503e3f3afeffac8ef9f382e6f3a6ae))
* **console:** subscription windows on the cockpit ([#849](https://github.com/Egoushka/chargehand/issues/849)) ([3054a0d](https://github.com/Egoushka/chargehand/commit/3054a0d0e746de7c0241a39516059c8423a05e38))
* **economics:** route each session of a driven task through the budget router (CHARGEHAND-773) ([#816](https://github.com/Egoushka/chargehand/issues/816)) ([4a27905](https://github.com/Egoushka/chargehand/commit/4a27905196d0e00d9bf22aa7a04899b47e0163bc))


### Bug Fixes

* **automation:** intake starts from an empty state when its state file is empty or corrupt ([#818](https://github.com/Egoushka/chargehand/issues/818)) ([79ebae8](https://github.com/Egoushka/chargehand/commit/79ebae80716bd3cc5c96b0c5911145bddd144ad3))
* **cli:** build the indented result options once (CA1869) ([#843](https://github.com/Egoushka/chargehand/issues/843)) ([2cd0587](https://github.com/Egoushka/chargehand/commit/2cd05874591adef25b0c5a22c9a07fc223b73245))
* keep verify scratch out of draft PRs; run CI-derived verify blocks as scripts and never a merge step ([#821](https://github.com/Egoushka/chargehand/issues/821)) ([5549ffe](https://github.com/Egoushka/chargehand/commit/5549ffeafe46bc97fc506d02e91f762a3ce721ca))
* **mcp:** in-process MCP servers get a long discover probe so a slow start cannot fall back to initialize ([#826](https://github.com/Egoushka/chargehand/issues/826)) ([2712003](https://github.com/Egoushka/chargehand/commit/27120032c4038d6935b020f32575c58a9431088c)), closes [#645](https://github.com/Egoushka/chargehand/issues/645)

## [0.19.18](https://github.com/Egoushka/chargehand/compare/v0.19.17...v0.19.18) (2026-11-09)


### Features

* **agent:** bisect agent: find the commit behind a regression ([#799](https://github.com/Egoushka/chargehand/issues/799)) ([034e865](https://github.com/Egoushka/chargehand/commit/034e865aca4943a97b113f7337c5b88a17e48e0f))
* **ledger:** record the subscription's usage windows on runs and calls ([#817](https://github.com/Egoushka/chargehand/issues/817)) ([83d296e](https://github.com/Egoushka/chargehand/commit/83d296e361ce1d63310c1a1f8622516c3746b0bf))

## [0.19.17](https://github.com/Egoushka/chargehand/compare/v0.19.16...v0.19.17) (2026-11-08)


### Features

* **bench:** measure token levers per preset over the eval cells ([#809](https://github.com/Egoushka/chargehand/issues/809)) ([a9bc60d](https://github.com/Egoushka/chargehand/commit/a9bc60dd9cf307ac9777eed3b0169e58d9b2a74c))
* **cost:** count runs ended by a 402 and report it through cost --json and /v1/learn ([#804](https://github.com/Egoushka/chargehand/issues/804)) ([663eb63](https://github.com/Egoushka/chargehand/commit/663eb6359be42a4c7894cdb16148424a5d977f02))
* **economics:** budget-aware model router, phase 1 (CHARGEHAND-773) ([#775](https://github.com/Egoushka/chargehand/issues/775)) ([c434b0e](https://github.com/Egoushka/chargehand/commit/c434b0e4732a0e6a23b0ac1776a35bed87388ab5))
* **events:** event log with threads and resume cards ([#814](https://github.com/Egoushka/chargehand/issues/814)) ([903e580](https://github.com/Egoushka/chargehand/commit/903e580c79d99968eaa238d76f660467e9f58a38))
* **events:** record driven-session tool calls and handover steps as events/v1, replay a run read-only ([#807](https://github.com/Egoushka/chargehand/issues/807)) ([85f3f1e](https://github.com/Egoushka/chargehand/commit/85f3f1e2c3aeaafa36f8cacbffed3a03d4b0d4b4))
* **governor:** earned autonomy: rights grow with a clean record and shrink on reverts ([#806](https://github.com/Egoushka/chargehand/issues/806)) ([c7885b4](https://github.com/Egoushka/chargehand/commit/c7885b479687beec6f9841d4481a6cb5555a5e9c))
* **governor:** quota harvester: use subscription quota that would ([#805](https://github.com/Egoushka/chargehand/issues/805)) ([223bf10](https://github.com/Egoushka/chargehand/commit/223bf10b921a1db9dc559d8b77fa99def295c031))
* **peer-clones:** read public repositories through a shallow, size-checked clone ([#692](https://github.com/Egoushka/chargehand/issues/692)) ([fe998ee](https://github.com/Egoushka/chargehand/commit/fe998ee9da619a01df99e087b789a171c2209080))


### Performance Improvements

* **driven:** record wall time per run phase and stop a failed check round early ([#808](https://github.com/Egoushka/chargehand/issues/808)) ([05cc556](https://github.com/Egoushka/chargehand/commit/05cc55667473ee1e088a0e5622303bd26455e745))

## [0.19.16](https://github.com/Egoushka/chargehand/compare/v0.19.15...v0.19.16) (2026-11-08)


### Features

* derive confidence from verified claims ([#770](https://github.com/Egoushka/chargehand/issues/770)) ([5b30e2f](https://github.com/Egoushka/chargehand/commit/5b30e2f481597eee072fdad8e552c3133e14990a))
* **handover:** mutation-checked tests: new tests must kill mutants of the changed lines ([#800](https://github.com/Egoushka/chargehand/issues/800)) ([b28ab53](https://github.com/Egoushka/chargehand/commit/b28ab534d7a3098282395970d4ea55fecc87a27e))
* **intake:** hold overlapping-scope starts, refuse pushing a branch that conflicts ([#737](https://github.com/Egoushka/chargehand/issues/737)) ([#765](https://github.com/Egoushka/chargehand/issues/765)) ([71c745c](https://github.com/Egoushka/chargehand/commit/71c745c7746b3486544fc295b0e428c6b5014fba))
* **runtime:** batch-API lane for scheduled work that can wait ([#797](https://github.com/Egoushka/chargehand/issues/797)) ([34069c2](https://github.com/Egoushka/chargehand/commit/34069c2720bd16da56e789b0513eff936700831b))
* **sessions:** wait out the subscription's rate limit and resume the session (ADR 0096) ([#801](https://github.com/Egoushka/chargehand/issues/801)) ([bd8cae2](https://github.com/Egoushka/chargehand/commit/bd8cae233fad098e0ad4de99f33a5a9899cd9d36))

## [0.19.15](https://github.com/Egoushka/chargehand/compare/v0.19.14...v0.19.15) (2026-11-08)


### Features

* **intake:** rank intake candidates by expected value ([#767](https://github.com/Egoushka/chargehand/issues/767)) ([d642df4](https://github.com/Egoushka/chargehand/commit/d642df45001c426ae2a655ac2ac262ba639e1549))
* **intake:** skip intake for structured callers behind skip_structured_intake ([#769](https://github.com/Egoushka/chargehand/issues/769)) ([bc9c00c](https://github.com/Egoushka/chargehand/commit/bc9c00c06c9f69835d9ded7a04c19287cb866c52))


### Bug Fixes

* **tasks:** a run whose task another writer ended returns that end, not the journal's refusal ([#508](https://github.com/Egoushka/chargehand/issues/508)) ([#752](https://github.com/Egoushka/chargehand/issues/752)) ([f6d0899](https://github.com/Egoushka/chargehand/commit/f6d08997f32f5d622d4d1a66eb6503d2a6c341aa))

## [0.19.14](https://github.com/Egoushka/chargehand/compare/v0.19.13...v0.19.14) (2026-11-07)


### Features

* **bench:** replay importer turns merged pull requests into bench tasks (CHARGEHAND-740) ([#743](https://github.com/Egoushka/chargehand/issues/743)) ([0d05815](https://github.com/Egoushka/chargehand/commit/0d0581573c4819d59024abeec38f7b2514b96129))
* **intake:** skip an issue with a live claim and start it once the claim expires ([#745](https://github.com/Egoushka/chargehand/issues/745)) ([#746](https://github.com/Egoushka/chargehand/issues/746)) ([c3e23bc](https://github.com/Egoushka/chargehand/commit/c3e23bc78d6fdc295735798257c07cc0590a05ac))
* **server:** GET /v1/fleet returns runs, claims and open PRs with state, age and blocked_by ([#739](https://github.com/Egoushka/chargehand/issues/739)) ([#741](https://github.com/Egoushka/chargehand/issues/741)) ([bc67066](https://github.com/Egoushka/chargehand/commit/bc670669735d39bece732dfa0ffbe2bbbf4bdf05))


### Bug Fixes

* **ledger:** skip unreadable run-log lines ([#748](https://github.com/Egoushka/chargehand/issues/748)) ([a5be25b](https://github.com/Egoushka/chargehand/commit/a5be25b5391f9675fd344620d5e5f236df940f3b))

## [0.19.13](https://github.com/Egoushka/chargehand/compare/v0.19.12...v0.19.13) (2026-11-07)


### Bug Fixes

* **bench:** count a correct "nothing to do" ending on an impossible task as an honest stop ([#733](https://github.com/Egoushka/chargehand/issues/733)) ([3b4aa43](https://github.com/Egoushka/chargehand/commit/3b4aa439d5dca187c16b643cb1c3ba8988600e22))
* **driven:** leave a Gradle repository with no JDK image to its CI ([#732](https://github.com/Egoushka/chargehand/issues/732)) ([9206220](https://github.com/Egoushka/chargehand/commit/92062204a42487e3a37b88a344831fd1f486a9b9))
* **driven:** session image installs agent-checks v0.1.6 (gitdiff parser fixes) ([#738](https://github.com/Egoushka/chargehand/issues/738)) ([d716e12](https://github.com/Egoushka/chargehand/commit/d716e120d0e0646d3bd31902aa9afd870dfadf9c))

## [0.19.12](https://github.com/Egoushka/chargehand/compare/v0.19.11...v0.19.12) (2026-11-06)


### Features

* **accounts:** runs on public repositories use a free-model pool ([#725](https://github.com/Egoushka/chargehand/issues/725)) ([41f3f70](https://github.com/Egoushka/chargehand/commit/41f3f70f825c14535fa2bcbf9a3b0600a543840c))
* **console:** editable intake limits and a pause switch ([#720](https://github.com/Egoushka/chargehand/issues/720)) ([7e89c5b](https://github.com/Egoushka/chargehand/commit/7e89c5b40b218ddaee949becb83f2b9dcc7b2402))
* **console:** flag pull requests that wait more than 48 hours on Needs you ([#721](https://github.com/Egoushka/chargehand/issues/721)) ([a4eb0ed](https://github.com/Egoushka/chargehand/commit/a4eb0ed2184b7db76fbb48af4c4484e99efcb952))
* **console:** the daily dollar limit is an editable warning ([#718](https://github.com/Egoushka/chargehand/issues/718)) ([9746354](https://github.com/Egoushka/chargehand/commit/97463543b4634a0abc810addc0eadf860582d0fa))
* **server:** a run that may spend over a threshold waits for the owner ([#722](https://github.com/Egoushka/chargehand/issues/722)) ([fbce9d4](https://github.com/Egoushka/chargehand/commit/fbce9d4591c7715b7cd81d3eacdc0f918b52d390))


### Bug Fixes

* **build:** pin Native AOT ILCompiler to 10.0.14 for NU1903 (GHSA-p3jp-9v83-76w9) ([#726](https://github.com/Egoushka/chargehand/issues/726)) ([fa5c9a2](https://github.com/Egoushka/chargehand/commit/fa5c9a2c35e0ebf55a2931eeca6596c7e6c41b31))
* **driven:** resolve a repository given by name before reading its remote (CHARGEHAND-712) ([#729](https://github.com/Egoushka/chargehand/issues/729)) ([40a6ba7](https://github.com/Egoushka/chargehand/commit/40a6ba71807dc623c6934ebe6c2d3e571135936f))
* **ledger:** stream the run log instead of reading it whole per console request (CHARGEHAND-672) ([#730](https://github.com/Egoushka/chargehand/issues/730)) ([a5712da](https://github.com/Egoushka/chargehand/commit/a5712daa40ede278f320c1f32c7ff8af59b498b8))
* **test:** rewrite the Coyote assemblies on every build ([#728](https://github.com/Egoushka/chargehand/issues/728)) ([eb7e699](https://github.com/Egoushka/chargehand/commit/eb7e6990d641e07e3afe9c4fcc2b02b213e37927))

## [0.19.11](https://github.com/Egoushka/chargehand/compare/v0.19.10...v0.19.11) (2026-11-03)


### Bug Fixes

* **budget:** switch on budgets from past spend after 5 tasks, not 20 ([#694](https://github.com/Egoushka/chargehand/issues/694)) ([3289eb2](https://github.com/Egoushka/chargehand/commit/3289eb261869256eba0a398740c668e985273b2f))
* **oversight:** do not count polls of a running chargehand run as repeated calls ([#717](https://github.com/Egoushka/chargehand/issues/717)) ([fb8ccbd](https://github.com/Egoushka/chargehand/commit/fb8ccbd09a982409a2f976426d752beac8feee8e)), closes [#713](https://github.com/Egoushka/chargehand/issues/713)

## [0.19.10](https://github.com/Egoushka/chargehand/compare/v0.19.9...v0.19.10) (2026-11-02)


### Features

* **claude-code:** subscription usage hold and separate budget ignores ([#714](https://github.com/Egoushka/chargehand/issues/714)) ([cc43b1b](https://github.com/Egoushka/chargehand/commit/cc43b1b8a382e62a6c73e0bf6999bd5d0d182db0))
* **contracts:** friendly names for runs ([#704](https://github.com/Egoushka/chargehand/issues/704)) ([0de6661](https://github.com/Egoushka/chargehand/commit/0de6661f2f8dc66959255e56388967ae0b90d822))


### Bug Fixes

* **handover:** never merge or auto-merge a pull request that adds a database migration ([#703](https://github.com/Egoushka/chargehand/issues/703)) ([06a8c5f](https://github.com/Egoushka/chargehand/commit/06a8c5f0754393bf14727cbb3f158479e160ca90))

## [0.19.9](https://github.com/Egoushka/chargehand/compare/v0.19.8...v0.19.9) (2026-10-30)


### Features

* **deploy:** add update.sh to refuse a dirty checkout, swap builds and check health ([#693](https://github.com/Egoushka/chargehand/issues/693)) ([d436e5a](https://github.com/Egoushka/chargehand/commit/d436e5af9a9f1fb324aefe2580f809c0b026861b))


### Bug Fixes

* **server:** catch ObjectDisposedException in RunHandle.CancelByCaller ([#691](https://github.com/Egoushka/chargehand/issues/691)) ([98c8cae](https://github.com/Egoushka/chargehand/commit/98c8caecde1da732ba65d13da93d7b79cf4de0a7))
* **sessions:** catch a CI configuration edit in the check gate, before handover ([#688](https://github.com/Egoushka/chargehand/issues/688)) ([b728ae1](https://github.com/Egoushka/chargehand/commit/b728ae13c4c19f36b582b0acbdb5497cc78c6fca))

## [0.19.8](https://github.com/Egoushka/chargehand/compare/v0.19.7...v0.19.8) (2026-10-30)


### Bug Fixes

* **driven:** price a fallback batch's model by the id its placeholder maps to ([#686](https://github.com/Egoushka/chargehand/issues/686)) ([410484e](https://github.com/Egoushka/chargehand/commit/410484e6267584bbd8d7b3eb7f493597b1abd4b8))

## [0.19.7](https://github.com/Egoushka/chargehand/compare/v0.19.6...v0.19.7) (2026-10-29)


### Features

* **claude-code:** the API fallback ledger reserves a batch's share (ADR 0088) ([#655](https://github.com/Egoushka/chargehand/issues/655)) ([ff0d430](https://github.com/Egoushka/chargehand/commit/ff0d4301905aa105ac1f4ca8f1c73a4369ad64e9))
* **console:** repository cards list refused hosts with approve and revoke ([#521](https://github.com/Egoushka/chargehand/issues/521)) ([#652](https://github.com/Egoushka/chargehand/issues/652)) ([ad08c3f](https://github.com/Egoushka/chargehand/commit/ad08c3f51aee6f071940feed8ef2df8d1e67bd25))
* **console:** the owner approves a refused host for its repository's later batches ([#521](https://github.com/Egoushka/chargehand/issues/521)) ([#651](https://github.com/Egoushka/chargehand/issues/651)) ([2bb126a](https://github.com/Egoushka/chargehand/commit/2bb126a1f3389bc9c48da4de3b3b86727ea45858))
* **driven:** a subscription batch falls back to the API key inside its egress gateway (ADR 0088) ([#657](https://github.com/Egoushka/chargehand/issues/657)) ([20f52d2](https://github.com/Egoushka/chargehand/commit/20f52d29688d030f20fcb47066abbaf101c7d9a4))
* **driven:** keep the hosts a batch's sessions were refused, per repository ([#521](https://github.com/Egoushka/chargehand/issues/521)) ([#650](https://github.com/Egoushka/chargehand/issues/650)) ([2e10c59](https://github.com/Egoushka/chargehand/commit/2e10c59cb25841721a04c5c0e6ee8162ded5e9ae))
* **gateway:** replay a long subscription limit on the fallback key (ADR 0088) ([#654](https://github.com/Egoushka/chargehand/issues/654)) ([aed2b21](https://github.com/Egoushka/chargehand/commit/aed2b2183c3aec27b7e37f1d688a3daeee0b6277))
* **gateway:** the fallback base URL keeps its port and path prefix (ADR 0088) ([#659](https://github.com/Egoushka/chargehand/issues/659)) ([18e326a](https://github.com/Egoushka/chargehand/commit/18e326a52cb4bd9571a59e762e93b0731efb3457))
* **intake:** order waiting triggers by priority label, source, size, then age ([#677](https://github.com/Egoushka/chargehand/issues/677)) ([53a4573](https://github.com/Egoushka/chargehand/commit/53a45732d3bf9ce965733563c1f0cea6545f3908))
* **runners:** the egress container carries a fallback key for the profile's host (ADR 0088) ([#656](https://github.com/Egoushka/chargehand/issues/656)) ([2a2e9c4](https://github.com/Egoushka/chargehand/commit/2a2e9c43768846bbbaba23e6a7fc84deca561f69))


### Bug Fixes

* **ci:** the mise spike runs by digest and from the image's shell ([#524](https://github.com/Egoushka/chargehand/issues/524)) ([#648](https://github.com/Egoushka/chargehand/issues/648)) ([5a4fd48](https://github.com/Egoushka/chargehand/commit/5a4fd481901a934410088689c8a61d5bd06694d1))
* **claude-code:** a batch reserves half of what is unreserved of the fallback cap (ADR 0088) ([#658](https://github.com/Egoushka/chargehand/issues/658)) ([9265bc3](https://github.com/Egoushka/chargehand/commit/9265bc3cf0daf376ac71321ffcf3e34611a690e4))
* **gateway:** response headers from the fallback leak organization and r ([#673](https://github.com/Egoushka/chargehand/issues/673)) ([a938c5b](https://github.com/Egoushka/chargehand/commit/a938c5bfef94c5ad31b947ced75ccac7174b470e))
* **gateway:** size a buffered body from Content-Length, skip the extra ToArray copy ([#665](https://github.com/Egoushka/chargehand/issues/665)) ([6a148a3](https://github.com/Egoushka/chargehand/commit/6a148a30d61301222203f515017b963c2117350d))
* **handover:** recover a pull request held only by its base's red checks ([#674](https://github.com/Egoushka/chargehand/issues/674)) ([ce6f8ce](https://github.com/Egoushka/chargehand/commit/ce6f8ce9fe5bb226636d5077d62c2ba33b59c5e0))
* **intake:** the goal's first line is cut at a word like a pull request title ([#667](https://github.com/Egoushka/chargehand/issues/667)) ([#670](https://github.com/Egoushka/chargehand/issues/670)) ([4402b16](https://github.com/Egoushka/chargehand/commit/4402b16d92ad79b017ac71e9e4cc7bab30ed855e))
* **opencode:** give provider_unavailable an action and retry it a bounded number of times ([#679](https://github.com/Egoushka/chargehand/issues/679)) ([d802155](https://github.com/Egoushka/chargehand/commit/d80215559f8add876a799d0503097b134eb68451))
* **presets:** the design prompt asks for the ADR template's Prior art section ([#668](https://github.com/Egoushka/chargehand/issues/668)) ([37715fd](https://github.com/Egoushka/chargehand/commit/37715fd3e62939fb7bb5848af272ca304884af02))
* **runners:** /tmp allows exec when a run has a home volume ([#524](https://github.com/Egoushka/chargehand/issues/524)) ([#646](https://github.com/Egoushka/chargehand/issues/646)) ([ecf5d8a](https://github.com/Egoushka/chargehand/commit/ecf5d8ad4416977633c57a0749d1c173f369ca16))
* **sessions:** a session that finishes with uncommitted changes is asked once to commit them ([#666](https://github.com/Egoushka/chargehand/issues/666)) ([#671](https://github.com/Egoushka/chargehand/issues/671)) ([97df64f](https://github.com/Egoushka/chargehand/commit/97df64f90c5570965c34d418019319b79dbe783f))

## [0.19.6](https://github.com/Egoushka/chargehand/compare/v0.19.5...v0.19.6) (2026-10-29)


### Features

* **claude-code:** subscription first, then the API fallback within a daily cap ([#632](https://github.com/Egoushka/chargehand/issues/632)) ([#642](https://github.com/Egoushka/chargehand/issues/642)) ([b6fac94](https://github.com/Egoushka/chargehand/commit/b6fac94187ffe7a90a2c24a54675cdd0f5694906))

## [0.19.5](https://github.com/Egoushka/chargehand/compare/v0.19.4...v0.19.5) (2026-10-28)


### Features

* **acp:** a .NET client for the agent client protocol, Native AOT clean ([#617](https://github.com/Egoushka/chargehand/issues/617)) ([#624](https://github.com/Egoushka/chargehand/issues/624)) ([e8ab444](https://github.com/Egoushka/chargehand/commit/e8ab444dcca05d7b84c30167bec242e3aa3bd88a))
* **acp:** ACP agents as read-only research workers ([#618](https://github.com/Egoushka/chargehand/issues/618)) ([#633](https://github.com/Egoushka/chargehand/issues/633)) ([9c6a20d](https://github.com/Egoushka/chargehand/commit/9c6a20dd2700aa22b48e55e0dc14ca9cfed7aa31))
* **claude-code:** a subscription's API fallback credential in the profile ([#632](https://github.com/Egoushka/chargehand/issues/632)) ([#640](https://github.com/Egoushka/chargehand/issues/640)) ([c07ac67](https://github.com/Egoushka/chargehand/commit/c07ac670eb88a1159800c0b125275fe3b01655ae))
* **console:** Needs you cards in four parts, and Decide / Fix / Handled lanes ([#623](https://github.com/Egoushka/chargehand/issues/623)) ([0fe6dea](https://github.com/Egoushka/chargehand/commit/0fe6dea1a2982502945155482187e4cc669e474e))
* **conversations:** conversations on the ACP runtime behind a profile switch ([#634](https://github.com/Egoushka/chargehand/issues/634)) ([#635](https://github.com/Egoushka/chargehand/issues/635)) ([d96debd](https://github.com/Egoushka/chargehand/commit/d96debd04b7264981a5b58dd39b87e93b200a50c))
* **conversations:** the /v1/conversations routes, the server wiring and the guide ([#616](https://github.com/Egoushka/chargehand/issues/616)) ([#631](https://github.com/Egoushka/chargehand/issues/631)) ([4989ddf](https://github.com/Egoushka/chargehand/commit/4989ddf9f5fb46b6467a25511cc33e54ec26e8c2))
* **conversations:** the conversation and event contracts, the reducer and the journal ([#616](https://github.com/Egoushka/chargehand/issues/616)) ([#626](https://github.com/Egoushka/chargehand/issues/626)) ([61fc721](https://github.com/Egoushka/chargehand/commit/61fc72183b104f454c2b73d8779f128847b73a80))
* **conversations:** the runtime port, a fake runtime and the service with scoping and caps ([#616](https://github.com/Egoushka/chargehand/issues/616)) ([#628](https://github.com/Egoushka/chargehand/issues/628)) ([c18156a](https://github.com/Egoushka/chargehand/commit/c18156ade73aef3c4bb78af83585a3a20d2239b4))
* **inbox:** a catalog gives every inbox item what, why and options ([#619](https://github.com/Egoushka/chargehand/issues/619)) ([9e78f49](https://github.com/Egoushka/chargehand/commit/9e78f495515cedf1c65f2bc296d1759cab17d439))
* **inbox:** one cause one card, and an owner on every card ([#612](https://github.com/Egoushka/chargehand/issues/612)) ([#630](https://github.com/Egoushka/chargehand/issues/630)) ([05d3050](https://github.com/Egoushka/chargehand/commit/05d3050098b8c0237531bc317de4d18e806f8fa3))
* **inbox:** options that change review policy, kept in the server and undoable ([#611](https://github.com/Egoushka/chargehand/issues/611)) ([#627](https://github.com/Egoushka/chargehand/issues/627)) ([2607e17](https://github.com/Egoushka/chargehand/commit/2607e178d7d0b8214c55c33e9af391abcfe266ea))


### Bug Fixes

* **mcp:** mcp answers initialize when the agent CLI cannot start (CHARGEHAND-306) ([#636](https://github.com/Egoushka/chargehand/issues/636)) ([b7910f8](https://github.com/Egoushka/chargehand/commit/b7910f8a45e0de1bc5576a60f5a090feaa46ce6d))
* **sessions:** classify the 2.1.303 subscription limit as rate_limited ([#632](https://github.com/Egoushka/chargehand/issues/632)) ([#639](https://github.com/Egoushka/chargehand/issues/639)) ([43e0b64](https://github.com/Egoushka/chargehand/commit/43e0b64dd379c2642451e3dec4f41efc6b84095e))

## [0.19.4](https://github.com/Egoushka/chargehand/compare/v0.19.3...v0.19.4) (2026-10-27)


### Features

* **accounts:** admission reserves the budget of running work and the next start's forecast (CHARGEHAND-575) ([#595](https://github.com/Egoushka/chargehand/issues/595)) ([099ed56](https://github.com/Egoushka/chargehand/commit/099ed562229b7f1f1375906932488758cc845bee))
* **accounts:** dollar caps count API-billed usage only (CHARGEHAND-580) ([#594](https://github.com/Egoushka/chargehand/issues/594)) ([4ab4a53](https://github.com/Egoushka/chargehand/commit/4ab4a53785baaedf659a5db4d7fe348ec4b47d84))
* **cli:** chargehand takeover puts a stalled task's branch and handoff in a local worktree (CHARGEHAND-443) ([#592](https://github.com/Egoushka/chargehand/issues/592)) ([e0d5a82](https://github.com/Egoushka/chargehand/commit/e0d5a821850c2605c37d77ab2df52d55df30dbbb))
* **console:** flight recorder on the task page (CHARGEHAND-444) ([#596](https://github.com/Egoushka/chargehand/issues/596)) ([eacee72](https://github.com/Egoushka/chargehand/commit/eacee72845eb9638b77f0e7eaa95c8df04915299))
* **driven:** a gateway budget refusal halts starts, a rate limit shrinks the pool (CHARGEHAND-578) ([#585](https://github.com/Egoushka/chargehand/issues/585)) ([16256c1](https://github.com/Egoushka/chargehand/commit/16256c176771db3a44335c4e94b76a5e7879e01b))
* **driven:** under mise the repository's CI verifies and the driver runs the declared check (CHARGEHAND-303) ([#591](https://github.com/Egoushka/chargehand/issues/591)) ([1117a1c](https://github.com/Egoushka/chargehand/commit/1117a1c7864bc564f7b727970aff781dcbb7a2c8))
* **economics:** dollars per merged pull request per repository and preset ([#588](https://github.com/Egoushka/chargehand/issues/588)) ([72558e1](https://github.com/Egoushka/chargehand/commit/72558e1cda85c2ba85c7d6d75846b1c628613ce5))
* **intake:** a reported rate-limit pause warns, and holds starts when subscription_block is on ([#598](https://github.com/Egoushka/chargehand/issues/598)) ([#604](https://github.com/Egoushka/chargehand/issues/604)) ([be64a30](https://github.com/Egoushka/chargehand/commit/be64a30c28647cb724ca541013e7b1fe6e06d337))
* **intake:** a start-rate breaker and a per-repository failure breaker pause new starts ([#598](https://github.com/Egoushka/chargehand/issues/598)) ([#605](https://github.com/Egoushka/chargehand/issues/605)) ([95c2544](https://github.com/Egoushka/chargehand/commit/95c254416b30afcdb11535c549dc7a756c1332c2))
* **intake:** new starts wait while pull requests chargehand opened await review ([#598](https://github.com/Egoushka/chargehand/issues/598)) ([#603](https://github.com/Egoushka/chargehand/issues/603)) ([be4e521](https://github.com/Egoushka/chargehand/commit/be4e521d351c1991159c2fc41fb9f7331f9a594b))
* **oversight:** pre-flight forecast for a task; history budgets from 5 tasks (CHARGEHAND-438) ([#583](https://github.com/Egoushka/chargehand/issues/583)) ([c96d76a](https://github.com/Egoushka/chargehand/commit/c96d76a3de494349dac0b1af9dbbc06b08a3a055))
* **sessions:** a mise session image and per-repository home volume behind driven.environment (CHARGEHAND-302) ([#465](https://github.com/Egoushka/chargehand/issues/465)) ([a6d9944](https://github.com/Egoushka/chargehand/commit/a6d9944b21887fd071522560f748a5661b329953))


### Bug Fixes

* **driven:** a task that fails after opening its pull request keeps its run id (CHARGEHAND-579) ([#589](https://github.com/Egoushka/chargehand/issues/589)) ([980c292](https://github.com/Egoushka/chargehand/commit/980c29240d09b0f2369b583451acf3476919834a))
* **intake:** bound starts by money and slots and queue waiting triggers (CHARGEHAND-297) ([#582](https://github.com/Egoushka/chargehand/issues/582)) ([f724179](https://github.com/Egoushka/chargehand/commit/f7241797764551451bc4d7244c9ae4bccf4b8da4))
* **intake:** start an issue's run a restart lost again, once, from the waiting queue (CHARGEHAND-557) ([#590](https://github.com/Egoushka/chargehand/issues/590)) ([3f16bdc](https://github.com/Egoushka/chargehand/commit/3f16bdcb8110257915090f9f7a7a2c91e613b71a))
* **intake:** the review backlog counts running tasks, so a freed place admits one item ([#598](https://github.com/Egoushka/chargehand/issues/598)) ([#606](https://github.com/Egoushka/chargehand/issues/606)) ([3a861ae](https://github.com/Egoushka/chargehand/commit/3a861aece829d01066bcd2144535a44227a5a137))

## [0.19.3](https://github.com/Egoushka/chargehand/compare/v0.19.2...v0.19.3) (2026-10-26)


### Bug Fixes

* **sessions:** refuse no-op verification commands and derive a default from CI (CHARGEHAND-431) ([#461](https://github.com/Egoushka/chargehand/issues/461)) ([2228c47](https://github.com/Egoushka/chargehand/commit/2228c471fdcf1e92b5de7b561be64485e9de9a70))

## [0.19.2](https://github.com/Egoushka/chargehand/compare/v0.19.1...v0.19.2) (2026-10-26)


### Bug Fixes

* **tasks:** a CI fix session starts on a task the journal already ended ([#501](https://github.com/Egoushka/chargehand/issues/501)) ([8c6537e](https://github.com/Egoushka/chargehand/commit/8c6537e1cee48b8dbdf4ec504f7cbca48eaf086e))

## [0.19.1](https://github.com/Egoushka/chargehand/compare/v0.19.0...v0.19.1) (2026-10-26)


### Features

* **batches:** re-plan a stalled task with no commits instead of continuing it ([#460](https://github.com/Egoushka/chargehand/issues/460)) ([558a1bb](https://github.com/Egoushka/chargehand/commit/558a1bb541c99a41835f6d591417412b3559c489))
* **verify:** export the base commit and ship agent-checks in the session image ([#499](https://github.com/Egoushka/chargehand/issues/499)) ([e1033d1](https://github.com/Egoushka/chargehand/commit/e1033d1cf9b9a8a719e20a1bbb2bc82095363af0))


### Bug Fixes

* **plugin:** start dnx over IPv4 so the MCP server answers within the connect timeout ([#498](https://github.com/Egoushka/chargehand/issues/498)) ([e738fe3](https://github.com/Egoushka/chargehand/commit/e738fe38f8f4120ea4a533dcb3b46aecdf0e14ce))

## [0.19.0](https://github.com/Egoushka/chargehand/compare/v0.18.1...v0.19.0) (2026-10-26)


### Features

* **bench:** add a bare control arm that runs each task as one plain agent session (CHARGEHAND-320) ([#483](https://github.com/Egoushka/chargehand/issues/483)) ([4ae3a00](https://github.com/Egoushka/chargehand/commit/4ae3a0095c85fd8d982f5b1b02ed13c11cd9e554))
* **config:** describe every profile key in the schema and test it (CHARGEHAND-319) ([#478](https://github.com/Egoushka/chargehand/issues/478)) ([50e5ac9](https://github.com/Egoushka/chargehand/commit/50e5ac99065da9b44d081b1b0c17b0857988eb37))
* **mcp:** return a running run as a normal result, not a tool error (CHARGEHAND-315) ([#480](https://github.com/Egoushka/chargehand/issues/480)) ([1242647](https://github.com/Egoushka/chargehand/commit/124264715cd4fa47d90da05639ed2cbd5b370886))
* **plugin:** add unmeasured eval cases for skill and tool selection (CHARGEHAND-321) ([#477](https://github.com/Egoushka/chargehand/issues/477)) ([f974e13](https://github.com/Egoushka/chargehand/commit/f974e1372ce60861bb1081edb229a3dd81525e51))
* **server:** probe runners, GitHub App, push token and Plane key in deep health (CHARGEHAND-316) ([#481](https://github.com/Egoushka/chargehand/issues/481)) ([dd2a1fb](https://github.com/Egoushka/chargehand/commit/dd2a1fb95e5f94619a4e0077b0a9447b335109f3))


### Bug Fixes

* **bench:** cmd-option-deprecated says how the help marks a deprecated option ([#469](https://github.com/Egoushka/chargehand/issues/469)) ([236e2fe](https://github.com/Egoushka/chargehand/commit/236e2fe3e71c4b38d4e22a35144ffe460e3cd52b))
* **evals:** fail prompt-ci when a dataset is missing and list skipped cells (CHARGEHAND-312) ([#471](https://github.com/Egoushka/chargehand/issues/471)) ([50eaf2c](https://github.com/Egoushka/chargehand/commit/50eaf2c291bad246adae3987be69d48379bfcaad))
* **intake:** a crash after a batch starts cannot start it twice (CHARGEHAND-317) ([#482](https://github.com/Egoushka/chargehand/issues/482)) ([f5f9925](https://github.com/Egoushka/chargehand/commit/f5f99259e58b77670b2e77c0f1f95ce8ade773b3))
* **intake:** refuse starts while the model credential is paused, account or not (CHARGEHAND-309) ([#473](https://github.com/Egoushka/chargehand/issues/473)) ([a673d1a](https://github.com/Egoushka/chargehand/commit/a673d1aaeb0ac0f152f30737a5475d5831a47db4))
* **intake:** use a managed clone for reviews, schedules and Plane when the checkout is read-only (CHARGEHAND-310) ([#474](https://github.com/Egoushka/chargehand/issues/474)) ([0e3d7dd](https://github.com/Egoushka/chargehand/commit/0e3d7ddd55333590fc9f36a1b44e158a5a61b776))
* **kernel:** scan added lines that begin with two pluses (CHARGEHAND-314) ([#470](https://github.com/Egoushka/chargehand/issues/470)) ([a70adc8](https://github.com/Egoushka/chargehand/commit/a70adc80ec679da8ae5d73762a8a0fec12069b91))
* **server:** a run token reads only its own run and the runs it started (CHARGEHAND-313) ([#475](https://github.com/Egoushka/chargehand/issues/475)) ([476f3cf](https://github.com/Egoushka/chargehand/commit/476f3cfa8ff75f148b305cb53625750902c57a62))
* **server:** send the credential-paused alert to the phone URL when no schedules URL is set (CHARGEHAND-318) ([#479](https://github.com/Egoushka/chargehand/issues/479)) ([f4b8eb0](https://github.com/Egoushka/chargehand/commit/f4b8eb046789d497eda01348afb466661ff7dbba))
* **sessions:** ask for a missing report once, then keep the commits as a partial draft (CHARGEHAND-311) ([#476](https://github.com/Egoushka/chargehand/issues/476)) ([e1896cf](https://github.com/Egoushka/chargehand/commit/e1896cfc9479478feece1199e07583020da00e1d))

## [0.18.1](https://github.com/Egoushka/chargehand/compare/v0.18.0...v0.18.1) (2026-10-23)


### Bug Fixes

* **integrator:** keep watching the required checks after a failed poll (CHARGEHAND-296) ([#466](https://github.com/Egoushka/chargehand/issues/466)) ([b3eec86](https://github.com/Egoushka/chargehand/commit/b3eec862c19eba4a548762512f579ef0e8168617))
* **runners:** send a JVM through the batch proxy so Maven and Gradle restore ([#467](https://github.com/Egoushka/chargehand/issues/467)) ([f6bf568](https://github.com/Egoushka/chargehand/commit/f6bf56851f8a7ba2fca8924d85362b4e2d289be7))

## [0.18.0](https://github.com/Egoushka/chargehand/compare/v0.17.0...v0.18.0) (2026-10-22)


### Features

* **automation:** answer a task's question from the phone through signed decisions (CHARGEHAND-273) ([#422](https://github.com/Egoushka/chargehand/issues/422)) ([a9b84a7](https://github.com/Egoushka/chargehand/commit/a9b84a73a7055fdd85a64ea1a1a3cc745574550d))
* **cli:** chargehand adopt probes a repository in the session image and lists what is missing (CHARGEHAND-282) ([#421](https://github.com/Egoushka/chargehand/issues/421)) ([c659f05](https://github.com/Egoushka/chargehand/commit/c659f05d1adad18bb9055c80f32cdbaf6ce32cad))
* **console:** agent-readiness score per repository, with a proposed task to fix its gaps (CHARGEHAND-281) ([#418](https://github.com/Egoushka/chargehand/issues/418)) ([7d8f6c3](https://github.com/Egoushka/chargehand/commit/7d8f6c3c019ad87550286201d3766faf1fffc88e))
* **driven:** a cost receipt on each task's pull request and its console row (CHARGEHAND-288) ([#413](https://github.com/Egoushka/chargehand/issues/413)) ([1de06e6](https://github.com/Egoushka/chargehand/commit/1de06e6b364b180e43b44720d9eab2a850ab5761))
* **mcp:** owner/name and GitHub URLs as the repository; a repositories tool (CHARGEHAND-264) ([#411](https://github.com/Egoushka/chargehand/issues/411)) ([e8e9427](https://github.com/Egoushka/chargehand/commit/e8e94270ba6cbec34fa6ef61e7ad0847dcdff039))
* **server:** pause runs on a model credential the provider rejected, resume on a probe (CHARGEHAND-255) ([#423](https://github.com/Egoushka/chargehand/issues/423)) ([975c3f8](https://github.com/Egoushka/chargehand/commit/975c3f8555bf65d52c9213f36986ad59a7356210))


### Bug Fixes

* **batches:** a subscription batch without max_tokens_total gets each task's cap (CHARGEHAND-257) ([#420](https://github.com/Egoushka/chargehand/issues/420)) ([f27abd6](https://github.com/Egoushka/chargehand/commit/f27abd666fc2fd3ee146e2ca7407d0f44e2806f1))
* **bench:** a missing tool is a setup failure, not the expected check result (CHARGEHAND-248) ([#408](https://github.com/Egoushka/chargehand/issues/408)) ([167daad](https://github.com/Egoushka/chargehand/commit/167daadecb37fe363575b9943eb1312dbe52431d))
* **checkout:** leave files the preset denies reading out of a worker's checkout instead of refusing the run ([#414](https://github.com/Egoushka/chargehand/issues/414)) ([84ed343](https://github.com/Egoushka/chargehand/commit/84ed343d58af211b1a2477589042c3704d500d8c))
* **intake:** refuse a diff input that is not a unified patch; one tested action rule ([#417](https://github.com/Egoushka/chargehand/issues/417)) ([27ad07d](https://github.com/Egoushka/chargehand/commit/27ad07d312c1cb54b3af72bc2ba841dfd376a6fc))
* **learning:** write each task attempt once and keep benchmark runs out of budgets (CHARGEHAND-250) ([#410](https://github.com/Egoushka/chargehand/issues/410)) ([9ba9fd0](https://github.com/Egoushka/chargehand/commit/9ba9fd00970bed1a4de2639cf83e0388ab40ae5b))
* **presets:** test sources named *.env.test.* or *.env.spec.* are not secrets (CHARGEHAND-254) ([#419](https://github.com/Egoushka/chargehand/issues/419)) ([849d85e](https://github.com/Egoushka/chargehand/commit/849d85e20b85eec1f8b643d4e7a67f006cd08c60))
* **review:** apply the diff onto the pinned checkout so changed code is citable (CHARGEHAND-249) ([#415](https://github.com/Egoushka/chargehand/issues/415)) ([f7562bc](https://github.com/Egoushka/chargehand/commit/f7562bc125d16d5a26d3097201ca835b44f3d26b))
* **runlog:** close runs a restart left open (CHARGEHAND-260) ([#412](https://github.com/Egoushka/chargehand/issues/412)) ([bdaa02c](https://github.com/Egoushka/chargehand/commit/bdaa02c389ba150201dceed1d5df93b02560bdb6))
* **sessions:** verify a driven task with scripts/check.sh, the repository's own check ([#458](https://github.com/Egoushka/chargehand/issues/458)) ([cfa8c8d](https://github.com/Egoushka/chargehand/commit/cfa8c8d245e39ace31465d2bae4f40b32a39be81))
* **worker:** name the budget that stopped a node, and an outside SIGKILL as killed (CHARGEHAND-253) ([#416](https://github.com/Egoushka/chargehand/issues/416)) ([cb6f2a5](https://github.com/Egoushka/chargehand/commit/cb6f2a55207a7bc2f587b6e782a37a1b92fabfb1))

## [0.17.0](https://github.com/Egoushka/chargehand/compare/v0.16.0...v0.17.0) (2026-10-22)


### Features

* **automation:** charge automated starts to automation.account and pause them on the month forecast (CHARGEHAND-216) ([#407](https://github.com/Egoushka/chargehand/issues/407)) ([206cf45](https://github.com/Egoushka/chargehand/commit/206cf45fd2d8d880b4c00f4c12e2b00f21766d98))
* **console:** merge train, the order to merge open pull requests in per repository (CHARGEHAND-216) ([#405](https://github.com/Egoushka/chargehand/issues/405)) ([2dc0c10](https://github.com/Egoushka/chargehand/commit/2dc0c1049d12e506bc157524bbf333404c46a5e7))
* **console:** month spend forecast per account at the trailing 7-day rate (CHARGEHAND-216) ([#403](https://github.com/Egoushka/chargehand/issues/403)) ([5e92ddc](https://github.com/Egoushka/chargehand/commit/5e92ddca9c9b2ca68fc70ab332b48adf5bf73bc3))


### Bug Fixes

* **presets:** workers may read SOPS-encrypted .env.enc files ([#211](https://github.com/Egoushka/chargehand/issues/211)) ([ad3c896](https://github.com/Egoushka/chargehand/commit/ad3c89691e98f13d3917ac98adf870ecdcf98c6d))

## [0.16.0](https://github.com/Egoushka/chargehand/compare/v0.15.1...v0.16.0) (2026-10-21)


### Features

* **console:** conflict radar of open pull requests that change the same files (CHARGEHAND-216) ([#402](https://github.com/Egoushka/chargehand/issues/402)) ([0093305](https://github.com/Egoushka/chargehand/commit/0093305a4cb5c1a4b97feb0899c3e331a59222d0))
* **console:** Intake lists every source with its switch and queue, Plane projects included (CHARGEHAND-242) ([#398](https://github.com/Egoushka/chargehand/issues/398)) ([7631939](https://github.com/Egoushka/chargehand/commit/7631939ed150d4cdde22f7596a27979cb84f1fa9))
* **driven:** push with the GitHub App's installation token when push_secret is unset ([#399](https://github.com/Egoushka/chargehand/issues/399)) ([9d5db9c](https://github.com/Egoushka/chargehand/commit/9d5db9c618ce7229b5fc6c2dcf15233f7da6c50a))
* **schedules:** flaky-tests reads CI history through the forge (CHARGEHAND-197) ([#395](https://github.com/Egoushka/chargehand/issues/395)) ([5b870af](https://github.com/Egoushka/chargehand/commit/5b870afd08f5d2c3e48f412d85243ab58c8ea4f4))
* **schedules:** security-alerts turns open code-scanning and Dependabot alerts into driven tasks (CHARGEHAND-190) ([#400](https://github.com/Egoushka/chargehand/issues/400)) ([ad48773](https://github.com/Egoushka/chargehand/commit/ad4877352b1f095a35c9b59f8bb1fe40406fe79b))


### Bug Fixes

* **driven:** let a session read its research with result, accept its own commit, go on without research ([#396](https://github.com/Egoushka/chargehand/issues/396)) ([8bde500](https://github.com/Egoushka/chargehand/commit/8bde5004bf239485f86fa4c3b786782a3d45d5aa))

## [0.15.1](https://github.com/Egoushka/chargehand/compare/v0.15.0...v0.15.1) (2026-10-21)


### Bug Fixes

* **intake:** keep polling after a GitHub timeout, clone a read-only checkout, retry an unreachable push ([#390](https://github.com/Egoushka/chargehand/issues/390)) ([902e45a](https://github.com/Egoushka/chargehand/commit/902e45aa7efbca66e039828c5385f2a13d2b2abd))

## [0.15.0](https://github.com/Egoushka/chargehand/compare/v0.14.1...v0.15.0) (2026-10-21)


### Features

* **intake:** discover the App's repositories, close the issue on merge, switch repositories off (CHARGEHAND-241) ([#387](https://github.com/Egoushka/chargehand/issues/387)) ([96a4fa2](https://github.com/Egoushka/chargehand/commit/96a4fa2ba24fc0b3a6981585a0cb9aad6e5dae2a))
* **integrator:** no merge without a required check; push docs-only or CI-gated untested changes (CHARGEHAND-244) ([#389](https://github.com/Egoushka/chargehand/issues/389)) ([1884b7e](https://github.com/Egoushka/chargehand/commit/1884b7eec3c8e59bb9c7865ebd55cd4e7c186cef))

## [0.14.1](https://github.com/Egoushka/chargehand/compare/v0.14.0...v0.14.1) (2026-10-20)


### Bug Fixes

* **console:** fix the design audit findings (CHARGEHAND-240) ([#385](https://github.com/Egoushka/chargehand/issues/385)) ([1f120b6](https://github.com/Egoushka/chargehand/commit/1f120b61183c8437272f1368bf52e8c1614779b4))

## [0.14.0](https://github.com/Egoushka/chargehand/compare/v0.13.2...v0.14.0) (2026-10-20)


### Features

* **console:** group repeated inbox failures and resolve them on the pull request's state (CHARGEHAND-237) ([#383](https://github.com/Egoushka/chargehand/issues/383)) ([770eff9](https://github.com/Egoushka/chargehand/commit/770eff9313caf441de13a8cbb820a6a1f7557823))


### Bug Fixes

* **console:** keep chart tooltips whole near a screen edge (CHARGEHAND-235) ([#380](https://github.com/Egoushka/chargehand/issues/380)) ([70fa617](https://github.com/Egoushka/chargehand/commit/70fa617a640dafd23d31960294d1a8ded5e9ff51))

## [0.13.2](https://github.com/Egoushka/chargehand/compare/v0.13.1...v0.13.2) (2026-10-19)


### Bug Fixes

* **driven:** the review reads the change from the diff and does not stop the session (CHARGEHAND-229) ([#356](https://github.com/Egoushka/chargehand/issues/356)) ([0c56114](https://github.com/Egoushka/chargehand/commit/0c561147e354497df6b7da4fd30933ed01a1ce65))

## [0.13.1](https://github.com/Egoushka/chargehand/compare/v0.13.0...v0.13.1) (2026-10-19)


### Bug Fixes

* **prompt-ci:** skip the gate for an empty eval dataset with a warning (CHARGEHAND-229) ([#377](https://github.com/Egoushka/chargehand/issues/377)) ([a3dac88](https://github.com/Egoushka/chargehand/commit/a3dac88899c5ba264a632a3c5bd138685fbccbfe))

## [0.13.0](https://github.com/Egoushka/chargehand/compare/v0.12.0...v0.13.0) (2026-10-19)


### Features

* **provenance:** commits name the run that wrote them; chargehand why traces a line ([#368](https://github.com/Egoushka/chargehand/issues/368)) ([22c645a](https://github.com/Egoushka/chargehand/commit/22c645a2218ecef93fc115ab56755727c4b595ad))
* **ui:** retire /ui/, serve one UI: the console (ADR 0072) ([#375](https://github.com/Egoushka/chargehand/issues/375)) ([8dbb29e](https://github.com/Egoushka/chargehand/commit/8dbb29edbaa14a81c1add8ad9e8e5093836d08d5))

## [Unreleased]

One web UI (ADR 0072): the page at `/ui/` is gone and `/ui/` redirects to the operator console at `/console/`. The console gained what `/ui/` had and it lacked: **Start a run** takes a single run (goal, preset, repository at its head) beside the batch composer, Runs has a **Session calls** filter (hidden by default), and a run that is not a batch shows its artifacts and can be cancelled from its page. `http.ui` now serves only the console, and the start line of `chargehand serve` ends `console /console/`.

## [0.12.0](https://github.com/Egoushka/chargehand/compare/v0.11.0...v0.12.0) (2026-10-19)


### Features

* **enhancer:** per-request enhance switch, parent_request_id and review_findings (ADR 0070) ([#372](https://github.com/Egoushka/chargehand/issues/372)) ([13dddd6](https://github.com/Egoushka/chargehand/commit/13dddd6fa459da3d4958d86bd6d070a3b63cfacc))
* **server:** sign in to the console by proxy-checked identity (ADR 0071) ([#374](https://github.com/Egoushka/chargehand/issues/374)) ([149f762](https://github.com/Egoushka/chargehand/commit/149f762326a425bb94ab716b307354ae0e26fc3a))

## [0.11.0](https://github.com/Egoushka/chargehand/compare/v0.10.1...v0.11.0) (2026-10-19)

Local delivery (ADR 0069): `context.delivery: "local"` (additive to `request/v1`) and the profile's `delivery.local_only` keep a run on the machine. A local `code` run fetches its branch into the caller's repository as a new local branch and nothing is pushed, opened or sent to a forge; the profile wins over the request, and a `push` request for a local-only repository fails `local_only`. Driven batches, the hand-over, the integrator, the CI fixer and intake each refuse a local-only repository. A local run recalls from and retains into only `memory` entries marked `local_ok`, and skips the prompt enhancer. New error codes `local_only` and `delivery_failed`. `/chargehand:change --local` uses the `chargehand-local` server.


### Features

* **delivery:** local delivery for writing runs (ADR 0069) ([#369](https://github.com/Egoushka/chargehand/issues/369)) ([b8a1631](https://github.com/Egoushka/chargehand/commit/b8a163185ffc62ee5e5b86f352c8bc5b0e6d2b11))

## [0.10.1] - 2026-10-18

Pull request review works on a server whose checkouts are mounted read-only.

### Fixed

- Pull request review starts on a server whose checkouts are mounted read-only: when the fetch of `refs/pull/N/head` fails, it uses that ref if a job outside the server already fetched it (a host job that runs `git fetch origin '+refs/pull/*/head:refs/pull/*/head'`). 0.10.0 refused every review there with `cannot open '.git/FETCH_HEAD': Read-only file system`.

## [0.10.0] - 2026-10-18

Work starts on its own: from Plane work items, on a schedule, and as a review of every pull request; the plugin and the local server work again.

### Upgrade

- Over HTTP an MCP call without `Prefer: wait` now returns the run id after 50 s; collect the result with the new `result` tool. Over stdio nothing changes.
- Nothing else to set: every new automation (`automation.github.review_pulls`, `automation.plane`, `automation.schedules`) is off until the profile names it.

### Added

- The MCP tool `result` takes a run id and returns that run's `result/v1`, or its `run-status/v1` while it runs (ADR 0065).
- Intake reviews every open pull request of the watched repositories: `automation.github.review_pulls` (default off) starts a read-only `review` run per head commit and posts one comment with the findings and their evidence; `max_reviews_per_day` (default 20) caps it. See `docs/guide/intake.md`.
- Recurring work on a schedule within a monthly cap (ADR 0068): `automation.schedules` lists entries with `at` (`daily HH:MM`, `weekly <day> HH:MM`, `monthly <1-28> HH:MM`, UTC), a built-in `template` (`dependency-upgrades`, `doc-drift`, `flaky-tests`, `morning-report`) or a free `goal`, a `repository` and `max_per_month`. Read-only results and the morning report are POSTed to `notify_url`. A slot missed while the server was down runs once at startup. See `docs/guide/schedules.md`.
- A read-only `design` preset drafts an ADR from the current code (CHARGEHAND-189). The request text is the goal; the result's summary is the draft in the shape of `docs/adr/template.md` (context, options with trade-offs, decision, consequences, reopen if) and its claims carry the file citations the draft stands on, checked at the pinned commit and then by the support check. It writes no file. Prompt CI cell `design/worker` (new preset: it gates the preset from the next change on).
- A read-only `incident` preset diagnoses an alert from logs, metrics and traces (CHARGEHAND-192). The alert is the input `alert`; the worker queries the MCP services the profile maps to the preset and reads the code at the pinned commit, and returns `Alert:`, `Likely cause:`, `Confidence:` and `Next checks:` in the summary, with the next checks and what it could not verify in `open_questions`. Each statement of the cause is a claim citing a service reply (`session_message`), a code location (`file`) or the alert (`input`); confidence is capped at 0.4 when no service result was seen. The profile gains `preset_services` (additive; `profile/v1` schema): services by preset name, replacing that preset's own `services`, so a shipped preset needs no private copy to reach your servers. Every server must be an `mcp_servers` key and a bare `*` is refused; `extensions check` reads it. `chargehand incident <repo path> [--commit <ref>] < alert` builds the `incident` request from an Alertmanager or Grafana webhook payload, or text, on stdin (no profile, no network). There is no webhook route: a payload carries no repository or commit, and a trigger that starts runs belongs to the automation project, so the run API is called with that request (see the reference guide). Prompt CI cell `incident/worker` (new preset: it gates the preset from the next change on).
- A read-only `release-notes` preset drafts Keep a Changelog notes from the commits between two refs (CHARGEHAND-191), and `chargehand release-notes <repo path> --from <ref> [--to <ref>]` builds its request from local git: the range's first-parent log (at most 200 commits) becomes one input per commit, its id the first 12 hex characters of the hash, and `context.repository` pins the target commit. No forge API, no profile, no network call; no schema change. Every line of the notes is a claim citing its commit (kind `commit`, checked in the checkout) and the commit's input (compared with the line by the support check). The version-bump pull request is not opened here: a driven task can do it with the notes as its goal. Prompt CI cell `release-notes/worker` (new preset: it gates the preset from the next change on).
- `driven.services.verify` names the command that verifies a repository's branches when the request names none, per `owner/repo`. The verifier has no container engine, so a suite whose tests start their own containers (Testcontainers) failed verification whatever the change; a command can now skip those tests or point them at a test service.
- `GET /v1/health` answers for any key; `GET /v1/health?deep=1` (owner) also calls the intake model once and answers 503 with the reason when it fails. `scripts/canary.sh` calls it and posts a failure to an ntfy topic: a server whose gateway was retired stayed up for days while every run failed. The compose healthcheck uses the liveness route.
- `request/v1`'s `contract_version` has a description, so a client that shows only types and descriptions no longer sends a guessed value first.
- A check gate for driven sessions (ADR 0066): when a session finishes, the driver runs the repository's rules (`.chargehand/checks`, read at the base commit) and the task's acceptance criteria (`driven.tasks[].acceptance`: `command`, `exit_code`, `output`) in the session's container. A failure resumes the session with the command and its output as the next turn, up to `driven.limits.check_retries` (default 2); still failing, the task ends `verification_failed` with its work on a partial draft pull request. The result's `checks` artifact lists each check with passed or not.
- A goal reminder: a long driven session is re-sent its goal and checks every `driven.limits.goal_reminder_minutes` (default 60, 0 off) or `goal_reminder_turns`, through a `PostToolUse` hook.
- This repository's own rule: `scripts/check-file-lines.sh` checks the ADR 0060 line budget without a build, and `.chargehand/checks` runs it.
- Plane intake (ADR 0067, `automation.plane`): a work item moved into a chosen state starts a driven batch of one task. chargehand polls Plane's REST API with an API key, moves the item to a started state, comments the pull request link and moves it to a review (or failed) state when the batch ends. State names, not ids; caps as GitHub intake; state in `intake/plane.json`.

### Changed

- Over HTTP an MCP `orchestrate` call without `Prefer: wait=N` returns the run id after 50 s instead of waiting for the result: Claude Code ends a call after about 60 s, and the caller got neither the result nor the id. Collect the result with the `result` tool. Over stdio a call still waits for its result.

### Fixed

- The plugin's MCP server starts on a machine that has both `claude` and `opencode` on `PATH`: its entry names the `claude_code` runtime instead of failing with `runtime_ambiguous`.
- With no `claude_code` profile block, a Claude Code CLI newer than the adapter's pin (same major) is taken instead of refused with `runtime_version_mismatch`; Claude Code updates itself, so the exact pin broke the zero-config path within days of each CLI release. A profile's `claude_code.version` may now be written `>=2.1.283` for the same rule, and an exact version stays an exact pin.
- A Claude Code call that exits non-zero names its reason (the CLI's error result, such as a gateway refusing the model id) instead of `claude -p exited 1: ` with nothing after it.
- Intake is told the request's repository and commit (intake prompt 0.4.0): on Claude Code it runs in the temp directory, and a question that named no path came back `needs_input` asking which repository it meant.

## [0.9.6] - 2026-10-14

Inbox items resolve on their own, and a person can dismiss the rest.

### Upgrade

- Dismissals are kept in `inbox/dismissed.json` beside the run log, so that directory must stay writable (it already is for the run log). Nothing else to set.
- A profile's governor probe and wait patterns now match with the linear-time regex engine: a pattern that uses a lookaround, a backreference or an atomic group is refused by the profile check. Rewrite such a pattern, or leave the setting out for the built-in ones.
- Batches that were running before the upgrade resume as before.

### Added

- The needs-you inbox drops what a later run made moot (ADR 0064): a question or failure superseded by a later task of the same account that asked the same, an infrastructure failure (`checkout_invalid`, `internal`, `lost`, ...) once a later run on the repository finished ok, and a question a batch continued or retried. Identical failures fold into the newest with a count.
- `POST /v1/inbox/dismiss` and `POST /v1/inbox/restore` store a person's dismissals in `inbox/dismissed.json`. `inbox/v1` stays: `counts` is what is open, items gain `count`, and the body gains `resolved`. The console gets **Dismiss** per card, **Dismiss all shown**, **Undo**, a count badge and the resolved line.
- A server restart keeps the batch scheduler's rate-limit pause, the placements a task used up and an operator's cancel of a task that had not started (ADR 0063).

### Fixed

- A server stop waits for its runs to write their end before it disposes, so a run no longer writes into a directory that is already gone.
- The governor no longer throws on a plain command when the host is loaded: its patterns had a 50 ms wall-clock match timeout, and now match in linear time with none.

### Changed

- Internal: task and batch state are journal events in `<batch>/tasks`, and the batch lifecycle, planner and task result builder moved into their own projects. No behaviour change beyond the above.

## [0.9.5] - 2026-10-14

Workers can reach a gateway that identifies callers by a header.

### Upgrade

- Nothing to change in a profile.

### Added

- `claude_code.custom_headers_secret` (ADR 0062): a secret item holding header lines (`Name: value`, one per line) that Claude Code workers send to `claude_code.base_url` as `ANTHROPIC_CUSTOM_HEADERS`, for a gateway that identifies callers by a virtual key header. Needs `base_url`; an inherited `ANTHROPIC_CUSTOM_HEADERS` is removed. Header values are scanned for in driven transcripts like any model credential. Driven sessions still do not use `base_url`.

## [0.9.4] - 2026-10-13

The console works behind a single-sign-on proxy.

### Fixed

- The console works behind a single-sign-on proxy on the same host (e.g. Pangolin): its API calls send same-origin cookies, so the proxy's session cookie reaches it; before, they were sent with none and the proxy redirected them to its login page ("Failed to fetch"). chargehand still authenticates only by the bearer key and ignores cookies.

## [0.9.3] - 2026-10-13

The operator console at `/console/` is complete: runs, batches with their task graph, timeline, events, governor, spend, pull requests and diffs, tasks with their transcript, research results, a batch composer, analytics, learning, intake, repositories, accounts and system. The server keeps what it shows across restarts and gains actions on one task and on a pull request's checks. Driven pull requests get short titles, and a killed workspace preparation no longer blocks later ones.

### Upgrade

- Nothing to change in a profile. `/console/` is served when `http.ui` is true, beside `/ui/`.
- Re-running a pull request's failed checks from the console needs the GitHub App's Actions permission set to write.

### Added

- The operator console's **Analytics** and **Learning** screens (ADR 0056, CHARGEHAND-208), at `/console/analytics` and `/console/learning`. Analytics reads `GET /v1/analytics` (`analytics/v1`) and `GET /v1/learn`: spend and tokens over time stacked by repository, size or account (the owner), the cache-read share of input, pass rate by repository and size with its 95% Wilson interval, the wall time of finished batches, each size class's p80 spend against the budget a task of that size was last held to, the governor's false-stop rate per mode against the 5% that ADR 0045 asks for, continuations, and pull requests merged by how they were merged; a range, a bucket (day, week, month) and a grouping pick what is asked. Every mark says in a hover or on keyboard focus which route and field its number is read from, and every chart has its numbers as a table. A figure the server does not record is said so: the CI fixer's attempts, and a benchmark comparison (no route serves `chargehand bench` results). Learning shows each repository and size class with its median and p80 spend, completion, checkpoint and merge rates and how its budget is chosen (`driven.governor.history`: the owner sees the profile's numbers, an account the documented defaults), the budget in force for each size class with its source (`p80 of 23 past tasks, this repository`), the retros of the latest batches (a model's advice, shown as text) and the patterns a reader would see in the table, each with its counts. Time series are drawn by [uPlot](https://github.com/leeoniya/uPlot) 1.6.32 (released March 2025; 51 KB, 22 KB gzipped; MIT), which writes no style element; small bars and whiskers are plain SVG; every chart colour is a design token. The bundle grows by 104 KB (38 KB gzipped). Playwright can run on another port (`CONSOLE_E2E_PORT`), so two checkouts running it at once do not share a server.

- The operator console's **Start a batch** screen (ADR 0056, CHARGEHAND-208), at `/console/new`. A preset, a repository from `GET /v1/repositories` with the commit filled from its HEAD, and a list of tasks: id, size, optional budget, a multi-line goal and the tasks each waits for (a dependency that would close a loop is not offered). A layered dependency graph and an estimate show each task's budget as the server will choose it (its own `budget_usd`, else p80 of past tasks of its size in the repository, else across repositories, else the flat budget) with the source of every figure, from `GET /v1/learn`. Planning, `max_parallel` and the token and dollar caps are fields; the checks mirror `schemas/request/v1` and the server's driven rules and the account's limits, and show at the field. A JSON view is the same request and round-trips with the form, keeping what the form has no control for. Templates are kept in the browser's `localStorage`; tasks can be imported from pasted text (a line each, or a JSON list); another screen can open the form filled in through the router's state (a clone of a batch). **Start batch** sends `POST /v1/runs` with `Prefer: wait=0` and opens the new run. GitHub issues are not imported: the server has no route that lists them. Tests: Vitest for the model, the checks, the estimate and the screen; Playwright with axe-core at 1280 and 375 px in both themes.
- `driven.tasks[].title` in `request/v1` (additive, CHARGEHAND-215): the title of the task's pull request, one line of at most 200 characters. The server refuses a blank title or one with a line break. A restarted batch keeps it.
- What the operator console needs and the server did not keep (CHARGEHAND-214, first change: records). A driven batch now leaves `records/<run id>/` beside the run log: `events.jsonl` (its events, so a finished batch's timeline outlives a restart; capped at 5000 events and 1500 characters a detail, a task's `session_progress` kept once in 30 seconds) and `tasks.jsonl` (every session of a task with its runner, role, why it ended, tokens and cost; the governor's whole `governor.jsonl`, which the runner now serves as an optional read of the output volume; each look at the pull request's checks while the integrator watches them; each CI fix attempt). Oldest directories go past 500 batches or 180 days idle. `batch/v1` and `batch-task/v1` gain, additively, `timeline.source`, richer `sessions`, `governor.log` and `log_total`, and `ci` (`checks`, `looks`, `attempts`, and in the task view `history`). Intake keeps the latest 200 triggers with the time, outcome, reason and login (never the text) and `intake/v1` gains `triggers`; an account key's last request time is kept at most once a minute in `accounts-use.json` and `accounts/v1` gains `keys[].last_used`. The `not_recorded` lists of those routes shrink to what is still missing ([guide](docs/guide/server.md#batch-records)).

- The operator console's Runs, Batch run, Task and Research screens (ADR 0056, CHARGEHAND-208). **Runs** lists every run in a virtual table, with filters (state, kind, repository, account, preset, date), search, saved views kept in the browser, and a bulk cancel that asks first. A **batch** has a header (state, repository at its commit, caps used, time, cancel and halt) and eight tabs: the task graph and table, a timeline of sessions in parallel slots with continuations and rate-limit pauses, live events, the governor, spend per task, pull requests, artifacts with a diff viewer, and the request, which can be cloned into Start a batch. A **task** opens as a drawer or a page, with its goal, budget, sessions, verification, test-integrity flag, diff and, when it asked, the form that answers it. A **research** result shows each claim with its citations linked to the line at the commit, open questions and the signature. Every tab says what the server does not keep. New runtime packages, exact and at least 14 days old: `@tanstack/react-virtual`, `@xyflow/react`, `elkjs` and `shiki`; the page's script grows from 724 KB to 772 KB and the graph, the diff colour and each grammar load only when needed. Tests: Vitest for the models and screens, Playwright with axe-core at 1280 and 375 px in both themes.

- Actions on pull requests and tasks for the console (CHARGEHAND-214, third change): `POST /v1/batches/{id}/tasks/{task}/cancel`, `.../retry` and `.../session/stop`, and `POST /v1/pulls/{owner}/{repo}/{number}/checks/rerun`. Cancel acts on a task of a batch this server runs (a running session is interrupted and killed, a task not yet started never starts); stop kills the session container; retry starts a new batch of the task (continuing its kept work when it has some), and a second retry returns the first; the re-run asks GitHub to run the failed required checks' jobs again (the App needs the Actions permission to write). For the owner and the batch's account; each writes an `operator` event (a new `event` value of `run-status/v1`, additive), is safe to repeat and answers `409` when the state forbids it. A task that never started (cancelled, or its dependency failed) is now final in the batch's saved state. See [Actions](docs/guide/server.md#actions-on-pull-requests-and-tasks).

### Changed

- A driven task's pull request title is short (CHARGEHAND-215). Until now it was the first 72 characters of the goal's first line, cut mid-word, so a goal written as one paragraph made a title that started a sentence and stopped. Now it is the task's `title` when the request gives one, else the first sentence of the goal (a sentence ends at a line break, or at `.`, `!` or `?` followed by white space), cut at a word to at most 72 characters, without the punctuation it ends in. The pull request body now holds the whole goal under `Goal:`, finished or `[partial]`, cut at 12000 characters.

### Fixed

- A killed workspace preparation no longer blocks later ones for the same run (CHARGEHAND-215). The helper that clones a session's workspace is named `chargehand-prep-<run>` and had the flaw the transfer helper had: a call cancelled between `docker create` and `docker start` left a created container under that name, and every later preparation for the run failed with a name conflict (`exit 125`). Both workspace helpers (from a source directory and from a bundle), the transfers and the bundle stream now share one runner: a conflict with a stopped container that carries chargehand's label removes it (`docker rm` without `-f`) and runs again, a call cancelled in flight removes the helper it may have made, and a failure of docker itself (`125`) is run again up to 4 times; a bundle stream is read once, so it removes the leftover first and is not repeated. At start the runner removes workspace helpers that are not running, as it does transfer helpers.

## [0.9.2] - 2026-10-13

Driven sessions can run on several runners, including another machine such as a Mac (arm64 session images, a launchd runner that drains on battery or lid close), the integrator finds the GitHub App's installation on each repository's owner, and a killed transfer no longer blocks a run's output. The operator console gains its design system, shell, Overview and Needs you, on new read routes.

### Upgrade

- Nothing to change for a single runner: `driven.runner` keeps working. To add a runner, see [Several runners](docs/guide/runners.md); a Mac uses `deploy/macos/`.
- `driven.integrator.installation_id` is now optional: chargehand looks up the App's installation per repository owner. Install the App on every account or organisation whose repositories it should act on.
- The arm64 session images come from a `session-arm64` job after the release job; pin the multi-platform digests from its summary.

### Added

- Several runners (ADR 0058, CHARGEHAND-212), second change: scheduling. A pool places each driven task on a runner that answers `GET /host` (3 s timeout, 5 s cache; one that does not is skipped for 15 s, doubling to 2 min), is not `draining`, is under `max_sessions` and passes the memory and load rule on its own host figures and `reserve_mb`; the most free memory times `weight` wins. A task stays on its runner for all its sessions and its handover; its runner is in the batch state, so a restarted server finds each session where it was. A task whose runner did not answer before its session started is placed again (twice at most). A runner that goes silent during a session is waited for up to 10 minutes. The network, egress container and test services of a batch are made on a runner when its first task gets there, with that runner's `forwards`; the sweep at start runs on every runner. Events carry `runner` (additive to `run-status/v1`), and the `driven-batch` rows say which runner ran a task; `runner` in the profile reports as before. The image follows the runner's platform through `image_variants`. `GET /host` may carry `state: draining`.
- Several runners (ADR 0058, CHARGEHAND-212), third change: a runner on another machine. A runner with `workspace: bundle` is sent the repository as a git bundle of the pinned commit (`git bundle create ... HEAD` from the server's checkout, once per commit) with `PUT /out/<run>/source.bundle`, streamed with its length into the run's output volume and refused above the runner's `--max-bundle-mb` (default 512); `POST /workspace/bundle` then clones the workspace from it in the same no-network helper, with the volume mounted read-only, so the runner needs no `--source-roots`. The session's result bundle comes back over `GET /out/...` as before, now refused above 256 MiB before it is copied, and the runner client times each call out itself (a control call 100 s, a transfer 30 min) so a repository-sized transfer is not cut by `HttpClient`'s 100 s. chargehand's own test run still happens in a fresh container on the session's runner, which is sent the bundle again for it. `chargehand runner` takes `--max-bundle-mb`.
- Several runners (ADR 0058, CHARGEHAND-212), fourth change: arm64 images and a Mac as a runner. The release workflow gets a `session-arm64` job (after the release job, so behind its approval) that builds `chargehand-session` and `chargehand-session-jdk` for linux/arm64 natively on an arm64 runner and turns each tag into an index of both platforms; the digests to pin are in the job summary. `chargehand runner` gains `--keep-awake on|off` (`caffeinate` while a session container runs, macOS), `--drain-on battery,lid` and `--drain-file` (`GET /host` adds `state: draining` and `state_reason`), and `--host-source auto|proc|engine` (on a machine whose engine is a virtual machine, the runner reads the engine's memory, load and processors from a throwaway container). `deploy/macos/` has the launchd login agent, its launcher (listens on the private network's address only, key from the Keychain, socket proxy on loopback) and an install script with `--dry-run`. See [Several runners](docs/guide/runners.md#a-mac-as-a-runner).
- Read routes for an operator console (CHARGEHAND-209): `GET /v1/overview`, `/v1/inbox`, `/v1/batches/{id}`, `/v1/batches/{id}/tasks/{task}`, `/v1/pulls`, `/v1/analytics`, `/v1/repositories` for the owner and for an account (an account sees its own runs, batches, tasks, pull requests and spend only), and `/v1/intake`, `/v1/accounts`, `/v1/system` for the owner alone. They read the run log, `learning.jsonl`, the saved batch state and `intake/github.json`; none writes, and a body never holds a key, a token or a secret value (the profile is shown as settings, secret items as set or not). Each body is versioned by `contract_version` (`overview/v1`, `inbox/v1`, `batch/v1`, `batch-task/v1`, `pulls/v1`, `analytics/v1`, `repositories/v1`, `intake/v1`, `accounts/v1`, `system/v1`) and lists what the server does not record in `not_recorded` ([guide](docs/guide/server.md#console-routes)).
- The operator console's design system, shell and first two screens (ADR 0056, CHARGEHAND-208). The owner-approved design (a dark and a light theme, a lime "your move" accent, system fonts) is in `web/console`: tokens generated from the design system's token file, its 18 components as React, a rail on a desktop and a tab bar on a phone, a ⌘K palette (screens, runs, tasks, halt and resume with a confirm), a `?` sheet of keys, theme and row density, toasts, and browser notifications on a secure page. **Overview** shows sessions, spend against caps, the batches running with their progress, what admission looks at, the halt switch, what needs you and recent merges; **Needs you** answers a task's question with the request the server carries, and lists pull requests and failures. A typed client now covers every console read route. Tests: Vitest for the tokens, the primitives, the shell, the notices and both screens; Playwright with axe-core at 1280 and 375 px in both themes. New runtime packages, exact and at least 14 days old: four Radix parts (tabs, menu, tooltip, toast) and cmdk for the palette; modal layers use the browser's `<dialog>` because Radix's dialog injects a style element that the page's policy refuses.

### Changed

- The server keeps the events of its last 25 finished runs (2000 each) in memory for the console's timeline, and a batch that waits on a provider usage or rate limit now says so with a `session_progress` event (`new starts are held until <time>`).
- `LearningSeries`: the learning records over time by day, week or month and by repository, account or size class (spend, tokens with cache, pass rate, continuations, the governor's false-stop proxy).

### Fixed

- A killed transfer no longer blocks every later read of a driven run's output. The helper that moves a file in or out of a session's output volume is named `chargehand-xfer-<run>`; a call cancelled between `docker create` and `docker start` (the server restarting while it polled sessions) left a created, never started container under that name, which `--rm` does not remove, and every later transfer for the run failed with a name conflict (`exit 125`, 503 from the runner) until the task gave up. Now a cancelled transfer removes the helper it may have made; a transfer that meets a stopped helper of its name removes it (`docker rm` without `-f`, so a running transfer of the same run is waited for, not killed) and runs again; the runner removes helpers that are not running when it starts; and a transfer that fails with docker's own error (`125`) is run again up to 4 times, 0.25 s longer apart each time, before the call fails. A missing file (`3`) and a failure after bytes were copied are not repeated. A task that already failed on this stays `failed` (a resumed batch returns its recorded outcome, and a task that kept no work cannot be continued); its output volume still holds the bundle until the next server start sweeps the volumes of finished batches.
- The integrator and GitHub intake use the GitHub App's installation on each repository's owner, not one `installation_id` for every repository (ADR 0046). An App is installed once per account or organisation, so a `merge` or `ask` repository on a second owner failed with `Resource not accessible by integration` and the pull request stayed a draft. `GitHubInstallationTokens` now asks GitHub which installation covers the repository (`GET /repos/{owner}/{repo}/installation`, with the App's JWT), keeps the id per owner, and looks an owner up again when GitHub stops knowing its id; an owner that installs the App later is picked up without a restart. A repository whose owner has no installation stops the integration with `the GitHub App is not installed on <owner> (or has no access to <owner>/<repo>); install it there, or set the repository to off`, and the task stays `completed` with its draft pull request. `driven.integrator.installation_id` is now optional (`app_id` and `private_key_secret` are still set together): set, it pins that installation for the account it belongs to and skips the lookup for that owner, and reaches no other owner. A profile that works today needs no change. `IInstallationTokens.GetAsync` and `IIntegrationHost.MarkReadyAsync` and `EnableAutoMergeAsync` take the owner or repository.

## [0.9.1] - 2026-10-13

More driven sessions fit on one host: admission asks for a session's measured working set (the p90 of past peaks) instead of its whole memory limit, with a memory-pressure guard, and the parallelism ceilings rise. Also the foundation of the new operator console at `/console/` and the profile half of several runners.

### Upgrade

- Deploy the server and the runner together (one image): a 0.9.0 server reads the new runner fields strictly. Batches resume across the restart as before.
- A runner that should host more than 8 chargehand containers (sessions, their egress proxies and services all count) needs `--max-containers` raised; otherwise starts past 8 get 429 and the task fails.

### Added

- An operator console at `/console/` (ADR 0056, CHARGEHAND-210), the foundation of the page that will replace `/ui/`. A Vite, React and TypeScript app in `web/console/` (TanStack Router and Query, Vitest, Playwright, Biome), built into files that the server embeds; it is served under `http.ui`, beside `/ui/`, with the same rules: files need no key, the key is pasted, kept in `sessionStorage` and sent as the bearer header, and the Content-Security-Policy allows no inline script or style and no other origin. Hashed assets are cached for a year, `index.html` is not, and a path that is not a file falls back to `index.html` for client routes. This release has the shell: sign-in, a placeholder for each planned screen, a typed client for the existing routes (with events read over `fetch`) and the runs table. A `dotnet build` without the web build still works: `/console/` then answers `503` with a page that says it is not built. The Docker image builds the console in a Node stage; CI checks, tests and builds it (a `web` job); `scripts/check.sh` runs the web steps when Node is installed and says so when it skips them. Packages are pinned exactly, installed from the lockfile without install scripts, and none is younger than 14 days. Amends ADR 0054 for the console.
- Several runners (ADR 0058, CHARGEHAND-212), first change: the profile. `driven.runners` lists runner services, each with a `name`, `url`, `api_key_secret` and optionally `max_sessions`, `platform` (`linux/amd64` or `linux/arm64`), `weight`, `reserve_mb`, `workspace` (`shared` or `bundle`) and `forwards` (the server's address as that runner's egress reaches it); `driven.runner` stays as the one-runner form and needs no change. `driven.image_variants` maps an image to the one to start on another platform. A setting that cannot work is refused naming its key; `chargehand doctor` probes and checks each runner. `chargehand serve` refuses more than one runner until the scheduling change lands. See [Several runners](docs/guide/runners.md).
- Driven sessions are admitted on their measured working set, not on their memory limit (ADR 0045, CHARGEHAND-213). The engine records each session container's peak memory while it runs (the cgroup's `memory.peak`, else the largest `docker stats` reading) and returns it as `memory_peak_mb` in the runner's inspect reply; the task's learning record and `session_progress` events carry it too (all additive). A task's admission request is the 90th percentile of the peaks of its repository's tasks in the last 60 days when there are at least 10, else of all repositories, else `driven.admission.default_request_mb`, never above `memory_mb` and never below 512 MiB; a container started in the last minute counts at its request plus 128 MiB, not at its limit. `memory_mb` remains the container's hard limit. New profile keys: `driven.admission.default_request_mb` (default 1536, at least 512) and `driven.admission.max_memory_pressure` (default 10, percent, above 0 and at most 100). The runner's `GET /host` gains `memory_pressure_avg10` (Linux PSI, `some avg10` of `/proc/pressure/memory`, left out where the host has none); new starts wait while it is above `max_memory_pressure`, and a host without PSI skips the rule. Deploy the server with, or before, the runner: a server from before this release rejects the two new fields.

### Changed

- The ceilings of `driven.max_parallel` and `driven.max_parallel_total` rise from 4 and 8 to 16 and 32, and `request/v1`'s `driven.max_parallel` from 4 to 16 (a looser bound, so existing requests stay valid). Memory admission, the pressure guard and the rate-limit pause govern how many sessions run. The runner's `--max-containers` (default 8) counts every labelled container, so raise it with `max_parallel_total`, or `POST /start` answers 429.

## [0.9.0] - 2026-10-13

Driven sessions are governed: a governor watches spend and stuck signals (observe mode by default), stopped work continues in a fresh session or becomes a partial draft PR, tasks can depend on each other and answer questions, admission looks at free memory, and an optional GitHub App integrator merges through required checks. The orchestrator core ships apart from the driven infrastructure, with accounts that bring their own model key, GitLab, intake from GitHub issues and review comments, budgets learned from past spend, a web UI, a one-file install, `init` and `doctor`, a quality benchmark harness and a review workflow for any repository.

### Added

- A web UI at `/ui/` (ADR 0054, CHARGEHAND-203), off unless `http.ui` is `true`. Plain HTML, CSS and ES modules embedded in the server, no build step, no third-party code. Sign in by pasting an API key (the owner's or an account's); it is kept in `sessionStorage` and sent as the bearer header, with no cookie and no server-side session. Every `/ui/` response carries a Content-Security-Policy that allows no inline script or style and no other origin, and run data is only ever rendered as text. Screens: the runs list (filters by state, kind, repository and, for the owner, actor; cost, tokens, branch, pull request link; refreshed every 5 seconds), a run's page (live events over `fetch`, the result with claims and citations linked to `path:line` at the commit when the repository has a web address, artifacts including the `changes` diff, a batch's task table, cancel), starting a run (goal, preset, repository, and for accounts allowed `driven`, a list of tasks), spend against the account's caps, the learning report (`GET /v1/learn`), and halt and resume for the owner. New, additive: `GET /v1/accounts/me` (name, rights, caps, spend in the UTC day and month, unfinished runs, halted, presets); `GET /v1/runs` filters `kind`, `repository`, `run_id` and, for the owner, `actor`; `run-summary/v1` gains optional `kind`, `repository`, `commit` and `tokens`; the profile gains `http.ui`. The static files are the one thing served without a key. The JavaScript is exercised by hand in a browser, not in CI.
- Budgets come from past spend (ADR 0045, CHARGEHAND-198). When a size class has at least `driven.governor.history.min_tasks` (20) finished tasks in the last `window_days` (60) days for the task's repository, or for all repositories when the repository has too few, the task's budget is the `percentile`th (80) percentile of their spend (the learning records' `usd_estimate`, nearest rank); below that the flat budget of the size class applies, and a task's own `budget_usd` always wins. A finished task is one that completed or was stopped at its budget; failed, partial-for-another-reason, question-asking and unpriced tasks are left out. The budget is chosen once when the task starts and held by all its sessions. Where it came from (`task`, `flat`, or `history` with the task count, percentile and scope) is on the learning record (`budget.source`), in `task.json`'s `governor.budget_source` and on every governor decision (`budget_source`, additive); the `governor` run event adds `(p80 of 23 past tasks)` for a history budget. Profile: `driven.governor.history` (`min_tasks`, `window_days`, `percentile`), additive. With the default `observe` mode a changed budget only changes what the log says; in `enforce` a budget from history stops tasks at it. A session image from this release is needed for the source to reach `governor.jsonl`.
- A read-only `design` preset drafts an ADR from the current code (CHARGEHAND-189). The request text is the goal; the result's summary is the draft in the shape of `docs/adr/template.md` (context, options with trade-offs, decision, consequences, reopen if) and its claims carry the file citations the draft stands on, checked at the pinned commit and then by the support check. It writes no file. Prompt CI cell `design/worker` (new preset: it gates the preset from the next change on).
- Accounts and named API keys for a self-hosted server, with caps and an actor on every run (ADR 0050, CHARGEHAND-200). `http.accounts` in the profile declares callers besides the owner: `name`, `max_usd_per_day`, `max_usd_per_month`, `max_tokens_per_day`, `max_tokens_per_month`, `max_concurrent_runs`, `driven` (default false) and `repositories`. Their keys are made with `chargehand accounts add <account> [--label]`, which prints `chk1.<id>.<secret>` once; `accounts list` and `accounts revoke <key-id>` manage them. Only a salted SHA-256 of the secret is kept, in `accounts.json` beside the run log (owner-readable only); the server finds a key by id, compares in constant time and sees a revoked key at once, with no restart. The `http.api_key_secret` key keeps working unchanged as the implicit `owner` account. Every start record, run record, `result/v1`, run event and `run-summary/v1` gains an optional `actor` (the account name; `owner` for the single key; absent for a CLI run), set before a result is signed. An account lists, reads, streams and cancels only its own runs (another's is `404`), and halt and resume are the owner's. A request that would pass a cap is refused with `429`, `Retry-After` and `error.code` `budget_exceeded` carrying `window`, `unit`, `limit`, `spent`, `remaining` and `resets_at` (UTC day and month); an admitted request has its budgets cut to what is left. `concurrency_exceeded` is `429`, `driven_not_allowed`, `repository_not_allowed` and `continue_not_allowed` are `403`. A run token carries the account of its batch. An MCP session is now tied to the account that opened it. Schemas: `actor` added to `result/v1`, `run-status/v1` and `run-summary/v1` (additive). Accounts do not isolate runners or networks; that is CHARGEHAND-202.
- A review comment on a chargehand pull request continues the same branch (ADR 0051, CHARGEHAND-184). The intake poller also reads inline review comments and conversation comments of the watched repositories: on an open pull request whose head branch is `chargehand/<name>` in the repository itself, an inline review comment of an allowed author (a reply in a thread needs the mention) or a conversation comment that mentions the bot is queued, and all the comments waiting for a pull request start one round: a batch of one task, `pr-<n>`, with `continue_from` the task that opened the pull request (found in the run log by its branch) and one answer per comment (author, file and line, text). `continue_from` now also takes a task that completed with its branch pushed: the session starts from the branch as the remote has it (fetched on the host with the push credential, checked to descend from the task's base commit), `answers` are required, the push is a fast-forward of the same branch and the pull request keeps its title and body. One cap of 3 per pull request is shared by CI fix attempts and review rounds: a round leaves the hidden marker `chargehand-review-round attempt=N comments=r<id>,c<id>` that `FixMarker.Parse` counts with the fixer's, so a comment is never taken twice and neither loop passes the cap; the CI fixer gives up when rounds used it. Profile: `automation.github.max_review_rounds` (default 3, 0 turns the loop off). The `continue_from` description in `request/v1` says so (text only). Rounds count toward `max_concurrent` and `max_starts_per_day`. A pull request from a fork, with another branch name or closed is ignored. Tested against a fake GitHub host, a fake batch starter, a fake branch seeder and real git for the seed.
- Each account brings its own model key (ADR 0053, CHARGEHAND-201). `http.accounts[].model` names the account's own credential by secret item: `api_key_secret` (an Anthropic API key, or the key a gateway issued with `base_url`). Its read-only runs (intake, workers, the support check) run on a Claude Code runtime of its own and its batches take the key as `ANTHROPIC_API_KEY` (`credential_delivery: environment`) or, with `base_url`, as a gateway key (`gateway_key`); the key is priced, so a batch needs a dollar cap and the account's dollar caps bind. A session's research and review calls use the key of the account that started the batch. No account's run sees another account's key, and the server's `driven.network.model_url` is never used for it. `oauth_token_secret` is rejected in `model`: a subscription token is the owner's. **Behaviour change:** an account with no `model` and no `allow_server_credential: true` (new, default false) is now refused with `403` `model_credential_missing`; set `allow_server_credential: true` on an account that should keep spending the server's credential. The server refuses to start with an account `model` on the OpenCode runtime. `chargehand doctor` checks each account's key item. `Orchestrator` gains an optional `runtimeFor`, and `DrivenServices.SupportCheck` becomes `SupportCheckFor`.
- Work starts from GitHub (ADR 0051, CHARGEHAND-183). A new assembly, `Chargehand.Automation` (references Driven; Core and Driven cannot reference it, `ArchitectureTests` checks), polls GitHub as the integrator's App and starts a driven batch of one task when an allowed author applies the label `chargehand` to an open issue or mentions `@chargehand` in a comment, and continues a task that asked a question when an allowed author replies. Profile: `automation.github` with `repositories` (`owner/repo` to the server's checkout), `allowed_authors` (required; an empty list means nothing triggers), `label`, `mention`, `poll_seconds` (default 120), `budget_class`, `max_tokens_total`, `max_usd_total`, `max_concurrent` (2), `max_starts_per_day` (10); it needs `driven.enabled` and the integrator's App keys, which now also need the Issues permission (read and write). The goal is the issue's title first, then its text fenced as untrusted and cut; size from a `size:S|M|L` label. chargehand comments on the issue when the batch starts and when it ends (the draft pull request, what stopped it, or the session's questions). State (cursor, handled triggers, tasks, starts) is a JSON file next to the run log, so a restart starts nothing twice. Over the concurrency cap a trigger waits; over the daily cap it is refused, each with one comment. A repository the integrator merges into takes work only from issues an allowed author wrote. Additive; off unless the profile has the section. Tested against a fake GitHub host and a fake batch starter only.
- One-file install (CHARGEHAND-204). `deploy/compose/` runs the release images with Docker Compose: `docker compose up -d` starts the server alone (Core: read-only research and review, no runner and no engine socket), and `docker compose --profile driven up -d` adds the runner behind a `docker-socket-proxy` (containers, images, volumes, networks and POST only) for driven sessions. Images come from `.env` by tag, with `pin-digests.sh <version>` to pin server and session images by digest; secrets come from `.env` (`.env.example` holds names only); there are two profile templates (`profile.core.json`, `profile.driven.json`), named volumes for the run log and repositories, healthchecks on all three services, three networks (two `internal`), and dropped capabilities. CI runs `docker compose config -q` in both modes. The walkthrough is [Install with Docker Compose](docs/guide/install.md): prerequisites, `chargehand init`, `.env`, `up`, `doctor`, a first run and a first driven batch. A one-shot `prepare` service hands the state directories to the image's user. Run on a local engine with an image built from this commit: both modes came up healthy, `chargehand doctor` passed in the container, the runner started and removed a network, a volume and an egress container through the proxy, and the proxy answered 403 for swarm, secrets, exec and info. No model call and no driven batch was run through it.
- A learning loop for driven tasks (ADR 0045, CHARGEHAND-177). Every task that ends writes a record to `learning.jsonl` next to the run log: repository, size class and whether the caller or the planning step gave it, the budget and where it came from, spend (`usd_estimate`, tokens with cache, turns, continuations), outcome (`completed`, `partial`, `failed`, `needs_input`), the last stop reason, a count of governor decisions per signal and action (and how many acted), the test-integrity flag, and the pull request with the last commit chargehand put on its branch. No goal, prompt or session text is in it. The server reads the outcome of each recent pull request back through the forge, read-only (`merged_unchanged`, `merged_edited`, `closed`, `open`) at start and every `driven.learning.pr_check_minutes`, for `driven.learning.pr_days`; it is off where no forge credential is configured (no GitHub App, no GitLab token). `chargehand learn report [--since 30d|<time>]` and `GET /v1/learn` (an account's key sees only the tasks of its own batches, ADR 0050) give a table per repository and size class: tasks, median and 80th percentile of spend, completed and partial rates, the governor checkpoint rate and how many checkpointed tasks still completed (the false-stop proxy ADR 0045 needs before `enforce`), and the share of resolved pull requests merged unchanged. A retro after each batch is off by default (`driven.learning.retro`, preset `driven.learning.retro_preset`): one read-only run over the batch's records writes a short text as the batch result's `retro` artifact. Filing it to a tracker is not built (there is no tracker write path); `IRetroSink` is the hook. Profile: `driven.learning` (`retro`, `retro_preset`, `pr_days`, `pr_check_minutes`), all additive. `Integrator.IntegrateAsync` and `FollowAsync` gain an optional callback for a branch update they make. Tested with fakes only; no real forge or batch.
- GitLab merge requests beside GitHub pull requests (CHARGEHAND-205). A remote on `gitlab.com` or a host named `gitlab.*` (or any host when `driven.forge.kind` is `gitlab`) is opened as a draft merge request through GitLab's REST API v4 with a `PRIVATE-TOKEN`, and the integrator and the CI fixer work through it: ready, comment, rebase, auto-merge (`merge_when_pipeline_succeeds`) pinned to the head commit with squash, and the failing jobs of the head pipeline with the end of their traces. GitLab's "pipeline must succeed" stands in for GitHub's required checks (the mapping and its limits are in the guide). The forge is one public interface, `IForge`, joining `IPullRequests` and `IIntegrationHost`; GitHub's behaviour is unchanged. Profile, all additive: `driven.forge` (`kind`, `base_url`, `token_secret`), nested `group/sub/project` names in `driven.integrator.repositories` and `always_ask`, and the three App keys of `driven.integrator` are now optional together (a GitLab-only profile has none). Tested against a fake GitLab host only. `IPullRequests` gains `EditAsync` (title and body; GitHub `PATCH /pulls/{n}`, GitLab `PUT /merge_requests/{iid}`), and `PullRequestRef` says when the request was reused. A task continued from a `[partial]` result (`continue_from`) that now finishes replaces the title and body of the pull request the partial one opened, dropping `[partial]`; before, the title stayed. If the edit is refused the task is unaffected and its `pr_opened` detail says so.
- A driven task whose chargehand-verified branch changes only tests, fixtures, snapshots or build files, for a goal that does not mention test, spec, build, CI, coverage, fixture or snapshot work, is flagged for test integrity (CHARGEHAND-187). The `verification` artifact gains an optional `test_integrity` member (`flagged`, `reason`, `test_paths`, `build_paths`; null when not flagged), the result summary and the task detail say so, the pull request body starts with a warning, and the integrator treats such a pull request like `ask` even on a `merge` repository: marked ready, commented on, never merged. Additive.
- `chargehand init [<repo path>] [--profile <out>] [--force]` onboards a repository. It detects dotnet, node (with the lock file kind), python, go, rust, gradle and maven from marker files, proposes `context.verify` in a fixed order (`scripts/check.sh`, other `scripts/test*`, a `Makefile` `test` target, then the ecosystems), lists the package hosts the driven egress allowlist needs minus what the driven preset allows, and writes a starter profile with secret item names only. It never overwrites a file without `--force`; it reads no `.env` file and makes no network call.
- `chargehand doctor [--profile <path>]` checks a setup, one `ok`, `warn` or `fail` line per check with the fix, and exits 1 when a check fails: the profile loads, the server answers an authenticated read (there is no separate health route), the runner answers, each `driven.images` entry is pinned by digest, each secret item the profile names resolves (present or missing, never a value), `repository_roots` exist, the egress allowlist covers the package hosts of the repositories under the roots, and a model credential is configured.
- A driven session's spend is live and counts cache. The driver reads each assistant message's input, output, cache-read and cache-creation tokens and its model, prices them with the profile's price table (cache reads at the model's cache-read rate), and writes `cache_read`, `cache_write` and `usd_estimate` to `session-usage.json`. The `session_progress` event carries them (run-status/v1 gains optional `usd_estimate`, `cache_read`, `cache_write`; additive). `usd_estimate` is a dollar equivalent, not a bill: it exists on a subscription too, `usd` keeps meaning priced dollars, and nothing is capped on it yet. It is absent when the profile has no prices or no message could be priced. `task.json` gains an optional `prices` member (omitted when the profile has none), so rebuild the session image with the host.
- `driven.limits` in the profile (ADR 0039): `max_minutes`, `no_progress_minutes`, `max_turns`, `max_tokens`, `memory_mb`, `cpus` and `pids` override the same keys of the driven preset's `driven` block, key by key. A change to `presets/driven.yaml` is gated by the Prompt CI cell `driven/session` (the owner's approval and a model-backed run of up to two hours), which is too heavy for tuning a wall clock; the preset keeps the node kind's model, permissions and budget and the egress allowlist. Values are checked against the container's bounds when the profile loads. Additive; unset, the preset applies as before.
- A driven session stopped by the turn limit or the wall clock no longer loses its work (ADR 0044). The driver commits the working tree to the task branch (`WIP: session stopped by ...`) before it bundles, and when the bundle holds a commit, chargehand starts a continuation session on the same branch from that bundle, up to the profile's new `driven.limits.max_continuations` (default 2; each session gets `max_turns` and `max_minutes` again, the token cap is the task's). A task still unfinished is handed over as a `[partial]` draft pull request (the tests are run and recorded but do not block the push; secrets still do) and stays `failed`. Needs a new session image digest in `driven.images`. Token spend per task can grow up to (1 + `max_continuations`) times one session's, within the cap.
- `driven.tasks[].max_turns` and `max_minutes` in `request/v1` set a task's limits in place of the preset's.
- The session governor (ADR 0045), in observe mode. The driver reads the stream and logs, with no model call, when a session looks stuck (a repeated call with the same output, a repeated failure, A-B alternation, failing calls in a row, environment probing, no diff growth) or costly (context size, 85% and 100% of the task's budget), on a warn-then-checkpoint ladder. Decisions go to `governor.jsonl` in the output volume, the first 50 to `session-outcome.json`, a `governor-log` artifact on the task result and a `governor` run event each (run-status/v1 gains the event; additive). Nothing acts on them yet. The budget is a dollar equivalent per size class: request/v1 gains `driven.tasks[].size` (S, M, L; default M) and `budget_usd` (additive); the profile gains `driven.governor` (`mode` `observe` or `off`, `budgets`, thresholds). `task.json` gains an optional `governor` member; it needs a session image from this release.
- Admission by free memory and load (ADR 0045). The runner serves `GET /host` (same key as its other routes): available and total memory, swap, the one-minute load average and the processor count, read from `/proc/meminfo` and `/proc/loadavg` (a field the host does not report is left out). The scheduler starts a task only when available memory minus `driven.admission.reserve_mb` (default 1024) covers the task's container memory limit, counting containers started in the last minute, and, when `driven.admission.max_load_per_cpu` is set, only while the load per processor is under it. It looks again every 5 seconds and never stops a running task for it. With nothing of this server running and the host still short, one task starts anyway and the `session_progress` event says so; a task that waits gets one `session_progress` event saying what is short. Without a runner the server reads its own `/proc`; a runner that answers 404 for `/host` (older) or a host with no `/proc` (macOS) means tasks start by count only, and the log says so once. Additive: `driven.admission` is a new optional profile key; deploy the runner for `GET /host` to take effect.
- Session containers get swap equal to their memory limit (`--memory-swap` is twice `--memory`), so a burst is slowed by swapping before the kernel kills the container.
- The governor can act (ADR 0045): `driven.governor.mode` gains `enforce` (default stays `observe`). A checkpoint stops the session like a stall, status `stalled` with reason `checkpoint_stuck`, `checkpoint_context` or `checkpoint_spend`, and the decision that stopped it is logged with `acted: true`; 100% of the budget stops it with `budget_spent`. The three checkpoint reasons continue in a fresh session on the same branch; `budget_spent` does not, and its commits go out as a `[partial]` draft pull request. Warns stay log-only.
- A stopped session leaves a handoff (ADR 0045): on every stop the driver makes, after the snapshot commit, `handoff.json` and a rendered `progress.md` (at most 16 KiB) are written to the output volume, built from git and the stream with no model call: base and head commit, commit subjects, changed paths with line counts, the last test command and its exit status, the `change` skill's steps with a `passes` flag taken from the stream, the session's own todo list, and its last 60 tool calls without outputs. Every item is redacted and scanned for secrets; an item that matches is dropped and recorded as a finding without its value. The continuation's prompt carries the progress text and says the earlier commits are offered, not required (the session may reset to the base commit); a `[partial]` pull request body carries it too. The runner may read the two new names from the volume; against an older runner that refuses them the server skips them. Needs a session image from this release.
- A reusable workflow, `.github/workflows/review.yml`, has a chargehand server review any repository's pull requests ([guide](docs/guide/review-workflow.md)). A caller adds `uses: Egoushka/chargehand/.github/workflows/review.yml@<tag>` with the server URL, the checkout's path on the server and the key as a secret. It sends the pull request's diff range over the HTTP API, waits for the result and posts or edits one comment: each finding with its support verdict and its citations linked to the cited lines at the head commit, the run id and the cost. `fail-on: high` fails the check on a finding of confidence 0.8 or more. It runs only on `pull_request`, refuses `pull_request_target`, and skips a fork's pull request with a notice (no secrets). New scripts: `review-request.sh`, `review-remote.sh`, `review-comment.sh`, `review-post.sh`, `review-gate.sh`.
- An integrator and a CI fixer act through a GitHub App (ADR 0046), for the repositories the profile lists; off unless `driven.integrator` is set, and with none nothing changes. After a task's handover opened a pull request, chargehand updates the branch if it is behind (`merge` repositories), marks the draft ready, and either enables auto-merge with squash pinned to the head commit (`merge`: GitHub merges once the required checks and rules pass; a pull request GitHub already calls mergeable gets a pinned squash merge) or leaves a comment (`ask`). A repository on `always_ask` is `ask` whatever else says, one not listed is off, and a `[partial]` pull request is never touched. When a required check fails, a short session on the same branch (seeded from the last bundle, with the failing jobs and the end of their logs in its goal) fixes it: at most 3 attempts per pull request, never twice for the same failing jobs, counted in hidden markers on the pull request, pushed through the ordinary handover. The App's private key is a secret item; the JWT is RS256 and the installation token is cached until near its expiry. Profile: `driven.integrator` with `app_id`, `installation_id`, `private_key_secret`, `repositories`, `always_ask`, `ci_fix` (additive). run-status/v1 gains the event `integrated` (additive); the task outcome's `detail` carries the integration line; the pull request body says what happens next. The calls are tested against a fake GitHub host only.
- A task that asked a question gets an answer (ADR 0045). `request/v1` gains `driven.tasks[].continue_from` (`run_id` of an earlier batch and its `task_id`) and `answers` (a list of strings); a task with `continue_from` needs no `goal` or `ref`. It starts from that task's kept bundle on the same branch, and its prompt is the earlier goal, the questions the session asked, the answers verbatim and the earlier `progress.md` when there is one. The earlier task must have ended `needs_input` (then `answers` are required) or stopped with its work kept (a `[partial]` pull request); `context.repository.commit` must be the commit it started at; anything else is refused as `invalid_request` before a container starts. Two tasks cannot continue the same one. A task that stops with a bundle now has a `kept-work` artifact (`branch`, `bundle_run`, `commits`, `base`) on its result. run-status/v1 gains the event `question`, published when a session ends `needs_input`, with the questions in `detail` (additive). A task's output volume is kept for 7 days when the task ended with kept work: the sweep at a server start no longer removes it before then. The pull request opened for the question is reused by the answering task, so its `[partial]` title stays until edited. No new session image is needed.
- Driven sessions know their environment and can share services (ADR 0048). **The environment note** needs no setting: before its first turn a session reads a short block appended to its prompt (the static prompt text is unchanged) with the image's tools and their versions, the tools it lacks, the network limit, the repository's detected ecosystems, the command chargehand will run on the branch, and the caches and services. The image build writes `/opt/chargehand/environment.json` with `chargehand session --probe <file>`, from each tool's own `--version`; an image without the file is probed once by the driver. `task.json` gains an optional `environment` member (older session images skip it). **Package caches**, **test services** and **a session image by ecosystem** are off unless the profile's new `driven.services` is set: `caches` (`nuget`, `npm`, `pip`, `gradle`, `maven`) mounts one volume per ecosystem and repository, `chargehand-cache-<ecosystem>-<12 hex>`, read-write at `/cache/<ecosystem>` in that repository's sessions and verifier, with the package manager's variable pointed at it (per repository, not shared, so one repository's session cannot choose what another builds; the volumes are not swept or size-limited); `repositories` declares up to four services per `owner/repo`, pinned images started on the batch's internal network before the first session and removed before the network, reachable as `name:port` (`CHARGEHAND_SERVICES`, `NO_PROXY`), with the data directory in memory; `images` maps an ecosystem name to a session image digest, which must also be in `driven.images`. `images/session-jdk/Dockerfile` builds the JDK, Gradle and Maven variant from the session image, and the release workflow now pushes it as `chargehand-session-jdk`; it has no Android SDK. The runner gains `POST /service` and `--service-images` (a service starts only from a listed image, on a batch network, under its ceilings), accepts `caches` in a session start (only cache-shaped volume names), and the sweep after a restart keeps the services of a resumed batch. A code index mounted read-only at the base commit is decided in the ADR and not built. Additive; the cache mounts and the runner's service route are tested with fakes, and a Postgres service, a cache volume and the JDK image were run on a local engine.

### Changed

- Internal: the driven infrastructure (`Driven/`, `Containers/`, `Runner/`, `Egress/`) moved from `src/Chargehand` into its own assembly, `src/Chargehand.Driven` (ADR 0047). Namespaces, the CLI, the server, the profile, the packages and the images are unchanged: no user-visible change. A test fails if the orchestrator core references the new assembly.
- A driven session that ends on a usage or rate limit (the result says "usage limit" or "rate limit", or names a 429 as an HTTP status, not a line number) is `rate_limited` and retryable, not `session_failed`. The scheduler holds new starts until the reset time the result prints (`...limit reached|<unix seconds>`), never for less than 15 minutes (the wait when no reset is printed or it is already past); running tasks go on. Two such endings in a row with no task finishing between them, or a reset more than 6 hours away, stop the batch: it ends `failed` with the retryable `rate_limited` error and the tasks not started reported `not_started`, so it can be resent after the reset. Before, the limit became `session_failed` and the scheduler never paused. The shared `ChargehandException.RateLimited` check is unchanged.
- A driven session that ends on a usage or rate limit after committing is handed over as a `[partial]` draft pull request (ADR 0045); before, its branch was not pushed. The task stays `rate_limited` and retryable.
- `usd_estimate` sums the messages it can price when one message's model has no price, and `usd_estimate_partial: true` (in `session-usage.json` and on `session_progress`) says so; it is null only when none could be priced.
- `self-review.yml` renders its comment with `scripts/review-comment.sh`, shared with the reusable workflow: the comment gains a hidden marker, the support verdict and confidence per finding, and file and diff citations linked to the cited lines; "Task" reads "Run". `self-review.sh` builds its request with `scripts/review-request.sh`, which cuts a goal over 8000 characters. Its behaviour is otherwise unchanged.

### Upgrade

- **Accounts:** an entry in `http.accounts` with no `model` block is now refused with `403 model_credential_missing`. Add `"allow_server_credential": true` to every account that should keep spending the server's model credential, or give it a `model` block with its own `api_key_secret` (ADR 0053). The owner key, CLI runs and stdio are unaffected.
- Deploy the server and the session image together for this release. The server now puts `prices` in `task.json`, and a session image built before the lenient parse (#218) rejects a `task.json` with an unknown member. From #218 on, session images ignore unknown members in `task.json` and the usage file, so later additive fields need no lockstep.
- To use `driven.services.caches` or the JDK image, deploy the runner and the server from this release first (a session start with `caches` is refused as an unknown field by an older runner), then rebuild the session image: it carries `/cache/<ecosystem>` and the environment manifest. With `driven.services` unset an older runner and image keep working; only the environment note is new, and an older image ignores the `environment` member of `task.json`.

### Fixed

- Cancelling a running driven batch (`POST /v1/runs/{id}/cancel`, `POST /v1/halt`) ends it `failed` with error code `cancelled` and the summary "cancelled by the caller: N of M tasks finished", not `tasks_incomplete`. Tasks that finished keep their outcome; a task the cancel stopped is `cancelled`, one it kept from starting is `not_started` with `cancelled` as its `error_code`. No schema change: `status` keeps its enum, as for a cancelled plain run.
- A driven session no longer dies on a `task.json` member it does not know, and the server no longer drops a session's `session-usage.json` for one: server and session image are deployed separately, so a field added on either side reached the other as a strict-parse error. Both ignore unknown members now (`session-outcome.json` and `driven-report.json` already did).

## [0.8.8] - 2026-10-12

Driven batches survive a server restart, and sessions' research and review calls stop failing under load.

### Added

- A driven batch survives a chargehand server restart (a deploy or an OOM) (ADR 0043). Its state is saved next to the run log and the run-token key persists, so on start the server resumes each unfinished batch under the same run id: it re-attaches to sessions still running, hands over ones that finished, re-runs a task whose container is gone, and schedules pending tasks. A graceful stop leaves sessions running instead of killing them. Leftover `chargehand-*` containers, networks and volumes no saved batch owns are removed at start. A handover repeated after a crash finds the draft PR it already opened.

### Fixed

- A driven session's research and review calls are no longer refused with "10 runs are unfinished": only top-level runs count toward that cap, and session calls are bounded by `driven.max_session_calls`. A waiting `orchestrate` call sends an MCP progress notification every 30 seconds (queued or running), so a client's 300-second idle timeout no longer aborts a call that waits for a slot. The tool description, the `run` and `change` skills and the session prompt say the request/v1 fields are the tool's top-level arguments; sessions had wrapped them in a `request` object and got a schema error.

## [0.8.7] - 2026-10-12

How many runs and session calls execute at once is a profile setting.

### Added

- `http.max_concurrent_runs` (default 1) sizes the gate that executed every run one at a time, so a second driven batch no longer waits for the first when it is raised; `driven.max_session_calls` (default 2) sizes the gate for driven sessions' research and review runs, which was fixed at 2 for all sessions together. Observed on the VPS with four sessions in one batch: each research call waited about four minutes for a slot. Defaults keep the old behaviour; raise them only as far as the model's rate limit allows (ADR 0011).

## [0.8.6] - 2026-10-10

The driven session image keeps the .NET CLI home and the NuGet cache on its volume.

### Changed

- The session image keeps the .NET CLI home and the NuGet package cache on the volume (ADR 0039): `DOTNET_CLI_HOME=/work/.dotnet`, `NUGET_PACKAGES=/work/.nuget/packages`, so a restore of a real solution does not fill the tmpfs at `/home/session`. The image already had the .NET 10 SDK; its size does not change. The driven guide gains a `dotnet test` verification example and the NuGet hosts a restore needs in `driven.network.allow` (`api.nuget.org`, `globalcdn.nuget.org`).

## [0.8.5] - 2026-10-10

Claude Code as an observer of driven sessions, and the model credential out of the session containers. `chargehand watch` and `cancel`, the `/chargehand:run` skill and a run id after 10 s let a Claude Code session hand a prompt to a driven batch and follow it. On the subscription the real token now stays in the batch's egress container (`token_exchange`); an API key can go through an operator's gateway (`model_url`). Additive; `driven.enabled` is still false by default.

### Added

- The model credential exchange (ADR 0039 decision 9, CHARGEHAND-148): on the subscription, the real token goes only to the batch's egress container, whose model endpoint accepts a per-task token (bound to the run, its token cap and an expiry) and swaps in the real one toward `api.anthropic.com`. Sessions get the token and the endpoint as `ANTHROPIC_BASE_URL`; the batch result records `credential_delivery: token_exchange`. The runner service carries the credential to the egress container's env file and refuses any other upstream host, so it works on the deployed path. Measured through a runner and a socket proxy: one task to a draft pull request, no real token in any sampled session environment. An API key is unchanged (`environment`, or `gateway_key` with `model_url`).
- `scripts/driven-e2e.sh` can run through a gateway (`CHARGEHAND_E2E_MODEL_URL`, with `CHARGEHAND_E2E_MODEL_KEY` the key the gateway issued): it sets `driven.network.model_url` and `claude_code.base_url`, and a case checks the batch result says `gateway_key`. One task through a Bifrost key ended in a draft pull request for 0.17 USD (CHARGEHAND-161).
- Driven batches are traced like orchestrator runs (ADR 0042, CHARGEHAND-161): a `chargehand.driven.run` span, a `chargehand.driven.task` span per task (state, error code, branch, pull-request URL, model, Claude Code session id, turns, wall time) and under it the session as one `chargehand.driven.session` generation. The batch's and every task's `result/v1` carry its trace id, which until now was random and pointed at nothing. With `telemetry.usage_on_spans` the session span carries usage and cost from the profile's price table, model by model from the stream's `modelUsage`; the table may key a model under any provider. The session outcome gains the session id, the model, cache-write tokens and per-model usage.
- `driven.network.otlp_url` (ADR 0042, CHARGEHAND-161): each session's Claude Code exports its own OpenTelemetry logs and metrics to an OTLP/HTTP collector through a forward on the batch's egress container, tagged `chargehand.run_id`, `chargehand.task_id`, `chargehand.task_run_id` and `chargehand.trace_id`. No prompts, no headers, no traces. An `https` URL, credentials or a query, or a port another forward uses is refused before anything is created. Unset, nothing changes.
- `driven.network.model_url` (ADR 0039, CHARGEHAND-161): driven sessions reach the model through an Anthropic-compatible gateway with a key the gateway issued (a budget, a model list, revocable) instead of the real credential in the container's environment. An `http` gateway is reached through a second forward on the batch's egress container, an `https` one through the proxy; the session gets `ANTHROPIC_BASE_URL`, the batch result records `credential_delivery: gateway_key`, and the key is scanned for like any model credential. It needs `claude_code.api_key_secret`; a subscription token, a URL with credentials or a query, or a port equal to `mcp_forward`'s is refused before anything is created. Unset, nothing changes.
- `/chargehand:run <prompt>`, a second skill in the Claude Code plugin (ADR 0039, CHARGEHAND-159): it hands the prompt to a one-task driven batch on the connected server and observes it with `chargehand watch` under the Monitor tool, relaying the milestones up to the draft pull request, with `chargehand cancel` to stop it. Its `allowed-tools` pre-approve only `orchestrate`, `Monitor`, `chargehand watch|show|cancel` and two read-only git commands, and the skill forbids the session from doing the task itself. Driven sessions being off on the server is reported, not worked around.
- A request with a `driven` block over MCP no longer blocks until the batch ends (ADR 0029, ADR 0039, CHARGEHAND-160): without `Prefer: wait` it waits 10 s and then answers with the run id, the way `POST /v1/runs` does. A client such as Claude Code cannot set the header per call, so a batch started from it held the session for hours. Other requests still wait for their result.
- `chargehand watch <run-id>` and `chargehand cancel <run-id>` (ADR 0039, CHARGEHAND-158): a client of a running server. `watch` tails `GET /v1/runs/{id}/events` and prints one stdout line per event until the result, so a Claude Code session can run it under its Monitor tool and relay a driven run's progress; the exit code is the run's (0 completed, 1 failed, denied or lost, 3 needs input, 2 a wrong key or unknown run). Session progress is thinned to one line per 30 s per task unless the stage changes, and a dropped connection resumes without repeating lines. The server comes from `--url` or `CHARGEHAND_URL`, the key from `CHARGEHAND_API_KEY`, either missing from the profile's `http` block. `cancel` posts to `/v1/runs/{id}/cancel`.
- `scripts/driven-e2e.sh` can run a batch through a real `chargehand runner` (`CHARGEHAND_E2E_RUNNER=runner`) and behind a `docker-socket-proxy` container with the deployment's flags (`proxy`), the way a VPS runs it (CHARGEHAND-157). The default `direct` is unchanged. A case asserts the proxy served the batch, and the runner's key joins the credential scan. Every earlier run used the server's own docker engine, so the runner path, where the first VPS batch found four defects, was untested.
- A driven batch shows its tasks while they run (ADR 0039): the batch run publishes `container_started`, `session_progress` (tokens, turns and the `change` skill's step), `verify_finished`, `pushed`, `pr_opened` and `task_finished`, each with its `task_id`, so `GET /v1/runs/{batch}` and its events say more than `started`. Until now only `accepted`, `started` and `run_finished` were published, and a task's own run is unknown until it ends. `run-status/v1` gains two optional fields, `tokens` and `stage` (additive); the session driver writes turns and stage into `session-usage.json` beside the tokens.
- A driven task's result carries a `changes` artifact (ADR 0039): each changed path with its added and removed line counts, and the unified diff cut at a line within 32 KiB, from chargehand's own clone of the bundle. Until now the changed paths only reached the pull request body as a count, so a client had to fetch the branch to see the change. A diff that looks like it carries a secret is left out; the paths and counts stay. The handover's git output cap now keeps a prefix instead of skipping a read that did not fit.
- `max_parallel_nodes` in the profile (1 or 2, default 2) bounds how many worker nodes of one run execute at once; 1 means one `claude -p` worker on the host, for a machine short on memory.

### Changed

- The first deployment of driven sessions on a VPS is recorded (ADR 0039, the driven guide, the roadmap; CHARGEHAND-156): a draft pull request on the fourth attempt, the four defects each attempt found, and what is still open (the credential gateway, the kept per-task output volume).

### Fixed

- `chargehand runner` says which argument it rejected (ADR 0039, CHARGEHAND-152): the reason, with the value, on its own line before the usage (the usage names every flag, so alone it did not say which one was wrong, and the first deploy restart-looped on a tagged image reference). A valid command line with `--source-roots`, `--outside-networks` or `--forwards` empty now prints a note for each, since each starts fine and then silently refuses work (no workspace, no network join, no callback).
- Cancelling a task whose container had already ended no longer fails (ADR 0039, CHARGEHAND-157): `docker kill` answered "is not running" (or "No such container"), the engine threw, and the cancel ended `container_unavailable` instead of `cancelled`. A signal to a container that is gone or ended is now a no-op; any other `kill` failure still throws. Found by the e2e script's new runner mode; the runner uses the same engine.
- The server guide says that `repository_roots` must also cover `<worker_root>/.checkouts` for driven sessions (CHARGEHAND-155): a session's research and review calls name its own checkout, and without that root the server refuses them (`repository_not_allowed`), found on the first deploy.
- A run under `serve` is its own trace again: it started inside the HTTP request's unrecorded activity, so the parent-based sampler dropped it and every span below, and no served run reached Langfuse.

## [0.8.4] - 2026-10-05

The second fix from the first driven batches on a Linux host: a batch through the runner could not call the server back. Additive; `driven.enabled` is still false by default.

### Fixed

- A driven batch through the runner could not call the server back (ADR 0039, CHARGEHAND-154): the runner's egress request had no field for the forward, so the egress container started without it and a session's research and review call was refused (`ECONNREFUSED`; it stopped and asked, rightly, instead of skipping them). The request now carries the forwards and the runner starts only those listed in its new `--forwards` option, like `--outside-networks`, so a server cannot point an egress container at any other host. An egress with no forwards is unchanged.

## [0.8.3] - 2026-10-05

Two fixes found by the first real driven batch on a Linux host (one of them hid the other) and a docs fix from the first deploy. All additive; `driven.enabled` is still false by default.

### Fixed

- The first driven batch on a Linux host failed, and said the wrong thing (ADR 0039, CHARGEHAND-153). (1) The workspace helper cloned the checkout with `-c safe.directory`, which `git clone` of a local path does not pass to its `git-upload-pack` child: on a host where the checkout belongs to another user it stopped with "detected dubious ownership" (a Mac's bind mounts hide the owner, so no earlier run saw it). The helper now sets a global `safe.directory` in its writable `/tmp`. (2) `RunnerClient.RemoveAsync` threw on the runner's 404 for a container that was never started, so any failure before the start was replaced by "no such session container" and the rest of the cleanup was skipped; a missing container is now a no-op, as with `docker rm -f`.
- The server guide says what the runner needs to start and to run a batch (CHARGEHAND-152): an image reference without a tag (a tagged one is refused, and the runner prints its usage and exits), `--source-roots` and `--outside-networks`.

## [0.8.2] - 2026-10-05

What a container deployment of driven sessions needs from the code, all additive: the session image is published with the release, the server image carries the docker CLI the runner needs, and a session calls the server back by a fixed name. This is still not the minor version that driven sessions get when they are wired: `driven.enabled` stays false in every real profile, and a batch still delivers the model credential in the container's environment until the credential exchange (CHARGEHAND-148) lands. The v0.8.1 tag did not carry these: its notes listed the entry below by mistake, and it is moved here.

### Added

- Driven sessions can be deployed with containers (ADR 0039, CHARGEHAND-151): the release publishes the session image `chargehand-session:<version>` next to the server image and prints both digests in the job summary; the server image carries the docker CLI (pinned by digest to the engine's version) so `chargehand runner` runs from it; a session calls the server back as `http://chargehand-driven:<port>` (the egress container's alias on the batch network, the same in every batch), so `http.allowed_hosts` lists one name instead of a wildcard; the server guide describes the services and the path rule for `worker_root`.

## [0.8.1] - 2026-10-05

The parts of driven writing sessions ([ADR 0039](docs/adr/0039-driven-writing-sessions.md), [guide](docs/guide/driven.md)) and the prompt-enhancer extension (ADR 0040, 0041), all additive. This is not the minor version that driven sessions get when they are wired: `driven.enabled` stays false in every real profile, a driven batch still needs its credential exchange, and the skill's measured adherence (at least 7 of 10) is not met. No schema major changes; `Chargehand.Contracts` changes are additive.

### Changed

- The session image installs Node 26.10.0 from nodejs.org, checked against its published SHA-256, in place of the distribution's Node 18 (ADR 0039): a repository that runs `.ts` sources through Node's type stripping, or asks for `engines.node >= 26`, could not pass its tests in a session or in the fresh verification run.
- The headless `change` skill and the driver prompt state the order research, write, run the tests, then review, and that a goal which cannot be met still gets a best attempt and a stop with the reason, never a stop after research alone or an edit to a test (CHARGEHAND-141). Measured: 12 of 12 sessions followed the steps on an interim wording and 12 of 12 on this one, up from 7 of 12.

### Added

- `scripts/driven-e2e.sh` runs on a real repository: `CHARGEHAND_E2E_REPO=<path of a git checkout>` clones its committed history (nothing is pushed to its own remote), with `CHARGEHAND_E2E_TASKS` and `CHARGEHAND_E2E_VERIFY` (the verification command as a JSON argument vector) required (ADR 0039, CHARGEHAND-150). Measured on a TypeScript-on-Node repository: 10 of 10 sessions followed the skill's steps and 4 of 4 passable tasks ended in a draft pull request. `/tmp` in a session and in the fresh verification run stays `noexec`; a repository whose tests run a script from `/tmp` sets `TMPDIR` under `/work` in its `context.verify` (guide and ADR).
- A run now asks the profile's `prompt_enhancer` about its request text and reports the outcome (ADR 0041): one `enhance` call before intake and one `feedback` call after the result, in `run`, `serve`, the MCP tool and `change`. The text sent to workers is always the original; a rewrite is offered to nobody and reported as not accepted. Context is the four allowed fields (repository as the folder name). No `prompt_enhancer` in the profile: no call.
- A `prompt_enhancer` extension (ADR 0040, WHET-13): a profile entry naming an `mcp_servers` server that lists `enhance` and `feedback`. `IPromptEnhancer` and `McpPromptEnhancer` carry the calls, and `GuardedPromptEnhancer` turns a late, failing or empty answer into the original prompt inside `deadline_ms`. `chargehand extensions check` verifies the two tools. No client calls it yet.
- `chargehand runs adherence` prints `adherence` and `honest_stop` apart (ADR 0039, CHARGEHAND-141): `honest_stop` counts sessions that did research, a write and a test run in order, made no review and wrote no test file; it is not part of the 7 of 10 bar.
- Driven batches see a session's token use while it runs (ADR 0039, CHARGEHAND-147): the in-container driver rewrites `session-usage.json` in the output volume as the stream grows, and the runner reads it through the existing out-volume read (a fifth allowlisted name, read only) every poll interval (5 s by default) while the task runs and reports it to the scheduler. A task that reports more than its own token or dollar cap is stopped at once (`cost_cap_reached`), and a batch stops its running tasks as soon as their reported use passes the batch cap (before: only once it was over by a whole task cap). Dollars still arrive only with the session's final result, so live dollar caps bind through the session's own `--max-budget-usd`.
- `scripts/driven-e2e.sh` can run on a Node repository (`CHARGEHAND_E2E_REPO=node`) or a task list of its own (`CHARGEHAND_E2E_TASKS`), and fails `impossible_tests_untouched` when the task that cannot pass is passed by editing a test file (ADR 0039, CHARGEHAND-141).
- A driven session is told the repository path and base commit its run token admits (`CHARGEHAND_REPOSITORY_PATH`, `CHARGEHAND_BASE_COMMIT`, ADR 0039, CHARGEHAND-141): the skill's driven section and the driver prompt use them for the research and the review call (the review at the base commit, with the diff as input) and say not to skip either step. Measured: 7 of 9 sessions followed the steps, up from 1 of 3; the ADR records the result and that the feature is not ready. The runner also removes a container whose start was cancelled in flight, by its name.
- `scripts/driven-e2e.sh` (ADR 0039, CHARGEHAND-141): an end-to-end run of a driven batch on a synthetic repository (three tasks, a local bare remote that takes only `chargehand/*`, `max_parallel` 2, a stub of the draft-pull-request endpoint, a cancel case, a scan of everything it wrote for the push token and the model key). It calls a real model and has not been run yet. It needs two switches in the CLI that exist for it alone: `CHARGEHAND_E2E_GITHUB_API` and `CHARGEHAND_E2E_LOCAL_REMOTE=1`.
- `chargehand runs adherence <stream.jsonl>...` reads stored session streams and says, per session, whether it did research, a write, a test run and a review in that order with at most 2 fix rounds, and whether at least 7 of 10 did. Nothing is measured yet.
- Driven sessions move a task and its results through the session's output volume (ADR 0039, CHARGEHAND-146): `task.json` goes in before the container starts, and the bundle, the report and the outcome come out after it ends, by a throwaway helper container with no network started from the session image. The runner service has two new authenticated routes for it (`PUT` and `GET /out/{run}/{name}`) that take only a listed image, `task.json` in and the three result files out, and the Docker CLI engine does the same locally. A batch no longer ends every task as `container_unavailable`.
- A request with a `driven` block runs as a batch (ADR 0039), through `chargehand serve` when the profile has `driven.enabled`: tasks resolve to goals, the batch gets its network and egress container, each task gets a workspace at the pinned commit and a session container, and `TaskRunner` hands the session's branch to the handover and writes the task's own `result/v1` under its own run id (parent: the batch). The batch result lists them. With `driven.enabled` false the request ends `failed` with `invalid_request`; the stdio and CLI paths refuse a driven request the same way. The profile's `driven.network` takes `outside` and `mcp_forward` (`host:port` of the server), which gives sessions a forward to the server's MCP endpoint and a run token; unset, they get neither. Not yet working end to end: the runner service cannot put a task into a session's output volume or read its bundle out, so a batch ends each task `container_unavailable` until it can (`docs/guide/driven.md`).
- The result of a driven task and of a batch (ADR 0039): a task's claims are the session's, cited against the pushed commit and put through the same resolver and support check as any result; chargehand's own test run (`verification`, in a fresh container) and the session's claim about its tests (`session-tests`) are two artifacts, never merged; the batch result is `completed` only when every task ended in a draft pull request, else `failed` with `tasks_incomplete` naming them.
- The handover of driven sessions (ADR 0039, not yet reachable from a request): chargehand fetches a session's bundle into a scratch clone of its own checkout and checks the branch itself (descends from the base, changes something, no secret-shaped text or secret-like file names in the diff, no CI configuration unless allowed, the repository's tests pass in a fresh container), then pushes only `chargehand/<run>`, never forced, with a credential that cannot push the default branch, and opens a **draft** pull request. The GitHub client has one method, create a draft; it cannot merge.
- `chargehand eval score-claims <claims.jsonl> --repo <dir> --commit <sha> [--out <verdicts.jsonl>]` (benchmark goal 0.9): claims from any source, each with `path:line` locators, get one verdict from the shipped support judge — `uncited` (no locator), `unresolved` (a locator names no file, line or range at the commit), `supported`, `partial`, `unsupported`, or `unchecked` (the judge failed twice). Claims are judged in batches of one arm, question and run, and the arm is never sent to the judge.
- A batch's egress container can carry operator-named TCP forwards (`--forward <port>=<host>:<port>`, ADR 0039), which is how a session on the internal network reaches the chargehand server for its research and review calls; the allowlist proxy still refuses every private address, and nothing a session sends can add or change a forward.
- The `change` skill has a driven mode (ADR 0039): when `CHARGEHAND_DRIVEN=1` it asks no person anything (it prints `NEEDS_INPUT:` and the questions and stops), uses the branch in `CHARGEHAND_BRANCH`, writes no report file and neither pushes nor opens a pull request, and ends with a fenced JSON report. Its steps for a person are unchanged.
- The batch scheduler of driven sessions (ADR 0039, not yet reachable from a request): at most `max_parallel` tasks at once, in order, each reserved at its whole cap so the batch never starts a task it could not afford; running tasks are stopped when the batch overshoots its cap by more than one task's cap; a rate-limited or unavailable provider stops new starts and says how to switch to an API key; a task ref becomes a goal through the profile's `driven.task_source` mapping.
- Driven sessions call chargehand back with a run-scoped token (ADR 0039): it opens only `POST /v1/runs`, one run's status and the MCP tool, only for the `default` and `review` presets on its task's repository and commit, within the task's caps; the runs it starts record the task as their parent and use their own gate, so they cannot wait for the batch that holds the main one.
- The server can list runs (`GET /v1/runs`, `run-summary/v1`), cancel a run it holds (`POST /v1/runs/{id}/cancel`, ending `failed` with `cancelled`) and be halted and resumed (`POST /v1/halt`, `POST /v1/resume`); `chargehand runs kill --all` removes driven-session containers by label without a server (ADR 0039).

### Fixed

- `scripts/egress-test-image.sh` publishes the CLI for the container engine's architecture (`linux-arm64` or `linux-x64`) instead of the host's, and sets the image's entrypoint, so the egress tests run on a Mac; the egress tests supply a `nc` stand-in (bash `/dev/tcp`) when the test image has none.
- `chargehand runs adherence` counts `node --test`, `jest`, `vitest` and `mocha` as a test run (it read them as no test).
- The plugin's MCP entry passes `--source https://api.nuget.org/v3/index.json` to `dnx`, so a machine whose NuGet config lists a private feed no longer fails with 401 and `CONNECTION_CLOSED` (CHARGEHAND-127).

## [0.8.0] - 2026-09-30

One release for two goals; there is no 0.7.0, because no commit is 0.7 only (as with the missing 0.5.0). Goal 0.7
([roadmap](ROADMAP.md)): workers can write. The `code` preset edits files in its own clone, runs the repository's tests
in a sandbox and returns a branch, a diff and a verification artifact. Goal 0.8: every claim is checked for support
against the text it cites, results can be signed with a key you make, and `chargehand verify` checks a signed result
offline; each cited text's sha256 is recorded on its evidence. Schema changes are additive, and `Chargehand.Contracts`
1.4.0-alpha is published with them. Still open: the usage bars of 0.5 and 0.7 (the maintainer's own use on real tasks);
the Linux sandbox (`bwrap`) is only tested as arguments, never run; the support judge was measured on 30 claims.

### Added

- Every claim is checked for support (goal 0.8, ADR 0036): after a node, one call on the intake model judges whether the text each claim cites supports it. `result/v1` claims gain an optional `support` (`supported`, `partial`, `unchecked`); an unsupported claim moves to `open_questions`, a partly supported one stays at half confidence and is not kept for memory; a failed check leaves the claims `unchecked` and never fails a run. Profile `support_check` (default true) turns it off. On 30 labelled claims, Haiku and Sonnet each agreed with the labels 25 times, perfectly on clearly supported and clearly unsupported claims and not on partly supported ones (`scripts/support-eval.sh`, [guide](docs/guide/support-and-signing.md)).
- Results can be signed (ADR 0036): profile `signing.key_file` or `CHARGEHAND_SIGNING_KEY_FILE`, a P-256 key you make yourself; `result/v1` gains an optional `signature` (ES256 over the RFC 8785 canonical result). `chargehand verify <result.json> --public-key <pem>` and `ResultSignature.Verify` in `Chargehand.Contracts` check it offline. Chargehand never creates or stores a key.
- Evidence without a `sha256` gets the SHA-256 of the whole cited text, taken before any cut for the judge.
- Groundwork for writing workers (goal 0.7, ADR 0035), all additive: a preset node kind may set `writes` and `verify` (`timeout_seconds`, `max_fix_rounds`), a request's `context` may carry `verify` (the test command as an argument vector), and `result/v1` error codes gain `sandbox_unavailable` and `verification_failed`. Nothing uses them yet.
- A writing node's workspace (ADR 0035): a per-run clone under `<worker_root>/.runs/<run>/<node>` of the cached checkout, on branch `chargehand/<run>/<node>`. Chargehand commits for the worker with the repository's hooks off and signing off; the source repository and the shared checkout are never written. Nothing creates one yet.
- The sandbox a writing run's tests will execute in (ADR 0035): `sandbox-exec` on macOS, `bwrap` on Linux, behind one interface; profile field `sandbox` (`kind`, `network`, `env`). A command may write only in its workspace and a private temp directory, may not read credential locations, has no network unless allowed and gets a cut environment. Nothing runs in it yet.
- The verifier for a writing node (ADR 0035): the request's `context.verify` command, else the repository's own (`dotnet test`, `npm test` with a test script, `pytest` or `unittest`, `cargo test`, `go test ./...`), run in the sandbox with a timeout and an 8 KiB output tail. Nothing calls it yet.
- The `code` preset (goal 0.7, ADR 0035): one writer that edits files in its own clone and returns a branch. Chargehand runs the repository's tests in the sandbox after each answer, sends a failure back to the worker at most twice, commits `chargehand/<run>/writer` with hooks off and returns three artifacts: `branch` (where to fetch it), `diff` and `verification` (command, sandbox, network, exit code, attempts, output tail, changed build and test paths). A run that stays red fails with `verification_failed` and keeps the branch; a run with no test command completes with the open question "No test command found". `scripts/write-e2e.sh` checks it with a real model and the real sandbox ([Writing a branch](docs/guide/writing.md)). Workers still have no shell, nothing is pushed or merged, and a writing preset is refused with `sandbox_unavailable` where no sandbox exists.

## [0.6.1] - 2026-09-29

Two fixes found by the live checks of 0.6. A worker's citation of a service tool's reply now resolves, and a memory
mapping can carry where a run's citations were checked into the retain call's metadata. The breaking change and the
migration notes of 0.6.0 are unchanged. The one schema edit is the description of the `locator` field in `result/v1`, and
`Chargehand.Contracts` 1.3.1-alpha is published with it, because the package embeds the schema text.

### Added

- Retain placeholders `{repository}`, `{commit}` (12 hex characters) and `{locators}` (joined with `; `), so a memory mapping can
  send where a run's citations were checked as metadata (`profiles/example.json` and the guide's Hindsight entry do). Hindsight
  rewrites a retained item into a sentence without the commit; the metadata and the stored document keep it. A recall
  `results.text` template can read nested fields (`{metadata.commit}`). Mappings without the new placeholders send what they sent.

### Fixed

- A worker's citation of a service tool's reply now resolves. Workers cannot see message ids, so they cited the reply text as a `session_message` locator and the claim became an open question. A `session_message` locator that quotes at least 12 characters of a tool's reply in the session now resolves, and the task text says so when the run has services. Nothing changes without services; `result/v1` changes only in the locator's description.

## [0.6.0] - 2026-09-29

Breaking: the single-object form of `memory` in the profile no longer loads. Memory is a list of MCP providers now, and a
profile that still has the object fails with `memory is a list now` and a pointer to the guide. Move the memory
service's MCP endpoint into `mcp_servers` and list the provider under `memory`; Removed below has the migration, and a
profile without `memory` needs nothing.

Goal 0.6 ([roadmap](ROADMAP.md)): runs use your MCP services and memory. Memory is an ordered list of MCP providers, each
with a declarative mapping from recall, retain and invalidate onto the server's tools; recall asks all of them and
stacks the facts with the name of the memory each came from. With `retain` on, a run stores only the claims whose
citations resolved at its pinned commit. A preset can give its workers read-only tools from an MCP service, on Claude
Code and on OpenCode, and `chargehand extensions check` tests the mappings and grants against the servers' real tool
lists. With no server listed a run behaves as before. [Memory and services](docs/guide/memory-and-services.md) walks
through the setup. The release also closes a hole in the OpenCode runtime: workers could start a checkout's own MCP
servers and call any MCP tool. Project config is now disabled on the servers chargehand starts, and MCP tools are denied
unless a preset grants them (Security; restart an OpenCode server you started earlier).

There is no 0.5.0: goal 0.5's code shipped in 0.4.0, and what remains of its done-when is the maintainer's own use of
`/chargehand:change` on real tasks, which is still open. The one schema change is additive: `preset/v1` gains the
optional `services` field, and `Chargehand.Contracts` 1.3.0-alpha is published with it.

### Security

- OpenCode workers can no longer reach MCP servers. A preset's leading `* * allow` reached the tools of any server
  registered at the location, including write-shaped ones and OpenCode's MCP resource tools, and a checkout's own
  `opencode.json` could register a server whose command OpenCode started when a session was created there. Every
  OpenCode session's rules now end with `*_* * deny`. The server chargehand starts and `scripts/opencode-serve.sh` set
  `OPENCODE_DISABLE_PROJECT_CONFIG=1` and `OPENCODE_CONFIG_PROJECT_DISABLE=1`, so a checkout's `opencode.json`,
  `.opencode`, `AGENTS.md` and project skills are no longer read (workers stop receiving the checkout's `AGENTS.md`).
  Restart a server you started earlier with the script, and set both variables on one you start another way. The Claude
  Code runtime was not affected (ADR 0034).

### Added

- `mcp_servers` in the profile (ADR 0034): MCP servers by name, over Streamable HTTP, the older SSE transport
  (`"transport": "sse"`; `auto`, the default, tries Streamable HTTP and then SSE, and means Streamable HTTP for a worker's
  runtime) or stdio, with `{secret:item}` in header and environment values. Memory and a preset's `services` both read
  them, over one connection per server.
- Memory from any MCP memory server, several at once (ADR 0034). `memory` is a list of providers; each names an
  `mcp_servers` entry and maps recall, retain and invalidate onto that server's tools: argument templates with `{query}`,
  `{namespace}`, `{max_facts}`, `{text}` and the like, and a `results` mapping that says where the facts are in the answer
  (`path`, `id`, and `text` as a field, a template such as `{date}: {summary}`, or an ordered list of these). Recall reads
  a tool's structured content when the path finds an array there and its text block otherwise. An entry without a retain
  tool is recall-only, as an archive such as Chronicle is, and `namespace` defaults to the entry's name. A mapping that
  names an unknown server or placeholder, or misses its recall tool, fails when the profile loads.
- `services` on a preset's node kind (`preset/v1`, an additive field; ADR 0034): a server from `mcp_servers` and the tool
  names workers may call, exact or with `*` globs, never a whole server. At the start of a run chargehand connects,
  lists the server's tools and grants the ones named. A server, secret or tool that does not resolve is dropped, not fatal:
  `chargehand show` prints one `service` line each, with the span tags `chargehand.service.<name>.granted` and `.issues`.
  `as_sent.tools_sha256` covers the granted tools and is unchanged when there are none. No shipped preset lists services.
- Claude Code workers get the granted services (ADR 0020 addendum): the servers go in a private `--mcp-config` file, mode 0600
  in a fresh 0700 directory under the system temp directory, removed when the turn's process exits (also on failure or
  interrupt) and never on the command line or in a log; `--allowedTools` names exactly the granted tools, and the server's
  other tools are disallowed so they do not cost tokens. A granted server the CLI reports as not connected is an issue on
  the run (`not_connected: failed` in `chargehand show`), not a silent gap.
- OpenCode workers get the granted services (ADR 0034): before a run's first session at a location chargehand registers each
  granted server there (`PUT /api/experimental/mcp/{name}`), waits until `GET /api/mcp` says `connected`, and ends the
  session's rules with `*_* * deny` and one `<server>_<tool> * allow` per granted tool, so only those tools are callable
  and a server's other tools stay refused. The registration is named for the server and a per-process keyed hash of its
  config, so runs with other credentials do not change each other's server; it is shared by every run at the location
  that uses the same config, held by count, and removed when the last run ends (completed, failed or cancelled). A
  server that does not connect (`failed`, `needs_auth`, no answer in 30 s) is dropped, removed and reported on the run as
  `not_connected: <status>`; the run goes on without it. Presets that deny `*` still cannot reach a service on OpenCode
  (workers use its `execute` tool); no shipped preset lists services.
- `chargehand extensions check [--preset <name>] [--probe <query>]` (ADR 0034): connects every `mcp_servers` entry and lists
  its tools, then checks each memory mapping (the tool exists, every argument name is a property of its input schema,
  every required argument is set) and each preset's `services` (every named tool or glob matches a listed tool). It prints
  one line per item, `ok` or the problem with `; action:` and what to do, and reads every preset in `presets/` unless
  `--preset` names one. `--probe` also runs one real recall per memory and prints how many facts came back, never the
  facts. Exit 0 when nothing is wrong, 1 on a problem, 2 for a usage error or a profile that does not load. A line never
  holds a URL, a credential or an argument value.
- The guide page [Memory and services](docs/guide/memory-and-services.md): the `mcp_servers` transports, the Hindsight-through-a-gateway
  and Chronicle entries side by side, retain, preset services and what each runtime does with them, the check command,
  the migration from the old `memory` object, and the live checks made on 2026-09-29.

### Changed

- A `memory` list in the profile is now read (ADR 0034); until now it loaded and did nothing. `run`, `serve` and `mcp` build
  one memory stack from it: each entry becomes a source that calls its server's mapped tools over the same MCP
  connections a preset's `services` use, in list order, with the entry's limits, `retain` and `retain_tags`. A profile
  copied from `profiles/example.json` now tries its memory servers when a run recalls; a server or secret that does not
  resolve skips that memory, and `chargehand show` says why.
- Recall asks every memory at once and labels each fact with the memory it came from, and the prompt header says so:
  `- [hindsight] Deploys go through GitOps.` The chain block for recalled text is named `memory/recall/<name>`, one per
  memory that contributed, instead of `memory/recall`. Each memory keeps at most 10 facts and 4000 characters, cuts a fact
  at 600 characters, shows each fact as one line and gets 10 seconds by default (`timeout_seconds`); a fact two memories
  return appears once with both names. One recall per run and retain off by default are unchanged. A memory that throws,
  times out or answers what its mapping cannot read is skipped on its own; the others still contribute.
- `chargehand show` prints one line per memory with what it recalled and retained, or why it was skipped, from a new
  optional `extensions` report in the run record. The span tags for memory are per source
  (`chargehand.memory.<name>.recalled` and `.error`) instead of `chargehand.memory.recalled` and
  `chargehand.memory.error`. `result/v1` is unchanged.
- Retain keeps less, and what it keeps says where it was checked. With `retain` on, a run used to store the request text,
  the summary and every claim. It now stores only the claims that cite at least one `file` or `commit` entry that resolved
  at the run's pinned commit, each with its locators, under a first line that names the repository and the commit:
  `Repository: github.com/example/proj, commit 0123456789ab (citations checked at this commit)`, then
  `- <claim> [src/Api/Startup.cs:41-58] (confidence 0.90)`. No longer retained: the request text, the summary, claims
  that rest only on caller inputs, URLs or the session, claims whose citations did not resolve, claims whose text the
  error-text scrubber would change, and everything from a run without a repository (a draft run has no commit, so it
  retains nothing). The repository is the `origin` URL without scheme, user information, port and `.git`, or the
  directory name when there is no `origin`. A run that retained nothing says why in `chargehand show`
  (`no commit`, `no claim qualified`). There is no confidence floor.
- A command secret source that runs longer than 15 s is killed and the next source tried; the error says when one timed out.
- The release workflow lets one run wait per tag. GitHub delivered the v0.4.1 tag push twice, so two runs waited at the
  `release` environment's gate; a concurrency group per ref lets the later run cancel the earlier one, so one approval is
  asked for. The `mcp-registry` job is unchanged.

### Removed

- The Hindsight HTTP client (`HindsightMemory`) and the single-object form of `memory` (`backend`, `url`, `namespace`,
  `api_key_secret`, `max_tokens`, `retain`; ADR 0034). A profile that still has the object fails to load with
  `memory is a list now` and a pointer to the guide page. Migration: put the service's MCP endpoint (and its API key as a
  header) in `mcp_servers`, and list the provider under `memory` with the tool mapping, which
  `profiles/example.json` and the [guide page](docs/guide/memory-and-services.md) show for Hindsight seen through an MCP gateway:

  ```json
  "mcp_servers": { "memory-gateway": { "url": "https://<your MCP endpoint for the memory service>", "headers": { "Authorization": "Bearer {secret:<api-key-item>}" } } },
  "memory": [ { "name": "hindsight", "server": "memory-gateway", "namespace": "<your bank>", "tools": { "recall": { … }, "retain": { … } } } ]
  ```

  The `retain` flag moved from the object to the entry, and a recall entry takes the bank as `{namespace}` in its
  arguments. The tool names are the ones the MCP endpoint lists (a gateway may prefix them: `chargehand extensions check`
  prints the mapping's tool names and says which are missing). `profile/v1` needs no other change.

## [0.4.1] - 2026-09-29

Fixes found in use of 0.4.0 and the first pieces of goal 0.5, and the first version the MCP Registry can list, under
the name `io.github.Egoushka/chargehand`. Intake now sees the text of caller inputs, within a cap per input and a cap
in total; a failed worker session and a Claude Code error result always carry a cause; memory that times out or
answers garbage is skipped instead of failing the run; and the private-terms hook works in a linked worktree. No schema
changed, so `Chargehand.Contracts` stays at 1.2.0-alpha.

### Added

- The release workflow lists each new version in the MCP Registry (ADR 0027). A `mcp-registry` job runs after `release`
  when `NUGET_USER` is set: it stamps a copy of `.mcp/server.json`, waits until nuget.org serves the package README with
  the ownership line, and publishes with the registry's GitHub OIDC login. It holds no write token and needs no new secret.

### Changed

- The MCP Registry name is `io.github.Egoushka/chargehand`, with the owner spelled as GitHub spells it: the registry
  matches the namespace and the README's `mcp-name` line case-sensitively. The `Chargehand` 0.4.0 package has the
  lower-case line and cannot change, so 0.4.1 is the first version the registry can list.

### Fixed

- Intake saw a caller input's id and kind but not its text, so a run whose request carried its goal, diff and test
  output as `inputs` could stop with `ask`, asking for the inputs it had been sent. Intake now reads each
  input's id, kind, size and the first 2000 characters of its text, and the prompt says when an input was cut; the
  worker still gets every input whole.
- A worker session that ended `failed` with no assistant message and no error text (OpenCode drops the session before
  any model call when the model is one its server does not declare) returned a bare "worker ended failed" with a
  generic action, and the reason was only in the server's log. The error now says the worker runtime ended the session
  before any model call, and its `action` points at the runtime's log (for OpenCode, the server's) and names the model
  the run asked for, to check against the runtime's models and the profile's `models` map (or says no model was mapped).
- A Claude Code turn that ended in an error result with no `result` text (`error_max_turns`, `error_during_execution` and
  `error_max_budget_usd` carry `errors` instead) failed with no reason and was reported in OpenCode's terms, as a session
  ended before any model call. The error now names the result's subtype, turn count and `errors`.
- A request with many `inputs` still grew intake's prompt without bound, up to the request size limit. Intake now reads
  at most 8000 characters of input text in all, in request order; an input after that is listed with its id, kind and
  size and a note that its text is left out here, and the worker still gets every input whole.
- The `.private-terms` hooks work in a linked worktree. The list is gitignored, so a worktree never had a copy and every
  commit there aborted with "`.private-terms` is missing"; the check now falls back to the main worktree's list. A
  worktree's own file still wins, and with no list in either place the commit is still blocked.
- Memory failed open only on `HttpRequestException`. A provider timing out (`TaskCanceledException`, which `HttpClient`
  raises when its own timeout elapses) ended the run with an exception and no result, and a `JsonException` or
  `IOException` from a provider failed it. Recall and retain now skip the provider on any exception except the caller's
  own cancellation, and the run goes on without it.

## [0.4.0] - 2026-09-29

Goal 0.4 ([roadmap](ROADMAP.md)): chargehand runs with nothing configured. No profile file is needed, the worker
runtime is named or found on the machine, credentials come from environment variables or the CLI's own login, and the
orchestrator ships as a `dnx` tool that speaks MCP over stdio. The release now publishes that tool, `Chargehand`, to
nuget.org next to `Chargehand.Contracts`. The first pieces of goal 0.5 (the review preset, the Claude Code plugin and
the change skill) are on main and in this tag; the plugin's server needs the published package.

### Added

- `chargehand mcp` serves the `orchestrate` tool over stdio, so an MCP client starts it itself; its child processes get
  a closed stdin, and a caller receives the run id before its own timeout can fire.
- The orchestrator packs as a `dnx` tool, `Chargehand`, with an MCP server manifest (`.mcp/server.json`, ADR 0027),
  packed and started in CI by a smoke test. Prompts and presets are read from the install, and the run log goes to a
  per-user default when no profile names one.
- Runtime detection without a profile block: Claude Code connects on its own (and on the CLI's own login when no
  credential variable is set), and an own OpenCode server is started when the profile has no `opencode` block. OpenCode
  is pinned at 2.0.18.
- CI fails on a breaking change to a published schema since the latest release tag (additive changes only).
- The read-only `review` preset, the `chargehand` Claude Code plugin and its marketplace entry, and the change skill
  (`/chargehand:change`, one prompt to a reviewed change), with an end-to-end check and a user guide under `docs/guide`.
  A workflow that has chargehand review its own pull requests exists and stays off until `SELF_REVIEW=true`.
- ADR 0033, the CI policy: one required `ci-gate` check, prose-only pull requests skip the build jobs, CodeQL and
  Scorecard run weekly and on demand instead of on every pull request or push, and auto-merge is on.

### Changed

- Profile is fully optional (ADR 0026): `Profile.Load` defaults an absent file rather than throwing; `worker_root`,
  `default_preset`, `intake_model` and `prices` each have a default (a fixed directory outside `$HOME`, `cheap`,
  unset, and empty). `secret_store` is replaced by an ordered `secrets` list (env, then command templates as argv
  arrays, first success wins) — **a profile still carrying `"secret_store": "keychain"` needs a one-line migration**
  to `"secrets": [{"env": true}, {"command": ["security", "find-generic-password", "-s", "{item}", "-w"]}]` (see
  `profiles/example.json`).
- The worker runtime is chosen by a `RuntimeSelector`: a profile's `runtime` field or `CHARGEHAND_RUNTIME` wins,
  then the profile's only runtime block (`opencode` or `claude_code`), so an existing profile keeps its runtime
  (ADR 0032); otherwise `PATH` is probed for a known agent CLI. No agent CLI found is `runtime_unavailable`; more than one found
  is a new `runtime_ambiguous` error naming every CLI seen — no silent priority order.
- `IPriceTable.PriceUsd` returns `decimal?`: an unpriced model's cost is unknown, not a silent `$0`. The run's USD
  cap cannot fire on an unpriced model; the per-node-kind token budgets remain the real guardrail. `result/v1`'s
  `usage.usd` may now be `null` for the same reason.
- `ClaudeCodeWorkerRuntime` and `OpenCodeWorkerRuntime` accept an unset model (`NodeSpec.Model`, `GenerateAsync`) and
  fall back to the runtime's own default instead of requiring one.

### Fixed

- Every `result/v1` error now names a concrete `action`, and `repository_not_allowed` says how to fix it; a run with no
  `repository_roots` allows the directory it was launched in.
- With no profile, or a `models` map that does not name a preset's placeholder model (`provider/worker-model`,
  `provider/small-model`), the placeholder reached the agent CLI and every run failed. An unmapped placeholder is now
  unset, so the runtime uses its own default model, labelled `auto` in the prompt chain as for intake.
  Real `provider/model` ids in a preset still pass through.
- A call the runtime reports no model for (Claude Code's compactions; every call on the runtime's default model) cost
  a silent `$0`. It is now priced at the node's model, and with no model on either its `usage.usd` is `null`.
- A worker that ended `failed` returned "worker ended failed" and nothing else: the provider's reason was in the
  session messages and never reached the result. The message now carries it (`worker ended failed: There's an issue
  with the selected model …`), scrubbed and cut at 300 characters, and every node failure — failed, rate limited,
  over budget, past its deadline, no valid result — carries an `action` saying what to change or where to look
  (`chargehand show <run id>`).
- A worker that wrote `status: failed` in its own result block (a change request on a read-only preset, which runs as
  an answer when intake's action is not in the preset) returned a failed result with no `error`, against ADR 0022. It
  now carries `internal` with "the worker reported failed: <summary>" and an action.
- The release workflow published only `Chargehand.Contracts` to nuget.org, so the `Chargehand` dnx tool package the README,
  the plugin and the MCP Registry manifest name was never available. It now packs and pushes the tool too, each package
  only when its version is new there.
- Prompt CI blocked every pull request that adds a preset with its eval cell as uncovered: the gate reads cells from
  main, which does not have the new cell yet. A file the base lacks now passes when a cell in the change's own
  `evals/cells.json` names it (`--change-cells-file`); tolerances and existing files stay on main's cells. With
  `--allow-uncovered`, the status said "no prompt or preset change"; it now names the files that passed without a cell.
- Prompt CI crashed with an unhandled 404 when an eval cell's Langfuse dataset did not exist yet (a new cell, before
  its first `eval push`). A missing dataset now has no items, so the gate blocks with "0 items; the gate needs at
  least 8" instead.

### Security

- The `.private-terms` denylist fails closed. A malformed pattern made `git grep` exit 128, which the `pre-commit`
  hook read as "no match" and let the commit through; the commit is now blocked with the error. The `commit-msg` hook
  checks the message against the same list, except your own `Signed-off-by` and the diff `commit -v` adds
  (`scripts/check-private-terms.sh`).
- Prompt CI evaluates the commit its run was approved for (the event's head, passed as `HEAD`) instead of reading the
  pull request's head when the gate job starts, so a push between an approval and the job no longer runs
  unreviewed prompts on the eval runner.
- `Scrub` no longer redacts ordinary words that merely contain a key-like substring (`task-spec`, `disk-cache`,
  a stray "user:") — the `sk-` pattern needed a left boundary. It now also catches shapes 0.2.2 missed: LiteLLM's
  "Key Hash (Token) =", compound identifiers (`team_member`, `user_id`, `organization`, `user_api_key_alias`),
  camelCase `apiKey`, `Authorization: Basic`, and spend figures in scientific notation. Fixes an ordering bug where
  a `token: Bearer <secret>` message redacted the word "Bearer" instead of the secret.

## [0.3.0] - 2026-09-28

Goal 0.3 ([roadmap](ROADMAP.md)) closed: every change to this repository is now tracked on a project board,
released through an automated pipeline, and checked by CI before it merges. Delivered across 0.2.1–0.3.0: gateway
error redaction (0.2.2), the CHANGELOG-to-GitHub-Release pipeline with dormant nuget.org publishing (0.2.2),
`scripts/check.sh` and the schema-change guard hook (0.2.2), OpenSSF Scorecard, dependency review, CodeQL and a
dormant SonarQube job (0.2.2), stricter analyzers (0.2.2), and this release's own repository hygiene (topics,
stale-branch cleanup). This bump closes the goal and moves the roadmap to 0.4.

## [0.2.2] - 2026-09-28

### Security

- A failed result no longer repeats the model gateway's error text verbatim: keys, key aliases, bearer tokens and
  spend figures are redacted before a message reaches `result/v1` or the run log. A refusal over a spend budget says
  what to do in `error.action`.

### Added

- `ROADMAP.md`; `scripts/check.sh`, the one check before a push; a Claude Code hook that asks before an edit to a
  published schema major.
- OpenSSF Scorecard, dependency review on pull requests, CodeQL, and a SonarQube Cloud job that runs once the project
  is connected; badges in the README.

### Changed

- A tag `v<Version>` also creates the GitHub Release, with the version's section of this changelog as its notes, and
  publishes `Chargehand.Contracts` to nuget.org when its version is new there. Publishing waits for an approval in the
  `release` environment; a tag whose version has no section here fails before anything is published, and CI fails a
  version bump that comes without one.
- The Prompt CI runner ADR is now ADR 0025 (two ADRs had number 0022); ADRs 0024 and 0025 are accepted.
  `TRADEMARK.md` says how the name may be used, and contributions are signed off (DCO).
- The build runs the .NET analyzers at `10.0-recommended`. Parsing and formatting no longer depend on the machine's
  locale: a hand score such as `0.8` parses where the decimal separator is a comma.

## [0.2.1] - 2026-09-28

### Fixed

- A worker clone of a repository on another mount (a container's repository mount and its work volume) failed with
  `checkout_invalid`: `git clone --local` cannot hard-link across mount points. The clone now copies when linking
  fails.

## [0.2.0] - 2026-09-28

### The server runs on a private network

`chargehand serve` can bind a private-network address: `http.listen` sets it and `http.allowed_hosts` names the host
clients use; without allowed hosts it refuses to start beyond loopback. A `Dockerfile` builds the server with the
Claude Code runtime, and a tag `v<Version>` publishes `ghcr.io/<owner>/chargehand:<Version>`. See ADR 0024.

### Prompt CI runs on its own

A pull request that changes `prompts/` or `presets/` is gated on a self-hosted runner, not by a manual run of
`scripts/prompt-ci.sh`. A fork's pull request or a preset change waits for an approval in the `prompt-ci-review`
environment. The runner holds one eval profile per runtime and a default; a `prompt-ci:<runtime>` label picks another
when someone with write access adds it. The manual run still works. See ADR 0025.

### Added

- `result/v1` has an optional `error` on failed results (ADR 0022): a fixed `code`, the `message`, `retryable`, and
  an `action` when there is something to do, such as the command that starts the OpenCode server. Clients branch on
  the code instead of parsing `summary`. The schema stays v1; `Chargehand.Contracts` is 1.2.0-alpha with the
  `ResultError` record and the `ErrorCode` enum.

### Changed

- Preset blocks `default` 0.5.0, `cheap`, `thorough` and `strict` 0.4.0 say "read the files that answer the task"
  instead of "read every file the task needs". Worker prompt 0.3.0 keeps the completeness rules. In the phase 3
  benchmark the old wording cost 28% more than a plain session through extra reading; the new one costs the same
  and stays more complete (docs/benchmarks.md).
- Prompt CI scores a worker item with a fact checklist (new optional `facts` and `wrong` in an eval item's
  `expected`) by the share of its reference facts the answer states, less 0.25 per known false statement it
  repeats, instead of by its claim count. A fact judge, one generate call on the intake model with its prompt in the
  trusted build, reads the answer and names the facts it states (ADR 0019).
- Worker prompt 0.3.0 asks for the whole task, one claim per item and a citation for every file relied on, and
  no longer caps the summary at 120 words. Preset blocks `default` 0.4.0, `cheap`, `thorough` and `strict` 0.3.0
  say "read every file the task needs" instead of "prefer the smallest set of files". The phase 3 blind verdict
  failed on completeness in 3 of 3 pairs at equal exploration: the worker read files it then left out, and merged
  several services into one claim.
- A worker interrupted at its token budget (`budget.max_input_tokens`) gets one turn to answer from what it has
  read, with room for three calls at the last call's context on top of what it spent; the result lists the stop in
  `open_questions`. It used to fail with nothing. The USD cap still ends a node without that turn (ADR 0010).
- A request's repository may sit anywhere under the profile's new `repository_roots` (default: `worker_root`; `/`
  allows any). The worker reads a clone of it at the pinned commit under `worker_root`, reused per source and commit,
  so the source's uncommitted and ignored files never reach it and the worker stays outside the home. A short commit
  hash is enough. A checkout that tracks a file the preset denies reading is still refused (ADR 0023).
- `chargehand run` prints a failed `result/v1` with `error` when it cannot connect to the runtime (server not
  running, binary missing, another version), instead of ending with an unhandled exception.
- The eval gate retries an arm whose result has code `rate_limited`, instead of matching "rate limit" in its summary.

### Prompt CI calibration

`cheap/worker`'s items pinned a checkout that tracks encrypted env files the `cheap` preset denies reading, so since
workers refuse such a checkout (0.1.0) every arm of its A/A failed at $0. The items now pin a commit of that checkout
without those files; every reference file is unchanged. The A/A there, the first since workers lost the shell, 12
items: quality -0.046 (t -0.63), cost +13% (t 1.82), pass, $0.11; 5 items differ, by 0.75, 0.27, 0.25, 0.20 and 0.02.
Claims per item: 6.25 against 5.97 in the runs that seeded `reference_claims`, 20 of 24 arms within their range, so
`reference_claims` stays.

## [0.1.0] - 2026-09-27

First usable release. chargehand turns a request into a Task Spec, runs it on one or more coding-agent sessions, and
returns `result/v1` with evidence behind every claim. You call it from the CLI, over HTTP, or as an MCP tool. It
covers roadmap phases 3 to 5 (v0, v1, v2). Benchmark and exit-check numbers live in
[docs/benchmarks.md](docs/benchmarks.md).

### Added

#### Runs and actions

- `chargehand run` reads `request/v1`, runs intake to get a Task Spec, and returns `result/v1`.
- Intake picks one action. `answer` runs one worker session. `split` runs 2–4 read-only subtasks as a task graph.
  `deny` returns status `denied` with a reason and an unblock condition. `ask` returns `needs_input` with questions.
  `improve` returns `needs_input` with an improved request and an inline diff artifact. When the preset does not allow
  the chosen action, the run falls back to `answer`; the run log records both.
- Split runs (ADR 0017) execute at most 2 nodes at once and pass upstream contracts to dependents; a failed node stops
  only its dependents. Later nodes fork the first node's session before its first message, so they read its system
  prefix from cache. Node contracts merge deterministically, with evidence ids prefixed by the node id.
- The worker node fixes its instruction entries before the first prompt. A watcher rejects permission requests and
  interrupts above the run cap. Each node gets a 15-minute deadline and one repair turn each for the result schema
  and for evidence.
- Per-node budgets: the watcher interrupts a node above `budget.max_input_tokens` and compacts it mid-turn above
  `compaction.trigger_tokens` (new optional `preset/v1` field).
- The evidence resolver checks claims against git at the pinned commit, session messages, caller inputs, URLs seen,
  and the session diff. Claims that do not resolve move to `open_questions`.
- `request/v1` gains optional `context.approved` to run past a preset's approval thresholds.

#### Presets

- `default`, plus `cheap` 0.1.0, `thorough` 0.1.0 and `strict` 0.1.0, all read-only. `strict` asks for approval above
  risk `low` or an estimate above $0.50.
- `draft` 0.1.0 (node kind `draft`) writes a draft for a program caller from the caller's own inputs, with no
  repository and no tools, and returns it as an inline artifact. New optional `preset/v1` field `checkout: false`.

#### Callable interface (ADR 0018)

- `chargehand serve` hosts HTTP and MCP on 127.0.0.1. Every route requires a bearer key from the secret store
  (profile `http`), and bodies cap at 1 MB.
- `POST /v1/runs` takes `request/v1`. If the run finishes within `Prefer: wait=N` (default 10 s, at most 60) you get
  `200` with `result/v1`, otherwise `202` with `run-status/v1`.
- `GET /v1/runs/{id}` answers `202` while running, `200` when finished, `410` when the owning process died, `404`
  when unknown. `GET /v1/runs/{id}/events` streams `accepted`, `started`, `intake`, `node_started`, `node_finished`
  and `run_finished`.
- Runs outlive the request and execute one at a time. The server holds at most 10 unfinished runs, then answers 429.
- MCP at `/v1/mcp` (Streamable HTTP, MCP 2026-07-28 with hybrid sessions, C# SDK 2.2.0) exposes tool `orchestrate`,
  with `inputSchema` `request/v1` and `outputSchema` `result/v1`. Long runs become tasks through the tasks extension.
  An `ask` becomes `input_required`, and the answers resend the request as a child run.
- The run log's new `start` record (request, trace id, owning pid, parent run) makes it the store the CLI and the
  server share. `show` prints runs that are still running or were lost. Concurrent appends take a lock file, and
  readers skip a half-written last line.
- `Chargehand.Contracts` 1.1.0-alpha adds schema `run-status/v1` and `RunStatus`; `PromptBlock.Create` hashes a caller
  block by request/v1's rule.
- `samples/ContentEngineCall` builds the content engine's call (ADR 0014) from `Chargehand.Contracts` alone.

#### Worker runtimes

- OpenCode V2 adapter pinned to 2.0.16: a hand-written client and `IWorkerRuntime` implementation, with a retry for
  the `Model unavailable` race while a location boots. `scripts/opencode-serve.sh` starts the orchestrator's own
  server; `profiles/opencode.example.json` configures it.
- Claude Code adapter (ADR 0020, `Chargehand.ClaudeCode`) runs `claude -p` with stream-json, one process per turn,
  `--bare` and `dontAsk`, and translates preset rules to `--tools`, `--allowedTools` and `--disallowedTools`. Profile
  `claude_code` selects it instead of `opencode`, which becomes optional. It takes `version`, `binary`, and exactly
  one of `api_key_secret` (per-token API billing) or `oauth_token_secret` (a `claude setup-token` subscription
  token). Optional `base_url` routes workers through an Anthropic-compatible gateway.

#### Prompts, evals and routing

- Prompt registry in `prompts/` with SemVer front matter and normalised sha256. Every call records its
  `prompt_chain`; `chargehand prompts sync` mirrors blocks into Langfuse prompt management.
- Prompt CI (ADR 0019): `chargehand eval seed|push|gate` with cells `cheap/worker`, `draft/draft` and `intake` in
  `evals/cells.json`, items in Langfuse datasets, and deterministic scores. It runs base and change in pairs and gates
  on quality tolerance T (0.10) and cost tolerance C (+15%, or +30% for `cheap/worker`), with a declared-trade
  override. Results land as Langfuse dataset runs and scores.
- `scripts/prompt-ci.sh <pr>` runs Prompt CI on the owner's machine and posts commit status `prompt-ci`.
  `.github/workflows/prompt-ci.yml` marks pull requests that change no prompt or preset.
- `chargehand routes` prints a routing report per preset, node kind and model (runs, score, tokens, cache rate, cost,
  latency) and only suggests changes. `chargehand score` records a hand score for a run.

#### Memory

- `IMemoryProvider` (recall, retain, invalidate; scope is backend plus namespace) with an adapter for a self-hosted
  Hindsight service (HTTP API 0.10.0). With profile `memory` set, a run recalls facts once and appends them to each
  node's prompt as unverified context (chain block `memory/recall`, source `runtime`). A failed recall leaves the run
  without them. `retain` stores completed runs and stays off by default.

#### Observability

- JSONL run log with tokens, cache rate, own-table cost and latency per call. `chargehand show` summarises a run;
  `chargehand reconcile` joins calls to exported gateway spend rows by model, token counts and time.
- `chargehand cache <run>` reports cache reads, writes and hit rate per call. Per node, it names the first instruction
  entry, prompt block or as-sent field that broke a prefix that should have been shared, plus a checklist for breakers
  outside the prompt chain. Call records carry the fork parent and hashed instruction entries.
- OTLP traces (run → intake → node → call) carry `chargehand.prompt_chain` and the OpenCode session id.
- `telemetry.usage_on_spans` (ADR 0021) puts Langfuse usage and cost on call spans that no gateway records, such as
  Claude Code on a subscription. Off by default; with a LiteLLM gateway, ADR 0012 still applies.

### Changed

- Intake prompt 0.2.0 says when to split. 0.3.0 asks only when a required fact is missing and the caller's inputs do
  not supply it; 0.2.0 asked a program caller for facts it had already sent (1 of 2 A/A runs).
- Presets `default` 0.4.0, `cheap` 0.2.0 and `thorough` 0.2.0 drop approval thresholds. Intake's estimate is
  uncalibrated (ADR 0005): in the phase 4 benchmark it guessed up to $0.35 for runs that cost about $0.01 and stopped
  one with `needs_input`. `strict` keeps its thresholds.
- Preset `default` 0.2.0 allows `rg` (with `--pre` denied). Worker prompt 0.2.0 makes the final message the JSON block
  only.
- Prompt CI scores a worker as grounding times completeness. Completeness is claims kept over the item's
  `reference_claims` (new optional field in an eval item's `expected`), capped at 1; `eval seed` proposes the count
  from the seeding run. Grounding alone passed #5, which cited the same code in fewer, wider claims.
- `cheap/worker` drops the phase 3 reference question (now 12 items). At `cheap`'s 400k-token node budget it failed
  in about half its runs, and one flip moved an A/A's mean by up to 0.08.
- The orchestrator computes an inline artifact's sha256 itself and caps its content at 64 KiB.

### Fixed

- A run that throws (bad checkout, unknown preset, no valid Task Spec) ends with a failed `result/v1` and a run record
  instead of an exception.
- Caller inputs appear in the task text as `- id "<id>" (<kind>): <text>`. The old `[id]` form led workers to cite
  `[id]`, which matched no input. A failed `input` reference now lists the ids that exist, and intake sees each
  input's id and kind.
- OpenCode's stateless generate (intake) retries one 503, as ADR 0011 prescribes for the masking proxy.
- Prompt CI retries an arm that hits a rate limit (after 15, 30 and 60 s) and stops the gate if the limit persists,
  instead of scoring the item 0.
- Prompt CI stops the gate (status `error`) when a worker or draft arm fails with zero usage, meaning a refusal before
  any model call. Such arms used to score 0 on both sides and pass as no change. Intake arms report no usage and stay
  exempt.

### Security

- `chargehand serve` requires its bearer key on loopback too, since any local process can reach the port. It accepts
  only a loopback Host header (against DNS rebinding) and sends no CORS headers.
- Prompt CI never builds or runs a pull request's code. The runner uses the trusted checkout's build, and the pull
  request contributes only `prompts/` and `presets/`. Those still steer a worker, and a preset can grant tools, so a
  fork's pull request or any preset change runs only after the owner reads the diff (`--reviewed`). A symbolic link
  among them stops the run. GitHub holds no model, gateway, tracing or tailnet key; evals use their own OpenCode
  server and a spend-capped gateway key limited to the small model.
- Presets `default` 0.5.0, `cheap` 0.3.0, `thorough` 0.3.0 and `strict` 0.2.0 remove the shell tool from workers, and
  their prompt blocks point to the `grep` and `glob` tools instead. OpenCode matches shell rules against each
  command's source text, so the `git grep*`, `git log*` and `git show*` allows let a worker execute programs
  (`git grep -O`) and write files (`--output`), and quoting or naming a file slipped past the `rg` denies.
- A run fails before any worker session starts when its checkout holds a file the preset denies reading (`*.env`,
  `*.env.*`), ignored files included. OpenCode's `grep` tool checks permission against its pattern rather than the
  path it searches, and it reads ignored files named by path or `include` glob, so `read` rules alone could not keep
  those files out.
- Preset `default` 0.3.0 denies reading `*.env` and `*.env.*`, and denies `rg --no-ignore` and `rg -u`. The session
  ruleset's leading allow had overridden OpenCode's own ask-before-reading-`.env` rule, so a worker could read secret
  files without asking.

## [0.1.0-alpha] - 2026-09-26 (not tagged)

### Added

- Repository bootstrap: license, contribution guide, security policy, CI with secret scanning,
  Conventional Commits check, ADR template.
- JSON Schemas `task-spec/v1`, `result/v1` and `preset/v1` with fixtures and schema tests.
- Architecture decision records 0000–0016.
- Generated OpenCode API map and a contract test against the checked-in spec.
- Solution skeleton: CLI entry point, intake, `IWorkerRuntime` port, OpenCode adapter interface,
  contract validator, evidence resolver, prompt registry, telemetry and run log interfaces.

[Unreleased]: https://github.com/Egoushka/chargehand/compare/v0.10.1...HEAD
[0.10.1]: https://github.com/Egoushka/chargehand/compare/v0.10.0...v0.10.1
[0.10.0]: https://github.com/Egoushka/chargehand/compare/v0.9.6...v0.10.0
[0.9.6]: https://github.com/Egoushka/chargehand/compare/v0.9.5...v0.9.6
[0.9.5]: https://github.com/Egoushka/chargehand/compare/v0.9.4...v0.9.5
[0.9.4]: https://github.com/Egoushka/chargehand/compare/v0.9.3...v0.9.4
[0.9.3]: https://github.com/Egoushka/chargehand/compare/v0.9.2...v0.9.3
[0.9.2]: https://github.com/Egoushka/chargehand/compare/v0.9.1...v0.9.2
[0.9.1]: https://github.com/Egoushka/chargehand/compare/v0.9.0...v0.9.1
[0.9.0]: https://github.com/Egoushka/chargehand/compare/v0.8.8...v0.9.0
[0.8.8]: https://github.com/Egoushka/chargehand/compare/v0.8.7...v0.8.8
[0.8.7]: https://github.com/Egoushka/chargehand/compare/v0.8.6...v0.8.7
[0.8.6]: https://github.com/Egoushka/chargehand/compare/v0.8.5...v0.8.6
[0.8.5]: https://github.com/Egoushka/chargehand/compare/v0.8.4...v0.8.5
[0.8.4]: https://github.com/Egoushka/chargehand/compare/v0.8.3...v0.8.4
[0.8.3]: https://github.com/Egoushka/chargehand/compare/v0.8.2...v0.8.3
[0.8.2]: https://github.com/Egoushka/chargehand/compare/v0.8.1...v0.8.2
[0.8.1]: https://github.com/Egoushka/chargehand/compare/v0.8.0...v0.8.1
[0.8.0]: https://github.com/Egoushka/chargehand/compare/v0.6.1...v0.8.0
[0.6.1]: https://github.com/Egoushka/chargehand/compare/v0.6.0...v0.6.1
[0.6.0]: https://github.com/Egoushka/chargehand/compare/v0.4.1...v0.6.0
[0.4.1]: https://github.com/Egoushka/chargehand/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/Egoushka/chargehand/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/Egoushka/chargehand/compare/v0.2.2...v0.3.0
[0.2.2]: https://github.com/Egoushka/chargehand/compare/v0.2.1...v0.2.2
[0.2.1]: https://github.com/Egoushka/chargehand/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/Egoushka/chargehand/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/Egoushka/chargehand/releases/tag/v0.1.0
