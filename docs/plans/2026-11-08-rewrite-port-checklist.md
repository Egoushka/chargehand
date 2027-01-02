# Rewrite port checklist: what is left in the old projects

> A tracking list for ADR 0060 and ADR 0086, not a decision. Where a feature has no module named in either ADR, the
> target is a proposal and says so; the owner settles it when that port starts.

**Goal:** every feature still in `src/Chargehand*` has a target project in `src/Shared`, `src/Modules`, `src/Runtimes` or
`src/Hosts`. Once every box below is ticked, the old projects can be deleted (ADR 0060, port order: "then the old projects
are deleted and .NET 11 follows").

**State as of `5240c1f`.** Old projects: `src/Chargehand` (about 6,700 lines), `Chargehand.Automation` (6,000),
`Chargehand.Server` (6,700), `Chargehand.Driven` (1,200), `Chargehand.Cli` (1,000), `Chargehand.Mcp` (1,100),
`Chargehand.OpenCode` (1,000), `Chargehand.ClaudeCode` (900), `Chargehand.Acp` (600). `src/Chargehand.Contracts` is not on
the list: it stays the published wire contract, layer 0. Already ported, at least in part: Ledger, Accounts, Memory,
Journal, Forge, Oversight, Gateway, Runners, Sessions, Handover, Tasks, Batches (the lifecycle and scheduler), Research
(the task result and evidence port), Intake (settings, schedules, notify and task source types), Conversations,
Economics, and the Acp, ClaudeCode and OpenCode runtimes (settings only for OpenCode). Console, Evaluation, Onboarding and
Watch are empty projects; the four hosts are stubs.

**Re-checked against `c3c732f` (2026-12-13).** No unticked box was already done. Module-to-module references now have a
ratchet (`ModuleEdgeRatchetTests`, baseline `ModuleEdges.baseline.txt`): a port that removes an edge deletes its baseline
line. Buildable now, none waiting on an old project: Signing, Workspace, Verification and `ServiceResolver` (all to
Research), the OpenCode, Acp and ClaudeCode runtimes, Runner (server and CLI to Hosts.Runner, `RunnerSite` to Sessions) and
Warming (below). Everything else waits on one of those or on the owner decisions at the end. The board goal
`b-00500c0c` holds the slices.

## How the order is built

- Layers are `Skeleton.Layers` in `tests/Chargehand.Architecture.Tests/Skeleton.cs`. A project references only lower
  layers, and nothing in the skeleton references an old project, so a feature can move only after everything it uses
  has moved. The sections below go bottom to top; within a section the items have no order between them unless one
  names another.
- The old projects' own references give the rest: `Chargehand.Driven` uses `src/Chargehand`; `Chargehand.Automation`
  uses Driven; `Chargehand.Server` uses Automation and Driven; the runtimes and `Chargehand.Mcp` use `src/Chargehand`;
  `Chargehand.Cli` uses all of them.
- The only upward ports allowed stay the two in `UpwardPortTests`: `ITaskResults` and `IConversationRuntime`. A target
  below that would need a third is wrong and goes back to the owner (ADR 0060, "Reopen if").

## 1. Settings out of `Profile` (every layer, first)

ADR 0060: "The `Profile` record goes away: each module binds and validates its own options." Most modules already own
a settings type with its JSON context; what is left is in `src/Chargehand/Config`.

- [x] `Config/Profile.cs`: the sections it declared go to the module that reads each, with that module's settings JSON
  context: `SecretSource` (and the resolver behind `Profile.Secret`, `SecretSources`), `TelemetrySettings` and
  `DeliverySettings` to Kernel, `DrivenNetwork` to Gateway, `PromptEnhancerSettings` to Research, `InboxSettings` to Console.
- [ ] `Config/Profile.cs`, `Config/ProfileJsonContext.cs`: what is left is composition: the root record, `HttpSettings`
  (it composes Accounts', Events' and Conversations' sections, so it goes to Hosts.Server with the root, not to a module),
  `McpServerSettings` (now in Memory.Api) and `DrivenSettings`. The hosts compose the root. Plan: `2026-11-10-profile-move.md`.
- [x] `Config/DrivenRunners.cs` → Runners (`DrivenRunnerSet`; the `DrivenSettings` members stay as thin delegates until the root goes).
- [x] `Config/InstallPaths.cs` → Kernel (prompts, presets and run log locations; used by the CLI only today).
- [ ] `Config/Preset.cs` (preset/v1 loader) → Research, beside intake, which is its main reader. Proposal. The worker runtime port (section 3) is done; it
  no longer blocks it. Remaining: the loader
  (YamlDotNet into reflection JSON) needs a source-generated path before a host publishes it.

## 2. Layers 2 to 8: leftovers of modules already ported

- [x] Memory (2): `McpMemoryProvider.cs`, `MemoryStacks.cs` and the MCP client they sit on (`McpConnectionPool.cs`,
  `McpUnavailableException.cs`, `ToolArguments.cs` in Memory `Api`; `SecretTemplate.cs` internal in `Adapters/`), after `McpMemoryException.cs`, `RecallResults.cs`.
  `McpConnectionPool.Transport` (it returned the Core `ServiceTransport`) became `Endpoint`, returning `McpEndpoint` of Memory `Api`; `ServiceResolver` maps it to `ServiceTransport`.
  `MemoryStacks.From` takes the profile's `memory` list, not the `Profile`. ADR 0060 sends the MCP client to the separate MIT library; until then it is Memory's.
  Tests: `SecretTemplateTests`, `ToolArgumentsTests` moved; the pool, provider and stack tests stay in `Chargehand.Tests` beside the shared `FakeMcpServer`.
- [x] Ledger (2): `src/Chargehand/RunLog/ExtensionsCollector.cs` (what memory and services did, for the run record).
- [x] Accounts (3): `Chargehand.Server/AccountsCli.cs`, `AccountsHttp.cs`, `AccountStanding.cs`, `AccessSignIn.cs`
  (`ProxySignIn` and `CloudflareAccess` are there already); `RunToken.cs` (a driven session's capped token);
  `CredentialProbe.cs`, `CredentialAlert.cs` (beside `CredentialHealth`); `src/Chargehand/PublicFreeGate.cs` and
  `Chargehand.Server/RunService.PublicFree.cs` (beside `PublicFreePool`); `RunApprovalGate.cs` and
  `RunService.Approval.cs` (the owner's gate on priced spend, ADR 0092).
  Moved: `AccountsCli`, `AccountStanding`, `RunToken` (git half stays as `Server/RunScopeGit`), `RunApprovalGate`. Left behind (they need the
  server, ASP.NET, `Profile` or a layer above): `AccountsHttp`, `AccessSignIn`, `CredentialProbe`, `CredentialAlert`, `PublicFreeGate`,
  `RunService.PublicFree.cs`, `RunService.Approval.cs`.
- [x] Oversight (3): `Chargehand.Server/PrOutcomeRefresher.cs` (the timer around `PrOutcomeTracker`).
- [x] Gateway (4): `Chargehand.Driven/Driven/DrivenModelRoute.cs`, `BatchFallback.cs` (the model route and the API-key
  fallback inside the egress gateway, ADR 0088).
  Moved: `DrivenModelRoute` (#827). Left in place: `BatchFallback.cs` (`FallbackSetup`, `FallbackReservation`). Every type it uses is in a layer
  above Gateway: `ApiFallback` and `ClaudeCodeSettings` (Runtimes.ClaudeCode, 10), `BatchFallback` and `TaskFallback` (Batches, 9). The
  Gateway-owned pieces it builds on (`GatewayFallback`, `FallbackPrice`, `FallbackSpend`) are already there. It moves with or after
  Batches, or when `ApiFallback` moves down.
- [x] Runners (5): `Chargehand.Driven/Driven/RunnerSite.cs`; the runner's own server `Chargehand.Server/Runner/RunnerServer.cs`
  (its process entry `RunnerCli.cs` goes to Hosts.Runner, section 5).
  Left in place. `RunnerSite` holds an `ISessionVolumes` (Sessions, a layer above Runners), so it moves with or after Sessions
  (or the volumes port moves down). `RunnerServer` needs `Microsoft.AspNetCore.App`, which no module references, and serialises
  anonymous replies (`new { error }`, `new { count }`) through the reflection-based `RunnerJson.Options`, which Native AOT forbids;
  it goes to Hosts.Runner with `RunnerCli.cs`, after typed replies join `RunnerJsonContext`. Done: `RunnerSite` in `Chargehand.Modules.Sessions.Api`; `RunnerServer` and `RunnerCli` in `Chargehand.Hosts.Runner`, typed replies in `RunnerJsonContext`.
- [x] Handover (7): `Chargehand.Server/HeldPrReconciler.cs` (updates a pull request once its base turns green).

## 3. Layer 9: Research (the one-shot run) and Batches

Research is the module the answer pipeline lands in; ADR 0060 names it, and it already holds `IEvidenceResolver` and
`TaskResultBuilder`. Its parts depend on each other in this order; each box needs the ones above it.

- [x] Sandbox: `src/Chargehand/Sandbox/*` (`ISandbox`, `BubblewrapSandbox`, `SeatbeltSandbox`, `NoSandbox`,
  `SandboxSelector`, `ProcessRunner`, `CredentialPaths`). Needed by verification and by `Chargehand.Acp`.
- [x] Worker runtime port: `src/Chargehand/Runtime/*` (`IWorkerRuntime`, `RuntimeSelector`, `UnavailableRuntime`,
  `WorkerKill`, `IRunCleanup`, `IServiceHealth`, `IServiceResolver`). Layer 9 keeps the runtimes (layer 10) pointing
  down. ADR 0086's amendment makes this the step that lets `src/Chargehand.Acp` fold into `Runtimes.Acp`. Done: the types live in `Modules.Research.Api`, with `ServiceUse` (split out of `Preset.cs`).
- [x] Prompts: `IPromptRegistry`, `PromptRegistry`, `PromptChains` (build, caller-block check, instruction hash) and `LangfusePrompts` are in Research. `ToolSetHash` (was `PromptChains.ToolsSha256`) is in Research.Api beside `PermissionRule` and `ServiceGrant`; its JSON basis is typed records with a source-generated context (AOT), same bytes, same pinned hash.
- [x] Prompt enhancer: `IPromptEnhancer`, `GuardedPromptEnhancer`, `McpPromptEnhancer` and `PromptEnhancers` are in `Modules.Research.Api` (Research now references Memory for the MCP pool). `PromptEnhancers.From` takes the profile's `PromptEnhancerSettings`, not the `Profile`. Tests stay in `Chargehand.Tests` beside `FakeMcpServer`.
- [ ] Services per preset: `Chargehand.Mcp/ServiceResolver.cs` (needs the MCP client, section 2).
- [ ] Intake (request to Task Spec): `src/Chargehand/Intake/*` (`IIntake`, `GenerateIntake`, `StructuredSpec`).
- [x] Workspace: `src/Chargehand/Workspace/*` (`DrivenCheckout`, `CheckoutSweep`, `RepositoryNames`, `ReviewedChange`, `RunWorkspace`) is
  in `Modules.Research.Api`; `RepositoryNames.List` takes its roots instead of `Profile`, and the module tests moved to `Chargehand.Modules.Research.Tests`.
- [ ] Verification and support check: `src/Chargehand/Verification/*` (`Verifier`, `CitedText`, `GitEvidenceResolver`,
  `SupportCheck`, `SupportJudge`).
- [x] Signing: `src/Chargehand/Signing/ResultSigner.cs` (with `SigningSettings`) is in `Modules.Research.Api`. `VerifyCli.cs` goes to
  Hosts.Cli (section 5). The run-level tests (`SigningRunTests`) stay in `Chargehand.Tests` beside the orchestrator; `ResultSignerTests` in the Research tests cover the loader.
- [ ] Worker node, results, plans: `src/Chargehand/Nodes/WorkerNode.cs`, `Results/*` (`ResultAssembler`, `ResultMerger`,
  `ReviewReuse`), `Plans/*` (`GraphRunner`, `SplitPlan`), `ChangeRun.cs`.
- [ ] Orchestrator: `src/Chargehand/Orchestrator.cs` (844 lines; splits under the 400-line and CCN 15 budgets as it moves).
- [ ] `Chargehand.Server/RunService.cs` (the run admission and lifecycle the server and MCP tools share). The earlier
  proposal (service to Research) does not fit the layers: it uses Batches, which is the same layer as Research. Proposal now:
  the service to Hosts.Server, with `Caps`, `Approval` and `PublicFree` to Accounts.
- [x] Warming (not listed before): `src/Chargehand/Warming/*` (`DotnetProcess`, `NuGetPromoter`, `SandboxedStepRunner`,
  about 320 lines). Warmer (layer 3) holds the ports; these implement them with the Research sandbox, so they go to
  Research. Done in `Chargehand.Modules.Research.Api`; tests moved to `Chargehand.Modules.Research.Tests`.

Batches, same layer, independent of the Research boxes:

- [ ] `Chargehand.Driven/Driven/DrivenRun.cs`, `SiteBatches.cs`: the profile-dependent batch composition the CA1502
  amendment leaves in Driven until it is deleted. Needs sections 1 and 2 (Gateway, Runners) first.
- [ ] `Chargehand.Server/BatchResumer.cs`, `BatchEventStream.cs` (the journal's events as SSE).

## 4. Layer 10: runtimes and edge modules

Each needs the Research worker runtime port (section 3) unless it says otherwise.

- [x] Runtimes.OpenCode: `Chargehand.OpenCode/*` (`IOpenCodeClient`, `OpenCodeClient`, `OpenCodeServerProcess`,
  `OpenCodeServices`, `OpenCodeWorkerRuntime`). Done in `Chargehand.Runtimes.OpenCode.Api` and `.Core`; JSON via source-generated contexts; tests moved to `Chargehand.Runtimes.OpenCode.Tests`.
- [x] Runtimes.ClaudeCode: `Chargehand.ClaudeCode/ClaudeCodeWorkerRuntime.cs` (895 lines; splits as it moves),
  `AccountRuntimes.cs`. Done in `Chargehand.Runtimes.ClaudeCode.Api` and `.Core`; JSON via source-generated contexts; tests moved to `Chargehand.Runtimes.ClaudeCode.Tests`.
- [ ] Runtimes.Acp: `Chargehand.Acp/*` (`AcpWorkerRuntime`, `AcpConnection`, `AcpNode`, `AcpTranscript`, `AcpGit`,
  `AcpSandboxLauncher`), folded in as ADR 0086's amendment says; needs the sandbox too.
- [ ] Intake: GitHub intake `Chargehand.Automation/GitHubIntake.cs` (904 lines; splits), `GitHubIntakeHost.cs`,
  `IntakeHost.cs`, `IntakeGoal.cs`, `IntakeState.cs`, `IntakeSources.cs`, `IntakeBreakers.cs`, `ReviewBacklog.cs`,
  `ScopeOverlap.cs`, `IssueClaim.cs`, `TriggeredStart.cs`, `PullReviews.cs`, `CheckoutSources.cs`, `ManagedClones.cs`,
  `GitRepositoryHeads.cs`; schedules `Automation/Schedules/*`; phone answers `Automation/Notify/*`; the tracker source
  `src/Chargehand/ITaskSource.cs`, `Chargehand.Mcp/McpTaskSource.cs`; the hosted services
  `Chargehand.Server/IntakeService.cs`, `ScheduleService.cs`, `AnswerService.cs`. Needs Batches (section 3).
- [x] Intake, alerts: `Intake/Api/IncidentCli.cs` (an alert into a `request/v1`). Proposal.
- [ ] Console: `Chargehand.Server/Console/*` (29 files: inbox, fleet, batches, sources, routes, system and the rest),
  `WebConsole.cs`, `DependencyHealth.cs`. Needs Intake for its intake and sources screens, so it moves after it.
- [ ] Evaluation: `src/Chargehand/Evals/*` (`EvalRunner`, `EvalItem`, `Gate`, `Scoring`, `ClaimScorer`, `FactJudge`,
  `SupportEval`, `LangfuseEvals`); the benchmark `Chargehand.Automation/Bench/*` (15 files, `bench` and `bench replay`;
  needs Batches); `src/Chargehand/ReleaseNotes/ReleaseNotesCli.cs` (proposal: it reads verification types, as evals do).
- [ ] Onboarding: `src/Chargehand/Onboarding/*` (`AdoptCli`, `AdoptProbes`, `Doctor`, `DoctorCli`, `InitCli`,
  `StarterProfile`, `SystemDoctorEnvironment`); `Chargehand.Mcp/ExtensionsCheck.cs` (`extensions check`).
  Partly done: `StarterProfile` is in `Modules.Onboarding.Api`; the rest waits on `RepositoryDetector` and the doctor probes.
- [x] Watch: `src/Chargehand/Watch/WatchCli.cs` (`watch` and `cancel`; needs only Contracts, so it can move any time).

## 5. Layer 11: hosts

- [ ] Hosts.Server: `Chargehand.Server/ChargehandServer.cs`, the MCP tools `OrchestrateTool.cs`, `ResultTool.cs`,
  `RepositoriesTool.cs`, the conversation edge `Conversations/ConversationRoutes.cs` and `ConversationHost.cs`.
- [x] Hosts.Runner: `Chargehand.Server/Runner/RunnerCli.cs`. Done in `Chargehand.Hosts.Runner`.
- [x] Hosts.Session: `Chargehand.Driven/Driven/VerifyBranchCli.cs` (what a verification container runs).
- [ ] Hosts.Cli: `Chargehand.Cli/Program.cs` (980 lines of verb dispatch; each verb's code moves with its module above),
  `src/Chargehand/Signing/VerifyCli.cs`.
- [ ] Every host publishes with Native AOT (`scripts/aot-smoke.sh`), which needs a source-generated JSON context for
  every type above and the MCP tools registered explicitly (ADR 0060, consequences).

## 6. Delete

- [ ] Delete `src/Chargehand`, `Chargehand.Driven`, `Chargehand.Automation`, `Chargehand.Server`, `Chargehand.Cli`,
  `Chargehand.Mcp`, `Chargehand.OpenCode`, `Chargehand.ClaudeCode`, `Chargehand.Acp`, and their tests' references; the
  `Chargehand` dnx tool packs from Hosts.Cli.
- [ ] `tests/Chargehand.Tests/ArchitectureTests.cs` (ADR 0047: Core never references Driven) goes with the projects it checks.
- [ ] .NET 11 (ADR 0060, port order).

## Open questions for the owner

1. Settled: the sandbox and `IWorkerRuntime` live in Research (the worker runtime port and the sandbox are done there).
2. The MCP client (`McpConnectionPool` and its helpers): the separate MIT library now, or Memory's adapters first?
3. `IncidentCli` and `ReleaseNotesCli` have no module in ADR 0060; the targets above are proposals.
