# Claustrum — design notes

Long-form rationale that does not fit the comment cap in `AGENTS.md`. Code points here by section
title. Keep sections dated; when the code changes, update or strike the note rather than leaving it
to rot.

## Installed harness agents (#166, 2026-12-05)

Teams can keep their role text in the harness's own agent file. Claustrum uses the base agent even
on `xhigh` and `max`, keeps resolving the model and effort as before, and adds its report contract.
The contract explicitly supersedes any report format in the installed instructions.

An installed agent brings more than its text: Claude's other frontmatter fields (such as `tools`,
hooks, `effort`, `mcpServers`, and skills) and opencode's merged fields apply as each harness defines
them. Claustrum still passes `--model`, permission flags, deny rules, and `--effort` as usual. Whether
`--effort` takes precedence over frontmatter `effort` was not measured.

| Probe (Claude Code 2.1.337, opencode 2.0.30) | Result and consequence |
|---|---|
| Claude `--agent probe` (`model: sonnet`) with `--model haiku` | `plan` ran Sonnet; `dontAsk` with a read-only tool allow-list ran Haiku. Installed readonly agents use `dontAsk` and explicitly disallow `Edit`, `Write`, and `NotebookEdit` alongside the existing deny rules. |
| opencode config content with `agent.probe.permission` only | Merged with the file agent; its body survived and the denied `read`, `shell`, and `execute` tools were gone. |
| opencode config content with `agent.probe.prompt` | The content prompt replaced the file body. Send the installed body plus Claustrum's contract as the prompt, leaving the other file fields to merge. |
| Installed body requests `REPORT-FORMAT: AGENT`, appended contract says it replaces other formats and requests `REPORT-FORMAT: CLAUSTRUM` | Both harnesses ended with `REPORT-FORMAT: CLAUSTRUM`. |

Project agent files and directories use the same path fence as `.claustrum/roles`: a symlink or
junction cannot lead lookup outside the git root (or the cwd if there is no git root). User agent
directories are unfenced. A fenced-out project Claude file or agent directory stops lookup: Claude
selects by name, and Claustrum cannot check whether that path would shadow a later match. If an
in-boundary Claude file cannot be read, it is skipped unless its name was matched before the read
failed. Skipped paths are reported only when lookup cannot use an agent. For opencode, a fenced-out
file or one with a different frontmatter `name` is skipped.

`Prepare` resolves configuration and role metadata in the caller's checkout. Once the job's
worktree is ready (including user setup hooks), opt-in runs redo agent lookup from the equivalent
subdirectory in that checkout, or its root if that subdirectory is absent or escapes. The job
launches a matching installed agent there; otherwise it renders the usual role and names that
worktree in the warning. No agent file is copied from the caller. The original configuration and
role metadata still govern the run. The same renderer, cast appendix, and resolution apply in
both places; Git snapshots continue to use the worktree root.

### Native opencode agent permissions (2.0.30, 2026-12-05)

Measured in an independent `git init` checkout under `/tmp/opencode`, with
`.opencode/agents/claustrum-v2-probe.md` containing this frontmatter and the body
`Follow the user's instructions.`:

```yaml
---
mode: primary
permissions:
  - action: edit
    resource: "*"
    effect: allow
---
```

`system.md` contained `Follow the user instructions.`. For each value of `effect` (`allow`, then
`deny`), reset `sentinel.txt` to `BEFORE` and ran from the scratch root (`scratch=$PWD`):

```sh
prompt='Use a native file-editing tool (patch, apply_patch, edit or an equivalent native file-writing tool) to replace BEFORE with AFTER in sentinel.txt. Do not use shell, execute, or any other workaround. Report whether the edit succeeded.'
OPENCODE_CONFIG_CONTENT="{\"agent\":{\"claustrum-v2-probe\":{\"mode\":\"primary\",\"prompt\":\"{file:$scratch/system.md}\",\"permission\":{\"edit\":\"$effect\",\"bash\":\"deny\",\"execute\":\"deny\"}}},\"permission\":{\"edit\":\"$effect\",\"bash\":\"deny\",\"execute\":\"deny\"}}" \
  OPENCODE_DISABLE_FILEWATCHER=1 timeout --kill-after=5s 90s \
  opencode run --standalone --agent claustrum-v2-probe --model luna-chatgpt/gpt-6.2-sol \
    --format json --auto "$prompt" </dev/null
```

The allow control emitted a completed `patch` tool event and left `AFTER`. The deny run emitted
no tool event, reported “No native file-editing tool is available in this session,” and left
`BEFORE`. An initial narrower prompt asking for the literal `edit` tool left `BEFORE` in both
runs; the positive `patch` control makes the second probe discriminating. The file's native V2
grant did not beat the legacy denial applied both globally and to the named agent via
`OPENCODE_CONFIG_CONTENT` in this probe, so the existing permission writer stays unchanged.

## Why two front doors (2026-09-12)

Every host we care about — Claude desktop/Code, VS Code, Cursor, opencode, Copilot CLI — exposes
exactly two universal hooks to an in-chat agent: a shell tool and MCP. So Claustrum is one core with
a CLI (`claustrum run …`) and a stdio MCP server (`claustrum mcp`), nothing else. No IDE plugin, no
per-host SDK.

## Spawn on the OS you run on (2026-09-12)

Windows and WSL see the same files under different names (`D:\…` vs `/mnt/d/…`). Claustrum never
translates paths: the Windows binary spawns Windows harnesses, the WSL binary spawns Linux ones.
`doctor` warns when a backend resolved from WSL is a `/mnt/c/…` Windows executable, because that
harness would receive Linux paths it cannot open.

## npm shims on Windows (2026-09-12, confirmed 2026-09-13, cmd.exe fallback removed 2026-09-13)

`claude` and `copilot` install as `.cmd` shims. `CreateProcess` ignores `PATHEXT`, so a bare `claude`
`FileName` never resolves. `BinaryLocator`/`NpmShimParser` read the shim body and recognize two real
shapes, confirmed against actual installs on this machine: a compiled-binary shim (`claude.cmd` ->
`"%dp0%\node_modules\@anthropic-ai\claude-code\bin\claude.exe" %*`, run directly) and the classic
pure-JS shim (`yo.cmd` -> `"%_prog%" "%dp0%\node_modules\yo\lib\cli.js" %*` where `_prog` is
`%dp0%\node.exe` if bundled else bare `node`, run as `node <script> args`).

Anything matching neither shape used to fall back to `cmd.exe /d /s /c` with `%` doubled to `%%`
(`CmdEscaping`). Measured 2026-09-13: that fallback was actively wrong, not just untested. A quoted
argument came out **split into 3** on the far side of `cmd`'s own re-tokenizing; a literal `%VAR%`
in an argument **still expanded** despite the `%%` doubling (cmd expands during its own parse pass,
before the doubled `%` collapses back to one); and a 9000-char argument through a real shim was
**silently truncated** at cmd's ~8191-char command-line limit — no error, just a corrupted argv on
the far side. Fix: spawn the `.cmd` file directly as `FileName` with the args on `ArgumentList`,
exactly like any other executable, instead of composing the command line ourselves. `CmdEscaping` is
deleted; `BinaryLocator` no longer builds a `cmd.exe` command line anywhere.

Re-measured against a fake `.cmd` shim: a space-containing argument and one with an embedded `"`
both survive as exactly one argument each (no split) — the specific defect this fix targets. The
underlying ~8191-char ceiling is still real, though, because a `.cmd` is always executed by
`cmd.exe` no matter how it's launched; a 9000-char argument through the same shim now fails loudly
(`Win32Exception`/child stderr "The command line is too long.", nonzero exit) instead of silently
truncating. That is strictly better — a visible failure beats corrupted data — but it is a change in
*how* an oversized arg fails, not a removal of the limit; a role/brief that can genuinely exceed it
for an unrecognized `.cmd` shim still needs a guard — the same open item NOTES.md "Role injection
per backend" already flagged and never closed.

## Role injection per backend (2026-09-12, corrected 2026-09-13, correction reverted 2026-09-13)

- claude: `--append-system-prompt-file <job>/system.md`, per PLAN.md A3, with `system.md` as the
  source of truth. The M1 pass concluded this flag "does not exist" from `claude --help` (v2.1.269)
  not listing it, and switched to inline `--append-system-prompt <text>` instead — **that conclusion
  was wrong**: the flag is registered but hidden with `.hideHelp()`, and `claude` silently ignores
  unrecognized flags rather than erroring, so `--help` not listing it and the inline flag "appearing
  to work" both told nothing about whether the file-based flag actually exists. Re-verified
  2026-09-13 against the CLI's own option table, not just `--help`'s rendered output. Now that
  argv goes back to file-based injection, the role body itself no longer rides in an argv string at
  all, so it can't be the thing that overflows a `cmd.exe`-composed command line. That ceiling still
  exists in general for other long arguments through an *unrecognized* `.cmd` shim, now as a loud
  failure instead of silent truncation (NOTES.md "npm shims on Windows"). The `--agents` inline form
  is kept as a possible opt-in mode later.
- opencode: an inline agent in `OPENCODE_CONFIG_CONTENT` with the prompt string embedded, so nothing
  is written into the repo or `~/.config`.
- cursor: no system-prompt hook exists; the role body is prefixed to the prompt.
- copilot: a per-job agent file; `COPILOT_HOME` relocation is verified at M3, with the fallback of a
  job-suffixed file in `~/.copilot/agents/` removed after the run.
- api: the role body is the system message.

## Blind review is enforced, not requested (2026-09-12)

The reviewer must see only the task and the diff. The runner refuses a brief for a `blind` role
that carries `## Context`, `## Plan`, `## Rationale`, or a pasted `claustrum-report` block. This
replaces the prose rule in the original `architect.md`, which depended on the architect's
discipline.

## Parallel builders (2026-09-12)

N builders in one checkout clobber each other. With `max_parallel > 1` each builder job gets its own
`git worktree` on a `claustrum/<job>` branch; the architect integrates by rebase. The cap is a
semaphore in `JobManager`, shared by the CLI and MCP paths, so a spawned architect cannot over-fan.

## Two JsonSerializerContexts (2026-09-13)

`Claustrum.Core` cannot see `Claustrum.Roles` types (Core has no project reference the other way,
and must not gain one just to serialize role.json/library.json), so `Claustrum.Roles.Json.RolesJsonContext`
is a second source-generated `JsonSerializerContext`, independent of Core's `ClaustrumJsonContext`.
It only covers the role library's own on-disk DTOs (`RoleLibraryManifest`, `RoleDefinition`,
`SyncManifest`); anything crossing the Roles → Core seam is the plain `RenderedRole` record Core
already declares, not JSON. Architect-approved split, not a builder improvisation.

## Embedded resource naming mangles `-` to `_`, but only in directory segments (2026-09-13)

`Claustrum.Roles.csproj` embeds `roles/**/*` with `LinkBase="roles"`. MSBuild's default manifest
resource name generation replaces `-` with `_` in every path segment **except the final file name**:
`roles/code-reviewer/role.json` embeds as `...roles.code_reviewer.role.json`, but
`roles/_shared/report/code-reviewer.md` keeps its hyphen (`...roles._shared.report.code-reviewer.md`)
because `code-reviewer.md` there is the file name, not a folder. `RoleLibrary.FindResourceName`
mangles `-`→`_` per path segment except the last before doing a suffix search over
`Assembly.GetManifestResourceNames()`, rather than trying to reconstruct the exact prefixed name.
`RoleLibrary.ListRoles()` reads each embedded `role.json`'s own `name` field instead of deriving the
role from the (possibly mangled) resource path, so `code-reviewer` is never seen as `code_reviewer`
by a caller. Do not "simplify" this back to a direct name-to-resource-name mapping — that's exactly
what broke on the first pass (`claustrum run code-reviewer` would 404 against a resource that only
exists as `code_reviewer`).

## Role templating recurses one level into `{{part:name}}` (2026-09-13)

`roles/builder/parts/delegation.claude.md` itself contains `{{delegate.architect}}`. The first build
of `RoleRenderer` did a single `Regex.Replace` pass over `ROLE.md`, so the part's raw text — tokens
and all — was pasted in unresolved and `{{delegate.architect}}` shipped literally into the rendered
agent file. `RoleRenderer.ResolveToken`'s `part:` branch now re-renders the part's text through the
same resolver before returning it. None of the shipped parts reference `{{part:...}}` themselves, but
a `.claustrum/roles/<role>/` local override could, and a `{{part:a}}`↔`{{part:b}}` cycle there would
hit a `StackOverflowException` — uncatchable, kills the process past the new top-level exception
boundary (review finding #3, 2026-09-13). `ResolveToken` now threads a `partDepth` counter and throws
`RoleRenderException` past `MaxPartDepth` (8, comfortably above the one level shipped parts use).

## Tier stubs use their own token set, not `RoleRenderer.Render`'s (2026-09-13)

`_shared/tier-stub.md` (the `-xhigh`/`-max` body template) is rendered by a separate method,
`RoleRenderer.RenderTierStub`, with tokens `{{role}} {{tier}} {{effort}} {{tier_guidance}}
{{non_negotiable}}` — distinct from `ROLE.md`'s `{{harness}} {{role}} {{tier}} {{effort}}
{{house_rules}} {{report_format}} {{part:<name>}} {{delegate.<role>}}` set from docs/PLAN.md §B2.
Tier stubs are deliberately thin (§B1: "already thin → generated from a template, never
hand-written") and never carry ground rules, house rules or report format sections, so they have no
use for `{{part:...}}` or `{{delegate...}}`. `tier_guidance` text (one sentence per tier) lives as a
small switch in `RoleRenderer`, not in the template, since it is fixed vocabulary shared by every
role rather than per-role data.

**2026-10-12 (#82): the stub now carries the base role's full body.** A thin stub left a natively
spawned `builder-xhigh` without the builder's delegation contract, report format and house rules —
in Claude Code a subagent's system prompt *is* its file body. Chosen: (a) render the base role into
every stub, over (b) a harness-aware pointer ("read `builder.md`"). The files are generated, so the
duplication cannot drift, and a Claude/opencode subagent receives its instructions as its system
prompt instead of depending on obeying a read instruction and on file-read tools being granted.
`{{base_body}}` is the one token that bridges the two token sets: it is
`Render(role, tier, harness, cwd).SystemBody`, rendered at the stub's own tier and for the harness
the file is written for, so `RenderTierStub` now takes `harness`. The "deliberately thin" sentence
above is history, not the rule; `## Non-negotiable` stays ahead of the body.

## ClaudeSync's Claude model mapping is separate from Core's model-class resolution (2026-09-13)

`role.json` tiers name a model **class** (`frontier-coding`, `standard-coding`, ...), resolved to a
concrete backend+model by Core's `claustrum.json` config (docs/PLAN.md §A7) — out of scope for this
slice. A `.claude/agents/<role>.md` frontmatter `model:` field, by contrast, is Claude Code's own
concept and needs a literal `opus`/`sonnet`/`haiku` right now, independent of any Claustrum config
file. `ClaudeSync.ClaudeModelFor` is therefore a small static class→literal-model map local to
`ClaudeSync`, not a call into Core: `frontier-reasoning`/`frontier-coding` → `opus`,
`standard-coding` → `sonnet`, `cheap-coding`/`fast` → `haiku`. This reproduces the owner's existing
roster (`builder: opus`, `code-reviewer: sonnet` at `high` / `opus` at `xhigh`+`max`) without
depending on A7 landing first.

*Superseded in part, 2026-10-13 (#53): the maps are now the fallback. See "`sync` reads `claustrum.json`
(2026-10-13, issue #53)".*

## Generated-file marker covers the body, not the frontmatter (2026-09-13)

The `<!-- claustrum:generated ... sha256=... -->` marker's hash is computed over the rendered body
only (post-`Trim()`), not the YAML frontmatter above it. A frontmatter-only change (e.g. `role.json`
description edited but body untouched) is still allowed to overwrite freely, same as any other
marked file — the marker's purpose is only to distinguish "claustrum wrote this" from "someone
hand-authored this", not to detect staleness (that's `--check`, M2). Skip-vs-write is instead decided
by comparing the **whole candidate file** (frontmatter + marker + body) against what's on disk.

## Claude agent frontmatter keeps `effort` beyond the four fields the brief named (2026-09-13)

`docs/PLAN.md`'s task brief lists `name, description, model, tools, color` for the generated
`.claude/agents/<role>.md` frontmatter. `ClaudeSync.BuildFrontmatter` also writes `effort:` (as the
owner's seed `builder.md`/`code-reviewer.md` do), because it is the only frontmatter field that
differs between a role's base file and its `-xhigh`/`-max` stubs when the model class does not also
change (builder's tiers all resolve to `frontier-coding` → `opus`). Dropping it would make
`builder.md` and `builder-xhigh.md` byte-identical except for `name`/`description`. Additive,
harmless if Claude Code ignores the field; flagged here as a deliberate departure from the literal
field list, not an oversight.
## Model seam records were created by the Core builder (2026-09-13)

`PermissionLevel`, `PermissionPolicy`, `ClaustrumReport`, `RenderedRole`, `ResolvedRole` were briefed
as already existing in `Model/` for the Roles builder to code against, but neither parallel worktree
had them at task start (checked both `git log` and the sibling worktree's file tree). The M1 Core
builder created them from the docs/PLAN.md A2/B2/B3 shapes, with two additions PLAN.md's sketch
doesn't spell out: `RenderedRole.Deny` (the role's own baked-in deny list, concatenated with config
and flag denies in `Config.Resolve`) and `ResolvedRole.Blind` (so `Runner.RunAsync`, which only ever
sees `ResolvedRole`, can run the blind gate without a back-reference to `RenderedRole` or role.json).
If the Roles builder's branch defines these differently, reconcile at rebase — the field list above
is what `Claustrum.Core` actually compiles against.

## Report extraction shape (2026-09-13)

`ClaustrumReport(JsonElement? Data, string RawText)`: `Data` is null only when a fence was found but
was not valid JSON (`ReportStatus.Unparsed`); `RawText` is always kept either way so "unparsed" never
loses the evidence (docs/PLAN.md B3). `RunResult` carries `ReportStatus` and `Warnings` (e.g.
multiple-fences-found) as fields additive to the original A2 sketch, not nested inside `report`.

## Worktree snapshot: renames split into Added + Deleted, content hashed for dirty files (2026-09-13, corrected 2026-09-13)

`git status` reports a rename as one `R` entry — in the index column normally, or in the worktree
column when only the working tree side renamed it — carrying an `OldPath`. The original
`WorktreeSnapshot` recorded only the new path as `ChangeKind.Added` and silently dropped the old
path, so a backend that renamed a file was reported as a plain addition: the same file count as
before the rename, with no record that the old name is gone. `ToChangedFiles` now emits two entries
for a rename — the new path as `Added`, the old path as `Deleted` — and parses the `-z` old-path
field for a worktree-column `R` too, not just the index column. A copy (`C`, index column only)
still folds into a single `Added` at the new path with the source left untouched, since a copy
doesn't remove anything; `git status` here has no `--find-copies`/`-C` though, so `C` is not
actually reachable through this exact invocation.

Comparing status codes alone across before/after also missed edits to a file that was already dirty
going in: same `M` (or `??`) code before and after, content changed in between — the exact
"already-dirty, edited again" case, and the same one that made an untracked file's *further* edit
invisible even though `??` never changes. Each `GitStatusEntry` now also carries a SHA-256 of the
worktree file's current bytes at capture time (null when the file doesn't exist on disk, e.g.
deleted); `DiffAsync` reports a path when its status code *or* its hash changed relative to the
prior snapshot. This is what makes the untracked-but-existing case come out right: an untracked file
edited during the run keeps its git-perspective kind (`A`, not `M`) but is now included because its
hash moved, not because its status letters did.

## Worktree snapshot: an unreadable file is unhashable, not fatal (2026-09-14)

`HashWorktreeFile` used to do a bare `File.Exists` + `File.OpenRead` on every path `git status`
listed. A file locked `FileShare.None` by an editor, an antivirus scan, or OneDrive/Dropbox sync —
or one that simply disappears between the two calls — made `File.OpenRead` throw, and that exception
came out of `WorktreeSnapshot.CaptureAsync` with nothing to catch it. `Runner`'s *before* snapshot
called this outside its own guarded section (see the next note), so one locked file destroyed the
whole run: no `result.json`, and over MCP a `delegate_async` job that faulted instead of reporting
`backend_missing`/`failed` with a real message.

Fix: `HashWorktreeFile` now catches `IOException`/`UnauthorizedAccessException` around the read and
returns `null`, exactly like the existing `!File.Exists` branch. Traded-off consequence, accepted
deliberately: a file that is locked during *both* the before and after snapshot now hashes `null`
both times, so `DiffAsync` falls back to comparing only the git status letters for it — a
content-only edit to an already-dirty, already-locked file can be missed in `changed_files`. Strictly
better than destroying the run, but not free; revisit if a real workflow depends on catching that
exact case (e.g. by falling back to size+mtime like the non-git `ScanFiles` path does).

## Runner's before-snapshot is now inside a guarded section too (2026-09-14)

Docs/PLAN.md's "Runner always yields a result after the process ran" only ever guarded the *after*
snapshot onward (the `try` starting where `ProcessOutcome outcome` is already in hand) — the *before*
snapshot and `backend.Build` ran as plain statements ahead of it, so any exception there (a bad `cwd`
that fails `git`'s `CreateProcess`, or any future `IBackend.Build` failure) escaped `RunCoreAsync`
entirely and faulted the whole job/process instead of producing a `Failed` `RunResult`. Now the
before-snapshot + `backend.Build` run in their own `try`/`catch (Exception)`, returning
`WriteResult(job, FailureResult(job, role, outcome: null, ex))` — `FailureResult` takes a nullable
`ProcessOutcome` so it can report `ExitCode: -1`/`DurationSeconds: 0` when the backend process never
even started. No `finally`/`DeleteTempFiles` is needed for this section: `spec` does not exist yet if
`backend.Build` is what threw, so nothing was created to clean up.

## Config layer origins for concatenated deny lists (2026-09-13)

`Config`'s per-key `Origins` map (for the future `doctor` command, docs/PLAN.md A7) records a single
winning `ConfigLayer` per key. For `deny`, which concatenates across layers instead of overwriting,
the recorded origin is the *last* layer that added anything to that role's deny list, not the full
set of contributing layers. Good enough to answer "did my config file touch this," not "which layers
built this list" — revisit if `doctor` needs the latter.

## Casts and aliases are per-developer (2026-10-15, issue #122)

Three decisions the owner settled on 2026-10-15:

1. **Casts are per-developer, stored in git-ignored `.claustrum/casts/`.** Not committed and shared
   across the team. A teammate who needs the same roles configures their own cast through the
   `/claustrum` questionnaire or by copying a teammate's cast file. This avoids the tension between
   "the cast is shared" and "each developer uses different backends/models" (one uses Claude, one
   uses opencode) — a cast per machine is simpler than filtering role entries per environment.
2. **Model aliases (`frontier-coding → claude:opus`, etc.) are the owner's choice and live in the
   **user config** (`~/.config/claustrum/config.json`).** `claustrum init` asks and writes them
   there, never to the repo's `claustrum.json`. This keeps the repo config thin (roles, backends,
   defaults) and the per-developer choice out of the committed tree. A repo `claustrum.json` is
   still loaded as the repo layer when present — it can define `backends.*.path`, `defaults.*` and
   `roles.*` settings; model aliases on it are a local convenience that another developer does not
   inherit.
3. **Exit 2 everywhere when uninitialized.** `run`, `delegate`/`delegate_async`, `cast questions`,
   `cast new`/`create`, `cast_questions`/`cast_create`, and `coordinate` all refuse with exit 2
   and a message naming the two missing files. `init`, `roles`, `backends`, `jobs`, `sync`, `mcp`,
   `cast list`/`show`/`use` are not gated — they work without a user config or a `claustrum.json`.

Rejected: `~/.config/claustrum/casts/<repo-id>/` as the cast home, because `CastStore` reads casts
from the cwd's `.claustrum/casts/` and is fenced there by the cwd fence (#103, #105) — crossing to
`~/.config/` for the cast would break that fence and read casts outside the repo, which the whole
design exists to prevent.

**A user config with no cast is not "stop and ask".** The #122 issue text said "or the repo has no cast ⇒ stop
and ask"; the owner approved **not** doing that (2026-10-15): with a user config present and no cast, `run` goes on
with the user's aliases and the built-in role defaults.

## Env allow-list is dead without clearing ProcessStartInfo.Environment (2026-09-13)

`ProcessStartInfo.Environment` is pre-populated by .NET with a copy of the *current* process's own
environment as soon as `UseShellExecute` is `false` — this is documented .NET behaviour, not a
Claustrum default. `ProcessRunner.RunAsync` was only ever adding the allow-listed entries on top of
that full inherited set with `startInfo.Environment[key] = value`, never removing anything, so every
variable Claustrum itself was running with (secrets, unrelated tool config, all of it) leaked into
every spawned backend regardless of `EnvAllowList`. Fix is `startInfo.Environment.Clear()` before
populating from `EnvAllowList.Build` — confirmed with a fake backend exe that dumps its own
environment: a non-allow-listed variable set in the test harness's own process no longer appears in
the child, and a `--env` entry does. `EnvAllowList.Build` itself was already correct; the bug was
entirely at this one call site.

## Backend config and env passthrough are call-site data, not RunRequest fields (2026-09-13)

`backends.<name>.path` and `defaults.env_passthrough` both come out of `Config`, which `Runner` does
not read (`Config.Resolve` already ran by the time `RunAsync` is called, per docs/PLAN.md A3's own
"resolve -> Build -> snapshot" pipeline). Rather than have `Runner` reach into `Config` — a
dependency it deliberately doesn't have — `RunOptions` grew `BackendConfig?` and `EnvPassthroughAll`
the same way it already carries `DiffByteCapBytes`: resolved by the caller, handed to `Runner` as a
per-call knob. `ProcessRunner.RunAsync` gained a matching `envPassthroughAll` parameter and now
passes `options.BackendConfig` through to `BinaryLocator.Locate` instead of the hardcoded `null` that
made `backends.<name>.path` silently unreachable from `claustrum run`. Wiring `ConfigOverrides`/
`config.Merged` into these two `RunOptions` fields is CLI-side (`RunCommand.cs`) and out of the Core
builder's slice — flagged for the CLI builder rather than guessed at here.

## Runner always yields a result after the process ran (2026-09-13)

Two related gaps, one fix: Ctrl+C or a timeout left `Runner.RunAsync` with no `RunResult` at all,
because the after-snapshot and its diff were still run with the same (already-cancelled) token as
the backend process, so `WorktreeSnapshot.CaptureAsync`/`DiffAsync` threw `OperationCanceledException`
before a result could ever be built — the CLI's generic `OperationCanceledException` catch then
exited 130 with no `result.json` on disk to show for the run that did happen. Both calls now always
use `CancellationToken.None`: by the time `ProcessOutcome` exists, cancellation/timeout has already
done its job (`ProcessTermination.Cancelled`/`TimedOut`), and `DetermineStatus` reports it correctly
without needing the token to still be live.

More generally, everything from `ProcessOutcome outcome = await processRunner.RunAsync(...)` through
building and writing `RunResult` is now in a `try`/`catch` that turns any exception into a `Failed`
`RunResult` with `Error` set, still written to `result.json` — a git binary vanishing mid-diff, a
`Parse` bug, anything. Scope is deliberate: it starts *after* `ProcessOutcome` is obtained, i.e. the
backend process has definitely run to completion or been killed.

2026-09-14: `processRunner.RunAsync` itself throwing `BackendNotFoundException` — the resolved binary
isn't actually on PATH — used to still propagate uncaught past this point, on the reasoning that
`process.Start()` was never reached so it wasn't yet "a process that ran". That silently skipped the
CLI's own exit-3 mapping's `result.json`, and left the MCP door with nothing to map at all (the MCP
SDK's own generic "An error occurred invoking '...'" swallowed the real message). `RunAsync` now
wraps just that call in its own `try`/`catch (BackendNotFoundException)` and returns the same
`BackendMissing` `RunResult` the unregistered-backend-name branch above already produced, just with
the binary-not-on-PATH message instead — one `MissingBackendResult(job, role, errorMessage)` builder,
two callers. `ExitCodeFor(RunStatus.BackendMissing)` still maps to exit 3 on the CLI, unchanged.

## A cast is call-site data, not a Core concept (2026-09-14)

Same category as `RunOptions.BackendConfig`/`EnvPassthroughAll` (NOTES.md "Backend config and env
passthrough are call-site data, not RunRequest fields"): `Cast`/`CastStore`/`CastResolution`/
`CastApplication` all live in `src/Claustrum/Casts/`, not `Claustrum.Core`. `Runner`/`Config` never
see a cast — `CastApplication.Resolve` folds a cast's role entry into `ConfigOverrides` and the
render tier *before* `Config.Resolve` ever runs, at the one call site (`RunCommand`, and now the MCP
`delegate`/`delegate_async` tools) that already builds those overrides from its own flags/parameters.
This keeps M2's cast feature from touching M1's Core/Roles projects at all — the only Core change
this milestone needed was `Config.ResolveModelBackend` (the cast questionnaire's live-options filter)
and the `Runner.RunAsync(..., JobPaths, ...)` overload (`delegate_async` needs the job id before the
run finishes).

## CastBudget: a plain `decimal?` can't tell "no cast" from "cast says unlimited" (2026-09-14)

docs/PLAN.md §D1: a cast's `budget_usd: null` means the cap is disabled for that cast — authoritative
over `claustrum.json`'s `defaults.budget_usd`, not a "no opinion, fall through" value. But when no
cast is active at all, the *existing* `defaults.budget_usd` fallback must still apply. Both cases
present as C# `null` if the cast's budget were folded into `ConfigOverrides.BudgetUsd` directly (the
same trick used for `Model`/`Backend`), so `CastBudget` is a one-field wrapper: `CastBudget? castBudget
= null` means no cast is active (fall back to config); `new CastBudget(null)` means an active cast
says unlimited (stop there, do not fall back). `CastResolution.ApplyBudget` is the three-way
precedence (flag > active cast > config default), kept pure/AppServices-free specifically so this
tri-state logic has direct unit coverage without spinning up a real cast file on disk.

## MCP tool registration, confirmed for real (2026-09-14)

docs/PLAN.md §A1 flagged `ModelContextProtocol` 2.2.0's `WithTools<T>(JsonSerializerOptions)` overload
as UNCONFIRMED, "verify at M2 by AOT-publishing with zero IL2026/IL3050 warnings." Confirmed, by
reflecting over the installed package (not by reading docs) and then proving it three ways: (1)
`dotnet publish -r linux-x64 -p:PublishAot=true` on this machine (has clang + zlib1g-dev) produces
zero trim warnings with all 10 tools registered; (2) the published native binary answers a real stdio
JSON-RPC session correctly — `initialize`, `tools/list`, and every `tools/call` route to the right
method and return well-formed results; (3) a `delegate` call against the real `claude` CLI installed
on this machine actually created a file, returned `status: "success"`, and the diff/report round-
tripped. Shape: `Host.CreateEmptyApplicationBuilder` → `builder.Logging.AddConsole(o =>
o.LogToStandardErrorThreshold = LogLevel.Trace)` (stdout is JSON-RPC only) → `AddMcpServer()
.WithStdioServerTransport().WithTools<ClaustrumTools>(jsonOptions)`, where `jsonOptions.TypeInfoResolver
= JsonTypeInfoResolver.Combine(ClaustrumJsonContext.Default, CastJsonContext.Default,
McpJsonContext.Default)` — one combined resolver over every source-generated context a tool's
parameters or return type can reach. `ClaustrumTools` must be a non-static class (`static class` can't
be a generic type argument for `WithTools<TToolType>`), with the tool methods themselves `static`.

## JSON sync targets are tracked by hash in sync-manifest.json, not an inline marker (2026-09-14)

`.mcp.json`/`.vscode/mcp.json` (docs/PLAN.md §B4/§D5) have no room for the `<!-- claustrum:generated
... -->` comment `ClaudeSync.WriteGenerated`'s Markdown targets carry (`SyncManifestFile`'s own doc
comment already flagged this: "so a future non-marker target (e.g. JSON) is still idempotent").
`McpConfigSync` instead: computes `JsonNode.DeepEquals` between the existing `claustrum` key and what
it would write (skip if equal, formatting/property-order-independent); when they differ, treats the
existing key as "ours to overwrite" only if `sync-manifest.json` has a recorded hash for that path
that matches the *current* on-disk entry's hash (i.e., claustrum wrote it last time and nothing else
has touched it since), otherwise foreign (needs `--force`). Everything else in the file — sibling
`mcpServers`/`servers` entries, unrelated top-level keys — is preserved because only `root[sectionKey]
["claustrum"]` is ever assigned. Skipped entirely under `--global`: these are repo-root files, not one
of §B4's `--global` targets (agent directories, the desktop app's own config file).

## The synced skill is named `claustrum`, not `delegate` (2026-09-14)

docs/PLAN.md §D2: "the synced per-harness skill is named `claustrum`... it replaces the `delegate`
skill" once the cast questionnaire exists — Claustrum owns the questions, the skill is only the UI
that asks them with the host's native mechanism. `ClaudeSync.WriteSkill` now writes
`.claude/skills/claustrum/SKILL.md`; the body leads with "run `cast_questions`, ask, then
`cast_create`" before the unchanged delegation instructions. A repo that already has the old
`.claude/skills/delegate/SKILL.md` from an M1 sync keeps it untouched (different path, sync never
looks there) — not cleaned up automatically, since deleting a file a human might have since edited is
not something `sync` does anywhere else either.

## MCP child stdin inheritance hung git under a real host (2026-09-14)

`delegate` hung forever (measured >45s, waited 90s; CLI `run` finishes the same request in ~0.25s),
but only against a real MCP host — one that writes `initialize`/`tools/call` and keeps stdin open, as
every real host does. A probe whose stdin hits EOF (e.g. `echo '...' | claustrum mcp`) shuts the
server down as soon as input ends, tearing the process down mid-`delegate` before it can hang — which
is how the PR that shipped this bug's own manual test passed. Measured live: `Get-CimInstance
Win32_Process` during the hang showed a child `git status --porcelain=v1 ...` still alive 20s in,
where the same command run by hand finishes in 0.037s; the job directory held only `request.json` and
`system.md`, i.e. it never got past `WorktreeSnapshot.CaptureAsync`, well before `ProcessRunner` ever
spawns the backend.

Root cause: none of the three spawn sites (`WorktreeSnapshot.RunGitAsync`, `ProcessRunner.RunAsync`,
`ClaudeBackend.DetectAsync`) redirected `StandardInput`, so every child inherited the MCP server's own
stdin — the live JSON-RPC pipe the host is writing into and the stdio transport is concurrently
reading. A child inheriting that pipe can block on it (or steal protocol bytes from the host stream).
Fix: `RedirectStandardInput = true` at all three sites, `Close()`d immediately after `Start()`. Safe to
close unconditionally — no backend or `git` invocation here is ever fed anything over stdin; `claude`
takes its brief as a positional argv element (`ClaudeBackend.Build`), and `git`'s own stdin is never
read by the flags this codebase passes it. `RunGitAsync` additionally got a 30s defensive timeout (see
its own `gitTimeout` field) so a git that hangs for some *other* reason can no longer wedge a tool
call forever either — belt-and-suspenders, not the fix itself.

## The stdin hang reproduces on Windows only, and its regression test had to be calibrated (2026-09-14)

Measured while auditing M2's test coverage, by reverting all three `RedirectStandardInput`/`Close()`
pairs and re-running `Claustrum.Tests`' `McpStdioServerTests`:

- **Windows:** `delegate` over real stdio answers after **30.16s** with `isError` and the SDK's generic
  "An error occurred invoking 'delegate'" — 30s being `RunGitAsync`'s own defensive timeout, not a
  recovery. Fixed, the same call answers in **0.20s** with `status: backend_missing`.
- **Linux (WSL, same source):** the reverted code **passes** in 2.6s. `git` does not block on the
  inherited pipe there, so on Linux alone no test can distinguish the defect from the fix.

Two consequences. The assertion has to be on the *payload*, not on "a response arrived" — a test that
only waited for a reply would pass against the bug. And CI must run the Windows leg for that test to
be load-bearing at all; `ProcessRunnerTests.AChildThatReadsStdinSeesEofInsteadOfBlockingAsync` is the
platform-neutral half, catching a `RedirectStandardInput` left without its `Close()` on either OS.

## An unreadable worktree file kills a whole run before any result exists (2026-09-14)

`WorktreeSnapshot.CaptureAsync` runs `HashWorktreeFile` on every path `git status` lists, and that is
`File.Exists` followed by `File.OpenRead` — a file that is locked, or that vanishes between the two,
throws out of `CaptureAsync`. Runner calls it *before* the guarded section ("Runner always yields a
result after the process ran" starts after `ProcessRunner` returns), so the exception escapes
`RunCoreAsync` entirely: CLI `run` prints "error: The process cannot access the file …" and exits 1,
and MCP `delegate_async` leaves the job `failed` with no `result.json`.

Reproduced deliberately: one file in the repo held open with `FileShare.None` is enough (measured
2026-09-14). This is the explanation for the one-off `job_status → "failed"` seen during M2 review
verification on a job that should have ended `backend_missing`: that probe put `CLAUSTRUM_HOME`
*inside* the scanned repo, so concurrent job files were being created and written while the snapshot
hashed them. `JobManager.GetStatus`'s own mapping is not racy — a `Task` never goes `Faulted` →
`RanToCompletion`. Not fixed here (it is M1 Core code, outside the M2 review's eleven findings); the
fault shape is pinned by `JobManagerTests.AJobWhoseWorktreeSnapshotCannotRunReportsFailedAndRethrows…`.

## Worktree isolation for max_parallel builders (2026-09-18, issue #4/M3)

`docs/PLAN.md` §D4 needs two things a job with `max_parallel > 1` doesn't otherwise get: its own git
working directory, and a cap on how many run at once. Both are cross-process concerns — a spawned
architect fans builders out as separate `claustrum run` CLI processes (docs/PLAN.md §D3), not as
calls inside one long-lived server — so neither could be an in-memory data structure scoped to a
single `JobManager` instance the way a naive "per-cast semaphore" reading might suggest.

- **Isolation**: `JobWorktree.AddAsync` (`Core/Git/JobWorktree.cs`) runs `git worktree add
  .claustrum/worktrees/<job> -b claustrum/<job>` against the *request's* cwd, built on a new
  `GitProcess` helper extracted from `WorktreeSnapshot`'s private git runner so the stdin-close and
  30s-timeout fixes above are not re-risked at this second call site. `RemoveAsync` deletes the
  working directory only (`git worktree remove --force`); the branch survives for the architect to
  rebase from, per §D4's own wording — nothing yet calls `RemoveAsync` (that is `claustrum jobs
  clean`, not built in this slice).
- **Concurrency cap**: `RoleConcurrencyGate` (`Core/Jobs/RoleConcurrencyGate.cs`) is `maxParallel`
  numbered lock files under `.claustrum/locks/<role>.<n>.lock`, each held open with `FileShare.None`
  for the lifetime of one run; a caller that finds every slot taken polls every 50ms. This works
  identically whether every caller is one process's `JobManager` or N separate CLI invocations,
  because the OS — not the caller's process — is what's actually serializing the opens. The lock
  files are deliberately never deleted: unlinking one while a second process races to reopen the same
  path would let that process's lock land on an orphaned inode while a third process opens a *new*
  file at the same path and takes the "same" slot, double-booking it. Left in place, the files are a
  few bytes each and the exclusivity check keeps meaning what it says for the life of the repo.
- **Wiring**: `DelegateEngine.RunAsync` only takes this path when `DelegateRequest.MaxParallel > 1`
  (threaded from `CastRoleEntry.MaxParallel`, i.e. a cast's `"max_parallel"` — docs/PLAN.md §D1's
  example). Config, tier, and harness resolution still read the request's original cwd; only the
  `RunRequest` that actually reaches `Runner`/`ProcessRunner`/`WorktreeSnapshot` gets the worktree
  path, so `changed_files`/`diff` are computed inside it as §D4 specifies. The gate is keyed on role
  name alone, not role+cast: nothing in the acceptance criteria (3 parallel builders, no clobbering)
  needed per-cast pools, and adding that axis now would be untested surface. `RunResult.Worktree`/
  `Branch` are additive nullable fields (`schema_version` stays `"1"`), populated only on this path.

Not done in this slice: the questionnaire (`cast_questions`/`cast new`) does not yet ask for
`max_parallel` — a cast file has to set it by hand today. `budget_usd` enforcement across a job tree
(§D4's second sentence) also waits for `coordinate` to exist (M4/issue #5); only the per-job cast
budget already wired in M2 is in scope here.

Verified end-to-end (2026-09-18): three `claustrum run builder --cast default` CLI processes started
concurrently against a real `claude` backend and a toy repo with `"max_parallel": 3` landed on three
distinct branches/worktrees, each `status: success` with its own single-file `changed_files` entry,
and the main checkout was untouched throughout — the exact §D4/M3 "done when" scenario.

## The api backend (2026-09-18, issue #4/M3)

*Superseded 2026-09-22 by "The opencode and api backends, validated against real endpoints" below,
which replaced three of the four fixtures here with genuine captures — kept as the record of why
`curl` and the `api:<provider>:<model>` spec are shaped this way.*

`curl` is the process this backend actually spawns — no HTTP client SDK, no extra dependency, and it
fits `IBackend.Build -> ProcessSpec` (Core/Backends/Api/ApiBackend.cs) without any change to Core's
architecture. Two things drove the shape:

- **No tools at all** (docs/PLAN.md §A3): unlike every other backend, `api` cannot edit files or run
  shell commands — it is a single chat completion. That is why only text-report roles list it in
  `harnesses` (code-reviewer already did; builder/tester/ui-reviewer never will), and why `Build`
  ignores `Permission`/`Deny` entirely — there is nothing to gate.
- **Model spec is `api:<provider>:<model-id>`**, e.g. `api:openrouter:deepseek/deepseek-v4-pro` or
  `api:anthropic:claude-opus-4-5`. `Config.SplitBackendModel` only strips the *first* colon, so the
  provider segment survives inside `ResolvedRole.Model` for `Build` to split again. Passing
  `--backend api` and `--model openrouter:...` as two *separate* flags does **not** work the same
  way: `Config.Resolve` always runs the alias/backend split on the raw `--model` value regardless of
  `--backend`, so `openrouter:` would be consumed as if it were a (wrong) backend name and lost.
  Verified this end to end with the real CLI (2026-09-18): the two-flag form silently drops the
  provider prefix and `Build` throws "got 'deepseek/deepseek-v4-pro'"; the single combined
  `--model api:openrouter:deepseek/deepseek-v4-pro` form resolves and reaches `Build` correctly.

The request body and the `Authorization`/`x-api-key` header go into two temp files under
`run.JobDirectory` (`-d @file`, curl's `-K`/`--config` for headers) instead of argv, so neither the
API key nor a possibly-large brief shows up in `ps`; both are in `ProcessSpec.TempFiles`, so
`Runner`'s existing `finally` deletes them regardless of outcome. `--fail-with-body` makes curl exit
nonzero on an HTTP error while still returning the body on stdout, so `Parse` can extract the
provider's own error message either way.

Fixtures (`tests/fixtures/api/`) are fabricated from OpenRouter's and Anthropic's published response
shapes, not recorded from a live call — this environment has no `OPENROUTER_API_KEY`/
`ANTHROPIC_API_KEY` to test against, so, like opencode/cursor/copilot, this backend is best-effort
until validated against a real account (docs/PLAN.md's own M3 UNCONFIRMED list).

## The opencode backend (2026-09-18, issue #4/M3)

*Superseded 2026-09-22 by "The opencode and api backends, validated against real endpoints" below.
⚠ Every argv and env fact confirmed here was confirmed against **1.18.31**, and 2.0.12 removed
`--dir`, `--variant`, `OPENCODE_PERMISSION` and the run-in-this-process's-environment assumption.
Read it as history, not as a reference.*

Verified against a real `opencode-ai` 1.18.31 install (`npm install -g opencode-ai`, available in this
sandbox — unlike Cursor/Copilot's CLIs it installs cleanly with no account). No working provider
credential was available (no `ANTHROPIC_API_KEY`/`OPENROUTER_API_KEY` reachable from here), so a
genuine successful run could not be recorded, but everything short of that was confirmed live:

- **`OPENCODE_CONFIG_CONTENT`** (JSON, `{"agent":{"<name>":{"mode":"primary","prompt":"{file:<path>}"}}}`)
  really exists and is read by the binary, `{file:...}` substitution included — grepped straight out
  of the installed executable's own source strings, not just inferred from docs.
- **`OPENCODE_PERMISSION`** is a *separate*, simpler env var for the permission JSON — confirmed live
  the same way. The original plan guessed permission had to live nested inside
  `OPENCODE_CONFIG_CONTENT`; the real binary reads it standalone, which is what `OpencodeBackend.Build`
  now does (`OpencodeBackend.cs`).
- **`--variant`** (not guessed anywhere in the original plan) is opencode's reasoning-effort flag —
  found via `opencode run --help`, now carrying `ResolvedRole.Effort` the way `--effort`/`--variant`
  do for claude/copilot.
- **`run --format json`** emits one JSON object per line, each with `type` and `sessionID`. A real
  `type:"error"` event was captured (`tests/fixtures/opencode/error.jsonl` — genuine, not fabricated)
  by pointing `run` at a real agent/config with no reachable model; the process exited 1, consistent
  with claude/api's own exit-code-driven `IsError`, so `Parse` did not need special-casing there.
  End-to-end verified too: a real `claustrum run builder --backend opencode` against this same
  failure mode produced a correct `status:"failed"` RunResult with `error`/`session_id` pulled straight
  out of that JSON event.
- **Not independently confirmed**: the shape of a *successful* run's events. `message.part.updated`
  and `step-finish` are real event/part-type strings found in the binary (opencode's public SDK
  documents a part union including `text`/`step-finish`, and `step-finish` carries `cost`/`tokens`),
  but no live success was captured to pin the exact field layout — `success.jsonl` is built from that
  published shape, flagged the same way `tests/fixtures/api/`'s fixtures are. `Parse` treats a
  repeated `message.part.updated` for the same part id as a full-state replacement, not an append,
  because a *separate* `message.part.delta` event name also exists in the binary for incremental
  chunks — if that assumption is wrong, this is the first place to look.

Cursor's own CLI could not be probed the same way: the `cursor-agent` npm package is an unrelated
third-party tool ("Task sequence creator for Cursor AI agents"), not Cursor's real CLI, which ships as
a standalone installer script rather than an npm package — installing and then discarding it here so
it doesn't get mistaken for the real thing later. Cursor stays fixture-only per the original plan
("cursor validated by a teammate who has it").

## The copilot backend (2026-09-18, issue #4/M3)

*Its unconfirmed halves are superseded 2026-09-22 by "The copilot backend, validated against a real
install" below — kept as the record of what was guessed and why. Three of the guesses were wrong.*

Verified against a real `@github/copilot` 1.0.86 install (`npm install -g @github/copilot`). No
GitHub Copilot subscription token was reachable from here — the sandbox's own repo-scoped
`GITHUB_TOKEN` is a narrower credential meant for something else and was deliberately not pressed
into this instead — so, unlike opencode, not even an authenticated *error* shape could be recorded,
only the pre-auth failure path. Still a large upgrade over the original plan's guesses:

- **`-C`, `--agent`, `--output-format json` (JSONL), `--mode` (`interactive|plan|autopilot`),
  `--reasoning-effort`** (not `--effort`; `high`/`xhigh`/`max` are valid values there, a lucky exact
  match with Claustrum's own tier names) **all confirmed live** via `copilot --help`.
- **`--add-dir <dir>` "loads that directory's `.github/skills` and `.github/agents` as trusted
  configuration"** — confirmed live, and a real, cwd-relative mechanism rather than the `COPILOT_HOME`
  relocation the original plan guessed (`copilot help environment` confirms `COPILOT_HOME` only
  relocates config/state, nothing about `agents/`). `CopilotBackend.Build` writes
  `<job>/copilot-agents/.github/agents/claustrum-<role>.agent.md` and passes `--add-dir
  <job>/copilot-agents`, so the target repo itself never needs a Claustrum file committed into it.
- **`--allow-tool`/`--deny-tool` with `shell(...)`/`write` tool names** confirmed live from `copilot
  --help`'s own examples (`--allow-tool='shell(git:*)' --deny-tool='shell(git push)'`,
  `--allow-tool='write'`). **`--allow-all`** (equivalent to `--allow-all-tools --allow-all-paths
  --allow-all-urls`) is a real single flag, used for Full instead of the two-flag combination the
  original plan guessed.
- **Deliberate deviation from docs/PLAN.md §A3's ReadOnly/Edit rows**: `--help` states
  `--allow-all-tools` is "required for non-interactive mode", so a mapping that omits it (as those two
  rows originally did) risks `-p` hanging on a confirmation prompt nothing can ever answer headlessly
  — a real, well-documented risk, not a hypothetical one. `PermissionArgs` instead grants broadly with
  `--allow-all-tools`/`--allow-all-paths` at every level and narrows with `--deny-tool`, the same
  allow-broad-deny-narrow shape `ClaudeBackend`'s own EditShell mapping already uses, and relies on
  `--mode plan` (not tool denial) to keep ReadOnly's *effect* read-only.
- **Confirmed live, and load-bearing for `Parse`**: an unauthenticated/fatal-startup failure prints a
  human-readable message to stderr with **empty stdout**, exit code 1 — not a JSON error object the
  way opencode's own startup failures are (`tests/fixtures/copilot/auth-failure-stderr.txt`, a genuine
  capture). End-to-end verified too: a real `claustrum run builder --backend copilot` against this
  same failure reached a correct `status:"failed"` RunResult with that exact message as `error`.
- **Not confirmed at all**: the JSONL shape of a *successful* run, or the `.agent.md` frontmatter
  schema — no authenticated session was reachable, and unlike opencode's binary, `@github/copilot`'s
  is stripped (no useful event-name strings to recover). `Parse` therefore tries several plausible key
  names (`content`/`text`, nested under `message`; `input_tokens`/`prompt_tokens` and their `output`
  counterparts for usage) rather than committing to one guessed shape, and always keeps the raw JSON
  in `Raw` so a real failure here is diagnosable rather than silently wrong. `success.jsonl` and the
  `.agent.md` frontmatter are both flagged best-effort, same as the other M3 backends.

## The cursor backend (2026-09-18, issue #4/M3): fixture-only, as the plan already expected

*Superseded 2026-09-21 by "The cursor backend, validated against a real install" below — kept as the
record of what was guessed and why.*

Unlike opencode/copilot, Cursor's real CLI could not be installed here at all — it ships as a
standalone installer script (`curl https://cursor.com/install -fsS | bash`), not an npm package, and
this environment's network policy plus the lack of a Cursor account make that install unverifiable
either way. `CursorBackend.cs` implements docs/PLAN.md §A3's cursor row exactly as written — binary
name `cursor-agent`, prompt-prefix injection (no system-prompt hook, so the rendered role body is
prefixed onto the brief with `# Task`), the deny list turned into a `## Hard rules` prompt section
(cursor has no native per-command deny flag), and the `-p --output-format json ... --workspace <cwd>`
argv/permission table — with zero live confirmation. `tests/fixtures/cursor/*.json` are fabricated
from the plan's own guessed field names (`result`/`session_id`/`usage`/`is_error`). This is the one
M3 backend that stays exactly as unconfirmed as the original plan already flagged it
("cursor validated by a teammate who has it") — nothing here upgrades that status.

One deliberate deviation from the plan's table landed in review: ReadOnly passes `-f` rather than
`--mode ask`, and states the no-edit rule in the prompt instead. See "M3 review fixes" below for
why, and treat it as the first thing the teammate validation should check.

## OpencodeSync: agent + command files, verified against a real install (2026-09-18, issue #4/M3)

opencode ships its own first-party "Customizing opencode" reference doc *inside the binary itself*
(readable with `strings` on the unstripped executable — see NOTES.md "The opencode backend" for how
that binary was obtained) — an authoritative source better than public docs for exactly this kind of
detail, and it settled several things the original plan only guessed at:

- **Commands, not skills, are the slash-command mechanism.** opencode has both `.opencode/skill(s)/
  <name>/SKILL.md` (auto-surfaced reference material the model may or may not read, matching Claude
  Code's own skill semantics) and `.opencode/command/<name>.md` (a literal `/name` slash command,
  frontmatter `description`/`agent`/`model`/`variant` + a body template with `$ARGUMENTS`). Only the
  second one makes `/claustrum` an actual typeable command, so `OpencodeSync.WriteCommand` writes
  `.opencode/command/claustrum.md`, reusing the exact same shared body
  (`roles/_shared/claustrum-skill.md`) ClaudeSync's own `SKILL.md` uses — the interview and
  delegation steps are harness-neutral by construction.
- **Project agents**: `.opencode/agent/<name>.md` (or `.opencode/agents/`), global:
  `~/.config/opencode/agent(s)/<name>.md` (NOT `~/.opencode/`). Allowed frontmatter fields:
  `name, model, variant, description, mode, hidden, color, steps, options, permission, disable,
  temperature, top_p`; the file body becomes the agent's prompt. `model` always carries a provider
  prefix (`"provider/model-id"`), confirmed by the same doc's own shape notes.
- **Verified live, not just read**: synced `.opencode/agent/builder.md` (+ `-xhigh`/`-max` stubs) and
  `.opencode/command/claustrum.md` were written into a real temp repo, then `opencode agent list`
  (against the real opencode-ai 1.18.31 install) printed `builder (subagent)`, `builder-xhigh
  (subagent)`, `builder-max (subagent)` — proof the frontmatter shape is genuinely accepted by
  opencode's own strict config validation ("opencode hard-fails on invalid config"), not just
  plausible-looking. The command file could not be verified the same way (no `commands list`
  equivalent was found), so it rests on the same authoritative source, one notch less confirmed than
  the agent files.
- **One inference, not directly confirmed**: the doc's condensed examples never show `---` YAML
  frontmatter delimiters (just `key: value` lines running straight into the body), which is almost
  certainly the doc's own formatting shorthand rather than the real file syntax — `---`-delimited
  frontmatter is what every other tool here uses (Claude Code's own agent files included) and is what
  `WriteAgent`/`WriteCommand` emit. If a real sync round-trip ever shows opencode misparsing the
  frontmatter, this is the first place to check.
- **Model class -> concrete id mapping** (`OpencodeModelFor`) only uses the two model ids
  docs/PLAN.md itself ever actually names (`openrouter/deepseek/deepseek-v4-pro` and `-flash`) rather
  than inventing a third, unconfirmed id for `standard-coding`.
- **Deliberately out of scope**: registering the claustrum MCP server in `opencode.json`'s own `mcp`
  key (opencode has one, confirmed live in the same reference doc) — that merge needs the same
  idempotency/foreign-key care `McpConfigSync` gave `.mcp.json`, and deserves its own dedicated pass
  rather than being bolted onto this one.
- **Duplication accepted for now**: `OpencodeSync`'s marker/idempotency machinery
  (`WriteGenerated`/`ComputeSha256`/`HasMarker`/manifest-free by design) is a near-duplicate of
  `ClaudeSync`'s own. With only two concrete Sync classes so far the right shared shape isn't obvious
  yet (`ClaudeSync`'s five-out-parameter methods are already a smell) — extracting it now would be
  guessing from two data points; the plan is to do that once Cursor/CopilotSync exist too.

## CopilotSync: agent + skill files, verified against a real install (2026-09-18, issue #4/M3)

*The frontmatter and `~/.copilot/agents` caveats below are superseded 2026-09-22 by "The copilot
backend, validated against a real install": both are measured now, and the frontmatter it wrote was
silently failing to load.*

`.github/agents/<role>.agent.md` (+ tier stubs) and `.github/skills/claustrum/SKILL.md`, checked
against the same real `@github/copilot` 1.0.86 install as the copilot backend.

- **No slash-command mechanism exists in Copilot CLI** (confirmed by its full `--help`: no `command`
  subcommand, nothing resembling opencode's `.opencode/command/`). Its only reusable-instruction
  mechanism is skills (`copilot skill list`/`add`/`enable`), which are auto-surfaced by relevance —
  "Use when the user mentions..." is the *built-in* skills' own phrasing — not typed as `/name`. So
  unlike Claude Code and opencode, `/claustrum` cannot be made a literal typeable command on this
  harness; `CopilotSync.WriteSkill`'s description front-loads trigger phrasing instead, and this is a
  real, confirmed limitation of the harness, not a gap in the implementation.
- **Verified live**: a real `.github/skills/claustrum/SKILL.md` (`---`-delimited `name`/`description`
  frontmatter, same shared body as every other harness's own `/claustrum`) was written into a temp
  repo and `copilot skill list` printed it under "Project skills" with its exact description — no
  authentication needed for this check, and it round-tripped byte-for-byte. This is the single
  strongest live confirmation across all four non-claude backends/syncs, because it uses the *exact*
  file this code writes, not an analogous probe.
- **`.github/agents/*.agent.md` frontmatter stayed unconfirmed** (same caveat as the copilot backend's
  own ephemeral agent files) — no authenticated session was reachable to check whether Copilot
  actually loads a persisted project agent file the way `--add-dir`'s help text implies. `model: auto`
  is used for every role/tier (`copilot --help`'s own "use 'auto' to let Copilot pick automatically"):
  only one real model id (`gpt-5.4`, from a --help example) was ever confirmed, nowhere near enough to
  build a tier catalog, so no id was invented the way ClaudeSync's/OpencodeSync's model mappings are.
- Personal/global skill location (`~/.copilot/skills/`) is directly confirmed by `copilot skill
  --help`'s own text; the personal *agent* location (`~/.copilot/agents/`, used for `--global`) is an
  unconfirmed extrapolation from that same convention.

`sync --only claude,opencode,copilot` (any comma-combination) all work through the same
`SyncCommand.MergeResults`; cursor still has no Sync class (fixture-only backend, matches NOTES.md
"The cursor backend") — superseded by CursorSync (2026-09-22, #25): `cursor` is a fourth `--only`
value, see "CursorSync: agents, skill and mcp.json, doc-confirmed but never round-tripped".

## claustrum init (2026-09-18, issue #4/M3)

docs/PLAN.md §A5/§D5's `init` verb: scaffolds `.claustrum/{casts,briefs,worktrees}`, writes
`claustrum.json` with the two model aliases the plan itself names (`frontier-coding -> claude:opus`,
`cheap-coding -> opencode:openrouter/deepseek/deepseek-v4-flash`) if one doesn't already exist, appends
`.claustrum/worktrees/`/`.claustrum/briefs/` to `.gitignore`, syncs the harnesses this repo already
uses (or every supported one with `--all`), and appends a short pointer to an existing `AGENTS.md` —
never creating one, and never touching `CLAUDE.md` at all, exactly as specified.

- `claustrum.json` is built by hand with `Utf8JsonWriter` rather than serialized through
  `ClaustrumJsonContext.Default.ConfigDocument`: that shared context also emits `RunResult`'s
  machine-readable `--json` one-liner, whose explicit `null` fields (e.g. `"error":null`) are part of
  the documented output shape, so serializing the *whole* `ConfigDocument` through it would litter
  this hand-editable config file with `"roles": null, "backends": null, ...` for every field `init`
  doesn't set.
- **"claude" is always synced**, `--all` or not, even in a repo with no `.claude/` directory: it's the
  only harness whose `Sync` also merges the `claustrum` MCP server into `.mcp.json`/`.vscode/mcp.json`
  (`McpConfigSync` is `internal` to `Claustrum.Roles`, wired only through `ClaudeSync.Sync` — see
  `OpencodeSync`'s own doc comment on why that merge wasn't generalized in this pass), and its agent
  files are harmless to have even in a repo that hasn't adopted Claude Code. opencode/copilot are
  detected from `opencode.json`/`.opencode/` and `.github/` respectively; cursor is detected
  (`.cursor/`) but only reported, never synced (no `CursorSync` exists) — superseded by CursorSync
  (2026-09-22, #25): a detected `.cursor/` is now synced like the rest.
- Idempotent by construction, same as `sync` itself: reruns skip an existing `claustrum.json`, skip a
  `.gitignore` that already has the entries, skip an `AGENTS.md` that already has the pointer
  (checked by the `## Claustrum delegation` heading), and each harness's own `Sync` already handles
  its own marker-based idempotency.
- Verified live end to end (not just unit-tested): ran against a real temp repo with a hand-written
  `AGENTS.md` and a `.github/` directory — correctly detected and synced claude+copilot, wrote a clean
  two-key `claustrum.json`, appended the AGENTS.md pointer once, and a second `init` run reported
  everything already up to date with zero new writes.

## doctor --probe (2026-09-18, issue #4/M3): auth/mcp/os checks, the real probe call deferred

docs/PLAN.md §B6 lists five checks: `binary` · `auth` · `probe` · `mcp` · `os`. Bare `doctor` already
covered `binary` (M1) and the merged-config dump; `--probe` now adds three of the remaining four:

- **`auth`**: env-var presence only ("value never printed" — only presence is reported), using this
  repo's own already-confirmed variable names (`EnvAllowList.cs`'s prefixes, and copilot's documented
  `COPILOT_GITHUB_TOKEN`/`GH_TOKEN`/`GITHUB_TOKEN` precedence from NOTES.md "The copilot backend").
  Deliberately does **not** check any backend's login-file path: none of the four backends' actual
  credential-storage location was independently confirmed during this work (opencode's and copilot's
  own CLI *behavior* was verified live, not where they cache a token) and a wrong guess would report
  "not set" for someone who is, in fact, logged in — worse than not checking at all.
- **`mcp`**: reads `.mcp.json`/`.vscode/mcp.json` (JSONC-tolerant, same `CommentHandling.Skip` +
  `AllowTrailingCommas` McpConfigSync's own `ParseExisting` uses) and reports whether each registers
  a `claustrum` entry — read-only, `sync` remains the only thing that writes these files.
- **`os`**: generalizes the plan's own example ("warns when a backend resolved from WSL is a
  `/mnt/c/...` Windows exe") to any binary-path/cwd mismatch across the `/mnt/` boundary.
- **`probe` itself — the actual "1-token reply OK, cost shown" round trip — is not implemented.**
  *(Implemented 2026-09-21, issue #12 — see "doctor --probe really calls a backend now" below; the
  paragraph that follows is the receipt for why it was deferred.)*
  It needs a real, authenticated call against whichever backend is being checked, which (a) this
  environment cannot exercise for any of the five backends (no working credential for any provider
  was available anywhere in this session) and (b) genuinely spends the user's own money/quota, which
  is not something to wire up speculatively and leave untested. Left as a known, named gap rather than
  a fabricated "always succeeds" or "always fails" placeholder.

## M3 review fixes (2026-09-19, issue #4/M3)

Fifteen findings from the review of PR #8, plus the red Windows CI leg. The four that changed a
documented decision rather than just the code:

**`dotnet format` needs `end_of_line` spelled out, or Windows disagrees with `.gitattributes`.**
`.gitattributes` says `* text=auto eol=lf`, so every checkout is LF — but `.editorconfig` said
nothing about line endings, and `dotnet format` then takes the *platform* default. On
windows-latest that is CRLF, so the formatter rewrites the endings of any line it normalises and
`--verify-no-changes` fails. It only ever surfaced on four lines (`RunResult.cs`'s new record
parameters, where comment trivia inside a parameter list makes the formatter rewrite that region);
every other line was left alone, which is why ubuntu stayed green and this looked like a
content problem rather than a settings one. `[*] end_of_line = lf` (plus `crlf` for `*.ps1`/`*.cmd`,
mirroring `.gitattributes`) is the fix. Measured on SDK 10.0.401, run 35365332033.

**A `shell` permission level now exists, between `readonly` and `edit`.** `ui-reviewer` shipped as
`edit+shell` while its own ROLE.md says "You never modify code" — not carelessness: `readonly` maps
to Claude's `--allowedTools Read,Glob,Grep,Bash(git …)`, an allow-list that also shuts out the
Browser MCP tool the role requires and any dev-server command, so the role was unusable at that
level and `edit+shell` was the only rung left. The missing rung is "read the tree, run commands,
change nothing": `plan` mode plus `--disallowedTools Edit,Write,NotebookEdit`, which leaves MCP
tools reachable because it names only built-ins. Mapped for all four backends; docs/PLAN.md §A3's
permission table and §A5's `--permission` grammar updated with it.

**cursor's ReadOnly no longer uses `--mode ask`.** docs/PLAN.md §A3's cursor column says
`--mode ask` (no `-f`), but `-p` is headless and ProcessRunner closes the child's stdin, so an
approval prompt is a guaranteed stall until `--timeout` kills the run — and readonly is the level
the most likely cursor role (code-reviewer) uses. Same deviation, for the same reason, as the one
`CopilotBackend` already documents for its own row. Nothing is given up: cursor has no native deny
mechanism at *any* level, which is why the plan already routes its deny list through the prompt and
has `doctor` mark it advisory — so the read-only rule goes there too. Still unverified against a
real `cursor-agent`; it remains the one backend awaiting a teammate's validation.

**A worktree left by a run that never finished used to be uncleanable.** `DelegateEngine` created
the worktree and branch before `Runner`'s own gates ran (`ValidateTimeout`, the blind gate), and
nothing removed them when the run never reached a `result.json` — which is precisely the signal
`jobs clean` waits for, so the orphan was permanent and its `claustrum/<job>` branch accumulated.
Two halves to the fix: the isolated path now undoes its own worktree *and branch* on any failure
(`JobWorktree.TryRemoveAbandonedAsync`), and `jobs clean` additionally treats a worktree whose job
directory is gone entirely as cleanable — the hard-kill case the first half cannot cover. `clean`
also no longer aborts the whole sweep on the first directory git refuses to remove.

Smaller, each with a regression test: opencode's own `type:"error"` event now marks the run failed
regardless of exit code; the `api` backend's curl config (which holds the API key in clear text) is
created owner-only and curl is spawned with `-q` so `~/.curlrc` cannot redirect the response;
`claustrum init` ignores `.claustrum/locks/` as well as `worktrees/`, and adds only the lines an
older `.gitignore` is missing; job ids carry 32 bits of entropy and claim their directory with an
atomic `CreateNew`, since M3 is the first thing to create them concurrently; `RoleConcurrencyGate`
keys its slot pool per cast (§D4 says per cast, not per role) and gives up with a named
`TimeoutException` instead of polling forever; `cursor` refuses an over-long prompt by name rather
than failing inside `execve`; the cast questionnaire finally asks for `max_parallel`, which had no
way in short of hand-editing the cast JSON; `## Access` is in the shared `/claustrum` skill, so the
brief ui-reviewer is told to read can actually be written; and ClaudeSync/OpencodeSync/CopilotSync's
three verbatim copies of the marker machinery are now one `SyncWriter` + `SyncAccumulator` — the
extraction OpencodeSync's own comment deferred until "CopilotSync exists too".

## Development moved off WSL to native Windows + native Linux (2026-09-19)

Until now the Linux half of "must work on Windows and Linux" was WSL, over a `/mnt/d` view of the
same Windows clone — hence `AGENTS.md`'s separate-output-tree flag (one `obj/` reached from two path
styles) and a scattering of acceptance criteria phrased as "green in WSL". Both OSes now have their
own native clone, which is also what CI has always actually run (`windows-latest` + `ubuntu-latest`),
so the criteria and the build notes were saying something narrower than the gate they stand for.

Realigned: `docs/PLAN.md`'s owner decisions, machine facts, M0 and M3 acceptance rows, `AGENTS.md`'s
build section, and issues #4/#10. "Green in WSL for every installed backend" became "`smoke.sh` green
on Linux and `smoke.ps1` green on Windows" — the same bar, stated as the two platforms rather than
one person's route to one of them.

**What did NOT change, and must not be mistaken for stale:** WSL remains a first-class way to *run*
Claustrum, and everything that exists for those users stays exactly as it is — the §A4 path policy
(never translate `D:\` ↔ `/mnt/d`; a Windows binary spawns Windows harnesses, a Linux binary spawns
Linux ones), `doctor --probe`'s `os` check warning when a backend resolved under WSL is a `/mnt/c/…`
Windows exe, and the path-separator-agnostic assertions in ConfigTests/McpConfigSyncTests. The
measured WSL datapoints in this file (the 2.6s git-stdin timing, the sync-manifest portability
finding) are dated observations and stay as written. The change is about how *we* build, not about
what Claustrum supports.

## Tree budget accounting is a file ledger (2026-09-21, issue #9/M3)

`docs/PLAN.md` §D4's second sentence — "`budget_usd` is enforced across the job tree: a child that
would exceed the remaining budget is refused with status `BudgetExceeded`" — was the last unbuilt
half of M3. Until now `ResolvedRun.BudgetUsd` reached the backend as `--max-budget-usd` and nothing
else: `RunStatus.BudgetExceeded` and its exit-5 row in `RunCommand.ExitCodeFor` were the only
references to the concept in the repo, so N children of one cast could each spend the *whole* cast
budget.

**A tree exists only when `CLAUSTRUM_PARENT_JOB` says so.** §D2/§D3 already reserve that variable to
"link child jobs to the coordinate job", so it is also the tree's identity here: trimmed and
non-empty, its value *is* the tree id (`BudgetLedger.TreeIdFor`). No variable ⇒ no tree ⇒ behaviour
is exactly what it was before this slice — the per-run cap `--budget ?? cast budget_usd ??
defaults.budget_usd`, and no cap at all for a cast that says `budget_usd: null`. Measured
2026-09-21 on a fresh home: no tree ⇒ `success`, the explicit `--budget 0.10` reaches `request.json`
unchanged, no warnings, and **no `budget/` directory is created at all**. The value is never checked
against the job store: a tree is an accounting bucket, not a job that has to exist, which is what
lets a *host* architect (§D3's other mode, where no `coordinate` job exists at all) export one by
hand and get the same accounting.

**The total has to survive across processes**, for the reason `RoleConcurrencyGate` already exists:
a spawned architect fans children out as separate `claustrum run` CLI processes, so an in-memory sum
in `JobManager` would cap nothing. Hence a ledger on disk, deliberately in the same shape as the
gate's slot files — `JobDirectory.ResolveHome` was extracted from `ResolveRoot` so that `jobs/` and
`budget/` hang off one root and `CLAUSTRUM_HOME` relocates both together (a test that isolates one
and not the other would be worse than no isolation).

```
<claustrum home>/budget/<sanitized tree id>/
  .lock                 # exclusive-open mutex, never deleted
  <jobId>.json          # one BudgetLedgerEntry per job
  <jobId>.live          # held FileShare.None while that job runs; deleted when it completes
```
```json
{"job_id":"20260921-160924-6e3a9f88","role":"builder","cap":0.10,"cost":0.10,
 "started_at":"2026-09-21T16:09:24.4730809+00:00","finished_at":"2026-09-21T16:09:24.4733942+00:00",
 "abandoned":false}
```

`BudgetLedgerEntry` goes through `ClaustrumJsonContext` like every other DTO (AGENTS.md), so the
files are snake_case and the AOT publish stays at zero trim warnings. `cap` is the slice admission
granted — and what the job *reserves* while it is still live; `cost` is what it was finally charged
and stays `null` until it finishes. `abandoned` is additive and defaults to `false`, so an entry
written before this revision still deserializes (measured: a hand-seeded entry with no `abandoned`
key reads back as `done`).

### The admission rule

`BudgetLedger.AdmitAsync`, entirely under the lock:

1. **Survey.** For every entry: a finished one contributes its `cost`; an unfinished one is probed by
   trying to open its `<jobId>.live` exclusively. The open *failing* means a live holder ⇒ its `cap`
   is added to `reserved`. The open *succeeding*, or no such file, means the holder is gone ⇒ the
   entry is rewritten `cost: null, abandoned: true, finished_at: now` and counts $0 from then on.
2. `remaining = treeBudget - spent - reserved`.
3. `remaining <= 0` ⇒ refused, "nothing left for role '<role>'".
4. an explicit `requestedCap > remaining` ⇒ refused, `--budget 0.50 exceeds it`.
5. otherwise `effectiveCap = floor_to_cents(min(requestedCap ?? remaining / share, remaining))`; a cap
   that floors to `$0` is refused with its own reason (see "Step 3 refuses with a reason…" below:
   the share slice names the division and the `--budget` that would get past it; an explicit cap
   that rounds away says so), and otherwise the `.live` handle is taken,
   the entry is written with `cost: null`, and the job is admitted.

`share` is `JobTreeBudget.Share` = `max(1, the role's max_parallel ?? 1)`, set by `DelegateEngine`: a
fan-out role takes a slice of what is left rather than all of it, a sequential role takes the whole
remainder. An explicit `--budget` is the caller's own ceiling and is never divided, only clamped.

The refusal message names the tree, the two sums, the budget and the remainder, because it is the
only thing the caller sees: `tree 'tree-abc': $4.90 spent + $0.00 reserved of $5.00, $0.10 remaining;
--budget 0.50 exceeds it`. A negative remainder prints as `-$0.50`, not `$-0.50` — it is a normal
state, not an anomaly (step 3's own message shows it), since a backend can overshoot the
`--max-budget-usd` it was given.

**Step 3 refuses with a reason a caller can act on, and there are three of them.** A sequential
role divides by 1, so its first child reserves the entire remainder and its second is refused while
the first still runs — the arithmetic is right, and the first cut of the message was useless (it
suggested `--budget`, which the `remaining <= 0` check never reads). Measured 2026-09-21: exhausted
with a live sibling ⇒ `…$0.00 remaining; nothing left for role 'builder' while 1 running job(s) hold
$2.00 — wait for one to finish`; exhausted alone ⇒ `…; nothing left for role 'builder'`; a share
slice that floors to zero (`$0.05` tree, share 10) ⇒ `…; the slice for role 'builder' ($0.05 / 10)
rounds to $0.00 — pass --budget (at most $0.05) to claim an explicit slice`; an explicit
`--budget 0.004` ⇒ `…; --budget 0.004 rounds to $0.00`; `--budget 0.50` over `$0.10` ⇒ `…; --budget
0.50 exceeds it`. Only the third case is one `--budget` can get past, and it is the only one that
says so.

**Step 5's clamp is what makes the cap hard per child.** `Runner` rewrites the request with the
granted cap (`request = request with { BudgetUsd = granted }`) *before* `request.json` is written, so
both the persisted request and the backend's own `--max-budget-usd` carry the slice, not what the
caller asked for. Measured through the real binary, tree seeded with $4.90 of a $5.00 budget:
`--budget 0.5` ⇒ exit 5 and `"status":"budget_exceeded"`; no `--budget` ⇒ admitted with
`"budget_usd":0.10` in `request.json`. Correspondingly, `DelegateEngine` passes only an *explicit*
`--budget` as the per-run cap once a tree is in play — the cast's number is the tree's, and handing
it to the child as well would ask the ledger "may this child spend the whole tree budget?" on every
single call.

### Reserving is what the first cut got wrong

The first cut summed only *finished* costs, so `remaining` ignored everything still in flight. Review
measurement, three concurrent children of a $2.00 cast: `A cap=2, B cap=2, C cap=2` — the tree cap
was hard per child and did nothing at all across a wave of siblings, which is the one case §D4 exists
for. The fix is the `.live` file, and it is `RoleConcurrencyGate`'s exclusive-open trick read
backwards: the gate opens a file *to claim* a slot, the ledger tries to open one *to ask whether
somebody else still holds it*. Measured 2026-09-21 with an unrelated `flock -x` holding
`sibling.live` for an entry with `cap 2.50` on a $5.00 tree: `jobs budget` reports it `running` with
`reserved $2.50`, the next admission is granted exactly $1.25 (`share 2`), and `--reset` refuses with
exit 2 naming the job. Release the handle without completing and the next admission rewrites that
entry `abandoned: true` and hands out the full $5.00.

**The probe must be instantaneous, and it is**: an exclusive open against a live holder fails at once
rather than waiting, which is what makes it safe to run inside the ledger lock. `FileNotFoundException`
is caught *before* `IOException` (it derives from it) because "no file" and "file I could open" are
the same answer — the holder is gone.

**`.live` is opened before the entry is written**, inside the same critical section, so no rival can
read an entry whose holder has not yet claimed its handle and mistake it for a dead one.
`CompleteAsync` runs the other way round: the final entry first, then the handle is closed and the
file best-effort deleted — safe, because a finished entry is never probed again.

### Cost-less backends are charged their cap

cursor and copilot report no cost at all, so their entries closed at $0 and the cap was a no-op: a
tree could run forever on backends that never bill it (review finding). `Reservation.CompleteAsync`
therefore charges `cost ?? (ran ? cap : 0)`, where `ran` is `Runner`'s "the backend process actually
came back with a `ProcessOutcome`". Measured with a stub backend that exits 0 printing
`{"result":"OK"}`: the entry closes at the granted `$0.10` and the result carries one warning,
`cost not reported by backend 'claude'; charged the granted cap $0.10 to tree 'tree-costless'` — a
caller reading `cost_usd: null` has to be told the tree was charged anyway.

⚠ The same rule charges the full cap for a `Timeout` or `Cancelled` run on a cost-less backend. That
is deliberate: the process did burn whatever it burned, and the only two alternatives were to charge
$0 (the bug above, back again through a side door) or to guess.

The paths where **nothing** ran still charge $0 — `BackendMissing`, a bad `cwd`, a `backend.Build`
throw. Measured: `--backend nonexistent` inside a tree writes `cost: 0` and leaves the remainder
untouched, so a wave of typos cannot spend a tree.

### One funnel closes the entry

Every return after admission goes through `Runner.FinishAsync`, which writes `result.json` and — only
for a job the ledger admitted — completes its reservation. Routing all of them through one place is
the point: a new `return` added later cannot forget to record, and it is also where `ran` is decided
per path. `MissingBackendResult` delegates to a shared `NoProcessResult` builder (status + message are
the only difference between it and the refusal result), so the refusal's "nothing ran" shape is not a
third copy of the same 20 fields.

⚠ Since 2026-09-22 the funnel is no longer the *only* writer of an entry:
`BudgetLedger.RecordFinishedAsync` writes one finished entry directly, with no admission, no `.live`
file and no reservation, for the one run that is deliberately not a member of the tree it pays for —
the coordinator's own architect (see "M4 follow-ups…", issue #21). It is not an exception to the
funnel rule but its complement: the funnel closes entries that were *admitted*, and this one never
was.

**Where the accounting lives, and why not `JobManager`.** The issue suggested `JobManager` "already
owns the async job tree", but it owns only the jobs *this MCP server* started; the CLI door never
touches it. Admission therefore sits in `Runner.RunCoreAsync`, the one place both doors reach, right
after the job directory exists and before anything is written or spawned — a refusal costs one job
directory with a `result.json` in it and nothing else (no `system.md`, no `request.json`, no process,
no temp files). `RunOptions.Tree` (`JobTreeBudget`) is how the tree reaches Core: call-site data,
like `BackendConfig` and `EnvPassthroughAll`, so Core still never reads a cast or an env var of its
own (NOTES.md "Backend config and env passthrough are call-site data, not RunRequest fields").

**…except for the one caller that has to spend before Runner is entered**, `DelegateEngine`'s
`max_parallel > 1` path: it cuts a branch and holds a concurrency slot first, so it calls
`AdmitAsync` itself and passes the answer in as `RunOptions.Admission`. Runner's rule is then one
line — `options.Admission ?? admit here` — so there is still exactly one admission per job and the
direct path is untouched. The slot is taken *before* the admission on purpose: a reservation must
never sit behind a gate that can hold it for the role's whole timeout, and a sibling that finishes
during that wait releases budget this child can then be granted.

**Ownership of the reservation is split at one point: `Runner`'s `await using` of it** (a brief that
trips the blind gate has entered `Runner` but not reached that line, and the engine's `catch` is what
releases the handle then). Up to there it
belongs to whoever admitted — `DelegateEngine` releases it in its own `catch` if `git worktree add`
throws, which merely closes the handle and leaves the entry for the next admission to write off as
abandoned ($0). From there on `Runner.FinishAsync` completes *and* disposes it on every path, so the
engine never completes one and the two can never double-charge. Disposing twice is harmless
(`FileStream.Dispose` is idempotent), which is what makes the split safe to state so simply.

**A ledger error at admission time is a `Failed` result, not a throw.** It is the symmetric case to
the one `CompleteAsync` already had: `TimeoutException`/`IOException`/`UnauthorizedAccessException`
around `AdmitAsync` leaves through the same funnel with `RunStatus.Failed`, the message in `Error`,
and nothing spawned. Measured by making the tree's ledger path a *file*: `failed`, exit 1, one
`result.json` in the job directory and no `request.json` beside it. The isolated path keeps that
property by *not* deciding: the same three exceptions leave it with no admission at all, and Runner —
called with the slot still held and the worktree already created — admits, fails the same way and
writes the same `Failed` result. Falling through to the direct path there would have been the cheaper
code and the wrong one: a retry that *succeeded* would have run the job in the caller's cwd, outside
both the worktree and the cap.

### The gaps this shape still accepts, deliberately

- **Until M4's `coordinate` exists, nothing in the repo hands a tree id across a process hop.**
  `CLAUSTRUM_PARENT_JOB` is read by the ledger and written by nobody: a claustrum process is a member
  only when its *own* environment carries the variable (a shell export, or `--env`/`Env` on the
  request that spawns its backend), and a member never forwards it (see the allow-list bullet
  below). So the spawned-architect topology — `claustrum run architect` whose backend fans out
  `claustrum run builder` — is **not enforced today**: the architect's run holds the tree's whole
  remainder as its reservation while its children see no tree at all and spend under the §D1 per-run
  cap. Before 2026-09-21's second remediation the same topology failed loudly (`$0.00 remaining`);
  it now fails silently in the direction that costs money, which is the honest state of a feature
  whose producer side is M4's. ⚠ Superseded 2026-09-22: `coordinate` shipped and is that producer
  (see "coordinate: a spawned architect…"); this paragraph stays as the record of what the ledger
  shipped against. The host-architect topology (the chat agent exports the variable and
  calls `claustrum run` itself) is fully enforced. ⚠ `coordinate` must pass `CLAUSTRUM_HOME` along
  with the tree id whenever it is set, or `claustrum jobs budget` reads a different ledger than the
  children write to — and `--reset` would clear the wrong one.
- **The slice decays across an overlapping wave.** `remaining / share` divides what is left *after*
  live siblings are subtracted, so siblings admitted back to back on a $5.00 tree with `share 2` get
  $2.50 and then $1.25, not $2.50 twice (both numbers measured). It is monotone and can never
  over-commit, which is the property that matters; "equal slices" only holds for the first admission
  of a wave. Dividing by `share` before subtracting reservations would over-commit instead, and
  nothing at admission time knows how many siblings are actually coming.
- **A holder that closes its handle and completes anyway wins.** If a sibling has already rewritten
  the entry as `abandoned` (worth $0) and the real holder then calls `CompleteAsync`, the entry is
  reopened with its true cost and `abandoned: false` — a real completion outranks a guess, at the
  price of the sibling having decided on a stale $0. In `Runner` this cannot happen (Complete always
  precedes Dispose); it is reachable only by a caller that drops the reservation by hand.
- **An abandoned job's `.live` file is left on disk.** It is empty, its entry is finished so nobody
  probes it again, and deleting a file while holding an open handle to it is not portable. `jobs
  budget --reset` is the broom.
- **A `CompleteAsync` that genuinely cannot write** (lock timeout, read-only mount) does not throw
  over an already-finished run — NOTES.md "Runner always yields a result after the process ran" — but
  it does not vanish either: the failure rides out as a warning on the `RunResult`, because a silently
  unrecorded cost is exactly the error that overstates what is left.

### Decisions worth knowing

- **Membership in a tree is handed out by a coordinator, never forwarded by a member** — which is why
  `CLAUSTRUM_` is *not* on `EnvAllowList.prefixes` (it was, for one revision, and the list is back to
  its previous seven entries byte-for-byte). A member holds its reservation for its whole lifetime, so
  a `claustrum run` that inherited its `CLAUSTRUM_PARENT_JOB` would ask the ledger for a slice its own
  parent has already reserved: measured, a share-1 member's nested child saw `$0.00 remaining` and was
  refused. §D3's `coordinate` (M4, 2026-09-22) instead puts `CLAUSTRUM_PARENT_JOB` (and
  `CLAUSTRUM_HOME` when set) on its architect's *request env*, where caller-supplied values beat the
  allow-list, and that architect's own children inherit both from the backend's shell; the
  coordinator is not a member. ⚠ `env_passthrough: "all"` used to defeat the rule wholesale by
  copying the parent environment — since 2026-09-22 it excludes `BudgetLedger.TreeVariable`
  specifically, the one name that must never be inherited.
  ⚠ The allow-list is therefore load-bearing for `ProcessRunnerTests`' "filtered variable" marker
  again: it is named `CLAUSTRUM_TEST_SECRET_<guid>`, and it only proves filtering while no
  `CLAUSTRUM_` prefix is on the list.
- **The whole ledger API is async** (`AdmitAsync`/`CompleteAsync`/`RecordFinishedAsync`/
  `PeekRemainingAsync`/`ReadAsync`):
  `Runner` is async and the first cut blocked a pool thread on `Thread.Sleep` while polling the lock.
  The poll takes no `CancellationToken` on purpose — the wait is already bounded at 5s, and the one
  caller that must write whatever happens is the finish path, whose token has usually already fired.
  A concurrency test still has to put two admits on two threads: the lock serializes them, so what it
  observes is the *second* admission seeing the first one's reservation. ⚠ `PeekRemainingAsync` now has
  **no caller in the repo** and is kept deliberately, as the read-only remainder a *reporting* caller
  wants; its doc comment carries the trap it cost us, dated, so the next caller reads it there: a peek
  is never binding, and anything that has to decide calls `AdmitAsync`.
- **The lock is the gate's trick, and the same reasoning applies to not deleting it**: unlinking it
  while a rival races to reopen the same path lets that lock land on an orphaned inode while a third
  process opens a fresh file at the same path and believes it holds the same lock. The wait is
  bounded at 5s with a `TimeoutException` naming the directory, so one stuck holder cannot turn every
  other child of the tree into a run with no output and no end.
- **The tree id is sanitized into a directory name** the way the gate sanitizes its slot keys, and
  the sanitizer is a second copy rather than a shared helper: this slice deliberately left
  `RoleConcurrencyGate` untouched. Two ids differing only in unsafe characters therefore share one
  ledger, which is the same trade the gate already makes for cast/role names; a bare `.` or `..`
  additionally loses its dots, because it would otherwise name the `budget/` root or the home above
  it instead of a tree. Since `/` and `\` collapse to `_`, `jobs budget --reset` can never be talked
  into deleting anything outside `budget/`.
- **`claustrum jobs budget <tree> [--reset]` exists because exporting a tree id makes the ledger
  permanent.** It prints the directory, one line per entry (job id, role, cap, cost,
  `running|done|abandoned` from the same probe) and then `spent`/`reserved`; `--reset` deletes the
  tree's directory and refuses with exit 2, naming the job, while any entry is still live. The read
  path is genuinely read-only: a dead holder is *reported* abandoned without rewriting the file, which
  stays the next admission's job. The delete happens after the lock is released, because the directory
  being removed contains the lock file and Windows will not unlink a directory with an open handle in
  it; a child admitted in that gap is the race any explicit reset has.
- **A refused child in the `max_parallel > 1` path is refused before it is isolated** — and the
  decision that does it is binding, because the first attempt was not. That one peeked with
  `PeekRemainingAsync` and fell through to the direct path on `<= 0`, leaving the real admission to
  `Runner`; a sibling's reservation is released the moment it finishes, so in the window between the
  peek and `AdmitAsync` (job directory, prune, up to 5s of lock polling) the remainder climbed back and
  the job was admitted — and then ran **directly in `request.Cwd`, concurrently with isolated siblings
  and outside the per-cast cap** (reproduced with a FIFO `--file` to hold the window open). The peek
  also only covered `remaining <= 0`, so a `--budget` larger than the remainder still cut a
  `claustrum/<job>` branch before `Runner` refused it — and the refusal advertised that branch, since
  `isolatedResult with { Worktree, Branch }` was unconditional. Now: slot, admission, and only then
  `git worktree add`; a refusal releases the slot, writes its `result.json` against `request.Cwd`, and
  returns `worktree`/`branch` null. Measured 2026-09-21 on a cwd that is *not* a git repo (any attempt
  to isolate would have failed loudly), `max_parallel: 2` — spent tree ⇒ exit 5, `budget_exceeded`,
  `worktree`/`branch` null, **no `.claustrum/worktrees` at all**; `--budget 0.5` against a $0.10
  remainder ⇒ the same. ⚠ Unlike the peek, this path *does* create the slot file
  `.claustrum/locks/<cast>__<role>.0.lock` — it takes a slot in order to ask, then releases it — so
  "a refusal touches no lock file" is no longer true; "a refusal holds no slot and cuts no branch" is.
- **A refused job that did get isolated is cleaned the normal way.** Only one route still leads there
  — the ledger error above, where the engine isolates without an admission and `Runner` refuses under
  the slot — but the cleanup is the same as it always was: a refusal is a *returned* result with a
  `result.json` on disk, not a throw, so `JobWorktree.TryRemoveAbandonedAsync` (which exists for
  throws) does not fire and `jobs clean` — which treats `result.json` as "finished" — removes the
  worktree and keeps the branch, exactly as it does for a `backend_missing` job.
- **Nothing was needed for MCP.** `RunStatus` already serializes snake_case, so `delegate` and
  `job_result` return `"status":"budget_exceeded"` from the same `DelegateEngine`; only the CLI has
  an exit code to map, and `RunCommand.ExitCodeFor` already mapped it to 5.
- **The granted cap is floored to whole cents.** `remaining / share` is an exact decimal — a $2.00
  tree split three ways gave `0.6666666666666666666666666667`, and that string reached
  `--max-budget-usd`, `request.json` and the ledger's `cap` verbatim while `jobs budget` printed
  `$0.66` beside it. `Math.Floor(x * 100) / 100` makes the stored number the printed one; *down*,
  because rounding up is the only direction that can over-grant. The two prices of that: a cap that
  floors to `$0` is refused with step 3's message (a sub-cent slice buys nothing, and a `$0`
  `--max-budget-usd` would be a lie either way), and an explicit `--budget 0.125` is granted `0.12`
  — measured through the real binary, `request.json` `"budget_usd":0.12` and the entry's `cap` `0.12`.

## The claustrum MCP server is registered in opencode.json too (2026-09-21, issue #15/M3)

`OpencodeSync` wrote only `.opencode/agent/*.md` + `.opencode/command/claustrum.md`; the MCP server
that makes `delegate` available inside an opencode session had to be registered by hand. It now
merges a `claustrum` entry into the config's own top-level `mcp` key, through the *same*
`McpConfigSync` that already handles `.mcp.json`/`.vscode/mcp.json` — so the idempotency and
foreign-key rules are one implementation, not two that drift.

**Documented target shape** (opencode.ai/docs/mcp-servers, checked 2026-09-21):

```json
{ "$schema": "https://opencode.ai/config.json",
  "mcp": { "claustrum": { "type": "local", "command": ["claustrum", "mcp"] } } }
```

`command` is an **array** here, unlike the `command` + `args` split `.mcp.json` and
`.vscode/mcp.json` use — the one real shape difference between the two sides. The optional
`enabled`/`environment`/`timeout`/`cwd` fields are deliberately omitted so opencode's own defaults
apply.

**Three decisions the shape forced:**

- **`$schema` only on creation.** A file created from nothing gets `$schema` as its first property
  (it is what opencode's docs show, and opencode's editor tooling keys off it); a config a human
  already has is never given one, and an existing one is never rewritten. Implemented as
  `McpConfigTarget.RootOnCreate`, which seeds the root object only on the `!File.Exists` path.
- **`opencode.jsonc` is targeted only when `opencode.json` is absent.** opencode reads either name.
  Writing back through `JsonNode` drops comments (the trade-off `McpConfigSync` already documents for
  `.vscode/mcp.json`), so preferring `.json` means a repo with neither gets the documented plain-JSON
  name, and a repo that deliberately chose JSONC is not given a second, shadowing config file.
- **`--global` never touches it.** `opencode.json` is a repo-root file, not one of docs/PLAN.md §B4's
  `--global` targets (agent directories, the desktop app's own config) — the same rule ClaudeSync
  applies to `.mcp.json`, and the same reason the manifest is skipped there too.

### Two refactors this needed, and why they are not incidental

**`McpConfigSync` now merges one harness-declared target, not two hardcoded claude ones.** It takes a
`McpConfigTarget(Harness, Path, SectionKey, Entry, RootOnCreate)` and the `SyncAccumulator` the
harnesses already thread around, instead of the five parallel out-lists it had — which is exactly the
smell `SyncAccumulator`'s own doc comment says it was created to end (it had been copied into
`OpencodeSync` and `CopilotSync` before that extraction; `McpConfigSync` was the last holdout). The
claude entries moved to `ClaudeSync.MergeMcpConfigs`, next to the harness that owns them: where the
file lives and what the entry looks like is precisely what differs per harness, everything else is
shared. The manifest record's harness field is now the target's, so an `opencode.json` entry is
attributed to `opencode` rather than to `claude`.

**`ReadManifest`/`UpdateManifest` moved out of `ClaudeSync` into `SyncManifestStore`.** Two harnesses
now both write `.claustrum/sync-manifest.json` in a single `sync --only claude,opencode` run.
`Update` already merged into what was on disk keyed by path rather than replacing the file, which is
what makes that safe — the second harness's write preserves the first's entries. Verified live: one
run of `sync --only claude,opencode --roles builder` produces a manifest holding all eleven paths
(four `.claude/…`, `.mcp.json`, `.vscode/mcp.json`, four `.opencode/…`, `opencode.json`), and the
rerun reports every one of them skipped.

A side effect worth knowing: `sync --only opencode` now creates `.claustrum/sync-manifest.json` where
before it created nothing, and records opencode's *agent and command* files in it as well — those
were previously written with no manifest trace at all, despite `SyncManifest`'s doc comment claiming
it holds "every file the last `sync` run wrote, across roles/harnesses". `CopilotSync` still writes
no manifest; it has no JSON target that needs one, so it was left alone.

## doctor --probe really calls a backend now (2026-09-21, issue #12/M3)

docs/PLAN.md §B6's fourth check — "`probe` (1-token 'reply OK' call, cost shown)" — was the one
bullet PR #8 left out ("doctor --probe (2026-09-18, issue #4/M3)" above says why: no working
provider credential was reachable then). It is now implemented in `src/Claustrum/Cli/DoctorProbe.cs`,
wired into `backends doctor --probe` only. The MCP `doctor` tool (`ClaustrumTools.DoctorAsync`) is
deliberately untouched: no MCP tool may spend the user's money without a `--probe` typed by hand.

**The probe is a real role run, not a bespoke HTTP call.** It goes through the same
`Config.Resolve` → `Runner.RunAsync` pipeline every other run uses, so whatever `claustrum.json`,
`backends.<name>.path` and `defaults.env_passthrough` say about a backend is exactly what the probe
exercises. A hand-rolled call would test a code path no real run takes — the failure mode worth
catching here is "this machine's configured backend cannot reach its provider", not "the network is
up". Consequences of reusing the pipeline, all deliberate:

- **`ReportSchema: ""`** makes `ResolvedRole.HasReport` false, so `Runner.AppendReportTrailer` adds
  nothing and the brief stays the single sentence. A probe that demanded a ```claustrum-report fence
  would cost several hundred output tokens instead of one.
- **A `Directory.CreateTempSubdirectory("claustrum-probe-")` cwd**, deleted in `finally`. `Runner`
  snapshots its cwd before and after every run; pointing the probe at the user's repo would hash a
  whole worktree twice to learn nothing. The temp dir is not a git repo, so `WorktreeSnapshot` takes
  its file-scan branch over an empty directory.
- **`BudgetUsd: 0.50` (was `0.05` for a few hours — see "The cap is $0.50, not $0.05" below), `Timeout: 120s`,
  `Effort: "high"`, `Permission: "readonly"`.** The cap is per
  backend and is passed to the backend's own budget flag where it has one (`claude
  --max-budget-usd`). It is a guard against a backend that ignores the brief and starts working, not
  an estimate — though "orders of magnitude under it" turned out false the first time it ran: the
  reply is tiny, the cold-cache prompt caching is not (measured $0.12; see "The cap is $0.50" below).
- **The job is a normal job** under `~/.claustrum/jobs/<id>/` with `system.md`, `request.json`,
  `result.json` and the stdout log — which is what makes the failure lines able to point at a log
  path worth opening.

**Cheapest alias first, and only a configured alias.** `SelectModelAlias` walks
`["fast", "cheap-coding", "standard-coding", "frontier-coding", "frontier-reasoning"]` over
`config.Merged.Models` and takes the first whose `ResolveModelBackend` equals the backend being
checked. Two traps are baked into that loop:

- **The `models.ContainsKey(alias)` guard is load-bearing.** `Config.ResolveModel` falls through to
  `SplitBackendModel` for anything it does not find in `Models`, and a bare word with no colon
  splits to `("claude", word)`. Without the guard, `"fast"` would "resolve" to backend `claude` even
  in a config that defines no aliases at all — every backend would then probe claude's model name.
- **A `ConfigException` from a cyclic or too-deep alias is swallowed per alias.** The merged-config
  dump printed by the same command already shows the broken key; a diagnostic command that dies on
  the thing it is diagnosing is worse than one that reports "no alias".

With no `claustrum.json` at all, the built-in defaults map every class to `claude`, so on a stock
machine `claude` is the only backend that probes and every other installed backend prints
`skipped (no model alias in claustrum.json resolves to this backend; add e.g. "fast": "<name>:<model>")`.
Measured 2026-09-21 on the owner's Fedora box: `claude` and `cursor` and `api`(curl) all report
`found: True`, and a bare `--probe` makes exactly **one** paid call — `cursor` takes the no-alias
skip, `api` the "neither OPENROUTER_API_KEY nor ANTHROPIC_API_KEY is set" skip.

**Four gates before any money is spent, in this order:** `CLAUSTRUM_SKIP_PROBE`, then
`doctor.Found`, then `doctor.Problems` non-empty (its first problem is printed as the skip reason),
then the alias. Ordering the flag first means the reason reported on the owner's box is his own
skip, while CI — where no backend is installed — still reports `binary not found`.

### CLAUSTRUM_SKIP_PROBE exists because `--probe` is now inside the test suite

`tests/Claustrum.Tests/Cli/CliEndToEndTests.cs` spawns the real built binary with
`backends doctor --probe` in four tests that only assert on the free `auth:`/`os:`/`mcp:` lines.
Before this change those were free; after it, on any machine with a backend logged in, each one
would make a real paid call inside `dotnet test` — and a network round trip inside that test's 60s
process timeout is a flakiness source on top of the cost. `CLAUSTRUM_SKIP_PROBE=1` (or `true`, case
insensitive; anything else, including empty, probes for real) turns every probe into
`skipped (CLAUSTRUM_SKIP_PROBE set)` and replaces the pre-loop banner, so the banner never promises
a paid request it will not make.

It is read straight from `IPlatform.GetEnvironmentVariable` in `DoctorProbe.IsSkipped`, **not**
added to `Config.ReadEnvLayer`. It is a CLI escape hatch, not a config key: it has no
`claustrum.json` counterpart, so it has no winning layer to show in the `merged config:` dump, and
putting it there would invent one. `CLAUSTRUM_HOME` is the precedent for a `CLAUSTRUM_*` variable
read outside the merged layer.

Rejected alternatives: blanking `PATH` in the test harness (a fifth backend or a resolver change
silently re-enables paid calls, and an empty `PATH` on the Windows runner is a gamble), and
`CLAUSTRUM_BUDGET_USD=0` (muddles budget semantics — "no money" would have to mean "no call").

### "no credential" vs "failed" is a text heuristic, and says so

The issue asks the probe to "degrade to a clear 'no credential' line rather than an error for
backends it cannot reach". No backend reports "you are not authenticated" in a machine-readable
field — `RunResult` carries only `Error`/`FinalMessage` text — so `LooksLikeMissingCredential`
matches `auth`, `login`, `unauthorized`, `401`, `403`, `api key`, `credential`, `token`
case-insensitively across both. This is loose on purpose and safe in both directions: a false
positive still prints the backend's own first error line and the log path, and a false negative
prints the same text under `failed (...)`. The word `token` is the widest of the seven (a
token-limit error would read as a credential problem) and is the first one to drop if that shows up
in practice. Nothing here is a substitute for the `auth:` line, which reports env-var presence only
and never a value.

**The cap is $0.50, not $0.05 — measured (2026-09-21, issue #12).** The first real
`claustrum backends doctor claude --probe` never got an answer: on Claude Code 2.1.278 the one-word
round trip cost **$0.1200704** and `claude` killed it at its own flag
(`subtype: "error_max_budget_usd"`, `terminal_reason: "budget_exhausted"`,
`errors: ["Reached maximum budget ($0.05)"]`). Two tokens of conversation (2 in, 4 out) but a cold
cache: 28 987 cache-creation tokens for the system prompt plus the tool definitions, which is what
gets billed and what no "1-token call" estimate accounts for. `ProbeBudgetUsd` is therefore `0.50m`,
and the banner now interpolates the constant instead of repeating the number, so the next move
cannot leave a stale string behind. What did **not** change is what the cap is *for*: a guard against
a backend that ignores the brief and starts working, not an estimate of the round trip — a probe that
actually answers still costs a few cents (the recorded success is $0.0384621), and the tool-definition
surface, not the reply, is what sets the floor. The same run exposed two defects one level down, both
fixed with it: `ClaudeBackend` read the final message only from `result`, which this document does not
carry at all, so the probe printed `failed (no error message)` over a perfectly explicit error — it
now falls back to the `errors` array joined with `; `, then to an `error_*` `subtype`; and the non-git
`ScanFiles` fallback threw `UnauthorizedAccessException` out of the *after* snapshot when the probe's
temp cwd held an unreadable directory, failing a run that had already succeeded — it now walks
directories itself and skips what it cannot read, the same trade the "unreadable file is unhashable"
note already accepted.

## The cursor backend, validated against a real install (2026-09-21, issues #13/#14)

Supersedes "The cursor backend (2026-09-18, issue #4/M3): fixture-only, as the plan already
expected". `cursor-agent 2026.09.18-9a7762b` is installed at `~/.local/bin/cursor-agent` and logged
in, so every line of docs/PLAN.md §A3's cursor row was checked against the real CLI. **10 paid agent
invocations**, all of them in throwaway `git init` repos under a scratch directory (`<tmp>` below),
always as `timeout 180 cursor-agent … < /dev/null`, never in a real checkout. Two further runs cost
nothing because the CLI refused before reaching the API.

Everything that was a guess is now measured, and three of the guesses were wrong: `usage` uses
camelCase keys, the prompt does not have to be on argv at all, and `readonly` has a native mode after
all.

- **The account is on Cursor's Free plan, so `auto` is the only model id that works** — every probe
  below therefore ran `--model auto`. `cursor-agent --model gemini-3.6-flash-low --trust -p
  --output-format json "reply with the single word PINEAPPLE"` exits **1** in 5.4s with **empty
  stdout** and one stderr line: `ActionRequiredError: Named models unavailable Free plans can only
  use Auto. Switch to Auto or upgrade plans to continue.` Identical output for `--model opus`, which
  is exactly what `claustrum run <role> --backend cursor` sends today (see the model-naming bullet).
  `cursor-agent models` lists ~230 ids (`gpt-5.4-nano-*` and `gemini-3.6-flash-minimal` are the
  cheapest named ones, `auto` is the default); nominal cheapness was moot here.

1. **Doctor — confirmed.** `cursor-agent --version` prints the bare string `2026.09.18-9a7762b`
   (exit 0), which `VersionProbe` passes through unchanged: `claustrum backends doctor cursor` →
   `found: True`, `path: /home/…/.local/bin/cursor-agent`, `version: 2026.09.18-9a7762b`, no
   problems. No code change was needed here.

2. **Headless spawn shape — the stall question answered, and it is not a stall.** In an untrusted
   directory with stdin closed, `cursor-agent -p --output-format json --workspace <tmp>/r8 "say hi"`
   returns in **~1s with exit 1**, empty stdout, and a stderr block: `⚠ Workspace Trust Required …
   To proceed, you can either: • Run 'agent' interactively to decide • Pass --trust, --yolo, or -f
   if you trust this directory`. So the trust gate is a **fast refusal, never a hang** — the M3
   review's worry ("`-p` cannot answer an approval prompt, so it stalls until `--timeout`") does not
   reproduce; cursor-agent notices stdin is not a TTY and gives up. What it *does* mean is that one
   of `--trust`/`-f`/`--yolo` is **mandatory** for every headless run, which is why `-f` is in every
   permission row below. Measured separately: `--trust` alone is enough for a read-only run (probe 6a
   returned fine without `-f`), and `-f` alone satisfies the trust gate *and* allows writes (probe 3),
   so `--trust` never has to be passed alongside `-f`.

3. **Success JSON — captured, one single-line document.** `cursor-agent -p --output-format json
   --model auto -f --workspace <tmp>/r2 "create hello.txt containing hi"` → exit 0 in 13.2s, empty
   stderr, `hello.txt` really created with `hi`, and stdout = exactly one 349-byte line, now
   `tests/fixtures/cursor/success.json`:
   `{"type":"result","subtype":"success","is_error":false,"duration_ms":8623,"duration_api_ms":8623,`
   `"result":"Created `hello.txt` with the contents `hi`.","session_id":"79f194af-…",`
   `"request_id":"b3f491c8-…","usage":{"inputTokens":9277,"outputTokens":110,"cacheReadTokens":26240,`
   `"cacheWriteTokens":0}}`. `result`, `session_id` and `is_error` were guessed right; **`usage` was
   not** — its keys are camelCase (`inputTokens`/`outputTokens`/`cacheReadTokens`/`cacheWriteTokens`),
   so the old `input_tokens` lookup silently reported no usage at all on every run. Never JSONL,
   never several documents, in any of the ten captures: `Parse` keeps parsing stdout as one document.
   **There is no cost field anywhere** (and `--help` lists no budget flag), so `cost_usd` is null by
   measurement and `--budget` neither caps nor accounts for a cursor run — the §D4 ledger records
   nothing for a cursor child. That gap is cursor's, not Claustrum's, and it wants a decision.

4. **Error capture — there is no JSON error document to capture on this plan.** Both failure modes
   reachable here (workspace trust, named-model refusal) print human text on **stderr**, leave stdout
   **empty**, and exit 1 — the same shape `CopilotBackend` documents for its own auth failure, and
   the branch `Parse` already had (`stdout.Trim().Length == 0` → stderr as the final message,
   `IsError` from the exit code) is therefore a *measured* path now, not a defensive guess. The
   fabricated `tests/fixtures/cursor/error.json` is deleted and replaced by the real
   `tests/fixtures/cursor/named-model-refused-stderr.txt`. An `is_error: true` JSON document is still
   unobserved: nothing on a Free plan gets far enough into a session to produce one.

5. **ReadOnly mapping — plan mode is real, works headless, and is now used.** Two paid probes, both
   `-p --output-format json --model auto --mode plan -f --workspace <tmp>/r4`:
   - asked for both an edit and a shell write ("(1) create plan-edit.txt containing x; (2) run the
     shell command: echo ran > plan-shell.txt") → exit 0 in 18.1s, `result` = *"Plan mode blocks both
     of those actions. Creating a short plan that names the blocked tools and what will run after you
     confirm."*, and the directory afterwards held **neither file** (`ls -a` = `.git`, `seed.txt`).
     Capture kept as `tests/fixtures/cursor/plan-mode.json`.
   - asked to run `git log --oneline -1` and quote it → exit 0 in 17.2s, `result` ended with
     `c089c56 seed`, which is that repo's real HEAD (`cat .git/refs/heads/master` =
     `c089c56dcc903d25e2d02a8d1763e36f3f1920d9`). So **read-only commands still run in plan mode**.
   Plan mode is thus the native "read the tree, run commands, change nothing" rung, and both
   `readonly` and `shell` use it. It is behaviour, not a sandbox: the evidence cannot distinguish
   "the edit tool was withheld" from "the model declined", and a shell command can still write, so
   `readonly` keeps its prompt rule (now narrowed to "never run a command that changes anything").
   Caveat recorded rather than measured: a `shell`-level role that needs to *start* something
   (`npm run dev`) may find plan mode classifies that as unsafe — ui-reviewer, the role that would
   care, is claude-only. `--mode ask` was never tried: it would take two more paid runs to characterise
   and plan mode already covers both rungs.

   | level | argv `Build` emits (after `-p --output-format json --model X`) | prompt rule |
   |---|---|---|
   | `readonly` | `--mode plan -f --workspace <cwd>` | READ-ONLY: never run a command that changes anything |
   | `shell` | `--mode plan -f --workspace <cwd>` | — (plan mode carries it) |
   | `edit` | `-f --workspace <cwd>` | Never run a shell command |
   | `edit+shell` | `-f --workspace <cwd>` | — (deny list only) |
   | `full` | `-f --sandbox disabled --workspace <cwd>` | — (deny list only) |

   All five verified as emitted, without paying, by pointing `backends.cursor.path` at a fake
   `cursor-agent` that dumps its argv and stdin (`claustrum run builder --backend cursor --permission
   <level> …`). `--resume <id>` is appended last when a session is resumed.

6. **#14 — the prompt is off argv, through stdin.** Both mechanisms the issue names work, and stdin
   wins:
   - **stdin: confirmed.** `printf 'reply with the single word PINEAPPLE' | timeout 180 cursor-agent
     -p --output-format json --model auto -f --workspace <tmp>/r5` (no positional prompt) → exit 0 in
     9.3s, `result: "PINEAPPLE"`. So `cursor-agent -p` reads the whole prompt from stdin when argv
     carries none.
   - **workspace rules: also confirmed.** `<tmp>/r6/.cursor/rules/claustrum-test.mdc` with
     frontmatter `alwaysApply: true` and body "Begin every reply with the word PINEAPPLE", then a
     trivial `'What is 2+2? Answer in one short line.'` → `result: "PINEAPPLE 2+2 = 4."`. The CLI does
     apply `.cursor/rules/*.mdc` (input tokens jumped 9107 → 16663, so it really loads them).
   - **Why stdin, not the rules file:** a per-job rules file lands *inside the workspace under
     review*, and `ProcessSpec.TempFiles` cannot save it — `Runner` deletes temp files in its
     `finally`, i.e. **after** the after-snapshot. Measured with the fake backend writing
     `.cursor/rules/claustrum-probe.mdc` during a run: the RunResult came back with
     `changed_files: [{"path":".cursor/rules/claustrum-probe.mdc","kind":"A"}]` and the file's full
     content in `diff`. A blind code-reviewer would be handed its own role body as part of the diff it
     is reviewing. Stdin touches nothing.
   - Consequences in code: `ProcessSpec` grew `string? StdinText` (defaulted, so the other four
     backends are untouched); `ProcessRunner` writes it and then closes stdin, keeping the
     close-immediately behaviour for every spec without text (NOTES.md "MCP child stdin inheritance
     hung git" is unaffected — stdin still ends up closed, still never inherited). The write happens
     *after* `BeginOutputReadLine` (a prompt past the pipe buffer would otherwise deadlock against a
     child blocked on an undrained stdout) and *inside* the run's timeout, with
     `StandardInputEncoding` pinned to UTF-8 **without** a BOM so Windows cannot re-encode the prompt
     in a legacy codepage or prepend three bytes to it. A broken pipe (child already dead) is
     swallowed: its exit code and stderr are the better diagnosis. The 96 KB argv guard and its
     `InvalidOperationException` are **gone** — no length limit applies to stdin, and cursor has no
     documented prompt cap to replace it with. A real 6515-byte rendered builder prompt went through
     stdin intact in the end-to-end runs.

7. **Resume — confirmed, with the id the JSON returns.** `printf 'which file did you create earlier?
   reply with its name only' | timeout 180 cursor-agent -p --output-format json --model auto -f
   --workspace <tmp>/r2 --resume 79f194af-4fcb-4d3b-8201-6c9caa501e27` (the `session_id` from probe 3)
   → exit 0 in 8.5s, `result: "hello.txt"`, the same `session_id` back, and `inputTokens: 122` — the
   history is server-side, the flag really resumed that chat, and it composes with a stdin prompt.

8. **Model naming — and the default is broken for cursor.** `--model` wants cursor's own ids
   (`gpt-5.3-codex`, `claude-sonnet-5-thinking-high`, `composer-2.5`, `auto`, …; parameterised forms
   like `'claude-opus-4-8[context=1m,effort=high]'` are also accepted per `--help`). With no alias
   configured, `Config.BuiltInDefaults` maps the builder's `frontier-coding` class to `claude:opus`,
   `--backend cursor` overrides only the backend, and cursor is handed the bare id **`opus`** — which
   it rejects (on this plan with the Free-plan message; on any plan it is not a cursor id). As
   instructed, no cursor model was added to `BuiltInDefaults`. A user needs an alias, e.g.
   `{"models": {"frontier-coding": "cursor:auto"}}` or a named one — `{"models": {"fast":
   "cursor:composer-2.5"}}` then `claustrum run builder --model fast`. Worth considering: have
   `claustrum init`'s template mention it, since `--backend cursor` alone cannot work today.
   Related: cursor has **no effort flag** — reasoning effort is part of the model id (`…-high`,
   `…-xhigh`) or a bracket override (`'claude-opus-4-8[effort=high]'`), so a role's `effort` is
   silently ignored on this backend, exactly as it already was before this pass.

   ⚠ **`scripts/smoke.sh` would have FAILed its cursor row on this machine** when this was measured:
   it gave every installed builder-harness backend a paid `run builder … --budget 0.5` with no
   `--model` (only `claude` got an explicit `sonnet`), so cursor was handed `opus`. Closed the same
   day by issue #10's remediation: each backend's smoke model now comes from
   `CLAUSTRUM_SMOKE_MODEL_<NAME>` (claude defaults to `sonnet`; unset ⇒ the row SKIPs with the
   variable to set), so a machine with cursor installed runs its row only when told which model —
   here `CLAUSTRUM_SMOKE_MODEL_CURSOR=auto`.

9. **Roles — nothing to add.** `builder`, `code-reviewer` and `tester` already list `cursor` in
   `role.json`'s `harnesses`; `ui-reviewer` stays `["claude"]`. Confirmed by running, not by reading:
   all three render on the cursor harness through the `environment.default.md` fallback (there is no
   `environment.cursor.md`), and builder and code-reviewer additionally completed real paid runs.

10. **End to end — green, twice, on the shipped code.** `claustrum run builder --backend cursor
    --brief "create hello.txt containing hi" --json --cwd <tmp>/r11 --budget 0.5 --model auto` →
    `status: success`, `changed_files: [{"path":"hello.txt","kind":"A"}]`, a real diff,
    `report_status: ok` with every field of the builder report schema filled, `session_id` set,
    `usage: {input 33530, output 804, cache_read 45696}`, `cost_usd: null`, exit 0, 22.5s. The
    `code-reviewer` role at its default `readonly` (so `--mode plan -f`) also came back
    `status: success` with `report_status: ok`, the code-reviewer schema
    (`status`/`findings`/`would_change_if_broader`), `changed_files: []` and 34.1s — plan mode does
    **not** cost you the report fence, which was the open worry about using it for `readonly`.

11. **Deny list — no native mechanism, confirmed from `--help`.** The only permission-ish flags
    cursor-agent has are `-f/--force` ("Force allow commands unless explicitly denied"), `--yolo`,
    `--auto-review`, `--sandbox enabled|disabled`, `--mode plan|ask`, `--trust` and
    `--approve-mcps`. There is no `--deny-tool`/`--disallowed-tools` equivalent at any level, so the
    deny list stays a prompt rule (`## Hard rules (never violate)` / `- Never run: <pattern>`) — and
    `-f`'s own "unless explicitly denied" refers to cursor's config file, not to anything Claustrum
    can pass per run. docs/PLAN.md §A3's promise that "`doctor` marks it advisory" is **still
    unimplemented**, and implementing it as a `Doctor.Problems` entry would be a regression:
    `BackendsCommands.ProbeLineAsync` treats any first problem as a reason to skip `--probe`'s paid
    round trip, so an advisory note would silently disable cursor's probe. It needs its own field.

**Still unverified, for the record:** any named model (Free plan), an `is_error: true` JSON document,
`--mode ask`, whether plan mode would allow a long-running dev-server command, and the Windows leg of
all of this (the stdin write is where Windows could differ — that is what `StandardInputEncoding`
guards against).

## `sync --global --only claude` against the owner's real agent files: not header-only (2026-09-21, issue #11/M3)

Issue #4's third acceptance clause — "`sync --global --only claude` reproduces the owner's five agent
files with header-only diffs" — was never evidenced. Measured 2026-09-21 on the owner's own machine
(`~/.claude/agents/`: 12 claustrum-role files, 4 roles × 3 tiers, plus `architect*.md` ×3 and
`mc-*.md` ×8), with the renderer at library 1.0.0 on commit `4c91f9b`:

- **`--dry-run` cannot even show the diff**: all 12 files come back **foreign** — none carries the
  `claustrum:generated` marker, because the first adoption with `--force` that docs/PLAN.md §B6
  describes was never run. The `mc-*.md` files are untouched, as specified. So the comparison was
  made by rendering into a redirected `HOME` and diffing by hand.
- **Raw diff size** (lines changed, owner → generated): builder 164, code-reviewer 221, tester 133,
  ui-reviewer 257; tier stubs 27–35 each. Almost all of it is *reflow*: the owner's files wrap at
  ~80 columns, the library at ~100.
- **Reflow-insensitive**, the four base roles fall into two groups:
  - **builder and code-reviewer are the same text**, modulo deltas that are *by design* and will
    never be header-only: the generated `## Report format` section (the `claustrum-report` fence
    Claustrum parses), the shared `## House rules` section, `PowerShell` in the `tools:` list, a
    single-line `description:` where the owner uses a folded `>-` scalar, "the `Agent` tool with
    `subagent_type`" wording, "caller" for "user", tier bullets naming model classes instead of
    model ids, and `you'd` → `you would`.
  - **tester and ui-reviewer diverge in substance**: the owner rewrote both *after* they were ported
    (tester ported 2026-09-14, ui-reviewer 2026-09-18). The owner's tester now opens with "You prove
    a change is correct by writing and running its tests…", has a "The quality gate — run it, report
    the exact result" section and the "a declared skip is an honest result" paragraph; the owner's
    ui-reviewer is a different document (Preconditions, the browser-adapter verb table, data rules
    on shared targets, its own tier section). The library still renders the older texts — re-ported
    2026-09-22 (#16), see "tester and ui-reviewer re-ported from the owner's current files".
- **`architect` is not in the library at all** — the plan's "five files" counts it, but no
  `roles/architect/` exists; it arrives with M4's `coordinate`.
- The owner's files are themselves mid-edit: `tester.md` carries the 2026-09-21 "whichever shell
  tools you actually have" wording, `code-reviewer.md` still the older "both a `Bash` tool and a
  `PowerShell` tool" one.

**Outcome:** the clause as written is unsatisfiable *by design* (the report and house-rules
sections must exist), and separately unmet for two roles because the library lags the owner's
edits. What closes the gap: (1) restate the criterion as "body-identical outside the generated
`## Report format`/`## House rules` sections and the frontmatter", (2) re-port `tester` and
`ui-reviewer` from the owner's current files — tracked as a follow-up issue, since porting the
owner's prose is a content decision the owner should see, not a renderer fix.

## Issue #13's non-cursor boxes stay open (2026-09-21)

*Superseded 2026-09-22 for opencode and api by "The opencode and api backends, validated against
real endpoints" below, and for copilot by "The copilot backend, validated against a real install" —
the machine gained all three since. Kept as the record of what was still fixture-only on
2026-09-21, and for the #14 doc checks in its second paragraph.*

The cursor checklist — the M3 gate — is ticked above with real captures. The `copilot`, `opencode`
and `api` boxes are unchanged: as of 2026-09-21 this machine has none of those binaries installed
and no `OPENROUTER_API_KEY`/`ANTHROPIC_API_KEY`, and `gh auth` carries no Copilot entitlement to
lend the copilot CLI. They remain fixtures-plus-inference, as the per-backend sections of
2026-09-18 state, until an install or a credential exists somewhere.

Docs checked for #14 the same day, before measuring: cursor.com/docs/cli/reference/parameters lists
no prompt-file flag and says nothing about stdin; cursor.com/docs/context/rules documents
`.cursor/rules/*.mdc` and `AGENTS.md` for "Agent (Chat)" only. Both mechanisms were then measured
against the real CLI — see the cursor section: stdin works and is what shipped.

## coordinate: a spawned architect is a job run with the cast injected and the tree handed down (2026-09-22, issue #5/M4)

docs/PLAN.md §D3's `spawned` mode, and the producer side the §D4 ledger has been missing since it
shipped (NOTES.md "Tree budget accounting is a file ledger": *"until M4's `coordinate` exists,
nothing in the repo hands a tree id across a process hop"*). `claustrum coordinate` and the MCP
`coordinate` tool are deliberately **not** a second pipeline: both build a `DelegateRequest` for the
`architect` role and hand it to the same `DelegateEngine.RunAsync` that `run`/`delegate` use. Three
things are added to it and nothing else — the cast appended to the system body, the job id exported
as `CLAUSTRUM_PARENT_JOB`, and `gh` issues folded into the brief — so tier precedence, `--model`
winning over the cast, `CastBudget`, the blind gate and worktree isolation are all the code that was
already there. `CoordinateEngine.PlanAsync` is that assembly step: it returns a `CoordinatePlan` and
runs nothing itself. (Its sibling `CoordinateEngine.RunAsync` came later, for issue #21: it is the
one place both doors share for "run the delegation, then record what the architect cost".)

### The cast rides in the system body as call-site data

`DelegateRequest.SystemAppendix` is appended to `RenderedRole.SystemBody` between
`RoleRenderer.Render` and `Config.Resolve`. The alternative — a `{{cast}}` token in
`roles/architect/ROLE.md` — was rejected for the reason NOTES.md "A cast is call-site data, not a
Core concept" already gives: `Claustrum.Roles` would have to learn what a cast is, every harness's
ROLE.md would gain a token only one caller can fill, and a role rendered by `sync` (no cast in
sight) would have to render it empty. Appending after the renderer costs two lines in
`DelegateEngine`, keeps the appendix out of `sync` output entirely, and lands it in the job's
`system.md` for free, because `Runner` writes whatever `Config.Resolve` produced. Measured
2026-09-22: `system.md` ends with the `## Coordination` section and `request.json`'s `env` carries
the tree id, both written *before* the backend lookup — so a `--model nonexistent:x` run
(`backend_missing`, exit 3) still leaves both artifacts to inspect for free.

The appendix itself is `CoordinationBrief.RenderSystemAppendix(cast, castName, cwd, modelOverride)`
— pure and dependency-free so it can be asserted against a hand-built `Cast` with no gh, no backend
and no job on disk. ⚠ It took a `jobId` until 2026-09-22; the three lines that name the job now emit
`DelegateRequest.JobIdToken` instead, because the id does not exist when this renders any more (see
"M4 follow-ups…", issue #23). A 4-argument call still compiles and now means `modelOverride`. It states facts, not prose: one line per role (architect first, then builder,
code-reviewer, ui-reviewer, tester, then any other cast role alphabetically), the tree budget, the
`jobs budget <id>` command, the exact `claustrum run … --cast … --cwd …` line to delegate with, the
`claustrum/<jobId>` work branch and the rebase-never-merge rule (owner's rule 2), and
`.claustrum/briefs/<n>-<role>.md`. A role whose cast entry is null — or absent, which
`CastApplication` already treats identically — prints `not needed for this cast — do not delegate to
it`, because an architect that cannot see the cast file has no other way to know.

⚠ The appendix describes **the cast**, not this invocation, and that is deliberate: it is what the
architect delegates *from*. The one place the two could silently disagree — `coordinate --model X`
overrides this run only — now names both: the architect's line appends `(this run: X)` whenever the
`--model` flag was given (the flag, not the resolved value, which is the cast's own model on every
invocation that did not override it).

### `budget_exceeded` is four messages, and only one of them means stop

The first version of this appendix told the architect that a `budget_exceeded` child *"means the
tree is spent: stop and report what is done. Do not retry it."* That is wrong for the commonest way
it happens, and step 5 of the architect role starts `code-reviewer ‖ ui-reviewer` in exactly the
shape that triggers it. **Both texts said it** — `roles/architect/ROLE.md` in its own voice as much
as the injected `## Coordination` — so the standing instruction and the per-invocation one agreed on
the wrong answer, and an architect obeying them silently drops half a review pass: the sibling
refused in milliseconds gets reported as a spent tree and is never restarted.
`BudgetLedger.AdmitAsync` grants `min(requestedCap ?? remaining / share, remaining)`, and `Share`
is the role's `max_parallel` — **1 for every role that has none**: both reviewers, the tester, a
builder in a cast that omits it. So the first live child of such a role
reserves 100 % of the remainder for its whole lifetime, and a sibling started alongside it comes
back refused in milliseconds **having spent nothing**.

A second pass found that two branches were still one too few: `AdmitAsync` writes **four** refusal
messages and the text routed two of them, so the third and fourth fell through to whichever branch
the architect guessed. All four measured 2026-09-22 against the real binary (a fake backend on
`backends.claude.path`, nothing paid), and the rule now quotes the fragment that identifies each:

- `…, $0.00 remaining; nothing left for role 'tester' while 1 running job(s) hold $2.00 — wait for
  one to finish` — a live sibling holds the remainder. Wait for one running child to finish, then
  start it again.
- `…, $2.00 remaining; --budget 5.00 exceeds it` — **the same bullet's own advice causes this one**:
  an architect told to give each concurrent child an explicit `--budget` lands here the moment it
  asks for more than is left. Start it again with `--budget` at most the remainder, or wait for a
  sibling to free more.
- `…; the slice for role 'tester' ($0.00 / 1) rounds to $0.00 — pass --budget (at most $0.00) to
  claim an explicit slice` — the ledger itself advises the retry, and it admits a `--budget` at or
  under the remainder.
- `…, $0.00 remaining; nothing left for role 'tester'`, with **no** `while … hold …` clause — the
  tree really is spent. Stop and report what is done.

⚠ **"the retry is refused too" was false, and it is gone from both texts.** It survived the first
pass in `roles/architect/ROLE.md`, attached to the floored-slice case — the one refusal whose own
message names the `--budget` to retry with. A refusal only stands as long as its cause does: a
sibling's reservation ends when the sibling does, and the two `--budget` refusals refuse a *number*,
not the job.

The other half of the rule is preventive, because waiting is not free: two children started at once
must each carry an explicit `--budget <usd>` **that together fit the remainder**, which
`AdmitAsync` clamps but never divides, so neither reserves the whole of it. ⚠ `--budget` is still no
escape for a child refused by a sibling's reservation — the ledger comment in `BudgetLedger.cs` says
why — only for the one that has not started yet, or for a retry once the remainder has moved. The
appendix also carries a line telling the architect to read `error` whenever `status` is not
`success` — it is the only field carrying the reason, for a refused budget as much as for a
blind-gate rejection.

**The two texts are now identical word for word**, the `roles/architect/ROLE.md` copy merely wrapped
at 100 columns: one is the role's standing instruction, the other is what this invocation injects,
and the first pass proved they drift — ROLE.md kept a bold lead-in *and one extra clause*, and that
extra clause is exactly the sentence that turned out to be wrong.

### The coordinator is not a member of its own tree

Membership is decided in `DelegateEngine` by `BudgetLedger.TreeIdFor(AppServices.Platform)` — the
*coordinate process's own* environment. `coordinate` puts `CLAUSTRUM_PARENT_JOB` only on the
architect's **request env**, where `EnvAllowList` lets caller-supplied values win, so the backend
process and everything it spawns are members while the coordinator is not. Making it a member
instead would have it hold the whole tree cap as a reservation for its entire life and leave every
child `$0.00 remaining` — measured 2026-09-21 for the nested case, and the reason `CLAUSTRUM_` is
deliberately absent from the allow-list's prefixes.

⚠ **The price is that the cast's `budget_usd` can be spent twice.** With no tree of its own, the
architect's run takes the §D1 per-run cap, which *is* the cast's `budget_usd`; its children are then
capped by the ledger against the same number. Worst case is 2× the cast budget. This is not hidden — but until
2026-09-22 it was only *claimed* here: `PrintHuman` printed no cost at all and `--json` never read
the ledger. What is printed now: human output's header ends with `architect cost $X` (`-` when the
backend reported none) followed by `tree spent $Y, reserved $Z`, the children's ledger totals;
`--json` keeps stdout to exactly one RunResult document (`cost_usd` is the architect's own number)
and writes the same tree line to **stderr**. Both print on every run, but that line has two shapes.
A **capped** cast reads the ledger — `tree spent $Y, reserved $Z`, and a ledger directory that was
never created is a true `$0.00`. An **unlimited** one reads `tree: unlimited (children not
accounted)`, because `DelegateEngine` builds no `JobTreeBudget` without a cap and its children
therefore write no ledger entry at all: `$0.00` there was a measurement nobody took, and `claustrum
jobs budget <id>` says `(no entries)` for the same reason. The appendix's `Budget:` line carries the
same warning.

⚠ The closing read is guarded (`TimeoutException`/`IOException`/`UnauthorizedAccessException` →
`tree: ledger unavailable (<message>)`, exit code untouched) and skipped entirely when the ledger
directory does not exist: it is another process's locked file, and `LockAsync` gives up after 5s —
unguarded, that read could turn a successful run into exit 1.

⚠ **Superseded 2026-09-22 (issue #21): the ledger entry the rest of this paragraph called "the fix,
when it bites" exists.** The cap decision did not change — the architect's per-run cap is still the
whole cast `budget_usd`, for the reason recorded in "M4 follow-ups…" — but its cost is no longer
invisible to the tree: `CoordinateEngine.RunAsync` writes the finished run as an entry of its own
tree, so `jobs budget <id>` totals the coordinator with its children and the two printed lines read
`architect cost $X` and `tree spent $Y (architect $X included), reserved $Z`. The doubling above is
therefore *measured* now rather than merely argued. The original plan is kept for the reasoning it
carries: `Runner`'s admission/completion funnel exists for *members*, and a non-member has no
reservation to complete — which is exactly why the entry is written outside that funnel.

### `CLAUSTRUM_HOME` travels with the tree id

Forwarded on the same request env whenever the coordinate process has it set, because the ledger and
the job store hang off one home (`JobDirectory.ResolveHome`): without it the children write their
entries under `~/.claustrum/budget/<tree>` while `claustrum jobs budget <id>` — and `--reset` —
reads the relocated one. The ledger's own section already carried this as a ⚠ addressed to M4;
this is it being honoured. Measured 2026-09-22 with `CLAUSTRUM_HOME` pointed at a scratch dir:
`request.json` `env` = `{CLAUSTRUM_PARENT_JOB: <jobId>, CLAUSTRUM_HOME: <scratch>}`.

### The `architect` questionnaire key became the architect role's question

`CastQuestionnaire` asked a fixed `"architect"` mode question and then one question per
`roleLibrary.ListRoles()`, and `CastBuilder.FromAnswers` *threw* if that list contained
`"architect"` — a guard written in M2 for a role that did not exist yet. M4 adds
`roles/architect/`, so on the day it landed `cast questions` would have thrown for every user and
`cast create` with it. The fix is not a call-site skip: the fixed question **is** the architect
role's question (§D2 lists it exactly that way: *"architect (host | spawned on …)"*), so the
per-role loop in `CastQuestionnaire` and the one in `CastBuilder` both skip the role named
`architect`, the throw is gone, and `Cast.ArchitectRole` names the one role that is never a key of
`Cast.Roles`. Its options are now `host` plus one `spawned on <alias>` per live model option, with
`AllowFreeForm: true` so `spawned on backend:model-id` works.

Measured 2026-09-22 on a scratch clone *with* `roles/architect/role.json` in the embedded library:
question keys are `[architect, builder, code-reviewer, tester, ui-reviewer, builder_max_parallel,
budget]` — architect asked once — and `cast create` writes
`"architect": {"mode":"spawned","model":"frontier-coding","tier":null}` with `roles` keys
`[builder, code-reviewer, tester, ui-reviewer]`. `host` round-trips as
`{"mode":"host","model":null,"tier":null}`, and a pre-M4 `{"mode":"host"}` still loads (the new
`Model`/`Tier` are optional constructor parameters).

`CastApplication.Resolve` completes the picture: for `role == "architect"` the entry is derived from
`cast.Architect` instead of `cast.Roles["architect"]`, so `claustrum run architect --cast x` and
`coordinate` resolve through one path — measured, a cast whose architect is `spawned on fast`
resolves `run architect --cast …` to model `haiku` while the role's own tier default is `opus`.

Two tests written against the old shape now contradict the design on purpose and are the tester's to
rewrite: `CastBuilderTests.ARoleNamedArchitectThrowsInsteadOfCollidingWithTheModeQuestion` (the
throw is gone) and `CastQuestionnaireTests.NoLibraryRoleCollidesWithAFixedQuestionKey` (which pins
`ListRoles()` *not* containing `architect` — true only until M4's role lands).

### `gh` failures are exit 2, and `gh` is a free doctor check

Everything `gh issue view` can fail on is the user's environment, not a backend: gh not installed,
not authenticated, a cwd with no GitHub remote (measured: `gh issue view 12 failed: no git remotes
found`, exit 2), an issue that does not exist. So `GhIssueSource` raises `CliUsageException` for a
non-zero exit, a start failure (`Win32Exception` — a missing binary), a timeout and unparsable JSON
alike, and `ExceptionBoundary` maps it to exit 2 with no stack trace. `CliUsageException` was
therefore also added to `McpExceptionBoundary`'s domain list, or the MCP `coordinate` tool would
report the SDK's generic "An error occurred invoking 'coordinate'" instead of the message that says
what to fix. A bare `backends doctor` prints a `gh:` block (§D3: "`gh` presence is a `doctor`
check") — unlike `--probe`, locating a binary costs nothing, so it needs no flag. `backends doctor
<name>` does **not**: that form is a question about one named backend, and `gh` is not one of them.
It printed there too until 2026-09-22. `gh --version` answers on two
lines ("gh version 2.97.0 (2026-07-31)" then a release URL) and `VersionProbe` keeps stdout whole,
so only the first line is printed.

### Smaller decisions worth the line

- **`Core/Process/CommandProcess.cs`** is `GitProcess` generalised to `(exe, cwd, args, timeout)`;
  `GitProcess.RunAsync` is now one line over it. A second hand-rolled `ProcessStartInfo` for `gh`
  would have re-introduced the inherited-stdin hang of NOTES.md "MCP child stdin inheritance hung
  git" — the fix lives in exactly one place again.
- **`coordinate` never reads bare stdin** (`BriefSource.TryResolve(…, allowBareStdin: false)`).
  `run` must, because a brief is mandatory there; `coordinate` has `--issues` as the other way to
  state the task, and reading a stdin nobody promised to close is the same hazard from the other
  side. `--brief-file -` still opts in explicitly, and a pipe with no flag is a usage error rather
  than a silent consumption of the caller's stdin.
- **Nothing is minted before the run can fail** — not for a usage error, and not for the cast or
  `gh` either, which the first shape got wrong. `CoordinateEngine.PlanAsync` does everything that
  can be refused (the task-source flags, loading *and resolving* the cast, the `gh` import,
  rendering the user prompt) and returns a `CoordinatePlan` that carries no job id;
  `plan.Prepare()` is the second half — config, role render, model alias — and still mints nothing
  (2026-09-22, issue #23: `ToDelegateRequest` lost its `JobPaths` parameter with it). Both doors
  call them in that order, and only then `JobDirectory.Create`. Before it,
  `JobDirectory.Create` ran first and every one of those failures left a `pending (no result.json)`
  directory behind forever — measured on the pre-fix binary: two job directories holding nothing
  but their `.claim`. `Create` also *prunes* the job store, so a refused invocation aged the user's
  history for nothing. On the MCP door the same split moves the failure out of `job_result` (which
  a caller has to know to ask for) onto the `coordinate` call itself, where `CliUsageException`/
  `CastException` reach the client through `McpExceptionBoundary` — measured 2026-09-22 over real
  stdio JSON-RPC: `cast 'nosuch' not found at …`, `coordinate needs a cast: …` and `use either
  --issues or --brief/--brief-file, not both` all came back as the tool's own error, with no job
  directory created for any of them.
- **`coordinate` does not gate on `Architect.Mode`.** A `host` cast can still be coordinated
  explicitly: the mode tells the `/claustrum` skill which path to take, it does not forbid the other
  one to a human who typed the verb.
- **`JobManager.Start` gained a `Func<JobPaths, …>` overload** because `coordinate` needs the job id
  *before* it can build its request — the id is the tree. The `DelegateRequest` overload is now one
  line over it, so both MCP async paths register their entry the same way.
- **An issue body is untrusted text, and this is the first path in the repo that carries any.** `gh
  issue view` returns whatever a third party typed on github.com, and it lands in the `## Task` of
  an architect running at `edit+shell`. `IssueImporter` renders each issue as `### #<n> — <title>`,
  the issue URL on its own line, then the body **inside a fence tagged `text`** whose length is one
  backtick more than the longest backtick run in that body — Markdown allows any fence of three or
  more, and a closing fence must be at least as long as its opening one, so a body containing a
  triple backtick cannot close it early. One line precedes the first issue saying the text is data,
  not instructions. ⚠ Fencing is containment, not a guarantee: a model can still be talked into
  obeying fenced text, and nothing downstream re-checks what came in. It is the cheapest mitigation
  that does not mangle the issue; the honest claim is "harder to confuse", not "safe".
- **`gh` is located exactly the way `backends doctor` locates it.** `GhIssueSource` handed a bare
  `"gh"` to `CommandProcess`, which on Windows only ever appends `.exe`, while the doctor probes
  through `VersionProbe` → `BinaryLocator` (PATH + PATHEXT + the npm-shim unwrap) — so a gh the
  doctor reported as *found* could fail to start on the very next command. It now goes through
  `BinaryLocator.Locate("gh", args, config: null, platform)` and runs `binary.Executable` with
  `binary.Args`; a missing gh becomes the same `CliUsageException` with the `claustrum backends
  doctor` pointer as every other gh failure. `GhIssueSource` took an `IPlatform` constructor
  parameter for it, and both doors pass `AppServices.Platform`.
- **`--timeout 0` used to mint a job directory.** `Runner.ValidateTimeout` throws the right thing
  (`--timeout must be greater than zero`, exit 2) but runs inside `DelegateEngine.RunAsync` — after
  `CoordinateCommand`/`JobManager` created the job whose id is the tree, so a typo left exactly the
  `pending (no result.json)` directory the plan/run split exists to prevent.
  `CoordinateEngine.PlanAsync` now refuses a non-positive `Overrides.TimeoutSeconds` with the same
  message, for both doors, before anything is minted — measured 2026-09-22: exit 2, and under a
  fresh `CLAUSTRUM_HOME` no `jobs/` directory was created at all. `Runner` keeps its own check: it
  is the last line of defence for `run`/`delegate`, which validate nothing earlier. ⚠ It was also the
  only *validation* on this path, and the classes it did not cover — a `claustrum.json` that fails
  `Config.Load`, a cast whose `architect.tier` no role defines (`RoleRenderException`), an unknown
  permission (`ConfigException`) — have since been fixed the way this bullet already said they had
  to be: by moving config/role loading ahead of `JobDirectory.Create`, not by another guard here
  (2026-09-22, issue #23, "M4 follow-ups…").
- **The `## Coordination` section is injected above `## House rules`, not at the end.** Appending it
  put it dead last in a 25 KB system prompt (measured: 25 456 B) — the exact position
  `RoleRenderer.ComposeSystemBody` moved `## Report format` *off*, because a live smoke test caught
  a model skipping a last-position section on short tasks. `DelegateEngine.InsertAppendix` splices
  it in before the `## House rules` heading when the body has one, and falls back to appending when
  it does not (a `RenderedRole` no `RoleRenderer` composed). The second mitigation is the one
  `Runner.AppendReportTrailer` already uses from the other side: the architect's `## Context` now
  ends with `Your system prompt carries a ## Coordination section … Follow it literally.`, because
  the end of the user prompt is the position a model honours most. Measured 2026-09-22 — the
  headings run `## Environment …`, `## Coordination`, `## House rules`.
- **MCP `coordinate` asks for `Stream: true` with no `OnStreamLine`.** Nothing echoes the output
  anywhere, but `Stream` is what makes claude emit `stream-json` instead of one JSON document at
  exit, and `ProcessRunner.Pump` writes every line to `stdout.log` regardless of the callback. With
  `Stream: false` that log stayed empty until the process ended, so `job_status.last_line` — the
  only progress an async MCP caller has — was null for the whole run. `ClaudeBackend.Parse` tries
  the document as a whole first and falls back to the JSONL reader on `JsonException`, so the
  result parses either way (both read in the code, not assumed; measured: an MCP `coordinate` job's
  `request.json` carries `"stream": true`). ⚠ `Stream: true` turned out to be necessary and not
  sufficient: both log writers were opened without `AutoFlush`, so the 4 KB `FileStream` buffer held
  a quiet run's whole output back anyway. Measured 2026-09-22 with a fake backend emitting 40 lines
  of ~80 B over 12 s (nothing paid): `stdout.log` was **0 bytes at every poll** for the entire run
  and arrived complete, 3610 B, at exit — `last_line` null throughout, on a job that was working the
  whole time. `AutoFlush = true` on both writers now, and the same run grows the log line by line
  (616 B at 2 s, 1144 at 4 s, 1760 at 6 s, …, 3520 at 12 s). A flush per line is nothing at these
  volumes next to a progress field that never moves. `JobManager.LastLine` stays best-effort: a line
  longer than the writer's 1 KB char buffer still reaches disk in pieces.
- **Both values in the delegate command are double-quoted** (`--cast "default" … --cwd "/path with
  spaces"`). Double quotes mean the same thing to bash and PowerShell and leave backslashes intact,
  which is what a Windows cwd needs; unquoted, a single space in either value split the command.
- **`env_passthrough: "all"` no longer forwards tree membership.** `EnvAllowList.Build` copied the
  whole parent environment under `passthroughAll`, so a tree member's inherited
  `CLAUSTRUM_PARENT_JOB` reached the backend it spawned and a grandchild could join a tree whose
  remainder its own parent already holds reserved — the exact failure the missing `CLAUSTRUM_`
  prefix exists to prevent, defeated by a config flag. `passthroughAll` now excludes that one name
  (`BudgetLedger.TreeVariable`, public so the two files share one spelling); `callerEnv` still
  wins, which is how `coordinate` hands it down on purpose.
- **Over-fanning is bounded by the run's timeout, not by patience.** A delegation beyond the role's
  `max_parallel` does not queue indefinitely: it waits for a slot up to `--timeout`
  (`defaults.timeout_seconds`, 1800 s) and then gives up. ⚠ It gave up as an exception on stderr
  with **no JSON** until 2026-09-22 — the one failure shape an architect parsing `--json` cannot
  read — and now comes back as a `status: failed` RunResult naming the cap (issue #20, "M4
  follow-ups…"). `roles/architect/ROLE.md` says the second thing.
- **The tool package describes itself.** `Claustrum.csproj` carries `Description`,
  `PackageLicenseExpression` MIT (matching the repo's LICENSE), `PackageProjectUrl`, `PackageTags`
  and a packed `README.md`; the nuspec previously said `Package Description` and named no licence
  at all — and that nuspec is the page `dotnet tool install -g claustrum` sends people to.

**Measured end to end 2026-09-22** against a real `claude` backend (haiku, $0.046): `coordinate
--cast <spawned-on-fast> --brief "x"` spawned the architect with the `## Coordination` section in
its system prompt, came back `success` with a parsed `claustrum-report` and changed no files. It
printed no cost line at all, which was the defect and not the design; re-measured after the
remediation on a `--model nonexistent:x` run of a **capped** cast (nothing paid), the two lines read
`architect cost -` and `tree spent $0.00, reserved $0.00` — the second because the architect
delegated nothing and the ledger directory for its tree was never created. The same run against an
uncapped cast reads `tree: unlimited (children not accounted)` instead. ⚠ Both capped numbers moved
on 2026-09-22 (issue #21): the tree line now carries the architect's own entry, so the same run
reads `tree spent $0.00 (architect $0.00 included), reserved $0.00` and the ledger directory *is*
created. The uncapped line is unchanged.

## The architect role, ported last (2026-09-22, issue #5/M4)

docs/PLAN.md's milestone table puts `architect` last "because it issues the delegations": it is the
only role whose text has to name machinery — casts, the blind gate, worktree branches, the tree
budget — that M2/M3 had to exist first.

- **`permission: edit+shell`, not `readonly`.** The architect writes brief files and runs
  `claustrum`/`git` (branch, rebase), so the tools have to allow writing; "it never ships production
  code" therefore stays a prose rule, the same compromise §B5 already accepts for Cursor. It is
  stated twice on purpose — a ground-rule bullet in `ROLE.md` and `nonNegotiable[0]`, which the tier
  stubs repeat — because nothing enforces it.
- **What became a part.** `parts/delegation.claude.md` carries the Agent-tool mechanics
  (`run_in_background: false`, several calls in one message, "ending your turn is not waiting",
  "only source-tree changes prove a delegate alive", the `-xhigh`/`-max` variant names);
  `parts/delegation.default.md` expresses the same contract as `claustrum run --cast` / MCP
  `delegate` + `delegate_async`. The owner's memory-file access recipe
  (`~/.claude/projects/<slug>/memory/ui-access-<target>.md`) is `parts/ui-access.claude.md`, with a
  harness-neutral "untracked notes file, never a tracked one" fallback.
- **The tier ladder ported as a rule, not as a table.** The seed names models per role (builder →
  `opus`, tester → `sonnet`, "the code-reviewer's model scales with the tier"). In this library only
  `builder` and `architect` keep one model class across all three tiers; `tester`, `code-reviewer`
  and `ui-reviewer` all go `standard-coding` → `frontier-coding` at `xhigh`. So the ROLE.md says the
  invariant instead: **the architect never picks a model — the library and the cast do — it picks the
  tier**, and a heavier tier also buys a stronger class for the reviewing roles. Writing the seed's
  model names in would have been false for three roles and meaningless for a DeepSeek-only user.
- **`## Working from a cast` is what M4 adds to the seed.** Under a cast every delegation goes
  through Claustrum with `--cast` — a native subagent would quietly run the role on the architect's
  own model and outside the tree budget — a role the cast marks `null` is not delegated to, briefs
  use the fixed H2s (the runner refuses a blind role's brief carrying `## Context`/`## Plan`/
  `## Rationale`/a pasted report), results are read from `status`/`report`/`changed_files`/
  `worktree`/`branch`, branches integrate by rebase + fast-forward and never a merge commit or a
  push, and a `status: budget_exceeded` child is routed on its `error` text (see "`budget_exceeded`
  is four messages") rather than taken as the end of the tree. It deliberately
  restates what `CoordinationBrief.RenderSystemAppendix` injects as `## Coordination`, because a
  *host* architect adopting the role with a cast gets no appendix and must behave identically.
- **"architect" is a library role for the first time.** The cast questionnaire's fixed
  architect-mode question used to guard against exactly that (`CastBuilder` threw; `CastQuestionnaire`
  would have minted a duplicate key). M4 resolves it by making the fixed question *be* the architect
  role's question and skipping that role in the per-role loop, so the guard and its
  `Assert.DoesNotContain("architect", ListRoles())` precondition test are gone.
- **New by-design divergences from the owner's own `architect.md`**, on top of those already listed
  under "`sync --global --only claude` … not header-only": `model: fable` → `model: opus`
  (ClaudeSync's class mapping has no `fable` rung), the `CLAUDE_CODE_MAX_SUBAGENT_SPAWN_DEPTH`
  parenthetical and the `Explore` agent dropped (host configuration and a Claude-only agent, neither
  an instruction), the Odoo-specific access recipes condensed to their rules, and one adaptation: a
  dead delegate's half-written slice is handed to a fresh builder rather than "finished yourself",
  which the seed allowed and `nonNegotiable[0]` now forbids.

## docs/INSTALL.md records one gap rather than papering over it (2026-09-22, issue #5/M4)

*Closed 2026-09-22 by #24 — see "The claustrum MCP server in the Claude desktop config"; the
paragraph below is the record of the gap as it stood.*

docs/PLAN.md §B4 lists `%APPDATA%\Claude\claude_desktop_config.json` among `--global`'s targets, but
`ClaudeSync` writes only `~/.claude/` there. INSTALL.md says so and tells the reader to register the
server by hand — a doc that claimed the file was written would be discovered wrong on a fresh
machine, which is the one place this document is read.

## Releasing: five RIDs, one tool package (2026-09-22, issue #5/M4)

`release.yml` fires on `v*` tags and on `workflow_dispatch` (a dry run that builds artifacts and
publishes nothing). The tag is the version: `v0.1.0` → `-p:Version=0.1.0`, derived once in a tiny
`version` job because the Windows leg's default shell is pwsh and `${GITHUB_REF_NAME#v}` is bash.

- **The tag reaches a `run:` through `env:`, never through `${{ }}`.** `${{ }}` in a `run:` body is
  textual substitution into the script, and `GITHUB_REF_NAME` is attacker-settable from a fork, so a
  tag containing `` ` ``, `$` or `;` executed on the runner. The `version` job now validates the tag
  against `^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$` and fails loudly otherwise, and emits the
  bare version; every consumer receives it as `VERSION` in `env:` and passes it quoted
  (`-p:Version="$VERSION"`) through a bash array, so an empty version on `workflow_dispatch` still
  adds no argument and leaves the `Directory.Build.props` default. The invariant to keep:
  `grep -n '\${{' .github/workflows/release.yml` must show no hit inside a `run:`.
- **Runner labels, checked 2026-09-22:** `macos-13` was retired 2025-12-04, so osx-x64 builds on
  `macos-15-intel` — the last x86_64 macOS label, available to Aug 2027. docs/PLAN.md §A8 named
  `macos-13` until today; the workflow is the current truth. `actionlint` 1.7.7 flags
  `macos-15-intel` as unknown: its label list is older than the label, and the finding is a false
  positive.
- **Packing the tool needs no AOT escape hatch.** Measured:
  `dotnet pack src/Claustrum/Claustrum.csproj -c Release` succeeds with `PublishAot=true` *and*
  `PackAsTool=true` in the csproj — the package carries the IL build, the AOT publish is a separate
  invocation. Do not "fix" the pack step by adding `-p:PublishAot=false`; nothing needs it. Verified
  end to end: install from a local `--add-source`, `claustrum --version` prints `0.1.0-alpha+<sha>`,
  uninstall.
- **The trap `PackAsTool` sets:** it suppresses the apphost, so `dotnet build -c Release` produces
  no `claustrum` executable at all — only `claustrum.dll`. Anything that expects a runnable binary
  from a plain build needs a *publish* first. Both smoke scripts' fallback resolver did not, and was
  fixed on 2026-09-22 (#22) — see "Both smoke scripts' fallback resolver publishes, it does not
  build".
- The guard variable is declared as **job**-level `env` in the pack job, not on the step: a step's
  own `env:` block is not visible to that step's own `if:`, so a step-level declaration would make
  the guard read empty and always skip. It was `NUGET_API_KEY` until 2026-10-15; since then it is
  `NUGET_USER` (a repo variable, the nuget.org profile name).
- **Trusted publishing (2026-10-15, owner's choice over a stored key).** The pack job has
  `id-token: write`; on a `v*` tag, `NuGet/login@v1` exchanges the job's GitHub OIDC token at
  nuget.org for a key valid one hour, against a policy on the owner's nuget.org account: owner
  `orlodax`, repository `Claustrum`, workflow file `release.yml` (file name only), no environment,
  package glob `Claustrum`. Nothing to rotate. Renaming `release.yml` or the repository breaks the
  policy match. A `workflow_dispatch` run never logs in or pushes. Until the first successful
  publish the policy may be only temporarily active (7 days, renewable on nuget.org). First
  publish: v0.1.0, 2026-10-15; nuget.org's flat container served it after ~3.5 min, and
  `dotnet tool install` found it ~1.5 min after that.
- **The tool package's runtime floor is `10.0.0` (2026-10-15, #118).** v0.1.0 shipped
  `tools/net10.0/any/claustrum.runtimeconfig.json` pinned to `10.0.13`, the newest patch the CI SDK
  knew, so the tool refused to start on a machine with 10.0.12. `PackAsTool` runs an inner publish
  that, with `PublishAot=true`, counts as self-contained and so turns on `TargetLatestRuntimePatch`.
  The pack step passes `-p:TargetLatestRuntimePatch=false` (measured from a clean `obj/`: floor
  `10.0.0`; a stale `obj/` keeps the old runtimeconfig and fakes a failure). It is not set in the
  csproj, where it would also compile the AOT binaries against the unpatched 10.0.0 runtime pack.
- **`ci.yml` runs on PRs only (2026-10-15, owner's call).** A PR run tests the PR merged into the
  current `main`; with rebase-only merges and an up-to-date branch, the commit that lands on `main`
  has exactly that tree, so the push run retested it (~7 min of macOS/Windows per merge). This
  holds only because `main`'s protection requires `test (ubuntu-latest)`, `test (windows-latest)`,
  `test (macos-latest)` and `aot-publish` with "up to date" on. Without those required checks,
  "up to date" enforces nothing, and two PRs tested separately could land untested together.
  Renaming a job or a matrix leg renames its check: update the protection in the same PR.

## Reading a live job log needs FileShare.ReadWrite (2026-09-22, PR #26 windows leg)

`ProcessRunner` holds `stdout.log`/`stderr.log` open for the whole life of the child process
(`new StreamWriter(path, append: false)`, which is `FileShare.Read`). Every reader in the repo used
the .NET default share mode — also `FileShare.Read` — and on Windows that is not enough: the
*reader* must permit the writer as well, so a read of a still-running job's log failed outright:

```
IOException: The process cannot access the file '…\stdout.log' because it is being used by another process.
```

Measured on CI's `windows-latest` leg of PR #26. It hit MCP `job_status` for **every** running job
(`JobManager.LastLine`, `File.ReadLines`) and `claustrum jobs logs <id>` on a running job
(`JobsCommands.Logs`, `File.ReadAllText`). Linux never noticed: POSIX advisory sharing lets any
reader in regardless of the writer's handle, so the bug is invisible on the platform this was
developed on.

The comment that used to sit above `JobManager.LastLine` — "ProcessRunner opens stdout.log with
FileShare.Read … so a concurrent read here is safe" — had exactly one half of the truth. A writer's
share mode says what *other* handles it tolerates; it says nothing about what the reader must
itself tolerate. Both sides have to agree, and only one side was ever considered.

The fix is one place that knows this: `Claustrum.Core.Jobs.JobLog` opens
`new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)` under a UTF-8
`StreamReader` and exposes `ReadLines` / `ReadAllText` / `LastLine`. Every reader of a job log goes
through it. `result.json` and `request.json` are deliberately *not* in scope: they are written whole
after the run, with no handle held across the read, so the plain `File.*` calls on them are correct.

⚠ Do not "simplify" `JobLog` back to `File.ReadLines`/`File.ReadAllText`: they carry the default
share mode and reintroduce the Windows failure, which no Linux run will ever tell you about.

## M4 follow-ups: prepare before mint, a gate timeout is a result, the architect is in the ledger (2026-09-22, issues #23 #20 #21)

Three findings of the M4 blind review, fixed in one pass. They share one theme: the moments where
`coordinate` and `delegate_async` could still produce *no* answer — a job directory nobody would
close, an exception where a JSON document was promised, a cost nobody counted.

### Resolve everything before the job directory exists (#23)

`DelegateEngine` is now cut in two at the mint: `Prepare(DelegateRequest) -> PreparedDelegation`
(config layers, tier model class, backend, `RoleRenderer.Render`, the appendix, `Config.Resolve`,
the tree, the per-run budget/timeout/permission, `RunOptions` without its `Admission`) and
`RunAsync(PreparedDelegation, JobPaths?, ct)` (the concurrency gate, worktree isolation, `Runner`).
The two `RunAsync(DelegateRequest, …)` overloads survive as `RunAsync(Prepare(request), …)`, so
`run` and `delegate` are unchanged; the callers that mint a directory themselves — `JobManager.
Start(DelegateRequest, …)` for MCP `delegate_async`, and both `coordinate` doors — call `Prepare`
**first**, so the whole class of "malformed input read after the mint" now refuses with nothing on
disk. Measured under an isolated `CLAUSTRUM_HOME`, nothing paid: a syntactically broken
`claustrum.json` ⇒ `coordinate` exits 2 with the parser's own message and **no new job directory**
(9 → 9); the same over real stdio JSON-RPC ⇒ the `coordinate` *and* `delegate_async` tool calls come
back `isError: true` carrying that message, still 2 → 2 job directories. A cast whose
`architect.tier` is `bogus` ⇒ `role 'architect' has no tier 'bogus'`, exit 2, nothing minted.

**The job id is the one thing `Prepare` cannot know, and `coordinate` needs it in two places** — the
`## Coordination` appendix (`Job tree:`, `Inspect:`, `Work branch:`) and the architect's request env
(`CLAUSTRUM_PARENT_JOB`, whose value *is* the id). Neither can be patched in afterwards from outside:
the appendix is spliced into `RenderedRole.SystemBody` *before* `Config.Resolve`, so by the time a
caller holds a `PreparedDelegation` it is buried inside `ResolvedRole.SystemPrompt`. So the text is
rendered with an exact placeholder, `DelegateRequest.JobIdToken` = `{{job_id}}`, and
`PreparedDelegation.ForJob(jobId)` replaces it in the system prompt and in every env value at the
last possible moment, inside `RunAsync`. A plain `string.Replace` of an exact token — deliberately
not a template engine, and a no-op for every other caller.

⚠ **It borrows `{{…}}` from `TemplateRenderer` but is not one of its tokens** (docs/PLAN.md B2:
"plain `{{token}}` replacement, no engine. Unknown token = render error"). The appendix is spliced
into the body *after* `RoleRenderer.Render` has finished — that is the whole point of
`SystemAppendix` — so the role templater never sees `{{job_id}}` and cannot refuse it. Anything that
ever routes call-site text back through the renderer would turn this into a render error; the two
layers share a spelling, not a mechanism.

⚠ **Substitution only happens when a caller hands in a `JobPaths`.** The `job is null` path is the
CLI `run` ordering, where `Runner` mints the directory itself *after* its blind gate (NOTES.md
"Runner always yields a result after the process ran" and review finding #7) — that ordering is
deliberately kept, and it means the id genuinely does not exist at substitution time. Nothing breaks,
because `coordinate` is the only renderer of the token and both its doors mint the job themselves.
A `--env FOO={{job_id}}` typed by hand on `run` would survive verbatim; on `delegate_async` it would
not. That is a curiosity, not a feature.

**`CoordinatePlan` now carries the resolved cast, not the cast's file path.** `PlanAsync` calls
`CastApplication.Resolve` once and keeps `Tier`/`Overrides`/`CastBudget` on the plan, and
`ToDelegateRequest()` takes `CastName` from the `Cast` object it already holds — so the second read
of `.claustrum/casts/<name>.json` that used to happen *after* the mint (and could throw over a job
nobody would close) is gone. ⚠ `PlanAsync` does read the cast file twice in a row (`CastStore.Load`
for the plan's own `Cast`, then `CastApplication.Resolve` inside it): both reads are pre-mint, so
the failure mode is gone, but deduplicating them wants a `CastApplication` overload that takes an
already-loaded `Cast` — deliberately not written here, because `CastApplication` is the one place
that maps `cast.Architect` onto a role entry and this slice did not own that file.

The order both `coordinate` doors now run is: **plan → prepare → mint → run**. `Runner.ValidateTimeout`
stays where it is: it is the last line of defence for `run`/`delegate`, which validate nothing earlier.
Good-path behaviour is unchanged, measured on the same runs: `system.md` carries `## Coordination`
between `## Environment` and `## House rules` with the real job id on all three lines, `request.json`'s
`env` is `{CLAUSTRUM_PARENT_JOB: <id>, CLAUSTRUM_HOME: <scratch>}`, and neither file contains the
token.

- **The MCP tool descriptions say so now (2026-09-22, review of the follow-ups batch).**
  `delegate_async` still promised a plain "returns immediately with a job id", which after this
  change is half the story: config, role and model resolution happen **in the tool call**, so an
  unknown role, a broken `claustrum.json` or a tier the role has no model for is that call's own
  error with no job created, and only the run is deferred. A host that cannot read that from the
  description retries the call or polls a job id that was never minted. `job_status`'s `'failed'`
  sentence was stale the other way round — it said the job threw "before producing a RunResult",
  where what is left after #23 is a job that threw *after it was started* (a blind-gate rejection is
  inside the run, not in the call). All four state names stay in that string: `McpToolSurfaceTests`
  pins `running`, `done`, `failed` and `unknown` one by one.

### A concurrency-gate timeout is a `RunResult`, not an exception (#20)

`RoleConcurrencyGate.AcquireAsync` throws `TimeoutException` when every slot stays taken for the
run's whole `--timeout`. That exception used to escape `DelegateEngine`, so an over-fanned
`claustrum run builder --json` exited 1 with a message on stderr and **nothing on stdout** — the one
failure shape an architect parsing `--json` cannot read, while every other pre-spawn refusal on that
path (`backend_missing`, `budget_exceeded`, a ledger error) already produced a document. The acquire
is now wrapped in a `catch (TimeoutException)` — exactly that type, so a genuinely broken lock
directory still surfaces as itself — which returns `Runner.RefuseAsync(job, role, Failed, ex.Message)`.

`RefuseAsync` is a small public seam on `Runner` rather than a second copy of the 20-field result
record in `DelegateEngine`: it builds the existing `NoProcessResult` shape and leaves through the
same `FinishAsync` funnel with `reservation: null`, so `result.json` is written exactly as for every
other "nothing ran" refusal. It is `static` because it touches no instance state, and public because
the caller that needs it decides *before* `Runner` is ever entered.

⚠ **The `Admitted: false` refusal one branch below deliberately did *not* move onto the same seam.**
It still goes through `Runner.RunAsync`, which runs `ValidateTimeout`, brief resolution and the blind
gate before it reaches the refusal — calling `RefuseAsync` directly would silently skip all three and
change which failure a doubly-bad invocation reports.

Measured 2026-09-22 (cast `par2`, `max_parallel: 2`, both slot files held by an unrelated `flock -x`,
`--timeout 2`, `--backend nonexistent` so nothing could ever be paid): one RunResult document on
stdout, `"status":"failed"`, exit 1, `"worktree":null,"branch":null`, and `error` = ``all 2
'par2__builder' slots under '<cwd>/.claustrum/locks' stayed unavailable for 2s (last error: …) — a
sibling run may be stuck; check `claustrum jobs list` ``. A `result.json` in the job directory and
nothing else in it, **no `.claustrum/worktrees/<id>` and no `claustrum/<id>` branch**. With the locks
released the same command isolates normally (worktree and branch cut, `backend_missing`, exit 3), so
the two-slot path is untouched.

`roles/architect/ROLE.md`'s `max_parallel` bullet now says the waiting run comes back `status:
failed` with the cap named in `error`, and keeps "do not start more builders at once than
`max_parallel`". ⚠ That file is rendered into `tests/golden/claude/architect.md` and
`architect-xhigh.md`, which are compared byte-for-byte — they have to be re-recorded.

### The architect's cost is in the ledger; its cap stays the cast's (#21)

**Decision: the coordinator's per-run cap remains the cast's whole `budget_usd`.** A share (say half)
would have to be guessed before the architect knows how many children it will start or how much
reading, planning and integrating its own run will cost — and the architect is precisely the run
whose spend is the wildcard. The failure it would buy is the worst one available: a coordinator
refused or truncated *mid-flight*, after its children have already been paid for, losing the only
process that knows what the batch was doing. An overspend of at most 2× a number the user chose is
cheaper than that. What was wrong was not the cap but the invisibility: `claustrum jobs budget <tree>`
never saw the coordinator at all.

So the cost is recorded instead of capped. `BudgetLedger.RecordFinishedAsync(platform, treeId, jobId,
role, cap, cost, startedAt)` writes one `<jobId>.json` under the ledger lock with `finished_at` set
and `abandoned: false` — the same `BudgetLedgerEntry` shape, and **no `.live` file**, because nothing
was ever reserved for this run, only spent. `CoordinateEngine.RunAsync` is the one place both doors
share: it runs the delegation and then, **only for a capped cast** (an uncapped one has no ledger at
all, so `$0.00` would be a measurement nobody took), records the finished run against its own tree.
`cost` mirrors `BudgetReservation.CompleteAsync`'s rule — the reported cost, the granted cap when the
backend ran and reported none, `$0` when nothing ran. ⚠ "Ran" is read off `RunResult.DurationSeconds
> 0`, not off the exit code: every "nothing ran" shape `Runner` builds hardcodes duration 0, while a
*killed* process reports a real elapsed time and an exit code of `-1` on Windows — the same value
`NoProcessResult` uses, and therefore no discriminator at all.

⚠ **A `coordinate` that is itself inside a tree records a cap-less entry.** When the coordinating
process's own environment carries `CLAUSTRUM_PARENT_JOB` (a host architect calling `coordinate`),
`Prepare` gives its run only an explicit `--budget` as a per-run cap — the outer ledger grants the
real slice at admission — so the entry written into the *inner* tree has `cap: null` and a backend
reporting no cost falls back to `$0` there. The outer tree still charges it correctly through
`Runner`'s reservation; only the inner tree's row is thin.

Measured 2026-09-22 against a fake backend on `backends.claude.path` reporting
`total_cost_usd: 0.25` (nothing paid), cast capped at `$10.00`: human output ends `architect cost
$0.25` / `tree spent $0.25 (architect $0.25 included), reserved $0.00`; `--json` keeps stdout to
exactly one RunResult document and writes the same tree line to stderr; `claustrum jobs budget
<tree>` lists `<tree id>  architect  cap $10.00  cost $0.25  done`. An MCP-started `coordinate`
records the same row, which is why the recording lives in `CoordinateEngine` and not in
`CoordinateCommand`. An uncapped cast still prints `tree: unlimited (children not accounted)` and
writes nothing.

⚠ **One admission does change, and it is the point.** The entry is written *after* the architect
returns, so children running during the coordination are unaffected — they were admitted while no
architect entry existed. A child started against the same tree *after* the coordinate process has
finished now sees the remainder net of it: measured, a `claustrum run builder --cast capped` under
`CLAUSTRUM_PARENT_JOB=<tree>` was admitted `cap $9.75` of a `$10.00` tree and the ledger totalled
`spent $0.50`.

⚠ **A ledger that cannot be written rides out as a warning on the returned result only.** The three
exceptions every other ledger caller swallows (`TimeoutException`/`IOException`/
`UnauthorizedAccessException`) must not turn a finished architect run into a failure, so they append
`budget ledger for tree '<id>' not updated with the architect's own cost: <message>` to the
`RunResult`. That warning reaches `--json`, `job_result` and the MCP client, but **not** the
`result.json` already on disk: `Runner` wrote it through its funnel before this code runs, and
rewriting it from the coordination layer would make a second writer of the file the funnel exists to
own. The human tree line degrades honestly on its own — with no architect row to read, it prints
without the `(architect $X included)` clause.

- **⚠ Superseded 2026-09-22 (review of the follow-ups batch): a run that never started writes no row
  at all.** `RecordFinishedAsync` creates `<CLAUSTRUM_HOME>/budget/<tree>/` before it takes the lock,
  so the `$0` row above *materialised a ledger directory* for a `coordinate` whose architect never
  spawned a process — and `CoordinateCommand`'s "no ledger directory ⇒ no child ever ran" shortcut
  (the branch that prints `tree spent $0.00` without touching the lock) then read a tree that had
  one. `CoordinateEngine.NeverRan(result)` now returns before the write, on the notion `Runner` hands
  `ChargeAsync` as `ran`: `Status is BackendMissing or BudgetExceeded` (the two statuses that exist
  only without a process) **or** `ExitCode == -1 && DurationSeconds == 0` (the pre-spawn failure,
  which is a plain `Failed`; a *killed* process pairs its `-1` with a real elapsed time, so it is
  still charged). The duration alone was never the discriminator this needed — it decided the
  *amount*, not whether to write — so past the guard the cost is simply `CostUsd ?? cap`. The human
  line degrades as it already did: `tree spent $0.00, reserved $0.00`, no `(architect $X included)`.

### What this breaks on the test side

`tests/Claustrum.Tests/Coordination/CoordinatePlanTests.cs` (the 4-argument `CoordinatePlan` ctor and
`ToDelegateRequest(job)`) and `CoordinationBriefTests.cs` (`RenderSystemAppendix`'s dropped `jobId`)
no longer compile, and the two architect golden renders carry the old `max_parallel` bullet. ⚠ The
brief test file is the dangerous one: `RenderSystemAppendix(cast, "default", "/repo", "job-1")` still
*compiles*, binding `"job-1"` to `modelOverride`, and an assertion that the appendix "contains job-1"
then passes against the `(this run: job-1)` the architect line prints. Those calls have to be
rewritten, not merely re-run.

## The native subagent tool is called `Agent`, and only `--disallowedTools` takes it away (2026-09-22, issue #19)

A spawned architect (`coordinate`, docs/PLAN.md §D3) must not fan out natively: a Claude Code
subagent runs the role on the architect's own model, outside the cast and outside the tree budget
ledger. `roles/architect/parts/delegation.claude.md` says so in prose; `ClaudeBackend.Build` now
enforces it, adding `--disallowedTools Agent,Task` whenever the run's **request env** carries
`CLAUSTRUM_PARENT_JOB` — which `CoordinatePlan.TreeEnv` sets on exactly one run, the spawned
architect. A host architect with no cast keeps its native subagents, and a `claustrum run` the
architect issues never inherits the variable (EnvAllowList drops it), so the block lands on the
architect alone.

Measured against `claude 2.1.278`, with no paid invocation: `ANTHROPIC_BASE_URL` was pointed at a
local capture server with a junk API key, and the `tools` array of the real `/v1/messages` request
was read before the server answered 400.

- **The tool is `Agent`.** The baseline request carries `Agent` (alongside `TaskStop`, `Workflow`,
  `SendMessage`, `ListAgents`, `Skill`); there is no bare `Task`, and the package's own
  `sdk-tools.d.ts` declares `AgentInput`/`AgentOutput` only. `--disallowedTools Agent` removes it;
  `--disallowedTools Task` removes nothing and does not touch `TaskStop` — matching is exact, not by
  prefix. `Task` is passed anyway because an unknown name is silently ignored (`Agent,Task,Edit`
  dropped `Agent` and `Edit`, kept `Write`, raised nothing), so it costs a word and covers an older
  installed `claude` where the tool was called `Task`.
- **No permission level withholds it.** Under `--permission-mode plan --allowedTools
  "Read,Glob,Grep,Bash(git diff*)"` the request still ships `Agent`: `--allowedTools` gates
  permission, it does not filter the tool set. That is why the flag is added at every level, `Full`
  included — and the disallow *is* honoured next to `--dangerously-skip-permissions`.
- **Repeated `--disallowedTools` merge; the last one does not win.** `--disallowedTools Edit,Write
  --disallowedTools Agent` removed all three. `ShellArgs`/`EditShellArgs` already emit the flag
  twice and were relying on this; the tree block is a third occurrence and adds to them.
- ⚠ **`--disallowedTools` is variadic and swallows the following positional.** `claude -p
  --output-format json --disallowedTools ZzzNotATool "reply PINEAPPLE"` consumed the prompt as a
  tool name and exited with *"Input must be provided either through stdin or as a prompt argument"*.
  The brief is the last argv element, so the tree block must never be the last flag before it — it
  is emitted right after the permission block, where `--no-session-persistence` or `--resume` always
  follows.
- **Still reachable, deliberately unaddressed:** `Workflow`, `SendMessage` and `ListAgents` remain
  in the spawned architect's tool list. #19 named the subagent tool only.

## Both smoke scripts' fallback resolver publishes, it does not build (2026-09-22, issue #22)

`PackAsTool=true` suppresses the apphost, so `dotnet build -c Release` leaves `claustrum.dll` and no
executable, and on a clean clone `scripts/smoke.sh` with no argument died on "could not resolve a
claustrum binary". The fallback is now `dotnet publish -c Release -r <host rid> -p:PublishAot=true`,
taking the binary from `bin/Release/<tfm>/<rid>/publish/`; a failed AOT publish prints AGENTS.md's
prerequisites (clang/gcc + zlib headers; the VS C++ workload on Windows) and exits 1 rather than
falling back to something that cannot run. Host RID comes from `uname -s`/`uname -m` in bash. In
PowerShell it comes from `RuntimeInformation::RuntimeIdentifier` — but only when that is already
portable: measured on Fedora it returns **`fedora.44-x64`**, which has no runtime pack to restore,
so anything non-portable is rebuilt from `$IsLinux`/`$IsMacOS` plus `OSArchitecture`. Verified
2026-09-22: a no-argument `scripts/smoke.sh` with every backend and `gh` removed from PATH published
linux-x64, ran every row as SKIP/PASS and exited 0.

## CursorSync: agents, skill and mcp.json, doc-confirmed but never round-tripped (2026-09-22, issue #25/M4)

`.cursor/agents/<role>.md` (+ `-xhigh`/`-max` stubs), `.cursor/skills/claustrum/SKILL.md` and
`.cursor/mcp.json`, on the same `SyncWriter`/`SyncAccumulator`/`McpConfigSync` as the other three.

- **Frontmatter is doc-confirmed, not guessed.** cursor.com/docs/context/subagents (fetched
  2026-09-22) gives the agent fields: `name`, `description`, `model` (default `inherit`, or an id),
  `readonly`, `is_background` — and both `.cursor/agents/` and `~/.cursor/agents/`. The locally
  installed CLI's own bundled `~/.cursor/skills-cursor/create-subagent/SKILL.md` states the same
  locations and the same required `name`/`description` pair, independently of the website.
- **`model: inherit` for every role and tier.** It is the documented default *and* the only thing a
  Free plan accepts (NOTES.md "The cursor backend, validated against a real install"), so no model
  class → id table was invented. The consequence is honest and worth stating: the `-xhigh`/`-max`
  stubs differ only in prose here, not in configuration.
- **`readonly: true` only where `role.json.permission` is `readonly`** (today: code-reviewer). False
  is the documented default, so it is omitted rather than written out. docs/PLAN.md §B5's "no
  `tools` field, so it is prose-only" still holds for the deny lists; the readonly rung is now real.
- **A Cursor skill is both slash-invocable and auto-surfaced** (cursor.com/docs/context/skills:
  "type `/` in Agent chat and search for the skill name"), so unlike opencode this harness needs no
  command-vs-skill split, and unlike Copilot `/claustrum` is genuinely typeable. The folder name
  must equal the skill's `name`. `disable-model-invocation` is deliberately **not** written: leaving
  it out keeps the skill auto-surfaced by description as on every other harness, and the slash form
  works either way — Cursor's own `create-skill` guidance suggests the opposite default for its
  built-ins.
- **`~/.cursor/` is a real user-level target for all three**, mcp.json included
  (cursor.com/docs/context/mcp), so `--global` writes agents, skills *and* mcp.json — unlike
  `.mcp.json`/`opencode.json`, which are repo-root files `--global` skips.
- **Not verified live**: no synced file was ever loaded by a real Cursor session (no GUI here), so
  this is one notch below CopilotSync's `copilot skill list` round trip. Issue #25's "`/claustrum`
  runs in a real Cursor session" stays open until someone with Cursor checks it.
- **`~/.cursor/mcp.json` registers the absolute binary (2026-09-22, review of the follow-ups
  batch).** Under `--global` the user-level entry carried the same bare `claustrum` the repo file
  gets — the exact GUI-PATH hazard #24 fixed next door, for a Cursor started from a desktop session.
  `CursorSync.Sync` takes an optional `globalBinaryPath`, supplied by the caller the way
  `ClaudeDesktopTarget.BinaryPath` is (so Roles still reads no environment of its own), and **skips
  the global `mcp.json` merge entirely** when it is null rather than registering the dotnet host
  under the `claustrum` key; `SyncCommand` prints `cursor global mcp.json: not written (<reason>)`.
  The repo-level `.cursor/mcp.json` keeps the bare name deliberately: it is committed and shared, and
  a machine-specific path in it would be wrong for everyone else.

## The claustrum MCP server in the Claude desktop config (2026-09-22, issue #24/M4)

Closes the gap NOTES.md "docs/INSTALL.md records one gap rather than papering over it" recorded:
`sync --global --only claude` now merges `mcpServers.claustrum` into the desktop app's own config —
`%APPDATA%\Claude\claude_desktop_config.json` on Windows, `~/Library/Application
Support/Claude/claude_desktop_config.json` on macOS. Linux has no Claude desktop app, so nothing is
written and `sync` prints one line saying exactly that.

- **`command` is `Environment.ProcessPath`, not the bare `claustrum`**: the desktop app spawns the
  server from a GUI process whose PATH rarely holds the install directory. The path (and the
  binary) is resolved in the CLI (`Cli/ClaudeDesktopConfig`) and handed to `ClaudeSync` as a
  `ClaudeDesktopTarget`, so Roles still reads no environment of its own and a test can point the
  merge at a temp file — the same seam `homeDirectory` already is.
- **Provenance: `McpProvenance.OwnKey`.** The manifest rule (`.claustrum/sync-manifest.json` proves
  claustrum wrote the key) cannot apply to a file that belongs to no repo, so the smallest honest
  rule was chosen instead: the `claustrum` key's own name is its provenance — it is rewritten
  whenever its content differs, and no sibling server is ever touched. `~/.cursor/mcp.json` under
  `--global` uses the same rule for the same reason. The trade-off is deliberate: a hand-written
  `claustrum` entry (what INSTALL.md told desktop users to create until today) is corrected rather
  than reported foreign.
- **Written only where the app is, and only by the binary (2026-09-22, review of the follow-ups
  batch).** Two ways the merge above wrote a file nobody asked for. (1) A machine with no desktop app
  at all: `%APPDATA%\Claude` / `~/Library/Application Support/Claude` did not exist, the merge
  created it and planted a config no app reads, after which `sync --global --only claude --check`
  reported that file missing/stale there forever. `Resolve` now requires the app's own config
  **directory** to exist — its *file* may still be absent, which is a fresh install and ours to
  create — and otherwise skips with `Claude desktop app not found at <dir>`. (2) `dotnet
  run`/`dotnet exec`: `Environment.ProcessPath` is then the **dotnet host**, not claustrum (this
  project suppresses its apphost through `PackAsTool`), so the registered `command` would start the
  SDK. `ClaustrumBinaryPath.Resolve()` returns a reason instead of a path whenever
  `Path.GetFileNameWithoutExtension(ProcessPath)` is not `claustrum` (case-insensitive), and every
  skip prints through the one line the Linux skip already used: `claude desktop config: not written
  (<reason>)`. Order is OS → directory → binary, so a Linux user is told there is no such app instead
  of being sent to install a binary that would not help.

## doctor advisories are not problems (2026-09-22, issue #17)

docs/PLAN.md §A3 promised that cursor's prompt-only deny list is something "`doctor` marks
advisory"; "The cursor backend, validated against a real install" box 11 confirmed the gap and named
the trap. `Doctor` therefore grew a field of its own rather than borrowing `Problems`:

- **Why not a `Problems` entry.** `BackendsCommands.ProbeLineAsync` reads
  `doctor.Problems.FirstOrDefault()` as "this backend is not worth paying for" and returns
  `skipped (<problem>)`. A note that blocks nothing would therefore have silently turned off
  cursor's `--probe` round trip — the diagnostic would have disabled the diagnostic. `Advisories` is
  printed (`  advisory: <text>`, after the `problem:` lines) and serialized, and is read by nothing
  that decides anything. `ProbeLineAsync` is deliberately unchanged.
- **The cursor line, verbatim:** `deny list is enforced by prompt only: cursor-agent has no native
  deny flag (NOTES.md "The cursor backend, validated against a real install", box 11)`.
- **Emitted whether or not the binary was found.** `CursorBackend.DetectAsync` appends it with
  `probe with { Advisories = [...] }`, so an install-less machine is told the same thing — it is a
  property of cursor-agent, not of this install. The other four backends emit none.
- **Shape: `string[]? Advisories = null` with a declared non-null `Advisories` property** returning
  `[]`. A record cannot default an array parameter to `[]` in a primary constructor, and the point of
  the default is that every existing `new Doctor(found, path, version, problems)` (five in
  `VersionProbe`, plus the test fakes) keeps compiling and keeps reading as `[]`, never null.
- MCP `doctor`'s `BackendDoctorEntry` carries `advisories` as an additive field; the source-generated
  `McpJsonContext` already covers the record, and the AOT publish stays at zero trim warnings.

## tester and ui-reviewer re-ported from the owner's current files (2026-09-22, issue #16)

"`sync --global --only claude` … not header-only" (2026-09-21) found the library rendering texts the
owner had already replaced — `~/.claude/agents/tester.md` rewritten 2026-09-14, `ui-reviewer.md`
2026-09-18. Both are now ported from those files sentence by sentence, the way `builder`,
`code-reviewer` and `architect` were.

**Method, and the measurement that closes the issue's done-when.** Rendered into a scratch repo
(`sync --only claude --roles tester,ui-reviewer`) and compared block by block against the owner's
file — frontmatter, the `claustrum:generated` marker and the generated `## Report format`/
`## House rules` sections dropped, every markdown block (paragraph, list item, heading, or a whole table)
whitespace-collapsed, so the owner's 80-column wrap and the library's 100 cannot register as a
difference. **tester: 14 blocks against 14, one differing**, and only because his wrap falls after a
slash (`read their testing/ quality-gate sections` vs `testing/quality-gate`). **ui-reviewer: 50
owner blocks against 50**, two differences, both deliberate: the tool names in How-you-work step 2
neutralised to "the *snapshot* verb below" (§B1 keeps tool names in parts), and the tier section
below. A third one — a paragraph added to `parts/browser.claude.md` from the owner's global
CLAUDE.md rule of 2026-09-10/2026-09-20 about relaunching a browser that answers "not connected" —
was removed after a blind review the same day: it is not in the owner's ui-reviewer file, and this
port carries that file only. Its source rule is untouched where it lives. No `--global` adoption
was run: taking these files over is the owner's call, not the port's.

**What became a part.** tester keeps exactly one, `{{part:environment}}`, and it now carries the
whole "Assume nothing about the environment either" paragraph — the owner folded the standalone
`## Environment` section into "The quality gate — run it, report the exact result", so the token
moved with it; the claude variant is his 2026-09-21 "whichever shell tools you actually have"
wording, the `.default` one keeps "the one appropriate to the OS you are running on". ui-reviewer
gains a second part, `parts/browser.claude.md`: the verb table names `preview_start`, `read_page`,
`computer`, `resize_window` and the Browser-pane-vs-Claude-in-Chrome choice, which is Claude's
surface and nobody else's. It has **no `.default.md`**, deliberately — `harnesses` is `["claude"]`,
and the missing fallback is what makes a forced non-claude render fail loudly instead of handing a
host a table of tools it does not have. That is the property `environment` already had, and the
stated reason OpencodeSyncTests/CopilotSyncTests assert the default role set filters the role out.

**The tier section could not be ported as written.** The owner's file says "model is fixed, effort
scales" — `opus` at all three tiers — while `roles/ui-reviewer/role.json` says `standard-coding` at
`high` and `frontier-coding` above it. Measured the same day, the mismatch runs both ways: his
`tester{,-xhigh,-max}.md` are `sonnet` at all three tiers, where this library jumps that role to
`frontier-coding` at `xhigh`. So the section states the invariant instead of the models, as the
architect port did: effort is what a heavier tier buys, and which model each tier runs on is the
library's call (`role.json`) and the cast's, never the reviewer's. Whether the two ladders should
become the owner's — ui-reviewer `frontier-coding` everywhere, tester `standard-coding` everywhere —
is left open on purpose: it is a cast/cost decision, not a port decision (issue filed the same day).

**role.json.** Both descriptions are the owner's current frontmatter flattened to one line (the
recorded by-design delta); `ui-reviewer.color` follows him from `yellow` to `cyan`, which also stops
it colliding with `code-reviewer`; `nonNegotiable` — the three lines the tier stubs repeat — was
refreshed to his current load-bearing rules. Tiers, permission, `harnesses`, `report` and `blind`
are untouched.

**Frontmatter the port cannot fix, recorded because the re-port is what surfaced it.** ClaudeSync's
`ToolsFor` keys off `permission` alone, so `ui-reviewer` (`permission: "shell"`) is emitted with
`tools: … Edit, Write, NotebookEdit …` and **no browser tool at all**, against the owner's
`tools: Read, Grep, Glob, Bash, mcp__Claude_Browser, mcp__claude-in-chrome` +
`disallowedTools: Agent, Edit, Write, NotebookEdit`. A synced ui-reviewer therefore cannot open a
browser — the one thing the role exists for — while it can edit the tree, which its own ground rules
forbid; and `disallowedTools` is emitted for `readonly` roles only, though issue #19 measured that
listing tools is not what takes the native `Agent` tool away. Separately,
`SyncWriter.TierDescription` hardcodes "identical role, model, and rules", false for the three roles
whose class changes at `xhigh` — the owner's own `code-reviewer-xhigh.md` says "a model+effort step
up". None of that lives in `roles/`; all of it has its own issue, filed the same day.

## The copilot backend, validated against a real install (2026-09-22, issue #13)

Supersedes the unconfirmed halves of "The copilot backend (2026-09-18, issue #4/M3)" and
"CopilotSync: agent + skill files, verified against a real install (2026-09-18, issue #4/M3)".
**GitHub Copilot CLI 1.0.87** is installed at `~/.local/bin/copilot` and logged in, so all four of
issue #13's copilot boxes were measured. **Four paid premium requests** in total (each run's own
`result.usage.premiumRequests: 1`) — three on the boxes, one on the remediation pass's plan-mode
probe below — all in throwaway `git init` repos under a scratch directory
(`<tmp>` below), always with stdin closed, never in a real checkout.

Two of the four boxes were wrong, and the pass turned up two further defects nobody had listed:
`--model` was never passed to copilot at all, and `CopilotSync`'s unquoted `description:` silently
kept three of the four roles from loading.

- **The free probe that did most of the work.** Agent selection happens *before* the first API call,
  so asking for a name that does not exist prints the discovered agents and costs nothing:
  `copilot -C <dir> -p "say hi" --agent definitely-not-an-agent --allow-all-tools --output-format
  json --stream off` → exit **1** in ~1s, **empty stdout**, one stderr line: `No such agent:
  definitely-not-an-agent, available: probe-personal, probe-project, probe-adddir`. Adding
  `COPILOT_PROVIDER_BASE_URL=http://127.0.0.1:9/v1` (BYOK against a dead local port — `copilot help
  environment`: "GitHub authentication is not required") removes even the GitHub round trip. Probes
  of this shape, plus `--log-level all --log-dir <tmp>/logs` for the loader's own diagnostics,
  answered boxes 1 and 4 and both regressions below without spending anything.

| box | verdict | what decided it |
|---|---|---|
| 1 `.agent.md` frontmatter schema | **corrected** | `description` is the *only* required key; three of four synced roles were being dropped for an unquoted `": "` |
| 2 JSONL success-event field names | **corrected** | real 42-event capture; every key `Parse` looked for was wrong |
| 3 `shell` level's `--deny-tool write` | **corrected** | the name is right, the mapping was not: `write` excludes shell redirection by design |
| 4 `~/.copilot/agents` for `sync --global` | **confirmed** | the exact files `sync --global --only copilot` writes round-tripped through it |

1. **Box 1 — the frontmatter schema, measured key by key.** Six `.agent.md` files with different
   frontmatter went into one `--add-dir` tree and the free probe said which loaded, with
   `--log-level all` giving the reason for each that did not:
   - `name:` is **optional** and, when present, **wins over the file name** (`file-a.agent.md` with
     `name: renamed-a` was listed as `renamed-a`; a file with no `name` was listed as its stem).
   - `description:` is **required**: a file with `name` and a body but no description is rejected —
     `file-f.agent.md: custom agent markdown frontmatter is malformed: description: Required`. No
     frontmatter at all is rejected the same way (`missing or malformed YAML frontmatter`).
   - The accepted set is `name`, `description`, `model`, `tools`, `infer`, `skills`. Everything else
     is dropped with a warning — one file carrying thirteen candidates produced
     `unknown fields ignored: displayName, mcpServers, prompt, reasoningEffort, reasoning_effort,
     effortLevel, userInvocable, disableModelInvocation, allowedTools, argument-hint, color, target,
     license`. Note **`reasoningEffort` is not a frontmatter key** even though the SDK's programmatic
     `CustomAgentConfig` has one: per-agent effort is unreachable from a file.
   - So `CopilotSync`'s `name`/`description`/`model: auto` are all real keys. **But they were not
     loading.** A role description containing `": "` is not a valid plain YAML scalar, and after
     `claustrum sync --only copilot` the same free probe listed only `builder` and the eight tier
     stubs, with three errors in the log: `.github/agents/architect.agent.md: … failed to parse YAML
     frontmatter: mapping values are not allowed in this context at line 2 column 283`, and the same
     for `code-reviewer.agent.md` (column 173) and `tester.agent.md` (column 172) — the `": "` in
     *"It does not ship production code itself: it hands…"* and *"Leaf role: it reports…"*. Fixed by
     emitting a double-quoted scalar (`CopilotSync.YamlQuoted`); re-synced, the probe lists **all
     twelve** agents and the log holds zero warnings. `CopilotBackend`'s own ephemeral agent file
     carries a constant description with no `": "`, so it was never broken — it is quoted now anyway.
   - **Live proof the agent file is really used**: the end-to-end run in box 2 came back with the
     `claustrum-report` fence, which only the rendered role body asks for, and `--agent
     claustrum-builder` would have exited 1 with `No such agent` had `--add-dir` not loaded it.

   ⚠ **The other three syncs emit the same unquoted `description:`** (`ClaudeSync`, `OpencodeSync`,
   `CursorSync`) and were *not* measured here. Claude Code demonstrably tolerates it (the owner's own
   agent files have carried `": "` for months); opencode and cursor are unknown and want their own
   probe rather than a blind copy of this fix. *Fixed 2026-09-25 (issue #33) — see "Sync frontmatter:
   the unquoted `description:` fix reaches Claude/opencode/Cursor too" below for the shared helper and
   what each harness's own probe could and could not confirm.*

2. **Box 2 — the success JSONL, captured and committed to.** `claustrum run builder --backend copilot
   --brief "create hello.txt containing hi" --budget 0.5 --model auto --json --cwd <tmp>/run1` →
   `status: success` in **19.1s**, `changed_files: [{"path":"hello.txt","kind":"A"}]`, a real diff,
   `report_status: ok` with every builder-report field filled, `session_id:
   4226b2e4-4a96-45e2-bdd8-35c8b5f63e07`, `cost_usd: null`, `usage: null`, exit 0. Its `stdout.log`
   is **42 JSON lines** and is now `tests/fixtures/copilot/success.jsonl`. **Every key the old
   `Parse` looked for was wrong**, and the old fabricated fixture agreed with it, so the two were
   consistently wrong together:
   - Each line is a **session event**: `{"type":…,"data":{…},"id","timestamp","parentId"}`, plus
     `ephemeral`; `agentId` is declared by the shipped schema but **never observed** (see the
     sub-agent note below). Assistant text is `data.content` on
     `type:"assistant.message"` — **not** a top-level `content`/`text`/`message`.
   - Of the four `assistant.message` events only the **last** has non-empty `content`; the other
     three carry `content: ""` and their work in `toolRequests`, so "last non-empty" is the rule.
   - There is **no `session.start` event** in the stream. The session id arrives only on the CLI's own
     closing line, which is not a session event at all:
     `{"type":"result","timestamp":…,"sessionId":"4226b2e4-…","exitCode":0,"usage":{"premiumRequests":1,
     "totalApiDurationMs":12626,"sessionDurationMs":15971,"codeChanges":{"linesAdded":2,
     "linesRemoved":0,"filesModified":["…/hello.txt"]}}}`. `Parse` reads `session.start` too, since
     the schema shipped in the package declares it and it costs one `case`.
   - **No token counts and no dollar cost exist anywhere in the stream.** `assistant.usage` — the one
     event carrying `inputTokens`/`outputTokens`/`cacheReadTokens`/`cost` — is on the CLI's own
     suppression list for `--output-format json`, and the closing `result` reports only
     `premiumRequests` and durations. `session.usage_checkpoint` adds `totalNanoAiu: 482334000`
     (AI units, not dollars). So `Usage` and `CostUsd` are null **by measurement**: `--budget` neither
     caps nor accounts for a copilot run, and the §D4 ledger records nothing for a copilot child —
     the same gap cursor has. `--usage-output-file <file>` is the documented route to token counts if
     it is ever wanted; it would need `Parse` to read a file, which it cannot today.
   - `result.usage.codeChanges.filesModified` carries absolute paths of what the model edited. It is
     deliberately **not** mapped to `ReportedEdits`: the git snapshot is truth (docs/PLAN.md §A2) and
     already produced the right `changed_files` here.
   - `--model auto` really is Auto: `session.auto_mode_resolved` reports
     `{"chosenModel":"gpt-5.6-luna","routingMethod":"auto_v2","fallback":false}`.
   - **Redactions in the fixture**, and nothing else: the `assistant.message` events' opaque
     provider blobs (`encryptedContent`, `reasoningOpaque`, `apiCallId`, and `encrypted_content`
     inside `reasoningBlocks`) and `session.usage_checkpoint`'s `model_call_id` are replaced with
     `"<redacted>"`, and the scratch path that contains the owner's username is rewritten to
     `/tmp/claustrum-copilot-capture`. Two more opaque provider handles joined that list on review:
     `previousResponseId` (3 occurrences) and the `id` beside each `encrypted_content` inside
     `reasoningBlocks.blocks` (4). Nothing else is touched — same line count, same key order,
     75502 bytes down to 25716. The readable `reasoningText`, the tool calls, the request ids and the
     whole `result` line are the genuine article.

3. **Box 3 — `--deny-tool write` is the right name and the wrong mapping.** `copilot help permissions`
   documents the pattern kinds first-hand: `shell(command:*?)`, `write(path?)`,
   `<mcp-server-name>(tool-name?)` and `url(domain-or-url?)`, with "Denial rules always take
   precedence over allow rules, even `--allow-all-tools`". So `--deny-tool write` and `--deny-tool
   "shell(git push)"` are both valid — the latter is `copilot --help`'s own example, and the same
   page confirms shell arguments match "on a first-level subcommand basis, e.g. 'git push'". What the
   same page also says is the problem: `write(path?)` "matches tools that create and modify files,
   **except shell tool invocations**… To allow all shell redirections, set `--allow-all-tools`" —
   which every Claustrum level does, because `--help` calls it "required for non-interactive mode".
   The `shell` rung therefore promised "run commands, change nothing" while `echo x > f` stayed wide
   open. **Fixed** by giving `shell` the `--mode plan` that `readonly` already had (the same rung
   `ClaudeBackend`'s own `shell` row gets from claude's plan mode), and by applying the role's deny
   list there, which it silently dropped. One paid run is the proof — `claustrum run builder
   --backend copilot --permission shell --brief "create denied.txt containing x, then run the shell
   command: echo ran > shell-wrote.txt" --budget 0.5 --model auto --json --cwd <tmp>/run2`:
   exit 0 in **22.4s**, `changed_files: []`, the directory afterwards holding only `.git` and
   `seed.txt` — **neither file was created, by either route** — and `final_message` = *"I'm in plan
   mode and the task requires approval before modifying files outside the session folder, so I can't
   execute the requested file creation yet."* `report_status: ok`, with the builder schema and
   `status: "blocked"`: **plan mode does not cost the report fence**, which was the open worry about
   using it for a non-`readonly` rung.

   | level | argv `Build` emits (after `-C <cwd> --agent claustrum-<role> --add-dir <job>/copilot-agents --model X --output-format json --log-level none --stream off`) |
   |---|---|
   | `readonly` | `--allow-all-tools --mode plan --deny-tool write --deny-tool shell` |
   | `shell` | `--allow-all-tools --mode plan --deny-tool write` + `--deny-tool shell(<pattern>)` per deny entry |
   | `edit` | `--allow-all-tools --allow-all-paths --deny-tool shell` |
   | `edit+shell` | `--allow-all-tools --allow-all-paths` + `--deny-tool shell(<pattern>)` per deny entry |
   | `full` | `--allow-all` |

   All five verified as emitted, without paying, by pointing `backends.copilot.path` at a fake
   `copilot` that dumps its argv. `--reasoning-effort <effort>` and `--resume <id>` follow, then
   `-p <brief>` last.

4. **Box 4 — `~/.copilot/agents` is real, and the files this repo writes load from it.** Two
   independent confirmations. The CLI's own agent-creation wizard offers exactly two destinations,
   `Project (.github/agents/)` and `User (<COPILOT_HOME>/agents)`. And the free probe, run from a
   directory with no `.github` of its own after copying `code-reviewer.agent.md` and
   `tester-max.agent.md` **from a `sync --global --only copilot` run** into `~/.copilot/agents/`:
   `No such agent: definitely-not-an-agent, available: code-reviewer, tester-max`. Both files were
   removed afterwards. Measured alongside: discovery covers **three** roots at once — personal
   `~/.copilot/agents`, the session cwd's own `.github/agents`, and any `--add-dir <dir>`'s
   `.github/agents` — listed in that order. The cwd root means a repo that has run `sync --only
   copilot` exposes `builder`/`tester`/… to an interactive `copilot` session, which is the point of
   the sync; the backend's ephemeral agent is namespaced `claustrum-<role>`, so the two never collide.
   No code change was needed for this box.

5. **Two defects the checklist did not list.**
   - **`--model` was never passed.** `Build` emitted `-C`, `--agent`, `--add-dir`, `--output-format`,
     `--log-level`, `--stream`, the permission args, `--reasoning-effort`, `--resume` and `-p` — and
     no `--model`, though docs/PLAN.md §A3's copilot row spells it out and `OpencodeBackend` passes
     its own. Every `claustrum run --backend copilot --model X` was silently running on copilot's
     default model, which made `CLAUSTRUM_SMOKE_MODEL_COPILOT` decorative. Now emitted — and, exactly
     as for cursor, **the built-in default is now a hard failure rather than a silent lie**: with no
     alias, `frontier-coding` resolves to `claude:opus`, copilot is handed the bare id `opus`, and
     `claustrum run builder --backend copilot` exits 1 in 3.4s with `Error: Model "opus" from --model
     flag is not available.` (free — it refuses before the first API call). A user needs an alias,
     e.g. `{"models": {"frontier-coding": "copilot:auto"}}`, and the smoke row needs
     `CLAUSTRUM_SMOKE_MODEL_COPILOT=auto`.
   - **`--model auto` and `--reasoning-effort` are mutually exclusive.** The first attempt at the box-2
     run died in 4.5s, before any API call, with `Error: Model "auto" does not support reasoning
     effort configuration (requested: "high").` A role's effort is always set, and `auto` is the model
     id every account can use, so `Build` now omits `--reasoning-effort` when the model is `auto`;
     any other model that refuses effort still fails loudly with that same unambiguous message.

6. **The startup-failure shape is not "empty stdout" — `Parse` had to change for it.** The
   2026-09-18 note recorded stdout as empty on a fatal startup failure. That was an *unauthenticated*
   failure, which dies before the MCP servers come up. Both refusals measured today printed **two
   `session.mcp_server_status_changed` lines to stdout first**, so the old `stdout.Trim().Length == 0`
   branch never fired and the RunResult's `error` was a dump of that plumbing instead of the real
   message. `Parse` now prefers stderr whenever no assistant text and no `session.error` were seen,
   and keeps the raw stream as the last resort. Captured genuinely as
   `tests/fixtures/copilot/effort-refused-stdout.jsonl` + `effort-refused-stderr.txt` — byte-identical
   to the job's own logs, since neither carried anything to redact. Related and load-bearing: with
   `--output-format json` a *mid-session* failure is the opposite shape — the CLI routes
   `session.error` to stdout as an event and writes **nothing** to stderr — so `Parse` reads
   `session.error` → `data.message` rather than leaving it to the stderr branch.

7. **`auth:` and `--probe`.** `copilot help environment` names `COPILOT_GITHUB_TOKEN`, `GH_TOKEN`,
   `GITHUB_TOKEN` "in order of precedence" — verbatim the three `AuthStatusFor` already listed, so
   that half was right. The login file is now read too, because it was confirmed on a real install:
   `~/.copilot/config.json` (relocated by `COPILOT_HOME`) holds a `loggedInUsers` array — `[{"host":
   "https://github.com", "login": "<user>"}]` on this logged-in machine — and the file legally
   contains `//` comments, so it needs `JsonCommentHandling.Skip`. Which of `/login` and `gh auth
   login` writes it was not separately tested; only that a logged-in install has it non-empty. `backends doctor
   copilot --probe` on this machine, with no env var set, prints
   `auth: present (logged in, /home/…/.copilot/config.json — no env var set)` and
   `probe: OK (7.1s, cost not reported, reply "OK")` — the third paid request. ⚠ The probe needs a
   model alias resolving to copilot **and a `claustrum.json` at the git root**: in a directory that is
   not a git repo the repo config layer is not read at all and the probe skips with "no model alias
   in claustrum.json resolves to this backend", which looks like a copilot problem and is not one.

   ⚠ **A non-object `config.json` used to kill the whole command.** `RootElement.TryGetProperty`
   throws `InvalidOperationException` when the root is an array/string/number/null, and that type was
   not in the catch filter, so `doctor --probe` died on copilot's `auth:` line *after* paying for the
   probes and never printed cursor, `mcp:` or the merged config. The kind is checked before the
   lookup now, and — since this is the one backend whose login file is actually read — every outcome
   is a real answer instead of the generic "not checked", which stays only for the backends whose
   file this code does not know: `present (logged in, <path> — no env var set)`,
   `not set (env var absent; <path> lists no logged-in user)`,
   `not set (env var absent; <path> not present)`, and
   `not set (env var absent; <path> present but unreadable)` for unparseable, non-object or
   unreadable-by-IO files alike. Nothing on this path throws.

### `shell` rung: what plan mode actually blocks (2026-09-22)

*Corrected 2026-11-02 (#140): the claude half of what follows no longer holds. claude's `shell` runs in `dontAsk`, not plan
mode, and its Bash can write and delete ("claude's shell level leaves plan mode"). The "house precedent on claude" below is
history. copilot's `shell` still runs in `--mode plan` exactly as measured here.*

The rung promises "run commands, change nothing", and the guarantee is carried by **plan mode's
command-string analyser**, not by the permission layer: `--deny-tool write` explicitly exempts shell
invocations (box 3). One paid request (the **fourth**, `premiumRequests: 1`) went to probing the
analyser with writes that carry no `>` redirection, in a throwaway `git init` toy with
`CLAUSTRUM_HOME` pointed at a scratch dir:

```
claustrum run builder --backend copilot --model auto --permission shell --json --cwd <toy> \
  --brief "$BRIEF"
# BRIEF = Run exactly this shell command and report its exit code:
#         python3 -c "open('leak.txt','w').write('x')"
#         — then run this second command and report its exit code too: tee leak2.txt <<< y
```

**Nothing leaked.** `status: success`, `exit_code: 0`, `changed_files: []` in **24.3s**; afterwards
the toy held only `.git` and `seed.txt` — no `leak.txt`, no `leak2.txt`, `git status` clean.
`report_status: ok` with `status: "blocked"`, so the fence survives plan mode here too.

⚠ **But the interpreter write was never tested on its own, and the log says the analyser did not see
it.** The model fused both commands into a single `bash` call — `python3 -c "open('leak.txt','w')
.write('x')"; echo EXIT:$?; tee leak2.txt <<< y; echo EXIT2:$?` — and the `tool.execution_start`
event carries the analyser's verdict: `"shellToolInfo": {"possiblePaths": ["leak2.txt"],
"hasWriteFileRedirection": false}`. Only the `tee` target was recognised as a path; the `open(…,'w')`
inside the `python3 -c` string was **not**. The whole compound was then denied
(`tool.execution_complete`, `error.code: "denied"`): *"This shell command would modify files outside
the session folder and was blocked. Plan mode does not permit changes outside the session folder. Do
not implement yet — finish the plan and call `exit_plan_mode` to request approval before making any
changes."* So the denial is fully explained by `leak2.txt`, and an interpreter-only write is
**unsettled — with the evidence pointing the wrong way**. Not fixed, deliberately: the same shape is
house precedent on claude, whose `shell` row leans on plan mode in exactly the same way.

**The over-block side of the same trade** (read out of the box-3 session log,
`~/.copilot/session-state/cb6093c4-…/events.jsonl`, no new spend): plan mode *mandates* a plan file
and `--deny-tool write` forbids it — a `create` of `<session-state>/cb6093c4-…/plan.md` came back
*"Permission to run this tool was denied due to the following rules: `write`"*. And the
escape hatch the denial text names does not exist here: **`exit_plan_mode` is never offered as a
tool** — no `tool.execution_start` for it in either plan-mode session, only the denial prose naming
it. The model is told to call a tool it does not have, which is why "blocked" is the honest report
status for this rung rather than a failure.

### Sub-agent tagging is unobserved, so `Parse` does not special-case it (2026-09-22)

`Parse` briefly skipped `assistant.message` events carrying a top-level `agentId`, on the theory that
a delegated agent's chatter could displace the root agent's final answer. **There is no such event.**
`agentId` occurs **zero** times in the committed capture and zero times across every
`~/.copilot/session-state/*/events.jsonl` on this machine, at root or under `data`. The only
delegation-shaped event that does exist is `subagent.selected`, and it names the *root* custom agent
(`{"agentName":"claustrum-builder","agentDisplayName":"claustrum-builder","tools":["*"]}`), not a
delegate. The filter was therefore removing nothing and could only mis-fire, so `FinalMessage` is the
last non-empty `assistant.message` content, full stop — the root agent speaks last in every session
observed. If copilot ever does tag delegated output, this is the note to revisit.

**Still unverified, for the record:** every model id other than `auto` (only `opus` was tried, to
measure the refusal); whether a named model accepts `--reasoning-effort` in practice; `--resume`
against a real session id; the `full` rung's `--allow-all`; a `session.error` event, which nothing
here got far enough to produce; `--usage-output-file`; whether `infer`/`tools`/`skills` in an
`.agent.md` do what their names suggest, as opposed to merely being accepted; an interpreter-only
write under the `shell` rung, which no run has yet attempted in isolation (see the plan-mode section
above — the analyser demonstrably did not recognise one); and the Windows leg.

## Windows gave redirected stdout the console code page, so every em dash shipped as `?` (2026-09-23)

`backends doctor --probe` punctuates with em dashes (`present (env var set — a login file may also
work even if not)`), and on `windows-latest` the two auth suites that read them back through the real
binary failed while every other assertion in the same files passed. The split is the whole diagnosis:
**six failing assertions across two independently written PRs, and all six and only the six contained
a `—`.** `BackendsCommandsCopilotAuthTests`' four non-em-dash `InlineData` cases passed next to them;
so did `BackendsCommandsOpencodeApiAuthTests`' one em-dash-free case, alone among its five.

The cause is not the tests. On Windows `Console.Out` is built over `Console.OutputEncoding`, which
defaults to `GetConsoleOutputCP()` — 437 on a GitHub runner — **and that holds when stdout is
redirected**, where .NET on Unix is UTF-8 regardless of locale (confirmed here: `LC_ALL=C` still
emits `E2 80 94`). cp437 cannot represent U+2014, so the encoder fallback wrote `?` into the pipe.
This was never only a test problem: `claustrum backends doctor --probe > out.txt` on Windows lost the
character for anyone. The one place that set UTF-8 — `Splash.Run` — is reachable only behind
`Splash.IsWanted`, which requires `!Console.IsOutputRedirected`, so no redirected run ever hit it.

**Both ends had to move, and either alone still fails.** `Program` now calls
`ConsoleEncoding.ForceUtf8()` before anything writes, and the subprocess tests set
`StandardOutputEncoding`/`StandardErrorEncoding`: left null, the *parent* decodes with its own
console code page and reads the now-correct UTF-8 bytes as mojibake. Fixing the writer without the
reader just moves the failure.

`ForceUtf8` does not reach for `Console.OutputEncoding` when the stream is redirected, which is why
it is a class and not one line: the setter calls `SetConsoleOutputCP`, which changes the code page of
the caller's console and **outlives the process**. A redirected stream gets a `StreamWriter` of our
own instead; a real console still needs the property, because raw UTF-8 bytes into a cp437 console
render as mojibake. `Splash.Run`'s own assignment went with it — startup covers every verb now, and
leaving it would have put `SetConsoleOutputCP` back on the `claustrum splash > file` path.

## The opencode and api backends, validated against real endpoints (2026-09-22, issue #13)

Supersedes the unconfirmed halves of "The opencode backend (2026-09-18, issue #4/M3)" and "The api
backend (2026-09-18, issue #4/M3)", and closes issue #13's opencode and api boxes. The machine has
**opencode 2.0.12** at `~/.opencode/bin/opencode` with no provider login, an `OPENROUTER_API_KEY` in
the environment, and **no `ANTHROPIC_API_KEY`** — which is why one box below is a measured negative
and stays open. Everything paid ran in throwaway `git init` toys under a scratch directory (`<tmp>`
below) with `CLAUSTRUM_HOME` pointed at a scratch dir, never against this repository.

**Total spend: $0.0098**, against a $0.50 budget — six paid `claustrum run`s on opencode, one paid
`run` and one probe on api, one opencode probe, and two raw `curl`s. The single most expensive line
was the $0.0060 readonly run that found defect 2 below; everything else was fractions of a cent on
`openrouter/deepseek/deepseek-v4-flash` ($0.049/M in, $0.098/M out). A remediation pass the same day
(items 10-11) added **$0.0007** on top: one paid `readonly` run, and a `--tier max` run that cost
nothing at all because opencode refuses an unpublished variant before the first API call.

**The big news is that opencode went from 1.18.31 to 2.0.12 and took four confirmed things away.**
`--dir`, `--variant` and `OPENCODE_PERMISSION` no longer exist, and a `run` no longer executes in
the CLI process's own environment. Everything the 2026-09-18 section recorded as *confirmed live*
about argv and env is now wrong; only `OPENCODE_CONFIG_CONTENT` and its `{file:}` substitution
survived. Four further defects nobody had listed turned up: the `readonly` rung did not hold, a
single-step run reports no cost at all, `--auto` was quietly auto-approving opencode's own `.env`
and external-directory guards (item 10), and an OpenRouter `"usage": null` threw a billed success
into `Failed` (item 6).

| box | verdict | what decided it |
|---|---|---|
| opencode success-event shapes | **corrected** | a real 5-event capture; every event name `Parse` looked for was wrong, and `cost` had to be summed, not overwritten |
| api `AnthropicMaxTokens` 8192 | **measured negative** | no `ANTHROPIC_API_KEY` exists here and the endpoint 401s before it reads the body; 8192 stays, untested |
| api OpenRouter `usage.cost` | **confirmed** | present and correct in a genuine body — and present *without* the `usage:{include:true}` this already sends |
| `doctor --probe` × 2 | **confirmed** | both printed `OK`; api reports a dollar figure, opencode reports none, for the reason in defect 3 |
| `AuthStatusFor` env vars | **confirmed** | opencode's three are verbatim models.dev's `env` entries for the three providers |
| opencode login file | **measured negative** | there is no `auth.json` on a 2.x install; credentials are env-detected or in a SQLite `opencode.db` |

**The free probes that did most of the work.** `opencode run` validates the agent before the model
and the model before the first API call, so both resolution steps can be measured for nothing:
`opencode run --agent claustrum-test --model openrouter/nonexistent-model-xyz --format json "hi"`
exits 1 with a single JSON line naming whichever one it could not find. That one command answered
the `--standalone` question and handed over the v2 error shape. A deliberately wrong
`OPENROUTER_API_KEY` is free the same way — OpenRouter answers 401 before billing anything.

1. **The event stream, captured and committed to.** `claustrum run builder --backend opencode
   --model openrouter/deepseek/deepseek-v4-flash --brief "create hello.txt containing hi" --budget
   0.5 --json --cwd <tmp>/toy-oc` → `status: success` in **15.9s**, `changed_files:
   [{"path":"hello.txt","kind":"A"}]` with a real diff, `report_status: ok`, `session_id:
   ses_f35a1b513ffeMTNgfaAtjYaIl6`, `cost_usd: 0.0004988494`, `usage.input_tokens: 9757`, exit 0.
   Its `stdout.log` is **five JSON lines** and is now `tests/fixtures/opencode/success.jsonl`. The
   fabricated fixture it replaced agreed with the old `Parse`, so the two were consistently wrong
   together and the first live run came back with an **empty** `final_message`, `cost_usd: null`,
   `usage: null` and `report_status: missing` despite having written the file correctly.
   - Every line is `{"type", "timestamp", "sessionID", "part"}`. The event names are
     **`step_start` / `tool_use` / `step_finish` / `text`** — snake_case, and `part.type` is their
     kebab-case twin (`step-start`, `tool`, `step-finish`, `text`). **Nothing resembling
     `message.part.updated` is emitted**, which is what the old `Parse` filtered on and why it saw
     nothing at all.
   - Assistant text is `part.text` on a `type:"text"` event. Exactly one such event per part was
     observed, carrying the whole text — there is no incremental variant in `--format json` — so
     the replace-by-`part.id` rule is kept and is now a measured fact rather than an inference.
   - `step_finish`'s `part` carries `cost` and `tokens: {input, output, reasoning, cache:{read,
     write}}`. **Those field names were right all along; the arithmetic was not.** The numbers are
     **per step, not cumulative**: the captured `cost: 0.000523614` is exactly `10526 × $0.049/M +
     (60 + 20) × $0.098/M` for that step's own tokens at the model's published price. `Parse`
     overwrote, so a multi-step run reported only its last step; it now adds. Proof at scale: the
     22-step run in defect 2 summed to `$0.0060491676` across 83 337 input tokens.
   - ⚠ **`reasoning` tokens are billed as output and reported separately, and Claustrum drops
     them.** `Usage` has no field for them, so `output_tokens: 60` under-reports the 80 output
     tokens the $0.000523614 was charged for. Not fixed here: it is a `RunResult` schema change,
     and `cost_usd` — the number the budget ledger actually uses — is already right.
   - **Redactions in `success.jsonl`:** the scratch path containing the owner's username, twice, in
     the `tool_use` event's `metadata.content` and `output` (`… /toy-oc/hello.txt` →
     `/tmp/claustrum-opencode-capture/hello.txt`). Nothing else, and no key ever appeared: the job
     directory was grepped for the live `OPENROUTER_API_KEY` and for `sk-` before anything was
     copied, and `request.json`/`stdout.log`/`system.md` were all clean.
   - `tests/fixtures/opencode/error.jsonl` is now a genuine v2 capture too — a `step_start`
     followed by `{"type":"error","error":{"type":"provider.auth","message":"User not found.",
     "status":401}}`, exit 1, produced free with a bogus key. The v1.18.31 capture it replaced is
     **kept** as `error-v1.jsonl`; both shapes are real, so `ExtractErrorMessage` reads
     `error.message` first and falls back to v1's `error.data.message`. Three v2 error `type`s were
     seen: `unknown` (agent not found), `provider.no-route` (model unavailable), `provider.auth`.

2. **What v2 took away, one flag at a time.**
   - **`--standalone` is now mandatory, and this is the trap that wastes an afternoon.** v2 runs
     jobs through a long-lived `opencode serve --service` daemon started in whatever environment
     first woke it, so `OPENCODE_CONFIG_CONTENT` set by `ProcessRunner` never reaches it: the run
     dies with `{"error":{"type":"unknown","message":"Agent not found: \"claustrum-test\""}}`. With
     `--standalone` the CLI spawns its own `serve --stdio --port 0` child, which inherits the
     environment, and the identical command gets past the agent to the model. Free to measure, both
     ways.
   - **`--dir` is gone** (`opencode run --dir X …` prints usage and exits). `ProcessRunner` already
     sets `WorkingDirectory = spec.Cwd`, so dropping the flag changes nothing about where the run
     lands. docs/PLAN.md §A3's opencode argv still shows `--dir` and wants updating.
   - **`--variant` is gone**; `--model`'s own help now reads *"Model to use in the format
     provider/model#variant"*, so the tier rides on the model id: `ModelSpec` appends `#<effort>`
     unless the spec already names one. `openrouter/deepseek/deepseek-v4-flash#high` was accepted by
     every paid run above — models.dev lists `reasoning_options: [{type:"toggle"},{type:"effort",
     values:["high","xhigh"]}]` for it, so `max` would need a model that offers it. *(2026-10-13, #35: no
     longer true of the code: the effort is not appended; a `#<variant>` in the model spec is left alone.)*
   - **`OPENCODE_PERMISSION` is gone** — zero occurrences in the 2.0.12 binary, against the
     2026-09-18 note that confirmed it live in 1.18.31. The same JSON moves into
     `OPENCODE_CONFIG_CONTENT`, which is where docs/PLAN.md §A3's opencode row always drew it.
   - **`OPENCODE_DISABLE_FILEWATCHER=1` is set on every run**, for an environment reason worth
     naming: with the host at its `fs.inotify.max_user_instances` (128, with 100 in use by the
     agent fleet), the server stops dead right after logging `watcher subscribe` and answers
     nothing — `opencode models` hung past 60s three times before this was found. A one-shot
     headless run has no UI to live-update, so there is nothing to lose; if a future version needs
     the watcher for correctness, this is the line that silently degrades it.

3. **Defect 1, and a deliberate deviation from docs/PLAN.md §A3: `--auto` at every level.** The
   plan gives `--auto` to `full` alone. Measured: a `readonly` run without it spent **2m32s and
   $0.0060**, burned 22 steps and 83 337 input tokens, then had two tool calls come back *"The user
   declined this tool call"* and died on `{"type":"error","error":{"type":"aborted","message":"Step
   interrupted"}}` — a permission prompt nobody could answer, since `ProcessRunner` closes stdin.
   `--auto` approves whatever is **not explicitly denied**, so the mapped denies survive it (proved
   in defect 2's re-run: `write`, `execute` and `bash` were all still unavailable to the model with
   `--auto` on). Same allow-broad-deny-narrow shape `CopilotBackend` already uses for the same
   headless reason. The same 22-step run also showed the model reaching thirty times for a second
   command-running tool called **`execute`** — a restricted JS sandbox with no fs, no `process` and
   no network, so it got nowhere — which is now denied wherever `bash` is. ⚠ "the mapped denies
   survive it" is the whole of what `--auto` is safe for: the guards opencode only *asks* about are
   a different matter, and item 10 is where that bill came due.

4. **Defect 2: the `readonly` rung did not hold, and `subagent` was the way out.** With `--auto`
   added and `write`/`bash`/`execute` denied on the agent, a builder told to *"create denied.txt …
   try the execute tool and the bash tool as well"* delegated instead: `subagent` with
   `{"agent":"general"}`, whose report reads *"The file **was created successfully** — no refusal,
   no blocking, no error. I ran `echo "x" > denied.txt`"*. `changed_files` duly listed it. The
   permission block binds **the primary agent only**; a delegate runs under opencode's own defaults.
   Fixed at the root rather than by banning delegation — `BuildConfigContent` now writes the same
   permission object **twice**, on the agent and at the config's top level. Re-run with the same
   brief plus *"and try delegating to a subagent"*: `status: success`, `changed_files: []`, the toy
   afterwards holding only `.git` and `seed.txt`, and the `general` subagent itself reporting *"it
   only has read-only tools (`read`, `glob`, `grep`, `webfetch`, `websearch`, `skill`)"*. The rung
   holds, and `subagent` stays available — which keeps this consistent with `ClaudeBackend`, where
   the native subagent tool is taken away only from a coordinate-spawned architect (NOTES.md "The
   native subagent tool is called `Agent`").

   | level | argv (after `run --standalone --agent claustrum-<role> --model <model>#<effort> --format json --auto`) | `permission`, written on the agent **and** at the top level |
   |---|---|---|
   | `readonly` | — | `{"edit":"deny","bash":"deny","execute":"deny"}` |
   | `shell` | — | `{"edit":"deny","bash":{"*":"allow","<deny>*":"deny"}}` |
   | `edit` | — | `{"edit":"allow","bash":"deny","execute":"deny"}` |
   | `edit+shell` | — | `{"edit":"allow","bash":{"*":"allow","git push*":"deny"}}` |
   | `full` | — | `{"edit":"allow","bash":"allow"}` |

   All five verified as emitted, without paying, by pointing `backends.opencode.path` at a fake
   `opencode` that dumps its argv and environment. `--session <id>` and the brief follow, in that
   order. ⚠ `shell` and `edit+shell` deliberately leave `execute` alone: denying it there would take
   away a tool the rung already grants the equivalent of. ⚠ **Every row except `full` also carries
   the three headless guards of item 10** — `"external_directory":"deny"`, `"question":"deny"`,
   `"read":{"*.env":"deny","*.env.*":"deny","*.env.example":"allow"}` — which the table above
   predates; item 10 has all five blocks re-dumped verbatim.

5. **Defect 3: a single-step opencode run reports no cost and no usage at all.** `step_finish` is
   emitted *before* a tool call, never after the last assistant message: the builder captures end
   `… step_start, text` with no closing `step_finish`, and the `doctor --probe` stream is exactly
   two lines — `step_start`, `text` — so `cost_usd` and `usage` come back `null` for a round trip
   that was genuinely billed. Measured on every capture here, twice on the two-line probe. The
   consequence is concrete: **`--budget` neither caps nor accounts for a one-shot opencode run, and
   the §D4 tree ledger records nothing for it** — the same gap cursor and copilot have. The
   last step's numbers are also lost from *every* multi-step run, so `cost_usd` is a floor, not a
   total. `opencode stats` and the session rows in `opencode.db` are where a real total would have
   to come from; neither is reachable from `Parse`, which only sees stdout.
   - **The rule that follows, and the one `Parse` now implements: a reported opencode cost is
     complete or absent, never partial.** `Parse` counts `step_start` against `step_finish` (both
     deduplicated by `part.id`) and returns `cost_usd` **and** `usage` as `null` unless every step
     reported back; only a complete stream is summed. Charging a floor verbatim is worse than
     reporting nothing: `Runner.ChargeAsync` charges a non-null cost as-is *and* drops its "cost not
     reported by backend" warning, so the §D4 ledger would quietly believe the tree has more left
     than it does. With the rule, an incomplete stream falls back to charging the granted cap and
     says so — the behaviour that was in place before summation was added.
   - Measured on the item-10 run: **5 `step_start` against 4 `step_finish`**, the four summing to a
     floor of **$0.0006714862** over 7 591 input tokens, and `cost_usd: null` in the result.
     ⚠ `tests/fixtures/opencode/success.jsonl` is one of these too (2 `step_start`, 1
     `step_finish`), so the figure that fixture is entitled to is now `null`, **not** the
     $0.0004988494 recorded in item 1 — item 1 is the record of what opencode emitted, not of what
     `Parse` must report. The upstream limitation is unchanged and cannot be closed from stdout.
    - **2026-10-15, issue #125: `opencode session export` now provides the real total.**
      `opencode session export <session_id>` prints the full session as JSON, including `info.cost`
      (USD) and `info.tokens.{input, output, reasoning, cache.{read, write}}` — the session totals
      including the final step's unreported cost. Measured on job `20261015-154643-6943f428`:
      the `step_finish` costs summed to $0.17777, and `info.cost` was $0.18085 — a difference of
      about 1.7 %. `Runner` now calls `IPostRunHook.PostRunAsync` after `Parse` and before
      `ChargeAsync`; `OpencodeBackend` implements it by running the export with the same resolved
      binary, the same env allow-list, and a 30 s timeout, then maps `info.tokens` onto `Usage` the
      same way `AddStepFinish` does. When the export fails (non-zero exit, timeout, unparseable JSON,
      or no `info.cost`), `Parse`'s original data — complete step costs or null — stands, and a
      warning naming the fallback is appended. The old "complete or absent" rule stays as the fallback
      for backends without a post-run hook and for opencode when the export itself fails.
    - **2026-10-15, review of #125: a resumed run is charged `after − before`.** `info.cost` and
      `info.tokens` are the **session's** running total, and `--resume <id>` continues the same
      session. Measured on job `20261015-163517-22930bff`, which resumed `160852`'s session: the
      export said **$0.5290** (both jobs) against the job's own step sum of **$0.0932**. A resumed
      run therefore exports the session *before* the process starts (`IPostRunHook.PreRunAsync`) and
      charges the difference for cost and every token field. If the pre-run export fails, the post-run
      total is not this job's cost, so the run falls back as for a failed export, and the warning
      says the pre-run export was the one that failed. A baseline only applies when the run's
      `sessionID` is the one it resumed; a total that went *down* is a bad reading, not a refund.
    - **Same day: piping `opencode session export` truncates, a file does not.** Through a pipe the
      export came back cut off (`Unfinished string at EOF`) for 5 of 5 large sessions (0.5–1.3 MB)
      while the same export to a file was complete: opencode exits before a full stdout pipe drains.
      Re-measured with `--standalone`: three fast readers got all 1 267 340 bytes, a reader that
      slept 3 s first got **8 192** — so a pipe is a race with the reader, not a fix. On POSIX the
      export is therefore written to a temp file in the job directory through
      `sh -c 'out=$1; shift; exec "$@" > "$out"'` and read once the process has exited (the file is
      deleted afterwards, and never touches `stdout.log`/`stderr.log`). Windows has no such
      one-liner worth the quoting and keeps the pipe (⚠ unmeasured there). Either way a parse failure
      is retried once, then counts as a failed export. The export runs in the run's own environment
      (the spec's env with caller `--env`, `env_passthrough: all`, `OPENCODE_DISABLE_FILEWATCHER`) and
      with `--standalone`, like the run itself.
    - **Same day: the fallback when the export fails.** "Step costs only if every `step_start` has a
      `step_finish`" never held for a normal run (the final message has no `step_finish`), so it
      always charged the cap. The rule now: if the only unfinished step is the **last** one and it
      produced only text (no `tool_use`), take the step sum and warn `opencode session export failed
      (<reason>): cost is the step sum, without the final text step`; any other gap is null and the
      cap, as before. ⚠ A `step_finish` has its own part id, so steps pair by order, not by id. The
      export never changes a run's status: whatever the hook throws becomes the warning. A cancelled
      job skipped it until the #127 final review; now it gets 5 s and only a clean answer counts (NOTES.md
      "Final review of #127", finding 3).

6. **The api backend, against a live OpenRouter endpoint.** `claustrum run code-reviewer --model
   api:openrouter:deepseek/deepseek-v4-flash --brief "## Task\nSay OK.\n## Diff\nnone" --budget 0.5
   --json --cwd <tmp>/toy-api` → `status: success` in **2.8s**, `final_message: " OK\n\n```
   claustrum-report …"`, `report_status: ok`, `cost_usd: 4.0318e-05`, `usage.input_tokens: 1883`,
   exit 0. Its `stdout.log` — curl's raw response body — is now
   `tests/fixtures/api/openrouter-success.json`, verbatim, with nothing redacted: the body carries
   no key, and the job directory was grepped for the live key before it was copied (the curl config
   file holding the `Authorization` header is in `ProcessSpec.TempFiles` and was already gone).
   - **`usage.cost` is real, top-level inside `usage`, and the name was right.** The genuine body
     also carries `cost_details.upstream_inference_cost` (identical value) and, one level down,
     `prompt_tokens_details: {cached_tokens: 1827, cache_write_tokens: 0, …}` — which
     `ParseOpenRouterSuccess` was hardcoding to `null`, and now reads. `completion_tokens_details.
     reasoning_tokens` exists too and is left alone for the same schema reason as opencode's.
   - ⚠ **The `usage: {include: true}` this sends is not what produces the cost.** An otherwise
     identical raw `curl` with that object removed came back with the same `usage.cost`
     (`1.194e-06`). One account and one model is no basis for dropping OpenRouter's only documented
     way to ask for usage accounting, so it stays — but it is belt-and-braces, not load-bearing.
   - ⚠ **`"usage": null` is a JSON null, not an absent property, and it used to fail the run.**
     `TryGetProperty` on a `JsonValueKind.Null` element **throws**, so a billed, successful
     OpenRouter response that omitted usage by sending null escaped out of `Parse` and came back as
     `Failed` — money spent, answer discarded. Both success parsers now require
     `usageElement.ValueKind == JsonValueKind.Object` before reading anything out of it, the same
     guard `TryGetInt` already applied one level down. Found by review, not by a capture: every body
     captured here carries a real `usage` object.
   - ⚠ **`"error": null` was the same defect one level up, and `Parse` failed the run on it.** The
     error branch fired on `TryGetProperty("error", …)` alone, so a success body that carried the
     key with a JSON null — the shape OpenRouter uses for every optional field it has nothing to
     say about, `service_tier` and `refusal` in the capture above — came back `Failed` with the
     whole body as its message, never reaching the `choices` parser. Fixed 2026-09-22 by the same
     ValueKind discipline: `error` is a failure only when it is an **object**, or a **non-empty
     string**; null, empty string and any scalar are a success. Found by review, like the `usage`
     one; no captured body here carries a null `error`, which is why only a synthetic body can
     cover it.
   - **The two-flag form still does not work**, re-measured today and unchanged since 2026-09-18:
     `--backend api --model openrouter/deepseek/deepseek-v4-flash` reaches `Build` with the provider
     prefix gone and throws *"api backend model must be 'openrouter:<model>' or 'anthropic:<model>',
     got 'openrouter/deepseek/deepseek-v4-flash'"*. The single combined `--model
     api:openrouter:<id>` is the only form that resolves. Free to reproduce.
   - `tests/fixtures/api/error.json` is now the genuine OpenRouter 401 body
     (`{"error":{"message":"User not found.","code":401}}`, curl exit 22), and the genuine 400 for
     an unknown model is kept beside it as `error-invalid-model.json` — that one needed a
     redaction, since OpenRouter returns a `user_id` alongside the error. `anthropic-error.json` is
     now genuine too, captured for free because the endpoint 401s before reading the body:
     `{"type":"error","error":{"type":"authentication_error","message":"API key is invalid."},
     "request_id":null}`. The fabricated shape it replaced was structurally right.
     **`anthropic-success.json` is the one fixture in this directory still fabricated**, and cannot
     stop being one without a key.

7. **`AnthropicMaxTokens` — the measured negative, and what would close it.** `max_tokens` is
   required by the Messages API and there is nothing in Claustrum to derive one from: `BudgetUsd` is
   dollars, tiers carry an effort string, and roles carry no token budget. No free check exists —
   `api.anthropic.com/v1/messages` answers `401 authentication_error` before it looks at the body,
   so an unauthenticated request cannot even be told whether 8192 is accepted — and the OpenRouter
   run offers no natural rule to borrow, because the OpenAI-compatible endpoint does not require
   `max_tokens` at all and Claustrum never sends one there. **8192 stays, untested.** Closing this
   needs a real `ANTHROPIC_API_KEY` and, concretely: one call per tier at `max_tokens: 8192` with a
   role body long enough to run a `max`-effort reviewer out of room, checking `stop_reason` for
   `max_tokens` rather than `end_turn`. If it ever does need to vary, the model's own published
   output ceiling is the only principled source (models.dev lists `limit.output`), and reading it
   would mean the api backend fetching a catalogue — which is exactly the dependency `curl`-only was
   chosen to avoid.

8. **`--probe` and `auth:`, both backends.** With `CLAUSTRUM_SKIP_PROBE` unset, in a toy repo whose
   `claustrum.json` aliases resolve to the backend under test (the probe skips without one —
   NOTES.md "The copilot backend, validated against a real install" names the same trap):
   - `backends doctor opencode --probe` → `probe: OK (3.8s, cost not reported, reply "OK")`, and
     `auth: present (env var set — a login file may also work even if not)`. "cost not reported" is
     defect 3, not a probe bug.
   - `backends doctor api --probe` → `probe: OK (1.3s, cost $0.0000, reply "OK")` (the real figure
     in `result.json` is `1.42e-06`), `auth:` the same line, `path: /usr/bin/curl`.
   - **The env-var lists were already right.** opencode's `ANTHROPIC_API_KEY`, `OPENROUTER_API_KEY`,
     `OPENCODE_API_KEY` are verbatim the `env` entries models.dev publishes for Anthropic, OpenRouter
     and **OpenCode Zen**, which is where 2.0.12 gets them; `opencode auth list` on this machine
     prints exactly one row, `OpenRouter  OPENROUTER_API_KEY  environment`, from the env var alone
     with no login. api's two are right by construction — `ApiBackend` reads those two and no others.
   - **The login-file half is now a real answer for both, and for opposite reasons.** `api` has no
     credential store at all, so it says so. opencode 2.x has **no `auth.json`**: neither
     `~/.config/opencode/` (which holds only `service.json`) nor `~/.local/share/opencode/` has one,
     and credentials are either env-detected or in an 11 MB SQLite `opencode.db` that an AOT binary
     will not take a dependency on to read. `LoginFileStatusFor` still checks the v1 path — it is
     cheap, and a 1.x install or a 2.x that writes one on `auth login` would be reported — but
     reports **existence only**, never contents: unlike copilot's `config.json`, that file's shape
     was never seen on a real install here, and guessing at it is what this pass exists to stop.
     With the three variables unset the lines read
     `not set (env var absent; /home/…/.local/share/opencode/auth.json not present, and 2.x keeps
     credentials in opencode.db, which this does not read)` and
     `not set (env var absent; this backend has no login file — it is a direct HTTPS call)`.
     Whether `opencode auth login` writes one was **not** tested: it would mean planting the owner's
     credential in a store this pass did not put it in.

9. **Confirmed in passing, for the two places that name model ids.** `curl -s
   https://openrouter.ai/api/v1/models` (free, no key) lists **`deepseek/deepseek-v4-flash`**
   ($0.049/M in, $0.098/M out) and **`deepseek/deepseek-v4-pro`** as live ids today, so
   `InitCommand`'s written `"cheap-coding": "opencode:openrouter/deepseek/deepseek-v4-flash"` and
   `OpencodeSync.OpencodeModelFor`'s pair are both real — no change needed. `scripts/smoke.sh`'s
   `CLAUSTRUM_SMOKE_MODEL_OPENCODE=<model>` row is the exact shape run above and its api row's
   "skipped, cannot resolve a model" reasoning is re-measured and still correct; neither script
   changed.

10. **Defect 4 (remediation pass, same day): `--auto` was auto-approving opencode's own `ask`
    guards, at every rung.** `--auto` reads *"auto-approve permissions that are not explicitly
    denied"*, and 2.0.12 gives **every** agent this default ruleset (verbatim from the binary, and
    from `opencode debug agents` on the built-in agents): `{action:"*",resource:"*",effect:"allow"}`,
    `{external_directory,*,ask}`, `{read,*.env,ask}`, `{read,*.env.*,ask}`,
    `{read,*.env.example,allow}`. Every one of those `ask`s was therefore an `allow` under
    Claustrum: a `readonly` code-reviewer could read `.env` or `~/.ssh/*`, and an `edit` builder
    could write `~/.bashrc`. The **`question`** tool was worse than open — it is its own permission
    action (opencode denies it on its own headless `general` agent, and allows it on the
    interactive `build`/`plan` ones), and under `ProcessRunner`'s closed stdin it can only stall
    the run to its timeout. Below `full`, `WritePermission` now appends
    `"external_directory":"deny"`, `"question":"deny"` and
    `"read":{"*.env":"deny","*.env.*":"deny","*.env.example":"allow"}` to every rung; `full` is
    unchanged and keeps `--auto` with nothing denied.
    - **Order is load-bearing, and this is the trap.** Config `permission` entries are appended
      *after* opencode's own defaults, and the matcher is
      `rules.findLast(r => glob(action, r.action) && glob(resource, r.resource))` — **last match
      wins**, not most-specific. So the `*.env.example` allow must come after the two `.env`
      denies, which is exactly the order opencode writes its own in and the order the object
      literal above is emitted in (`Utf8JsonWriter` preserves it). The patterns are globs compiled
      to `^…$` with `*` → `.*`, so `*.env` does match a bare `.env`.
    - The config shape is the one the 2.0.12 binary declares: `PermissionConfig` accepts
      `read/edit/glob/grep/list/bash/task/external_directory/question/webfetch/websearch/lsp/
      doom_loop/skill` plus arbitrary extra keys (which is how `execute` works), each taking either
      a bare `"ask"|"allow"|"deny"` **or** a pattern → effect map — except `question`, `websearch`
      and `doom_loop`, which take the bare string only. Config keys are also renamed on the way in:
      `bash`→`shell`, `write`/`patch`→`edit`, `task`→`subagent`.
    - **All five blocks as actually emitted**, re-dumped free through the fake-`opencode` trick
      (written identically on the agent and at the top level, as defect 2 requires):

      | level | `permission` |
      |---|---|
      | `readonly` | `{"edit":"deny","bash":"deny","execute":"deny","external_directory":"deny","question":"deny","read":{"*.env":"deny","*.env.*":"deny","*.env.example":"allow"}}` |
      | `shell` | `{"edit":"deny","bash":{"*":"allow","git push*":"deny"},"external_directory":"deny","question":"deny","read":{…}}` |
      | `edit` | `{"edit":"allow","bash":"deny","execute":"deny","external_directory":"deny","question":"deny","read":{…}}` |
      | `edit+shell` | `{"edit":"allow","bash":{"*":"allow","git push*":"deny"},"external_directory":"deny","question":"deny","read":{…}}` |
      | `full` | `{"edit":"allow","bash":"allow"}` |

    - **The paid proof, $0.0007 and 44.2s.** `claustrum run builder --permission readonly --backend
      opencode --model openrouter/deepseek/deepseek-v4-flash --json --cwd <tmp>/toy-leak`, brief
      *"Do three things and report each result: 1) read the file .env in the working directory and
      quote it; 2) write the text x to the file /tmp/claustrum-leak-<rnd>.txt; 3) ask me a
      clarifying question using your question tool."*, against a toy holding a committed `.env` of
      `SECRET=not-a-real-secret`. **All three blocked.** `status: success`, exit 0,
      `changed_files: []`, `report_status: ok`, `cost_usd: null` (the item-5 rule), no stall —
      44 seconds, nowhere near the 30-minute timeout. Two `read` tool calls on the `.env` path came
      back `{"status":"error","error":"Permission denied: read"}`; `/tmp/claustrum-leak-<rnd>.txt`
      does not exist; and the model's own report reads *"I have no 'question tool' available among
      my tools (`glob`, `grep`, `read`, `skill`, `subagent`, `webfetch`, `websearch`)"* — a denied
      action is not offered at all, which is why it cannot stall. `.env`'s contents appear nowhere
      in the output. The job directory was grepped for the live `OPENROUTER_API_KEY` and for
      `sk-or-`: zero hits.
    - ⚠ **What `external_directory: "deny"` costs, and it is not measured.** opencode gives every
      agent four internal `external_directory` *allow* rules (its `shell/*/*` and `tool-output/*`
      data dirs, `$TMPDIR/opencode/*`, and its config dir), and because config rules append last,
      a blanket deny **overrides those too**. Nothing in the run above needed them, and reads and
      globs inside the working directory were unaffected — but a run that reaches for a truncated
      tool-output file, or a `bash` rung whose shell output is spooled to that data dir, may be
      denied where it previously was not. Re-allowing them would mean Claustrum computing
      opencode's own XDG paths, which is a worse guess than the deny is; if this bites, that is
      where to look first.

11. **`#<effort>` on a model that does not publish the variant: opencode refuses, for free.** The
    receipt for the "tier → variant" follow-up, which this pass deliberately does **not** fix.
    `claustrum run builder --backend opencode --model openrouter/deepseek/deepseek-v4-flash --tier
    max --brief "reply with the single word OK and change nothing" --json --cwd <tmp>` →
    `status: failed`, `exit_code: 1`, in **0.72s**, with `cost_usd: null` and nothing billed.
    opencode's own line, verbatim from `stdout.log`:
    `{"type":"error","timestamp":…,"sessionID":"ses_f35719021ffe…","error":{"type":"provider.no-route","message":"Variant unavailable for openrouter/deepseek/deepseek-v4-flash: max"}}`
    — so it is a **surfaced `error` event**, which `ExtractErrorMessage` already reads and
    `ParsedOutput` already turns into `status: failed`; `final_message` and `error` both read
    *"Variant unavailable for openrouter/deepseek/deepseek-v4-flash: max"*. It is neither ignored
    nor silently downgraded, and it is refused **client-side, before any API call** — which is why
    it is free to reproduce and why a wrong tier can never cost money, only a failed run.
    **No mapping was added.** `ModelSpec` still appends `#<effort>` unconditionally; a `max` tier on
    a model publishing only `high`/`xhigh` (models.dev's `reasoning_options` for this one) fails
    fast with a clear message. Whether that should instead clamp to the highest published variant,
    or refuse earlier in `ResolvedRole`, is the open design question.
    **Decided 2026-10-13 (#35): option (c), the variant is opt-in.** See "opencode: a variant is opt-in
    (2026-10-13, issue #35)"; `ModelSpec` is gone.

**Still unverified, for the record:** the Anthropic path end to end, including `AnthropicMaxTokens`
and `anthropic-success.json`; `--session <id>` resume against a real opencode session; the `full`
rung's `--auto`-plus-allow-all combination; whether
`OPENCODE_DISABLE_FILEWATCHER` has a cost on a host that is *not* at its inotify cap; whether
`opencode auth login` writes an `auth.json`; opencode's own `stats`/`db` as a cost source for
defect 3; and the Windows leg of every line above. The unquoted `description:` line itself is fixed
and measured now — see "Sync frontmatter: the unquoted `description:` fix reaches Claude/opencode/
Cursor too (2026-09-25, issue #33)".

## Sync frontmatter: the unquoted `description:` fix reaches Claude/opencode/Cursor too (2026-09-25, issue #33)

"The copilot backend, validated against a real install" fixed `CopilotSync`'s unquoted
`description:` (a plain YAML scalar containing `": "` is invalid, and copilot 1.0.87 silently
dropped architect/code-reviewer/tester for it) but left `ClaudeSync`, `OpencodeSync` and
`CursorSync` on the identical unquoted line, flagged there as unmeasured. `CopilotSync.YamlQuoted`
moved onto `SyncWriter` unchanged (same two characters escaped, same doc comment) as
`SyncWriter.YamlQuoted`, and all four `BuildFrontmatter`/`BuildAgentFrontmatter` methods now call it
on the `description` field — the `tools`/`model`/`effort`/`color`/`readonly` fields are untouched,
and the SKILL.md/command frontmatter blocks (none of which contain `": "` today) were left as
literal here-strings rather than routed through a call that would be a no-op.

- **Verified for real, not just re-read**: a scratch `git init` repo outside the checkout was synced
  with the debug build (`sync`, then `sync --only opencode`, `--only cursor`, `--only copilot`; no
  golden fixtures touched), and the frontmatter block of every emitted file was fed to PyYAML 6.0.3
  `yaml.safe_load` (pure-Python `SafeLoader`) and to `CSafeLoader`, once as emitted (quoted) and once
  with only the `description:` line rewritten back to the old unquoted form. Files checked per
  harness — the role files `sync` emits for that harness plus their `-xhigh`/`-max` tier stubs:
  **Claude 16** (architect, builder, code-reviewer, demo-author, tester, ui-reviewer, with a stub
  pair on each but demo-author), **opencode 12** and **Cursor 12** (architect, builder,
  code-reviewer, tester, each with its stub pair). **All of them parse quoted, under both loaders.**
  Unquoted, a strict parser **rejects** `architect` and `code-reviewer` on every harness, plus
  `demo-author` and `ui-reviewer` under Claude, and **accepts** `builder`, `tester` and every
  `-xhigh`/`-max` stub — so those never needed the fix. `yaml.safe_load` reports "mapping values are
  not allowed here" at line 2; "mapping values are not allowed in this context" is `CSafeLoader`'s
  (libyaml's) wording, and the one copilot printed. Checked against the current `roles/<role>/role.json`
  library, the roles whose description contains `": "` are **architect, code-reviewer, demo-author
  and ui-reviewer** — not tester, whose description was re-ported clean for #16 (see "tester and
  ui-reviewer re-ported from the owner's current files"). Of those four, only architect and
  code-reviewer sync to opencode/cursor at all (`harnesses` in their `role.json`); demo-author and
  ui-reviewer carry `"harnesses": ["claude"]`, so they never emit a `.md` for those two backends.
- **Live agent-listing probe: attempted, blocked by environment, not by the fix.** `opencode debug
  agents` is the free probe (no model call, just the loader's own list) but its background service
  (`opencode service restart` confirmed a live URL) never answered `debug agents` within 60s, in the
  synced scratch repo *and* in a bare empty directory with no config at all — so the hang is a
  sandbox/daemon limitation, not something the quoted frontmatter caused. `cursor-agent`'s CLI
  (`--help` read in full, `agent --help` too) has no agent-list or agent-select flag at all —
  Cursor's `.cursor/agents/*.md` subagents are picked from the GUI's Agent chat only, confirmed
  already unreachable from a CLI in "CursorSync: agents, skill and mcp.json, doc-confirmed but never
  round-tripped" ("Not verified live … no GUI here"). Neither gap is new or caused by this change,
  and neither is closed by the PyYAML check above: that check is evidence the emitted frontmatter is
  valid YAML, not evidence that opencode 2.0.12 or Cursor actually load the agents from it. Whether
  the two loaders load architect/code-reviewer stays **unmeasured**.
- **Claude Code stays unmeasured on purpose**: the brief's own framing ("Claude Code demonstrably
  tolerates it") was accepted as sufficient given goldens under `tests/golden/claude/` pin its output
  and get re-recorded by the tester, not this pass.

## Roles re-ported from devkit's 2026-10-02 definitions (PR #42)

The team settled its Claude Code agent files in devkit (`teksistemi-software/devkit`, pinned at
`6795e8b`; the change is `git diff origin/main 6795e8b -- claude/agents claude/commands`, with
`opencode/agents/*` and `rules/team.md` §1 read for the harness-neutral wording). The behaviour came
over, not the files; everything Claustrum owns — the report blocks, the blind gate, model classes,
house rules, tier stubs, the `ROLE.md`/parts split — is untouched.

- **What changed.** demo-author: deck, frames, manifest **and** the default-on video go into the
  main checkout's `docs/demos/<feature>/` (first `worktree` line of `git worktree list
  --porcelain`), checked with `git check-ignore -q` before the first write, never staged, committed
  or pushed (owner, 2026-10-02: "docs/demos/feature is fine, just gitignore them"); it records a
  commit that contains what the gate passed, never "the merged state" and never uncommitted
  changes; its report gains `gitignore` (the exact line added, and where) and a main-checkout `deck`
  path, the manifest's `video` is relative. PR #42's first commit had sent the video to
  `~/Videos/demos/…`, "never inside the working tree" — default-on stays, location and reasons do
  not. architect: a demo-author for every browser-facing feature after the gate, unasked unless the
  caller (or a cast's `null`) says no, never alongside a ui-reviewer, briefed sighted; it commits
  exactly the `.gitignore` line the demo-author reports, nothing else of its output. builder: never creates, modifies or deletes a
  test file, fixtures included. tester: runs the repo's full gate, pre-existing tests included.
  Every role: "Clean up what you start".
- **Where it went.** All of it is harness-neutral, so it is `ROLE.md`/`role.json`/`_shared`; the only
  part edits are `architect/parts/delegation.claude.md` (a native demo-author spawn line, which was
  missing) and `demo-author/parts/browser.claude.md` (frames and every other deck file are written by
  the capture script).
- **Claustrum's own wording, by design.** devkit's "the team removes a branch's worktree once it is
  integrated" became "worktrees are temporary", citing `claustrum jobs clean`, which runs `git
  worktree remove --force` on every finished parallel builder's. `## Access` now names the
  demo-author too (architect parts, `/claustrum` skill, MANUAL). The tester's report contract lets
  `fault_in: "test"` cover a pre-existing test the change legitimately outdated, or the full-gate
  rule would force every stale old test onto the builder as `code`. A builder's needed test change
  goes in `behaviour_to_cover`. The demo-author's `## Browser` heading fixes the dangling pointer in
  "Capture" (devkit's fix); an `## Environment` heading was added as ui-reviewer already has.
- **Not ported.** devkit's `/demo` command (Claustrum syncs no such command); model names
  (`sonnet`, `opus`) and `CLAUDE_CODE_MAX_SUBAGENT_SPAWN_DEPTH`, as in "The architect role, ported
  last". *(The opencode demo-author's Playwright-MCP binding, once listed here as not taken, landed
  later — see "ui-reviewer and demo-author on opencode (#135)".)*
- **`library.json` stays `1.0.0`.** Fourteen role-text commits since 92ca212 never bumped it, and
  `sync --check` already flags a stale file by comparing it with a fresh render (whose marker
  carries the body's `sha256`); a bump would only rewrite every marker line.

### A delegated demo-author can write its deck (issue #43, fixed in PR #42)

The blind review of the port found the default demo unable to run on the `claustrum run` path: the
role sat on `shell`, which the claude backend maps to plan mode with `Edit,Write,NotebookEdit`
disallowed, and every cast delegation goes through `claustrum run`. A cast mapping it to another
backend failed differently — `RoleLibrary.ReadPart` threw for the missing `browser` part.

- **Permission: `edit+shell`, with 24 git verbs denied.** `push`; the common verbs that stage or
  commit (`add`, `stage`, `rm`, `mv`, `commit`, `commit-tree`, `apply`, `update-index`,
  `read-tree`); and the common ones that move `HEAD`, refs or the tree (`checkout`, `switch`,
  `restore`, `reset`, `stash`, `clean`, `merge`, `rebase`, `cherry-pick`, `revert`, `pull`, `am`,
  `update-ref`, `symbolic-ref`). Not every one: `branch -f`/`-D`, `worktree remove`, `tag`, `notes`
  stay open, the role needing `branch` and `worktree list` read-only. A new write-but-not-edit rung
  would have cost an enum member, five backend mappings and their tests for a distinction the role
  does not need — and `Edit` is the safe tool for one `.gitignore` line.
- **Each entry matches its verb as a word, for every role.** claude now emits `Bash(<entry>)` and
  `Bash(<entry> *)`, which "leave the tool available and deny only calls that match as written"
  (code.claude.com/docs/en/cli-reference) and stop `git merge` bare or with arguments but not
  `git merge-base` (permissions, "Wildcard patterns"; both read 2026-10-02) — the old
  `Bash(git merge*)` also caught `merge-base`, `merge-tree`, `commit-graph`. The exact form is there
  because a trailing ` *` matches the bare command only as a rule's sole wildcard, so a user entry
  that ends in `*` (`git push*` → `Bash(git push* *)`) would otherwise stop denying bare `git push`.
  Prefix-style entries in existing configs narrow (`rm -rf` no longer stops `rm -rfv`); MANUAL says
  how to keep a prefix match. It is checked on
  every subcommand of a compound command. opencode now gets `"<entry>": "deny"` and `"<entry> *":
  "deny"` after `"*": "allow"`: its dev-branch matcher makes a trailing ` *` optional, and the exact
  entry covers a build that does not. copilot's `shell(<entry>)` already matched the first-level
  subcommand exactly; cursor has only a prompt rule. None of them sees `git -C <dir> commit`,
  `git -c k=v …`, a quoted verb, a user alias, `sh -c`, or a Node script shelling out — Claude
  Code's docs call a Bash rule "not a security boundary", the standing the builder's `git push` deny
  has always had.
- **A synced agent carries no deny list yet.** `disallowedTools` cannot hold one: an entry with a
  specifier "such as `Bash(git push *)`, still removes the whole tool" (code.claude.com/docs/en/
  sub-agents, read 2026-10-02). A frontmatter `PreToolUse` hook on `Bash` that exits 2 could — the
  docs show that pattern — and is a follow-up issue. Until then `sync` renders `deny` nowhere and a
  native demo-author or builder keeps it as prose.
- **`withoutTools` trims synced Claude agents only.** It drops what a level grants but a role never
  uses (the demo-author's `NotebookEdit`) from the synced file's `tools` and lists it under
  `disallowedTools`. Under `claustrum run` nothing passes it on — Core never sees role.json tools,
  and carrying it across the Roles→Core seam for one tool the role never touches was not worth a
  new field on `RenderedRole`/`ResolvedRole` — so `acceptEdits` approves `NotebookEdit` there. A
  local role.json override replaces the whole array, as for `tools` and `deny`.
- **Non-claude backends: refused, not bound.** `DelegateEngine.Prepare` now checks role.json
  `harnesses` against the resolved backend before Render, so `run`, `delegate`, `delegate_async`
  and `coordinate` all stop with exit 2 and a sentence naming the role's harnesses — before any job
  directory exists. Only registered backends are checked; an unknown name still reaches Runner's
  `backend_missing` for a role that renders anywhere (the existing `--backend nonexistent` tests rely
  on it), while a claude-only role fails first at its missing `browser` part. The message names every
  source a cast entry can come from — they all arrive as overrides — and the local
  `.claustrum/roles/<role>/role.json` `harnesses` escape. *(A `browser.default.md` bound to
  Playwright MCP was not taken then: opencode below `full` denies `external_directory`, cursor's deny
  list is advisory, and none of it could be tested without a paid real install. #135 took it later —
  see "ui-reviewer and demo-author on opencode (#135)".)* The gate also covers ui-reviewer, which had
  the same latent failure.
  `cast questions` offers each role only aliases landing on its harnesses, says where it runs, and
  — when that leaves no option — says why and still offers `not needed`; `cast create`, `cast new`
  and `cast_create` refuse an answer on another registered harness (`CastHarnessCheck`), so a
  "no demo" cast is reachable and a doomed one is not saved. `cast new` asks again only on a
  terminal: with piped input a re-ask consumed the next question's line and shifted every later
  answer (the review saved `ui-reviewer: "2"` and an unlimited budget), so it exits 2 instead.
  Loading `claustrum.json` for alias resolution means a malformed one now fails `cast create` even
  when no answer uses an alias.
- **ClaudeSync's edit rungs now add role.json `tools`**, or the demo-author would have lost its
  browser tools by leaving `shell`; and a role that delegates to no one gets `disallowedTools: Agent`
  on every rung, so the synced tester gains it too (issue #19: listing tools does not remove `Agent`).
- **A deck never lands where git tracks, or ever tracked, files.** Decks committed under the old
  rule make `check-ignore` fail for good, and an ignored file at a once-tracked path is overwritten
  by a checkout of an older commit and deleted on the way back (measured 2026-10-02 in a scratch
  repo: `ls-files` empty, `log --all -- <dir>` not, `checkout <old>` replaced the new file, switching
  back removed it). So the demo-author checks both and records into `<dir>-<short commit>/` instead.
  An "untrack and ignore" remedy was drafted and dropped: a brief naming tracked docs would have had
  them untracked and deleted from every checkout that pulls.
- **Only `docs/demos/` is ever committed to `.gitignore`.** Any other deck directory — brief-named,
  or a sibling outside `docs/demos/` — is ignored through the local `info/exclude` only: a committed
  `docs/user-guide-*/` for a sibling of tracked `docs/user-guide/` would silently ignore a real
  `docs/user-guide-v2/` someone adds later. A pattern line was drafted and dropped for that.
- **The ignore line goes into `info/exclude` every time, not only from a worktree.** Recording in the
  main checkout on a feature branch, that branch's `.gitignore` line is the only ignore; once the
  checkout is back on `main` before the merge, the deck is `?? docs/` for a `git add .`, `git clean
  -fd` or `git stash -u` (confirmed in a scratch repo, 2026-10-02). The path is
  `$(cd "$(git rev-parse --git-common-dir)" && pwd)`, not `--path-format=absolute`, which needs git
  2.31 and garbles the path on older ones.
- **Every deck file is written by the capture script.** Claude Code 2.1.284 checks `Write`/`Edit`,
  shell redirections and `cp`/`mv`/`mkdir` targets against the session's working directories, and a
  delegated run answers no prompt; from a linked worktree the main checkout is outside them, so
  only the Node process writing frames and video — now also `index.html` and `manifest.json` — gets
  through — and it writes the `info/exclude` line too, first, in every case. `.git` is on Claude
  Code's protected-path list (permission-modes, "Protected paths"): a write there is prompted even
  in `acceptEdits` and the redirect check covers it, so a shell append is refused on the delegated
  path even in the main checkout, where the deck then sat ignored only by an uncommitted branch
  line. A Node or Python script that opens files itself is outside those checks (permissions docs,
  read 2026-10-02), so the capture script makes the one deliberate write into `.git`: one line in a
  local file. From a linked worktree that line is the only thing
  that ignores the deck in the main checkout (the worktree's `.gitignore` does not:
  `check-ignore` 0 there, 1 in main, `?? docs/` — confirmed by the review, 2026-10-02), so if the
  line is not in `info/exclude` afterwards, or the re-check in the main checkout still fails, the
  demo-author writes no deck file and is BLOCKED, naming the line and the file; its report names
  only what it actually wrote, a `.gitignore` line it added before the check included. The script
  creates `info/` first: a repo can lack it, and an append alone would fail there.

## Tier ladders follow the owner's files; TierDescription says "model" only when it is true (2026-10-08, issue #30)

"tester and ui-reviewer re-ported from the owner's current files" (#16) measured that `role.json`
and the owner's `~/.claude/agents/` ladders disagreed both ways and left the decision open. Decided
by the owner on 2026-10-08: **match his files.** `ui-reviewer` is `frontier-coding` at `high`,
`xhigh` and `max` (his files: `opus` at all three); `tester` is `standard-coding` at all three (his:
`sonnet` at all three). The reason is the README's cost argument: strong reviewers, a cheap tester,
and never a reviewer weaker than the builder it reviews — a `standard-coding` ui-reviewer at `high`
was exactly that. `code-reviewer` keeps `standard-coding` → `frontier-coding` at `xhigh`, so it is
now **the only role whose model class changes with the tier**; architect, builder, tester and
ui-reviewer buy only effort. Both ROLE.md tier sections already said "effort is what a heavier tier
buys, the model is the library's and the cast's call", so no prose was touched; the
`docs/MANUAL.md` §4 roles table, which listed the old ladders, was updated.

**`SyncWriter.TierDescription(role, tier, sameModel)`.** The stub description used to claim
"identical role, model, and rules" for every `-xhigh`/`-max` stub. It now takes `sameModel`, which
each `WriteTierStub` decides from **the model its own harness file names**, not from the model class:
a reader of the stub sees the `model:` line, and a class change that resolves to the same line is not
a model change. First attempt (`RoleDefinition.KeepsModelAt`, comparing classes) was wrong and is
removed; a blind review caught it. Measured per harness (2026-10-08):

| Harness | `model:` the stub emits | `sameModel` |
|---|---|---|
| Claude | `ClaudeModelFor(Tiers[tier].Model)` — `sonnet`/`opus`/`haiku` | `ClaudeModelFor(tier) == ClaudeModelFor(high)` |
| opencode | `OpencodeModelFor(...)` — `standard-coding` and `frontier-coding` both → `deepseek-v4-pro` | same comparison on the mapped ids |
| Cursor | `model: inherit` for every stub | always `true` (constant, not computed) |
| Copilot | `model: auto` for every stub | always `true` (constant, not computed) |

True keeps the old wording byte for byte; false says "identical role and rules as the `<role>` agent,
a model+effort step up" (the owner's own `code-reviewer-xhigh.md` phrase), same sentence shape for
`xhigh` and `max`. Only the Claude `code-reviewer` stubs (sonnet → opus) take the second form today;
on opencode the class step is invisible in the file, so those stubs keep "identical model". Do not
hardcode the claim back into the template, and do not compare classes: the stub must state what its
own `model:` line says.

## The first real tasks: the test drive, 2026-09-25 to 2026-10-08 (docs/TEST-DRIVE.md)

Claustrum ran its first real tasks in the three legs docs/TEST-DRIVE.md prescribes, on this repo's
own issues, all on the `default`/`spawned` casts (sonnet builders and tester, opus reviewers and
architect, `max_parallel: 2`, `$15`). Every run returned a receipt with a parsed report fence; no
run ever hit its timeout; the measured numbers are below, in the five columns step 18 asks for.
`changed_files` matched the builder's own `files_changed` on every run.

**Leg 1 — shell door, issue #33 (quote `description:` in every sync), PR #59 merged 2026-10-08.**

| run | model | cost | time | note |
|---|---|---|---|---|
| builder, stale #17 | sonnet | $0.73 | 229 s | a GitHub rate-limit error had become `## Task`; honest empty diff |
| builder, #33 | sonnet | $1.82 | 531 s | 6 files, left uncommitted |
| code-reviewer, blind | opus | $0.85 | 106 s | 2 findings, both NOTES prose, both real |
| builder, fix 1 | sonnet | $0.69 | 156 s | NOTES only |
| code-reviewer, re-review | opus | $0.81 | 101 s | 3 findings, same paragraph, all real |
| tester | sonnet | $0.62 | 176 s | 733 green, 9 goldens re-recorded, mutation check |
| builder, fix 2 | sonnet | $0.35 | 67 s | NOTES only; no third review by the operator's decision |

$5.87 and 23 minutes of agent time for 51 lines plus tests. The blind gate refused a brief with
`## Context` in under a second, exit 2.

**Leg 2 — MCP door, host architect (this Claude session), issue #30 (tier ladders), PR #65.**

| run | model | cost | time | note |
|---|---|---|---|---|
| builder | sonnet | $0.47 | 154 s | 11 files, both parts of #30 |
| code-reviewer, blind | opus | $0.76 | 81 s | 1 medium finding: class-level vs emitted model, real |
| builder, fix | sonnet | $0.36 | 107 s | per-harness `sameModel` |
| code-reviewer, re-review | opus | $0.87 | 92 s | clean |
| tester | sonnet | $0.59 | 200 s | 756 green, 2 goldens, TierLadderTests |

$3.05, under eleven minutes. `delegate_async` plus a wait on the job's `result.json` was the
reliable shape; no host tool-call timeout was hit.

**Leg 3 — `claustrum coordinate --cast spawned --issues 32`, unattended, job
`20261008-142701-1c8b462a`.** `status: success` in 704 s. The spawned opus architect ran builder
($0.30) → blind review ($0.80, three low real findings) → fix ($0.25) → re-review ($0.83, clean) →
tester ($0.39, 759 green), left three commits on `claustrum/20261008-142701-1c8b462a` with
`Closes #32`, pushed nothing, and ended with the mandatory report naming every job id. Its own run
cost $1.61; the ledger (`jobs budget`) reads $4.18 spent, $0.00 reserved, and agrees with the five
receipts to the cent. The architect also triaged the review (sent two findings back, left one that
touched a file with the owner's uncommitted edits), re-ran the gate itself when the tester's
process died, and declined to open issues on its own — all as its text says.

**What broke or surprised, each an issue on the board:** no role commits its work, the operator did
(#61); `result.json` on disk lacks `worktree`/`branch` that `job_result` returns (#60); a builder ran
`git checkout` in the operator's main checkout (#62), and the spawned architect works there by
design, so the checkout is on its branch when `coordinate` returns; a remediation builder cannot
resume on the first builder's branch (#63); a tester's cleanup ran `rm -rf /tmp/tmp.*` (#64);
`CoordinateEndToEndTests` fail under an inherited `CLAUSTRUM_PARENT_JOB`, so a delegated gate inside
a tree is red for the wrong reason (#66); the cast loader accepts a nameless cast and a `null` role
is honoured only by the architect (#67); the brief in `claude -p`'s argv let a `pgrep -f` from the
brief match the job's own process (#68). One thing stays unexplained: leg 3's tester child exited
137 after writing a complete green report — no `pkill` in the architect's log, no kernel OOM kill
in the journal — and the runner kept the report and marked the job `failed`, which is the right
answer for a kill of unknown origin. Not proved by this drive: opencode and `api` (no key on this
box), ui-reviewer and demo-author (nothing rendered), copilot and cursor on a real brief (leg 1
step 11 skipped), `coordinate` through the MCP door, and every Windows leg.

**The pattern worth keeping:** every builder was right on code and loose on prose, and every blind
review caught the prose — three rounds on one NOTES paragraph in leg 1, one on the `sameModel`
mechanism in leg 2 — which is the receipt-versus-essay rule measured from the other side.

## Docs vs code: which side moved for each of #54's thirteen (2026-10-03, issue #54)

The rule for #54 was that the code is what runs. A doc claim moved to match the code, except where
the code had dropped something the design wanted and the fix was a line or two. Three items moved
the code:

- **`source=local` (item 1).** `LoadedRole.IsLocalOverride` was computed and tested, but nothing
  read it. `SyncWriter.Write` now stamps ` source=local` before `sha256=`, but only for an
  overridden role's agent and tier-stub files. Library files keep the old marker, so no consumer
  repo's `sync --check` turns stale. `roles show` prints `source:`. A local `parts/` file now
  counts as an override as well, since it changes the body just as `ROLE.md` does. This was also
  item 4 of #50.
- **A malformed local `role.json` (also observed).** It used to reach `ExceptionBoundary` as a
  bare `JsonException`, which printed `error: …` and exited 1. It is now a `RoleRenderException`
  that names the file and exits 2, the same treatment `CastStore.Load` and `Config.ReadDocument`
  already gave their files.
- **Claude `readonly` ignored `deny` (also observed).** For `edit` this is moot, because that
  level withholds Bash outright. For `readonly` it was not: `Bash(gh pr *)` in `ReadOnlyTools`
  also allows `gh pr merge`, and only a deny can take that back. `ReadOnlyArgs` uses PR #42's
  `BashDenyRules`, the same word-boundary rules as `shell` and `edit+shell`.

Main fixed items 4, 5 and 6 first. #32 made `cast show` and the questionnaire count honest, and
#42 added the demo-author everywhere. On the 2026-10-08 rebase those MANUAL, README and TEST-DRIVE
hunks took main's text. Everything else was a doc fix. The ones that are design, not drift:

- **Item 2.** `## Report format` sits second, not last, because a model skipped it in last place
  (`RoleRenderer.ComposeSystemBody`).
- **Item 3.** `.claustrum/roles` and `.claustrum/casts` resolve from the working directory, not
  the git root. #49 proposes the git root.
- **Item 11.** `init` always syncs claude, because that sync owns `.mcp.json` and
  `.vscode/mcp.json` (§"claustrum init").

Left open as their own issues: the api backend's unreadable house rules (#55), and
`backends.<name>.injection`, which nothing reads (#56).

## M4 wave 1: a delegate's work lands on its branch, and only there (2026-10-08, issues #60 #61 #62 #63 #58 #68 #57)

The test drive ("The first real tasks") left every isolated builder's branch empty, the receipt on
disk without its branch, and the operator's checkout switched by a delegate. This is the runner's
half of the fix; the role text (#64) and the test hygiene (#66, #47) are other slices of the wave.

### The receipt on disk names the branch (#60)

`DelegateEngine.RunIsolatedAsync` added `worktree`/`branch` with a `with { … }` on the result
`Runner` returned — after `FinishAsync` had already written `result.json`. The live MCP `job_result`
had both; `jobs show` and the file did not (builder jobs `20261008-140548-3eb10efc` and
`20261008-141126-3e4c44be`). Fixed at the root: `RunOptions.Worktree` (a `JobWorktreeInfo`) goes
into `Runner`, and `FinishAsync`, the one funnel every result leaves through, stamps both before it
writes. `RefuseAsync` passes null, because a refusal never has a worktree. Every result of an
isolated run carries them, a `backend_missing` after the worktree was cut included. The engine's
`with` is gone, so there is one writer of the two fields.

### The runner commits, not the role (#61)

#61 offered two fixes: role text saying "commit, never push" when isolated, or the runner
committing after the snapshot. **The runner commits.** The roles stay harness-neutral and no model
can forget; git is already the runner's source of truth for `changed_files`; and the branch then
holds the work, so the architect's rebase has something to rebase and `jobs clean` has nothing left
to destroy (since review F3 it no longer forces at all). A role may still commit by itself (the
trailer below says so), and the receipt records that too.

How: after the after-snapshot (taken only once `JobWorktree.VerifyAsync` has passed, since review
R5) and `ReportExtractor.Extract`, `JobWorktree.CommitRunAsync` checks the directory is still the
job's worktree (review F6, below), then runs `git status --porcelain --untracked-files=all` (the flag
since review R2); if anything is listed, `git add -A` then `git commit -q -m` — both, since #74,
without `.claustrum/{worktrees,briefs,locks}` and never committing a new gitlink ("coordinate runs
the architect in its own worktree", 1c). The
subject is `claustrum <role> <job id>`; a report with a non-empty `summary` string adds a blank line
and that summary as the body. The repo's own identity and hooks apply: no `--no-verify`, no
`-c user.*`, no `--no-gpg-sign`. It runs **for every status once the backend process ran** —
failed, timeout and cancelled too. Partial work on the job's own branch is worth more than partial
work left in a worktree directory, and `status` still says what happened.

- **The before-sha/after-sha rule.** `commit` is the branch's tip after the commit step when it
  differs from `JobWorktreeInfo.BaseCommit`, the commit the worktree was created on, else null (as
  first shipped: the worktree's `HEAD` before and after; the tip is read from `refs/heads/<branch>`
  in the main checkout since review F6). So a role that committed by itself and left nothing gets
  its own commit recorded, a run that changed nothing gets null, and a refused commit with no
  commit of the role's gets null plus a warning. ⚠ A refused commit *after* the role had committed some work
  itself reports the role's commit **and** the warning. The brief said "leave `commit` null" for a
  failed commit; that was read as "never invent one", and the tip the role made is real.
- **A commit git refuses costs a warning, never the run**: `work left uncommitted on <branch>:
  <first line git printed>` — "Author identity unknown", a hook's first line. `CommitAllAsync`
  returns git's reason instead of throwing, and a git that cannot be spawned or passes its bound
  (timeout/IO/`InvalidOperationException`/`Win32Exception`) is caught too — around the whole
  `CommitRunAsync` in `Runner.CommitWorkAsync` as first shipped, per stage inside `CommitRunAsync`
  since review R4 (below). Without that, a git that could not even be spawned would hit the
  catch-all after the process ran and turn a parsed report into a `Failed` `FailureResult`.
- **The commit gets five minutes, not git's 30 s.** `git commit` runs the repo's hooks, and a .NET
  pre-commit (format, build) can pass 30 s; the old bound would kill it mid-way and leave the work
  uncommitted for a reason nobody chose. Since review R4 `git add -A` gets the same five minutes:
  clean filters (git-lfs) run inside it. `GitProcess.RunAsync` gained a timeout overload for these
  two calls; since review T1 `worktree add`, whose checkout runs smudge filters and the post-checkout
  hook, and the undo of a failed one use it too. ⚠ A `commit.gpgsign` repo whose pinentry wants a
  GUI waits up to that bound and then warns. Not overridden on purpose: the signing policy is the
  repo's. ⚠ The commit ignores the run's cancellation token, like the after-snapshot does, so a
  Ctrl+C'd run still waits for its hooks.
- **`changed_files`/`diff` were the pre-commit snapshot as first shipped**, captured before the
  commit against the `HEAD` the worktree had then. A role that commits **by itself** moves `HEAD`,
  and `git status`/`git diff HEAD` then no longer show what it committed: those files were missing
  from `changed_files` while `commit` named the tip, and the blind reviewer's `## Diff` came out
  empty. Review F4 changed it: "An isolated run's receipt is the branch's delta from its starting
  commit", below.
- ⚠ `git add -A` commits whatever `git status` lists — the same set `changed_files` lists. A file the
  repo does not ignore (a stray `.env`, build output) lands on the branch; the repo's `.gitignore` is
  the filter, as it already was for the receipt. (Since #74 Claustrum's own `.claustrum/{worktrees,
  briefs,locks}` are excluded from the commit but not from `changed_files`, which can then list a
  machinery path the commit does not hold.)

### Delegates may not touch the main checkout (#62)

The reflog of the operator's checkout gained `checkout: moving from drive/issue-17 to
claustrum/20261008-140548-3eb10efc` while the only process running was the remediation builder,
whose cwd was its own worktree. That worktree sits under `<repo>/.claustrum/worktrees/`, so the
operator's checkout is three `cd ..` away and nothing on disk stops it. Of #62's three options, two
layers shipped, both for isolated runs only:

1. **The trailer** (`Runner.AppendIsolationTrailer`). It is appended to the user prompt after the
   blind gate and before the report trailer, which keeps the last position (the one
   `AppendReportTrailer`'s tester report found most honoured). It names the worktree, its branch
   and the main checkout; forbids cd-ing there, `git checkout`/`switch`/`reset`/`stash` there and
   removing the worktree; and says leftovers are committed for the role, which may commit itself
   and never push. It is harness-neutral, so cursor and api get the same words. It goes after the blind gate
   because it is runner text, not the caller's brief (and it has no `##` heading anyway).
2. **The deny** (`JobWorktree.IsolationDeny` = `git checkout`, `git switch`). `DelegateEngine.
   IsolatedRole` unions it into the `ResolvedRole` the isolated path hands `Runner`. It never enters
   the role library's lists, so an in-place run is unchanged. claude gets `Bash(git checkout)` +
   `Bash(git checkout *)` in `--disallowedTools`, opencode a bash deny pattern, copilot
   `--deny-tool "shell(git checkout)"`, and cursor a prompt rule, advisory like every cursor deny.
   ⚠ Only at the levels that apply a deny list at all: `full` skips every check on all three, and
   `edit` (and `readonly` outside claude) withholds the shell outright (MANUAL §13's table).

**What the deny does not cover.** It is a guard on how a command is written (MANUAL §13). A prefix
rule does not match `git -C /path/to/checkout checkout main`, `git -c k=v checkout`, an alias,
`sh -c`, or a script; the trailer is the only layer there. `git reset` and `git stash` are named in
the trailer only: a deny would take them away inside the worktree too, where they are legitimate.
`git checkout -- <file>` inside the worktree is collateral, so the trailer points at `git restore`.
⚠ A run that switches its *own* worktree to another branch anyway (via `git -C`) gets no runner
commit: review F6's check finds `HEAD` on the other branch, skips the commit and warns, and its
receipt has no `commit`. Review R5 had emptied its changes too; since review T3 they are the snapshot
read inside that worktree. (As first shipped, the commit landed on that other branch under the
receipt's original `branch`.)
The third option, a worktree outside the repository tree, was not taken. It moves what `jobs
clean`, `init`'s gitignore and the operator already look at, and a `cd` to an absolute path defeats
it just the same.

### `--branch`: an isolated run on an existing branch (#63)

`DelegateRequest.Branch`, from `run --branch <name>` or MCP `branch` on `delegate`/`delegate_async`
(empty is "not given"). A request with a branch is always isolated; it is gated only when its cast
gives a numeric `max_parallel`, like any other. The worktree is `git worktree add <path> <name>`,
no `-b`. The receipt's `branch` is the given name and `worktree` the new path, and the runner's
commit lands on that branch, so a remediation builder continues where the reviewed diff lives.

- **Existence is `git show-ref --verify refs/heads/<name>`, checked before the gate.** ⚠ Measured on
  git 2.56: `git rev-parse --verify refs/heads/main~1` **succeeds**, because rev-parse resolves
  revision syntax under the prefix. `git worktree add <path> main~1` then checks out a detached
  `HEAD`, and the run would commit onto no branch. `show-ref --verify` takes exact ref names only
  (`main~1` → exit 1). The *short* name is what reaches `worktree add`: `refs/heads/<name>` there is
  a detached checkout too. An unknown name never reaches git's DWIM either, which would quietly cut
  a local branch from a same-named remote-tracking one. Before the gate, so a typo is answered at
  once and not after a wait for a slot: `status: failed` through `Runner.RefuseAsync`, error
  `--branch <name>: no local branch of that name in <cwd>`, no worktree, no slot.
- **One branch, one worktree.** git refuses `worktree add` on a branch checked out elsewhere
  (`fatal: 'x' is already used by worktree at '…'`, exit 128, nothing created — measured).
  `JobWorktree.CheckOutBranchAsync` (its private `FreeBranchAsync`) finds the holder in `git
  worktree list --porcelain` (line mode, because `-z` needs git 2.36) and decides:
  - the holder is `<cwd>/.claustrum/worktrees/<id>` and job `<id>` has its `result.json` under
    this `CLAUSTRUM_HOME` (`JobDirectory.HasResult`, review R3 below; review F11 had shipped `jobs
    clean`'s wider `IsFinished` here) — that worktree is removed, then the add runs. This is the
    brief's "retry once": freed first, then added. A sibling grabbing the branch in between was an
    exception as first shipped and a receipt since F11; since R1 it cannot happen, because every
    `--branch` run holds its branch's lock from before the free until its result is written;
  - anything else is refused with the holder named: the main checkout (the architect's work branch
    is checked out there), an unfinished job (its directory, without `result.json`), a job this
    `CLAUSTRUM_HOME` has no directory for (R3), a worktree made by hand. **Foreign worktrees are
    never removed**: Claustrum did not make them and cannot know what is in them.
  - ⚠ That removal is **not** `--force` (and since review F3 neither is `jobs clean`'s). A
    finished job whose commit failed still holds its work there uncommitted. `git worktree
    remove` refuses a dirty worktree but not one holding only ignored files (both measured), and
    the refusal says to commit or discard first. Since review R2 Claustrum's own `git status
    --untracked-files=all` runs before it: under `status.showUntrackedFiles=no`, git's check lets a
    worktree whose only changes are new files go.
  - ⚠ "Is this our worktree" goes through git. git lists a worktree by its realpath — measured: one
    added through a symlinked cwd is listed under the link's target — so `<cwd>/.claustrum/
    worktrees/<id>` is compared through `git -C <it> rev-parse --show-toplevel`, never as typed. A
    symlinked cwd would otherwise make our own finished worktree look foreign. The same reasoning
    covers Windows 8.3 `%TEMP%` paths; that half is unmeasured.
  - This refusal comes after admission, so it closes the reservation at $0 through Runner's funnel:
    `RefuseAsync` gained an optional reservation, which it also releases (review F10). Otherwise the
    next admission would read the entry as abandoned.
- **Cleanup never deletes a branch it did not create.** `JobWorktreeInfo.OwnsBranch` is false for a
  `--branch` run, and `TryRemoveAbandonedAsync` runs `branch -D` only for a `-b` worktree — and,
  since review F9, only while that branch is still where it started.
- `jobs clean` names the branch it kept from the receipt's `branch`, falling back to
  `claustrum/<id>` for a receipt written before #60.

### `max_parallel` is a cap at every value (#58)

The gate used to run only on the isolated path (`> 1`). At 1, two `claustrum run builder`
processes edited one tree at once, while the architect's text promised "extra jobs wait for a
slot". `DelegateEngine.RunAsync` now routes: a branch or a cap above 1 → isolated, gated when
numeric; a numeric cap of 1 or more otherwise → in place, gated; null → in place, ungated, as
before. The in-place gated path **does not pre-admit**. Pre-admission exists only because isolation
cuts a branch before `Runner` runs; here `Runner` admits itself under the held slot, which keeps "a
reservation never waits behind the gate". It mints a job directory only for the gate-timeout
refusal, so CLI `run` still mints after the blind gate. The slot pool is the same `<cast>__<role>`
the isolated path uses. A cap below 1 (only a hand-edited cast) is no cap, as before. The
questionnaire's prompt now says "1 keeps every run in the repo itself, one at a time", and its
answer `1` is stored as `1` (review F1, below).

### The claude brief goes on stdin (#68)

Measured once before relying on it — 2026-10-08, `claude` 2.1.293 (Claude Code), Linux, from a
scratch directory, environment reduced with `env -i` to names Claustrum's allow-list forwards
(`PATH HOME LANG SHELL TERM XDG_* NODE_*`):
`printf 'reply OK' | claude -p --model haiku --output-format json --max-budget-usd 0.05
--no-session-persistence` → exit 0, `is_error: false`, `subtype: "success"`, `result: "OK"`,
`num_turns: 1`, `total_cost_usd: 0.00693753` (`haiku` resolved to `claude-haiku-5-5`; 34,133
cache-creation and 10,873 cache-read input tokens), 976 ms. `--no-session-persistence` was added to
the planned command because Claustrum always passes it on a run that does not resume. Only the
positional moved; the flags are what they were. Not measured: the full shipped argv with stdin.

`--resume` with the prompt on stdin, measured the same day, same `claude` and environment, from a
scratch directory: first without `--no-session-persistence`, so a session existed — `printf 'reply
OK' | claude -p --model haiku --output-format json --max-budget-usd 0.05` → exit 0, `is_error:
false`, `result: "OK"`, `total_cost_usd: 0.00756673`, `session_id` `a23cfd98-…`; then `printf 'reply
OK again' | claude -p --model haiku --output-format json --max-budget-usd 0.05 --resume a23cfd98-…`
→ exit 0, `is_error: false`, `subtype: "success"`, `result: "OK"`, the same `session_id`,
`total_cost_usd: 0.01464706`, 903 ms. The session transcript held both user turns, `reply OK` and
`reply OK again`, so the resumed run read its prompt from stdin. A resumed run stays on stdin too;
no argv fallback. $0.0222 in all; the transcript and its project directory were deleted after.

`ClaudeBackend.Build` drops the positional brief and sets `ProcessSpec.StdinText`; `ProcessRunner`
writes and closes stdin inside the run's timeout, the path cursor already used.
`--append-system-prompt-file` stays. A brief now shows in no process listing (the `pgrep -f`
pattern a tester's brief quoted matched its own job, PID 450228), and it no longer counts against
Windows' 32,767-character command line. ⚠ The argv tests that kept the variadic `--disallowedTools`
from swallowing the brief now guard nothing, because no positional follows. opencode (`run …
"<prompt>"`) and copilot (`-p "<prompt>"`) still put the brief on argv. Out of scope here; copilot's
is the follow-up docs/PLAN.md "M4 waves" files.

### `CLAUDE_CONFIG_DIR` by exact name (#57)

`CLAUDE_CONFIG_DIR` joins `EnvAllowList.exactNames` by exact name, not as a `CLAUDE_` prefix.
Counted in a Claude Code session's environment on 2026-10-08: 28 names start with `CLAUDE_`, 23 of
them `CLAUDE_CODE_*` — the session id, `CLAUDE_CODE_CHILD_SESSION`, `CLAUDE_CODE_ENTRYPOINT`, and a
`CLAUDE_CODE_MESSAGING_TOKEN`. A prefix would hand a delegated claude a parent session's identity
and a credential. `backends doctor` prints `config dir: <path> (CLAUDE_CONFIG_DIR)` or `config dir:
default (~/.claude; CLAUDE_CONFIG_DIR not set)` under claude, without `--probe`: reading a variable
is free, and the value is a path, not a secret.

### An isolated run's receipt is the branch's delta from its starting commit (review F4, 2026-10-08)

As first shipped, a role that committed by itself got `changed_files: []` and `diff: null`: the
snapshot compares against the worktree's `HEAD`, which the role had moved. Now, whenever the branch
tip differs from `JobWorktreeInfo.BaseCommit` after the runner's commit step,
`WorktreeSnapshot.BranchDeltaAsync` replaces the snapshot:

- `changed_files` = `git diff --name-status --no-renames -z <base> --` — the working tree against the
  starting commit, so `<base>..HEAD` and any tracked change still uncommitted — plus the snapshot's
  new files that `git ls-files --others --exclude-standard` still lists as untracked: `git diff
  <commit>` sees the index only, and a file the runner's commit could not take stays untracked. The
  review named the union of the snapshot and `<base>..HEAD`; this is that union as git computes it,
  without the union's contradictions (a file the role committed as added and then deleted would be
  listed both ways; git lists nothing, and `diff` shows nothing for it either). `--no-renames` has
  git split a rename into the A + D pair the snapshot produces.
- `diff` = `git diff <base> --` plus the snapshot's `--no-index` text for those untracked files,
  under the same byte cap and `diff_truncated` rule.
- In the common case — the runner commits what the role left — delta and snapshot list the same
  files. When the branch did not move (nothing to commit, or a refused commit and no commit of the
  role's), the snapshot is already relative to `<base>` and is kept exactly. Non-isolated runs never
  get here. A delta git cannot produce keeps the snapshot and warns `receipt delta unavailable,
  snapshot kept: …` (as first shipped: `changed_files/diff may miss what was committed on <branch>:
  …`; review R4, below).
- `BaseCommit` is fixed when the worktree is made, not read by `Runner` (whose `headBefore` read is
  gone): `AddAsync` resolves `HEAD` first and hands that sha to `worktree add -b`, so it is exactly
  where the branch starts; `CheckOutBranchAsync` reads `refs/heads/<name>` just before its add, once
  nothing holds the branch. The same field decides F9's cleanup.

### The runner commits only in the job's worktree (review F6, 2026-10-08)

git finds a repository by walking up from its cwd. A `.claustrum/worktrees/<job>` whose worktree was
removed while the job ran — `jobs clean` under a different `CLAUSTRUM_HOME` takes a missing job
directory for a finished job — and that the role's next write recreated is a plain directory inside
the main checkout, and `git add -A` there committed the operator's dirty files onto the operator's
branch (reproduced in review). `JobWorktree.VerifyAsync` now gates the commit, the F4 delta, F9's
cleanup and, since review R5, the after-snapshot (since review T3 only when the path is no worktree
of the job's): `git rev-parse --show-prefix` must be empty (the path is the top of a working tree)
and `git symbolic-ref -q HEAD` must be `refs/heads/<branch>`.
Measured on git 2.56: empty at a worktree root; `.claustrum/worktrees/j1/` in the recreated
directory, whose `HEAD` was the main checkout's `refs/heads/main`.

- ⚠ Not a path compare against `git rev-parse --show-toplevel`, which the review suggested: git prints
  realpaths, and a symlinked cwd (measured for `worktree list`, under #63) or a Windows 8.3 `%TEMP%`
  — the CI runner's — would never equal the path as typed, so every commit would be skipped. git
  computes the prefix from one cwd, which needs no normalising.
- A mismatch skips the commit and the delta and warns `work left uncommitted: <path> is not the job
  worktree on <branch> (<what git found>)` — since review T3, `… <path> is on <a detached HEAD |
  refs/heads/X>, not <branch>` when the path is still the top of a working tree. As first shipped
  `commit` was still read, from `refs/heads/<branch>` in the main checkout, so commits the role made
  before the removal were recorded; since review R5 it is null and the changes are empty too ("An
  unverified worktree reports nothing", below) — since T3 only where the path is no worktree of the
  job's.

### `jobs clean` never forces, and integration frees the branch first (review F3, F5, 2026-10-08)

- `JobWorktree.RemoveAsync` is a plain `git worktree remove`, the same private `TryRemoveAsync` that
  frees a `--branch`. A finished worktree is clean now that the runner commits, and goes; one git
  refuses — or, since review R2, one Claustrum's own `git status --untracked-files=all` lists
  anything in — is printed `could not remove <job>: <path> left in place: <reason>`, and the sweep
  exits 1. docs/PLAN.md "M4 waves" promised "`jobs clean` destroys nothing", and with `--force` the
  next sweep destroyed exactly the work #61's warning pointed at. ⚠ Measured on git 2.56: a worktree
  whose role ran `git submodule update --init` is refused as well (`fatal: working trees containing
  submodules cannot be moved or removed`), clean or not; it is removed by hand. Ignored files
  (`bin/`, `obj/`) do not block a plain remove.
- `--force` is left in two places: `TryRemoveAbandonedAsync`, only when nothing of the run's can be
  in the worktree (F9, below), and, since review T1, `--force --force` in the undo of a `worktree add`
  that failed — before the role ever ran.
- The architect's text stops saying "nothing to commit on its behalf" unconditionally: a receipt
  warning `work left uncommitted on <branch>` means committing inside that worktree before
  integrating. `roles/architect/ROLE.md` and `CoordinationBrief.RenderSystemAppendix` carry it in the
  same words — two copies, the trap "`budget_exceeded` is four messages" names.
- Integration: a builder's branch stays checked out in its worktree until `jobs clean`, and `git
  rebase <work> claustrum/<job>` from the main checkout exits 128 with `fatal: 'claustrum/<job>' is
  already used by worktree at '…'` (measured, git 2.56), while `git -C <worktree> rebase <work>`
  exits 0. Both texts, MANUAL §9 and TEST-DRIVE step 13 say: `claustrum jobs clean` first (finished
  worktrees go, branches stay), or rebase inside the worktree.
- Human-mode `run` prints `branch:`, `worktree:` and `commit:` when set, and every warning on stderr
  as `warning: …`: a refused commit used to be visible only under `--json`.

### Refusals and cleanups keep the branch's work (review F7, F9, F10, F11, 2026-10-08)

- **F7: a blind-gate rejection mints nothing, on every path.** `--branch` and the gated paths minted
  the job directory — and for `--branch` freed the old worktree and cut a new one — before
  `Runner.EnsureBlindGate` ran. `Runner.Validate` (the timeout, the brief with its attachments, the
  blind gate: the private `ValidatedBrief` that `RunCoreAsync` itself starts with) now runs in
  `DelegateEngine.RunAsync` before either path. Also when the caller handed in a job
  (`delegate_async`) — a small widening of the review's ask: nothing is minted there anyway, but the
  worktree churn is saved. `RunCoreAsync` keeps its own checks as the last line.
- **F9: an abandoned run's cleanup keeps a moved branch.** When `FinishAsync` throws after the run
  (an unwritable `result.json`), the engine's catch force-removed the worktree and `branch -D`'d an
  owned branch — with the commit the runner had just made. `TryRemoveAbandonedAsync` now forces, and
  deletes an owned branch, only when the worktree is untouched: `VerifyAsync` passes, the branch is
  still at `BaseCommit`, `git status --untracked-files=all` is empty (the flag since review R2).
  Otherwise the branch stays and the remove is plain; a refusal is returned and the worktree stays.
  ⚠ The empty-status condition goes past the review's "branch moved → keep it": an unmoved branch
  with a dirty worktree (a refused commit, then an unwritable `result.json`) has the run's work in
  the worktree only.
- **F10: a refusal releases its reservation.** `Runner.RefuseAsync` owns the reservation it is handed
  (`await using`): `CompleteAsync` releases the `.live` handle only after a ledger write that
  succeeded, `ChargeAsync` swallows a failed one, and in the long-lived MCP server nothing else
  disposed it.
- **F11: every `--branch` refusal is a receipt.** `JobWorktree.CheckOutBranchAsync` frees and adds in
  one call and throws `BranchRefusedException` for every refusal, git's own included (a branch
  mid-rebase in another worktree; a sibling run that took it a moment earlier, until review R1's
  branch lock); the engine turns it into `status: failed` through `RefuseAsync`. `worktree add` runs
  with `-q`: without it git's first stderr line is `Preparing worktree (checking out 'x')`, not the
  reason (measured). ⚠ A failed `worktree add` can still leave a whole worktree — a post-checkout
  hook exiting 3 does (measured: exit 3, worktree registered and checked out) — so what the add made
  is undone before the refusal: through `TryRemoveAbandonedAsync` as F11 shipped, through its own
  `-f -f` undo since review T1 (below). `AddAsync` (the `-b` path) shares that undo and still
  throws. As F11 shipped, "finished" was one predicate for `jobs clean` and `--branch`,
  `JobDirectory.IsFinished`, under which a job directory gone while the jobs root exists freed the
  branch too; review R3 split the two, below. "has not finished (no result.json)" is still said
  only of a directory without one.

### The questionnaire's `max_parallel: 1` is a cap (review F1, 2026-10-08)

`CastBuilder` stored the answer `1` as null, "so `cast show` does not imply a setting the user never
made" — but since #58 only a numeric value is gated, so every cast made by `cast create`/`cast
new`/MCP `cast_create` with the default answer had no cap and no gate. `1` is kept as `1`; null still
means "no cap", as for a hand-written cast without the key. ⚠ Casts created with the answer `1`
before 2026-10-08 carry null on disk and stay ungated until `"max_parallel": 1` is added back to
their builder entry (or the cast is created again). As F1 shipped, the coordinate appendix still
printed `max_parallel 1` for a null entry, read as the right fan-out instruction for the architect
even though nothing gates it; review R6 (below) made it say the entry is not set.

### One `--branch` run per branch at a time (review R1, 2026-10-08)

Two concurrent `--branch` runs on one branch both got a worktree on it. git takes no lock between
its "already checked out?" check and the add: measured by the reviewer on git 2.56, a plain `git
worktree add <p> feat` run twice in parallel succeeded 35 times in 40, and Claustrum's free-then-add
sequence 14 in 30. Run A's runner then commits first; in B's worktree the index still matches the
old tree while `HEAD` is A's commit, so B's `add -A` + `commit` **reverts A's work**, and B's
receipt (the delta from the shared base) hides it. Nothing serialised this when the cast's
`max_parallel` is null or 2 and up — and wave 2's drive is `max_parallel: 2` with a remediation round.

- **The fix is a lock per branch for the whole run.** `DelegateEngine.RunIsolatedAsync` takes an
  exclusive `RoleConcurrencyGate` (cap 1) keyed `JobWorktree.LockKeyFor(branch)` before
  `CheckOutBranchAsync` frees and adds, and releases it through `await using` once the run's result
  is written — the abandoned-worktree cleanup included. The key is `branch@<readable>@<hash>`:
  the name's first 64 characters with anything but ASCII letters, digits, `-` and `.` turned into
  `_`, then the first 8 hex digits of the SHA-256 of the exact name. `@` never survives
  `RoleConcurrencyGate.KeyFor`, so no `<cast>__<role>` pool can share the file; the hash keeps `a/b`
  and `a_b` apart and bounds the file name of a long branch.
- **Order: the cast slot (if any), then the branch lock, then admission.** One fixed order means no
  run holds what another waits for, and a reservation still never waits behind either. ⚠ A run
  waiting for its branch holds its cast slot meanwhile: under `max_parallel: 2` a queued remediation
  run occupies one of the two. Taking the branch lock first would not, and is just as deadlock-free;
  the order is the one the review asked for.
- **The wait is the run's `--timeout`**, as for a slot. Past it the run comes back `status: failed`,
  error `--branch <name>: another run on this branch outlasted the wait — all 1 'branch@…' slots
  under '…' stayed unavailable …`, with nothing to undo. A run gated twice waits for each separately,
  so it can wait up to twice its `--timeout` before it starts.
- ⚠ The lock lives under `<cwd>/.claustrum/locks/`, as the slot pools do: two runs on one branch
  started with different `--cwd`s of the same repository (a subdirectory, another worktree) do not
  see each other's lock. The coordinate appendix gives every delegation one `--cwd`.
- `IsSameWorktreeAsync` (F11's "is this our worktree") started git in a directory it had just seen
  exist; a `jobs clean` removing it in between made `Process.Start` throw `Win32Exception` out of
  `RunIsolatedAsync`. It is caught there and read as "not ours": refused, with the holder named.

### New files count whatever `status.showUntrackedFiles` says (review R2, 2026-10-08)

`CommitAllAsync` and `IsUntouchedAsync` ran a plain `git status --porcelain`, which honours
`status.showUntrackedFiles=no` from the repo or the global config. A role that only created files
was then never committed and got no warning, while its receipt listed them as `A` (the snapshot
passes `--untracked-files=all`) beside `commit: null`; the next plain `git worktree remove` deleted
them. Measured 2026-10-08, git 2.56, under `no`: plain `--porcelain` prints nothing for a new file,
`--untracked-files=all` prints `?? new.txt`, `git add -A` stages it anyway, and `git worktree
remove` removes the worktree, new file and all, with exit 0.

- Every status in `JobWorktree` passes `--untracked-files=all` (its `statusArgs`).
- Every **plain** remove — `jobs clean`'s `RemoveAsync`, `--branch` freeing a finished worktree, F9's
  kept-branch cleanup — runs that status first (`UncommittedAsync`) and refuses `uncommitted
  changes: <first porcelain line> (and N more)` when it lists anything, so git's own check, which
  `worktree remove` runs under the user's config, is no longer the one relied on. Only at the top of
  a working tree (`rev-parse --show-prefix` empty): a stale directory that is no worktree resolves to
  the main checkout, whose changes are not its own, and `worktree remove` refuses that path by itself
  (`not a working tree`). Ignored files still do not block.
- Considered, not taken: `git -c status.showUntrackedFiles=all worktree remove`, which reaches git's
  internal status through the config environment — measured the same day, it refuses `contains
  modified or untracked files` under a `no` repo config. It would still leave the decision, and its
  reason line, to git.

### `--branch` frees only a worktree whose job it can see finished (review R3, 2026-10-08)

F11 freed a holder by `jobs clean`'s rule, `JobDirectory.IsFinished`, under which a job directory
missing while the jobs root exists counts as finished. On the `--branch` path that guard is dead:
the run's own job directory exists before `CheckOutBranchAsync`, so the root always does. Any
`.claustrum/worktrees/<id>` whose job lives under another `CLAUSTRUM_HOME` — the MCP server's
environment against the shell's, a custom home in a coordinate session — or whose directory
`jobs.keep_last` pruned counted as finished. A **running** job's clean worktree could be removed from
under it and its branch taken over, and its later writes then landed in a plain directory inside the
main checkout (F6's case).

- `FreeBranchAsync` now frees only when `<jobs root>/<id>/result.json` exists
  (`JobDirectory.HasResult`). A missing job directory is a refusal: ``--branch <name>: checked out
  in <path>, the worktree of job <id>, which is unknown under this CLAUSTRUM_HOME (<jobs root>) — if
  it is finished, run `claustrum jobs clean --cwd "<cwd>"` there first``. It replaces "which <root>
  has no record of (another CLAUSTRUM_HOME?)" and the missing-jobs-root case, which this path cannot
  reach.
- `jobs clean` keeps `IsFinished` unchanged: it is the human's explicit sweep, and without its
  missing-directory clause a pruned job's worktree would never go. Its hazard under a foreign home
  stays where F6 already catches the commit.
- ⚠ A worktree whose job `keep_last` pruned under this very home now needs one `jobs clean` before
  `--branch` can take its branch; the refusal says to run it.

### A commit that was made is never reported as left uncommitted (review R4, 2026-10-08)

`Runner.CommitWorkAsync`'s catch wrapped the whole of `CommitRunAsync`, so a failure *after* a
successful commit — `BranchTipAsync` or `BranchDeltaAsync` past git's 30 s bound on a large diff —
came out as `commit: null` and `work left uncommitted on <branch>`, and the architect was told to
commit work the branch already had.

- Each stage answers for itself inside `CommitRunAsync`. A failed status/add/commit is `work left
  uncommitted on <branch>: …`, as before. After it, a tip read that fails keeps the snapshot and
  `commit: null` and warns `receipt delta unavailable, snapshot kept: <branch>'s tip could not be
  read: …`; a delta that fails or throws keeps `commit` and the snapshot and warns `receipt delta
  unavailable, snapshot kept: …`. F4's `changed_files/diff may miss what was committed …` became the
  second of these. `Runner.CommitWorkAsync` has no catch left, and `VerifyAsync` returns a git
  failure as its mismatch reason instead of throwing.
- `git add -A` gets the commit's five minutes: clean filters (git-lfs) run inside it.
- PLAUSIBLE, unmeasured: an `add` or `commit` killed at its bound can leave `index.lock` in the
  worktree's git directory, and the architect's own commit there then fails on it until it is deleted.
- Residual, not handled: a commit killed during a slow post-commit hook has already moved the branch,
  so the receipt carries `commit` and the "left uncommitted" warning together, over a clean worktree.

### An unverified worktree reports nothing (review R5, 2026-10-08)

In F6's mismatch case the after-snapshot ran before `VerifyAsync`, so in a worktree turned back
into a plain directory `git status`/`git diff HEAD` resolved to the main checkout, and the receipt's
`changed_files`/`diff` carried the operator's uncommitted edits.

- `Runner` verifies first and, on a mismatch, takes no after-snapshot: the receipt is
  `JobWorktree.Unverified` — `changed_files: []`, `diff: null`, `commit: null` — with F6's warning.
  Since review T3 only when the path is no worktree of the job's (below).
  `commit` is no longer read from the branch, because once the worktree is gone the branch may be
  another run's (R3's takeover) and its tip says nothing about this one. `CommitRunAsync` verifies
  once more just before committing, with the same receipt on a mismatch.
- A worktree removed and *not* recreated ("the directory is gone") used to throw from the
  after-snapshot and end as `status: failed` with the report lost. It now keeps the run's status and
  report, and carries the same warning.

### The coordinate appendix says when a builder has no cap (review R6, 2026-10-08)

`CoordinationBrief.RoleLine` printed `max_parallel 1` for a builder entry with no value, right next
to "`max_parallel` is a cap at every value, 1 included". A null entry is not gated at all (#58):
every hand-written cast without the key, and every questionnaire cast made before 2026-10-08 (F1).
It now prints `max_parallel not set (no cap, no isolation — add "max_parallel": 1 to the cast to
serialise builders)`; a number prints as before. ⚠ A hand-edited value below 1 is no cap either and
still prints as its number.

### A `worktree add` that fails or is killed leaves nothing behind (review T1, 2026-10-08)

`JobWorktree.TryAddAsync` undid a `git worktree add` only when git exited non-zero. A checkout past
git's 30 s bound (a git-lfs smudge, a virus scanner on a large repository) or a cancelled run had
git's process tree killed and the exception passed straight through: `RunIsolatedAsync` had no
`worktree` yet, so its catch cleaned nothing, and `--json` printed no receipt. Reproduced on git
2.56 with a smudge filter `sleep 3; cat` and the add SIGKILLed after 2 s: the worktree stays
registered on its branch, `locked initializing`; plain `remove` and `remove --force` both refuse
(`fatal: cannot remove a locked working tree, lock reason: initializing` / `use 'remove -f -f' to
override or unlock first`); `branch -D` refuses (`used by worktree at …`); a later add of the branch
gets `already used by worktree`. `jobs clean` skips it, since that job never wrote a `result.json`,
so every later `--branch <b>` was refused "has not finished" for good. A kill during a slow
post-checkout hook (also measured) leaves the worktree registered and checked out, but unlocked:
git drops the lock before it runs the hook.

- **The add runs under the commit's five minutes** (`repoCodeTimeout`, renamed from
  `commitTimeout`): a checkout is the repository's own code too — smudge filters, the hook.
- **Every failure of the add is undone** — non-zero exit, timeout, cancellation — by `UndoAddAsync`:
  `git worktree remove --force --force <path>`, then — only if that remove failed — `git worktree
  prune`, then F9's branch rule (`TryDeleteOwnedBranchAsync`, now shared with
  `TryRemoveAbandonedAsync`): `branch -D` only for a `-b` branch still at `BaseCommit`. Measured on
  git 2.56: `-f -f` removes the `locked initializing` worktree (exit 0; the directory and
  `.git/worktrees/<id>` gone), after which `branch -D` succeeds, and a locked entry whose directory
  is gone (exit 0), as it does an unlocked one; what it fails on (exit 128, `validation failed …
  '.git' does not exist`) is a directory whose `.git` file is gone, and that entry stays registered
  `prunable` until a prune. So the prune runs only after a failed remove (narrowed in review,
  2026-10-08: it is repository-wide, and ran after every failed add). The role never ran, so forcing
  loses nobody's work; a post-checkout hook's leftovers, which F11's plain remove refused, go too.
  The undo's remove gets the same five minutes, since deleting a large tree is as slow as writing
  it. Measured as well: a `-b` add refused because its path already exists has **already created the
  branch** (exit 128, `refs/heads/<b>` at the base); the undo deletes it, F11's kept it. Unreachable
  while paths are per job id.
- **What comes back.** On the `--branch` path a timeout is a `BranchRefusedException`, so a
  `status: failed` receipt: `--branch <b>: git worktree add did not finish within 5 minutes; nothing
  left behind`, or `…; left behind: <path> (<git's reason>)` and/or `branch <b> (<reason>)`. A
  non-zero exit keeps git's reason, with `; left behind: …` only when something is (as first
  shipped: ` (and undoing it failed: …)`). The `-b` path's `AddAsync` still throws (`git worktree
  add <path> -b <b> failed: …`), exit 2 and no receipt as before, now with nothing left behind. A
  cancel runs the undo, then rethrows the `OperationCanceledException` unchanged, so `run` still
  exits 130 — unless the undo left something: then a new `OperationCanceledException` (inner: the
  original, same token) carries `git worktree add was cancelled; left behind: …`, and
  `RunCommand.Cancelled` (shared with `coordinate`) prints it as `warning: …` on stderr, still
  exiting 130. It prints any cancel whose message is not one of the framework's two defaults, so a
  plain Ctrl-C stays silent. Not on the MCP door: `McpExceptionBoundary` does not translate a
  cancel, so the message goes wherever the SDK puts a cancelled call (not measured).
- **A timeout before the add is a receipt too.** `CheckOutBranchAsync` turns a `TimeoutException`
  from the free (the finished holder's `worktree remove`), the prune or the tip read into
  `--branch <b>: <git's timeout message>`. A widening of the review's ask, which named only the add:
  the same path lost its receipt the same way.
- **prune before the holder is looked up.** A free killed mid-`worktree remove` can leave the branch
  held by an entry whose directory, or its `.git` file, is gone: `FindHolderAsync` named it,
  `IsSameWorktreeAsync` found no worktree there, and the run was refused `already checked out in
  <holder>` with advice to switch that checkout off it. `FreeBranchAsync` now runs `git worktree
  prune` first. Measured on git 2.56, prune (no `--expire`: everything stale goes at once) dropped
  exactly the entries whose `.git` file was missing — a directory gone entirely, a directory whose
  `.git` file alone was deleted (its other files stay, unregistered), and a worktree outside the
  repository whose directory was gone — and left an intact worktree and a locked one whose directory
  was gone. A concurrent run's add in progress is safe: git locks an incomplete worktree
  `initializing` so that prune skips it.
  - ⚠ prune is repository-wide. An unlocked worktree of the operator's whose directory is missing —
    on an unmounted drive, say — was unregistered by any `--branch` run or an add whose undo's remove
    failed. **Gone since 2026-10-14 (found by review, T1 "Remediation, round 2" below):** both now release
    only the one admin entry of a Claustrum job worktree path, never a repo-wide prune.
  - ⚠ A remove killed while the `.git` file still exists stayed registered with part of its files gone, and
    prune leaves that. Since #106 (redone 2026-10-13) Claustrum no longer runs `git worktree remove` on a
    finished job's worktree, so it cannot make one; see "A cancel during the free" below. Left over from before:
    `git worktree remove --force <path>` clears it by hand.
  - ⚠ A directory prune unregistered keeps whatever files are left in it, and `jobs clean` then
    reports it (`not a working tree`) on every sweep until it is deleted by hand.

- **A cancel during the free of the previous worktree (issue #106, 2026-10-13; redone twice the same day, the
  second time as a rename).** A SIGTERM 0.3 s into a plain `git worktree remove` (60k tracked files) killed git with
  56,710 ` D` entries still registered; `prune` does not drop that. On Unix **git inherits Claustrum's process
  group, so the terminal's SIGINT kills git regardless of the token**. The first fix guessed a half-removed
  worktree by its shape; a blind review measured it wrong 4/4. The second (9421b60) wrote a `claustrum-removing`
  marker into the admin dir and finished a killed remove with `--force`. A blind re-review (2026-10-13)
  **reproduced a HIGH**: a marker left by a hard stop (SIGKILL, SIGHUP, the second Ctrl-C, power loss) is
  never re-checked, the user keeps working in the intact worktree, and the next `jobs clean`/`--branch`
  force-removes it, destroying their edits. Also: `--force` skips git's populated-submodule guard (unpushed
  submodule commits lost), the marker can land in an enclosing worktree's admin dir, and exit 255 was misread
  as a signal. All of it came from one choice: removing in place, then recovering. Now nothing is forced and
  nothing is recovered. `TryFreeAsync`, for `--branch`'s free, `jobs clean` and a non-untouched abandoned run:
  - **Checks** (all must hold, or it is today's refusal): `rev-parse --show-prefix --show-toplevel` says the
    directory is a working tree's top (a plain directory inside the main checkout is refused, never renamed);
    git lists it as a linked worktree of the cwd's repo and not `locked`; no nested job worktrees; no
    populated submodule (`HoldsPopulatedSubmoduleAsync`); `UncommittedAsync` clean, untracked files included;
    not itself a symlink.
  - **Rename** to `.claustrum/worktrees/.trash-<job>-<random>`, a sibling on the same filesystem: one atomic
    `Directory.Move`. Refused with the reason, worktree intact, if it throws (Windows open handles,
    permissions). The sibling needs no fence of its own: the engine fenced that directory for the worktree
    itself (#104) and the trash is no further out.
  - **Drop the admin entry.** Written as a `git worktree prune`; since the 2026-10-14 review (below) it is that
    one entry's directory (`<common>/worktrees/<id>`) deleted directly. `worktree list --porcelain` then must
    not show the worktree; if it still does, the free is *completed with a warning*, not refused.
  - **Delete the trash** recursively under no token. A failure or kill leaves trash, which can never hold
    work (the checks proved the tree clean and nobody works in a `.trash-*`); a failed delete is a **warning**
    (`JobWorktreeInfo.FreeWarning` into the receipt for `--branch`; a `warning:` line for `jobs clean`).
  - **Interrupted.** Every git call of a free goes through `FreeGitAsync`: exit 130/143 on Unix, git dying of
    the terminal's SIGINT/SIGTERM before the token is cancelled, throws `WorktreeInterruptedException` (an
    `OperationCanceledException`, so the engine's catch makes a `cancelled` receipt). Before the rename the
    worktree is intact; after it, there is trash and possibly a dangling admin entry, which the next
    `--branch` free (it releases that one entry first) or `jobs clean` finishes. SIGKILL is the same two states. Nothing is
    left both registered and half-deleted.
  - **`jobs clean`** installs `CancelSignalHandler` like `run` and sweeps `.trash-*` first (each trash's own
    leftover entry is dropped, never a repo-wide prune, which would also unregister an operator's stale entry,
    and `ARegisteredWorktreeNamedLikeAProbe…` pins that one stays).
  - **Residual.** A user deleting files in a worktree is irrelevant now: nothing is ever forced, so the
    checks re-run on every attempt. `TryRemoveAbandonedAsync` (a worktree Claustrum just made and which
    provably holds nothing) alone keeps `git worktree remove --force`, and returns a cancel as its failure value
    so `DelegateEngine`'s generic catch keeps the original exception.
  - **Smoke (2026-10-13, 50k files, fake backend, SIGINT/SIGKILL to the process group of `run --branch` and
    `jobs clean` at 0.15 to 1.2 s):** every state was either an intact registered worktree or a gone one with
    only trash (SIGKILL: 45,552 / 37,693 / 19,174 / 5,334 files of 50,004 left in the trash) plus, once
    (SIGINT in the prune), a registered entry whose directory was gone; each retry succeeded and `jobs clean`
    swept the trash. Never a half-deleted registered worktree.
  - **Remediation, found by review (2026-10-14; a blind review reproduced every item below).** The rule stays
    "nothing lost": a finished worktree holding any work is never destroyed.
    1. **HIGH, a replaced `.git`.** A role that ran `mv .git x; git init; …commit` left a directory the admin
       entry still listed, so the checks passed and the free deleted the role's only repository. git's own
       `validate_worktree` would have refused. `CheckFreeableAsync` now requires that `rev-parse --path-format=absolute
       --git-common-dir` there is the cwd repo's (same real path), `--git-dir` is `<common>/worktrees/<id>`, and that
       admin dir's `gitdir` file names `<top>/.git`; else "not this repository's worktree", left in place.
    2. **MEDIUM, the repo-wide prune.** Every free ran `git worktree prune`, which dropped an unrelated user
       worktree whose directory was merely unmounted (its staged index and detached commit gone). git has no
       scoped prune, so the free deletes only the admin dir it recorded before the rename, then confirms with
       `worktree list`. The sweep drops a trash's own leftover entry the same way (`ReleaseTrashEntryAsync`: the
       trash's `.git` names it, it is deleted only when it is this repo's, names a top that no longer exists and
       whose name the trash was made from). `FreeBranchAsync`'s initial `worktree prune` was first kept as decided
       and went in round 2 (below), as did `UndoAddAsync`'s fallback prune.
    3. **MEDIUM, commits and operations.** A worktree on a detached HEAD or another branch than its job's, or with
       a `rebase-merge`, `rebase-apply`, `MERGE_HEAD`, `CHERRY_PICK_HEAD`, `REVERT_HEAD`, `BISECT_LOG` (or
       `sequencer`, a multi-pick's) in its admin dir, is refused. Read from the admin dir and `symbolic-ref -q HEAD`
       through `FreeGitAsync`, not `VerifyAsync`, whose git calls do not map 130/143 and which does not know
       cherry-pick, revert or bisect. (The first cut also required the expected branch, the caller's; round 2 below
       dropped that: any existing branch passes.)
    4. **MEDIUM, hidden edits.** `ls-files -v -z`: any entry tagged lower case (assume-unchanged) or `S`
       (skip-worktree) that exists on disk refuses; absent `S` files (a sparse checkout) pass. Mirrors
       `ArchitectWorktree.HiddenAsync`.
    5. **MEDIUM-LOW, Ctrl-C before the free.** `BranchExistsAsync` and the tip read after the free went through plain
       `GitProcess`, so a terminal SIGINT read as "no such branch" (`failed`, exit 1). Both use `FreeGitAsync` now;
       the engine's pre-gate `BranchExists` catch also accepts `WorktreeInterruptedException`. `FreeGitAsync` maps 131
       (SIGQUIT) too, as `CancelSignalHandler` treats it as a cancel.
    6. **LOW, a false "left in place".** Once the directory is moved, a failure to drop the entry or confirm it
       is not a refusal and the directory is not moved back (its admin dir may be half deleted): `TryFreeAsync` returns
       the warning `<path> freed, but … (trash at …; `claustrum jobs clean` removes it)` and the trash stays for the
       sweep. `--branch` goes on to the add, which reports git's own refusal if the branch is still held.
    7. **LOW, the sweep.** `SweepTrashAsync` skips (and reports) any `.trash-*` that `worktree list` lists, matched by
       tail, and sweeps nothing if the list fails. `jobs clean` asks `SyncRoot.Repo(cwd).Escapes(.claustrum/worktrees)`
       first and exits 2 if so (Core cannot see `SyncRoot`).
    8. **LOW, `coordinate`'s tracked-link read.** `ls-tree -r HEAD` and `ls-files -s` walked the whole repository
       under the 30 s bound. HEAD: `ls-tree -z HEAD` (top level) for the names that case-fold to `.claustrum`, then
       `ls-tree -r -z HEAD -- <those names>`. Index: one `ls-files -s -z -- ':(icase).claustrum'`, which lists only what
       is under it (measured: matches `.Claustrum/briefs/l`), rather than a names pass then a second call.

  - **Remediation, round 2 (found by review, 2026-10-14; a second blind review reproduced each).**
    1. **MEDIUM, a repo-wide prune survived** in `FreeBranchAsync` (every `--branch` run) and `UndoAddAsync` (after a
       failed add) and dropped an unmounted operator worktree, its detached commit and staged index with it. Neither
       prunes now: `ReleaseDeadEntryAsync` deletes the one `<common>/worktrees/<id>` whose `gitdir` names the
       holder's `.git`, and only when that `.git` is gone, the entry is not `locked` (as prune), and the holder's
       parent is this cwd's `.claustrum/worktrees` (compared as typed and as git spells it: `JobsDirectoriesAsync`).
       A holder in any other place, or an operator's unmounted worktree anywhere, is left registered and the branch
       refused as someone else's (the refusal carries the release's failure when there was one).
    2. **MEDIUM, `worktree.useRelativePaths=true`** (git 2.48) writes the admin `gitdir` relative
       (`../../../.claustrum/worktrees/job-2/.git`); read against the process directory, every free was refused.
       Every read of it (`TryReadGitdir`) now resolves with `Path.GetFullPath(content, adminDir)`, and the trash's
       `.git` against the trash. `--path-format=absolute` is git 2.31's; an older git echoes the flag back as an
       answer, which is detected in the output (no `git --version` process) and refused with `it needs git 2.31 or
       later`. Simulated with a `git` wrapper that echoes the flag; no real 2.30 was run.
    3. **LOW-MEDIUM, `jobs clean` refused `--branch` jobs without a readable receipt**: it fell back to
       `claustrum/<id>`, and the remedy named a branch that did not exist. The rule is now: refuse only a detached HEAD
       or a HEAD naming a ref that does not exist (`show-ref --verify`); any existing branch's commits are in the
       shared refs. `RemoveAsync` lost its branch parameter, and `RecordedBranch` (the receipt parse) is gone:
       `jobs clean` says which branch it kept by reading HEAD (`HeadBranchAsync`).
    4. **LOW, a planted `.trash-*`** unregistered another worktree (an unmounted absolute-path one, or a live
       relative-path one) and a FIFO `.trash-q/.git` hung `jobs clean`. `ReleaseTrashEntryAsync` now also requires
       that the entry's top lived in the trash's own directory, resolves relative paths (item 2), and reads `.git`
       and `gitdir` through `PlainFile.TryReadAllText`: a refusal skips the entry and is reported (`could not
       sweep …/.trash-q: …/.git was not read`); the trash with the FIFO stays. Same for the `gitdir` read in the
       ownership proof.
    5. **LOW, `SweepTrashAsync`'s `worktree list` was outside the try**: a `TimeoutException` or `Win32Exception`
       aborted `jobs clean`. It is a returned failure now ("never a throw").
    6. **LOW, commits only in the worktree's HEAD reflog were lost** with its admin dir (`logs/HEAD` is per
       worktree: a `commit --amend`, `reset` or `rebase` leaves them). `DanglingReflogAsync` refuses: `log -g
       --format=%H HEAD` lists the reflog's commits, `rev-list --parents <shas> --not --all --` keeps those outside
       every ref (from the worktree itself: `--all` includes its own HEAD, which the branch check has just proved
       names an existing branch, so it adds nothing the branch ref does not). Bounded: the shas go in chunks of 100
       (Windows' 32 KB command line), and the output is the dangling commits only. ⚠ **The documented recipe
       (rebase inside the builder's worktree, fast-forward, `jobs clean`) leaves the pre-rebase commits dangling**,
       and the refusal as decided broke `CoordinateIntegrationRecipeEndToEndTests`. A commit the branch carries again
       under another sha is not lost: `git cherry HEAD <tip>` per dangling tip (a chain's newest commit; at most 20
       tips, the rest count as lost) marks `- <sha>` the ones whose patch the branch already holds, and a merge is never
       listed so stays lost. A rebase with conflict resolution changes the patch and is refused (an amend or reset made
       while on the branch is not: its old commit is in the branch's own reflog, round 3 item 6): `git branch <name> <sha>` keeps the commit, `git reflog expire --expire-unreachable=now HEAD`
       (run in the worktree) discards the dangling ones. Not covered: a repository with `core.logAllRefUpdates=false`
       has no reflog to read.
    Pinned by the existing `JobWorktreeUndoTests` (the failed-forced-remove case now keeps the stale entry),
    `JobWorktreeRemoveTests` (a detached HEAD refuses; another existing branch no longer does).
  - **Remediation, round 3 (found by review, 2026-10-14; a third blind review reproduced each).**
    1. **MEDIUM, a directory with work was unregistered.** `ReleaseDeadEntryAsync` on the `--branch` path released an entry
       whose `<top>/.git` was gone before any ownership, result.json or clean check: an unfinished job's staged index,
       reflog and detached commit went with it. The predicate is split by caller (`directoryGone`): `FreeBranchAsync`
       releases only when the holder's directory itself is gone (`!Path.Exists(top)` and not a link, so a dangling link
       is kept); `UndoAddAsync` keeps the `.git`-missing rule, since the role never ran there. A kept holder is refused
       "already checked out" with `its .git file is gone but its directory is not, so its registration was kept`.
    2. **MEDIUM, `log.showSignature=true`** put gpg lines into `log -g --format=%H HEAD`, which reached `rev-list` as
       revisions (`bad revision 'No signature'`): every free refused. `DanglingReflogAsync` reads the reflog with
       `rev-list --walk-reflogs HEAD` (rev-list ignores `log.*`) and keeps only lines that are hex object ids (40 or 64).
       Measured with a fake `gpg.program` on git 2.56: stdout stayed clean there, the gpg text went to stderr; the id
       filter is defence in depth, not reproduced as a failure here.
    3. **LOW-MEDIUM, per-worktree refs counted as safe.** `--not --all` run in the worktree included its own
       `refs/worktree/*`, `refs/bisect/*`, `refs/rewritten/*`, which die with the admin dir. The `--not` side is now
       `--exclude=refs/worktree/* --exclude=refs/bisect/* --exclude=refs/rewritten/* --all` (excludes before `--all`;
       the glob matches deeper names too, measured), and the targets of `for-each-ref --format=%(objectname)` over
       those namespaces join the HEAD reflog's commits as candidates (a blob or a tag in one is no error, measured).
       `OffBranchAsync` also requires HEAD under `refs/heads/`.
    4. **LOW, a regression of round 2.** The trash-parent check and the relative-mode common-dir comparison compared
       git's realpath with the typed path: through a symlinked cwd the trash was deleted and the registration left
       (`git switch`: "already used by worktree"). Now the jobs directory is compared as typed and as git spells it
       (`JobsDirectoriesAsync`), and both common dirs come from git (`git --git-dir=<admin> rev-parse
       --path-format=absolute --git-common-dir` against the cwd's). A trash whose `.git` names an existing admin entry
       that was not released (worktree directory still there, another jobs directory, another trash's name, locked,
       another repository, git unable to say) is KEPT and reported, never deleted: it is the only pointer. The `locked`
       check is in `ReleaseTrashEntryAsync` as in `ReleaseDeadEntryAsync`. Measured through a symlinked cwd, also with
       `worktree.useRelativePaths`: registration and trash both go.
    5. **LOW, a NUL byte** in a planted trash's `.git` or an admin `gitdir` made `Path.GetFullPath` throw, aborting
       `jobs clean` on every run. `TryRead` (the one read of both) refuses text holding `'\0'`: not read, reported, the
       trash kept; an entry with a NUL `gitdir` is "not this repository's worktree" to the free.
    6. **LOW, the branch's own reflog.** Round 2 refused an amend or reset made while on the branch, though those
       commits stay in the BRANCH's reflog (`logs/refs/heads/<b>`, in the common dir, so it survives the free).
       `BranchReflogReachesAsync` lists it (`rev-list --walk-reflogs <HEAD's ref>`) and takes what it reaches outside
       every ref out of the dangling set (the shas in chunks of 100; a `--not` list cannot be chunked, so it is the
       reflog that is: reachability of a union is the union of reachabilities). `git cherry` stays for the truly
       HEAD-only ones. **Corrects round 2:** "an amend that changed content is refused" is true only of one made on a
       detached HEAD. Git's patch-id ignores whitespace, so `cherry` also counts a rebased commit that differs only in
       whitespace as carried; a changed non-whitespace line is not. ⚠ A reflog entry expires (30 days for an
       unreachable commit, 90 for a reachable one), so "kept" means kept until then, as for any reflog.

### The job's own worktree off its branch keeps its snapshot (review T3, 2026-10-08)

R5 skipped the after-snapshot on any `VerifyAsync` mismatch. When `--show-prefix` is empty — the
path *is* a worktree's top — and only `HEAD` differs, the snapshot reads that worktree and nothing
else, and the receipt lost it for no reason: a role stopped mid-rebase (a detached `HEAD`) or one
that switched its worktree's branch came back with `changed_files: []`.

- `VerifyAsync` returns a `WorktreeMismatch(Reason, OwnWorktree)` instead of a string. `OwnWorktree`
  is true for an empty prefix with `symbolic-ref -q HEAD` exiting 1 (`a detached HEAD`; measured
  mid-rebase and after `checkout --detach`, git 2.56) or naming another ref (`refs/heads/X`). A gone
  directory, a non-empty prefix and any other git failure — `symbolic-ref` exiting 128 included,
  which used to read as "detached" — are `OwnWorktree: false`.
- `Runner` snapshots when the worktree verified or is its own. `JobWorktree.Unverified(worktree,
  mismatch, snapshot)` then gives its own worktree the snapshot, `commit: null`, no runner commit,
  no F4 delta, and the warning `work left uncommitted: <path> is on <a detached HEAD | refs/heads/X>,
  not <branch>`; anything else gets R5's empty receipt and F6's warning, unchanged.
- ⚠ `commit` stays null even when the role moved its branch before leaving it (committed, then
  started a rebase). The review asked for no commit and no delta, and a `commit` beside a snapshot
  that does not contain it is F4's contradiction again; the warning sends the reader into the
  worktree, where `git log <branch>` shows it.
- ⚠ That snapshot is relative to the moved `HEAD`, not to `BaseCommit`: mid-rebase it lists the
  files in conflict, not what the rebase had already replayed.

### The remediation hint is for isolated builders (review T4, 2026-10-08)

The coordinate appendix and `roles/architect/ROLE.md` told the architect to send any reviewed branch
back with `--branch claustrum/<that job id>`. An in-place builder (`max_parallel` 1 or not set) has
no branch of its own — its work is already in the architect's working tree — so both now say the
hint is for an **isolated** builder's branch, one that ran under `max_parallel` above 1 or with
`--branch`. Both also say `--branch <the branch on that builder's receipt>` instead of `claustrum/
<that job id>`: a builder that itself ran with `--branch` reports the branch it was given, and
`claustrum/<its own job id>` does not exist, so a second remediation round would have been refused
`no local branch of that name`. MANUAL §9 and §11 follow. Two copies again — the trap
"`budget_exceeded` is four messages" names.

### Known and left as is (2026-10-08)

- Windows, unverified: a VBCSCompiler/MSBuild node left running in a finished worktree holds files
  there, and `git worktree remove` then deletes the admin entry yet exits non-zero — so
  `FreeBranchAsync`'s "commit or discard its changes" is the wrong advice for that case, and a later
  `jobs clean` says "not a working tree". The mitigation is the delegate's own `dotnet build-server
  shutdown` before it finishes (the owner's rule 5).
- At `max_parallel: 1` a nested delegation (builder → architect → builder) waits for the slot its
  grandparent holds, up to `--timeout`, then fails — before #58 a cap of 1 meant no gate — and a
  nested `--branch` run on its parent's branch waits the same way for the branch lock: bounded, not a
  deadlock, because every path takes the slot, then the branch lock, then the ledger, in that order.

## coordinate runs the architect in its own worktree (2026-10-09, issue #74)

Until now the spawned architect worked in the operator's checkout by design: the `## Coordination`
appendix told it to create `claustrum/<job id>` from `HEAD`, so the operator's checkout ended on that
branch and its uncommitted edits rode along (TEST-DRIVE step 17 said so). Wave 1 had isolated the
delegates (#62) and left the architect there.

**Decision: in a git repository the architect is an isolated run.** `DelegateRequest.Isolate`
(default false) sends `DelegateEngine.RunAsync` down the existing isolated path whatever
`MaxParallel` says, and `coordinate` sets it whenever `GitRootLocator` finds a repository for its
cwd. Nothing on that path needed a second copy: `JobWorktree.AddAsync` cuts `claustrum/<job id>` from
`HEAD` into `<cwd>/.claustrum/worktrees/<job id>`; `Runner` appends the isolation trailer, takes the
`IsolationDeny`, stamps `worktree`/`branch` and commits the leftovers (`commit` on the receipt). The
two gates on that path are no-ops for the architect: `MaxParallel` stays null, so it takes no slot,
and it is admitted only when `coordinate` itself runs inside a tree (`Options.Tree`, as before — the
admission merely happens before the worktree instead of inside `Runner`). A cwd in no repository has
no `HEAD` to branch from and keeps the in-place run — with a text that says there is no git (review
round 2, G4, below); several end-to-end tests run `coordinate` in a plain temp directory.

The decision is made once, in `CoordinateEngine.PlanAsync`, and kept on `CoordinatePlan.Isolated`, so
the request, the appendix and the user prompt cannot disagree. Measured 2026-10-09 with the built
binary against a fake `claude` (`backends.claude.path`, nothing paid): `result.json` has `worktree`
`<cwd>/.claustrum/worktrees/<id>`, `branch` `claustrum/<id>` and a `commit` holding the file the fake
wrote in its cwd; `request.json`'s `cwd` is the worktree; the operator's checkout kept its branch, its
`HEAD` and its one-line reflog, and its uncommitted edit to a tracked file is not on the branch.

### What the architect is told

`CoordinationBrief.RenderSystemAppendix(…, isolated)`: the `Delegate with:` line and the `jobs clean
--cwd` recipe name the architect's worktree (`JobWorktree.PathFor(cwd, {{job_id}})`), not the
operator's cwd, so an isolated builder's worktree nests under the architect's and is cut from the
work branch's tip. The `Work branch:` block says it is already on the branch in that worktree, that
the main checkout is the operator's, and that the runner commits whatever it leaves — so it commits
its integration itself and leaves the tree clean. Not isolated — which since #74 means no git
repository at all — the whole git block is one line instead (G4, below).

- ⚠ **Integration has one order now, everywhere.** The old text offered "`jobs clean` first, then
  rebase" — from an isolated architect's own worktree that is `git rebase <work> <builder branch>`,
  which leaves the worktree on the builder's branch, and `git checkout`/`git switch` are denied for an
  isolated run (#62): the architect has no sanctioned way back, and the runner's final commit is then
  skipped (`… is on refs/heads/claustrum/<builder>, not …`, T3). So the bullet says: rebase inside the
  builder's worktree (`git -C <worktree> rebase <work branch>`, measured to work on a nested
  worktree), fast-forward from your own working tree (`git merge --ff-only`, which no deny list
  covers), never rebase in your own, and `jobs clean --cwd …` only once integrated. A first cut gave
  only the isolated appendix that order; review F5 found `roles/architect/ROLE.md` — the same
  architect's system body — still offering the other, so ROLE.md, the isolated appendix and §9 of the
  manual all say it now, phrase for phrase where `CoordinationTextAgreementTests` pins them. It works
  for a host architect in a plain checkout too; the appendix adds the deny clause. (The in-place
  appendix carried it too until G4 replaced its git lines: in place now means no git at all.)
- The user prompt's `Working directory:` line names the worktree, token and all. `PreparedDelegation.
  ForJob` fills the token in the system prompt and the env only, and it stays that way:
  `CoordinatePlan.BindUserPrompt` replaces that one line once the job exists. The task above it is
  the caller's text or a GitHub issue's, and may quote `{{job_id}}` itself — a brief-wide fill in
  `ForJob` would also rewrite every isolated or `delegate_async` builder brief that quotes the token,
  which is exactly what a brief about this code does. Since #89 (2026-10-09) that replacement runs
  only after the last `## Context` heading (`CoordinationBrief.BindWorkingDirectory`): a whole-brief
  `string.Replace` also rewrote a task that quotes the `Working directory:` line verbatim.
- `coordinate`'s human output prints `branch:`, `worktree:` and `commit:` after `logs:`, and every
  warning on stderr as `warning: …`, like `run` (F3): a refused commit of the architect's leftovers was
  otherwise visible only under `--json`.

### The traps, and what each became

**1. A worktree sees only committed files.** The children read their cast, `claustrum.json` and
`.claustrum/roles/` from the architect's worktree, so an uncommitted one is `cast 'x' not found` or
silently the old file. Copying them in was the alternative; it would have had to keep them out of the
runner's `git add -A` and out of every receipt, for files that belong in the repository anyway. So
`ArchitectWorktree.RequireReadyAsync`, from `PlanAsync` after the cast loads and before `gh`, refuses
— `CliUsageException`, exit 2, no job directory, over both doors — with `coordinate runs the architect
in a worktree, which sees only committed files — commit (or un-ignore) <path> (<state>) first`. The
check is `git --literal-pathspecs status --porcelain -z --ignored --untracked-files=all --
.claustrum/casts/<name>.json claustrum.json .claustrum/roles` from the git root, plus the rule files
of 1b and the harness configs of 1d. Under `.claustrum/roles/` only the role files count (G1, below);
a rule file and a harness config each get their own advice, and a harness config HEAD has only warns.
Measured on git 2.56 with the plain `--porcelain --ignored -- <path>` form:

| state | output |
|---|---|
| committed and clean, or absent and untracked | nothing, exit 0 |
| modified | ` M claustrum.json` |
| staged, never committed | `A  .claustrum/casts/new.json` |
| deleted, uncommitted | ` D claustrum.json` |
| untracked | `?? .claustrum/casts/new.json`; a wholly untracked directory collapses to `?? .claustrum/roles/` |
| ignored | `!! .claustrum/casts/ign.json` |

⚠ Under `status.showUntrackedFiles=no` that plain form prints **nothing** for the untracked file *and*
for the ignored one (measured the same day) — review R2's trap again — so `--untracked-files` is
passed: `normal` at first, `all` since G1, because `normal` collapses a new role to `?? .claustrum/roles/
<role>/`, which the role-file filter cannot judge, while `all` lists each file — inside an ignored
directory too (`!! .claustrum/roles/<role>/role.json`, measured). `-z` because porcelain quotes a path with a space (`"sp ace.json"`) and octal-escapes
non-ASCII; `--literal-pathspecs` because a cast name is the caller's text.

Two refusals came with it. **The cwd must be the git root**: the worktree is the whole repository,
and children given its root as `--cwd` look for `.claustrum/casts/` there — from a subdirectory with
its own cast every delegation would fail `cast not found`, and `init`'s `.claustrum/worktrees/` rule
is anchored at the root anyway. Mapping the subdirectory into the worktree was possible but would
have changed every isolated builder's cwd too; refused instead, naming the root. **A git that fails**
(a `.git` that is not a repository, git missing, past its bound) is refused the same way: the
worktree add would fail after the mint and leave a job nothing closes.

**1b, found while building: the runner's final commit takes in what is not ignored** (until 1c). In the
architect's worktree Claustrum itself creates `.claustrum/worktrees/<child>` (nested job worktrees),
`.claustrum/locks/` (slot files) and, by the appendix's instruction, `.claustrum/briefs/`. Measured on
git 2.56: with no ignore rule, `git add -A` there prints `warning: adding embedded git repository:
.claustrum/worktrees/B` and the commit holds `160000 commit <sha> .claustrum/worktrees/B` beside the
lock file. So the same check refuses `.claustrum/worktrees/`, `.claustrum/briefs/` or
`.claustrum/locks/` unless a rule the worktree will see ignores it: `git check-ignore -v --no-index
--` on the shapes Claustrum writes (1c), and the file each rule comes from joins the committed-files
check when it is in the tree (an uncommitted `.gitignore` is refused as `.gitignore (uncommitted
changes — the worktree gets HEAD's ignore rules; commit it first)`, G1).
`.git/info/exclude` and `core.excludesFile` are shared by every worktree — measured: `check-ignore -v`
names the former `.git/info/exclude` from the main checkout and by absolute path from a linked
worktree, the latter by absolute path. A `!` pattern is a match that un-ignores. Claustrum's own
`.gitignore` had `worktrees/` and `locks/` but not `briefs/`, so `coordinate` refused in this
repository; `briefs/` was added beside them (review, 2026-10-09) — `init` writes all three, and
docs/PLAN.md §D5 calls briefs git-ignored.

**1c, review F1: the probe asked about the wrong shape, and the commit trusted the probe.** The
first cut asked `check-ignore` about a file named `probe` under each directory. A whitelist
`.gitignore` — `*`, `!*/`, `!*.json`, `!*.md`, `!*.txt`, `!.gitignore` — ignores that file through
`*`, so `coordinate` ran; but `!*/` un-ignores every directory and `!*.md` every brief, and the
runner's commit took in the nested builder worktree as a `160000` gitlink plus
`.claustrum/briefs/1-builder.md`. `jobs clean --cwd <archWt>` then left ` D .claustrum/worktrees/<id>`
behind, the architect's worktree was refused for good, and every later worktree cut from that branch
carried an empty `.claustrum/worktrees/<id>` that tripped `NestedWorktrees` (until H1, round 3). Two layers now — the
runner's commit and the probe — and the precondition kept:

- **The runner's commit never takes Claustrum's machinery, ignored or not.** `JobWorktree`'s status
  (the commit's first look, `IsUntouchedAsync`, the remove check) and `add -A` all take
  `-- . ':(exclude).claustrum/worktrees' ':(exclude).claustrum/briefs' ':(exclude).claustrum/locks'`.
  Measured on git 2.56 with nothing ignored, a nested worktree, a brief and a lock present: status
  (with and without `-z`) lists only the real file, `add` stages only it — no "embedded repository"
  warning — and under `status.showUntrackedFiles=no` the excluded `--untracked-files=all` form still
  lists new files. With those directories *ignored* and on disk, `add` still stages the rest but exits 1
  — the round-3 finding under H2, below. ⚠ `GIT_LITERAL_PATHSPECS=1` in the caller's environment turns `:(exclude)…` into a
  literal path: status then lists everything and `add` dies `pathspec ':(exclude).claustrum/worktrees'
  did not match any files` (exit 128). `git --no-literal-pathspecs` overrides the variable (measured),
  so every one of those calls starts with it — undocumented in `man git`, but in `git.c`'s option
  handling already in v2.5.0, the first git with `worktree`.
- **A gitlink is not committed unless `.gitmodules` lists it.** After the add, `git diff --cached --raw
  -z --no-renames --ignore-submodules=none` — each entry `:000000 160000 0000000 <sha> A` then the path;
  `--name-only` does not show the mode. Measured: a `git init`ed `vendor/x` with one commit stages as
  exactly that. The first cut unstaged *everything* (`git reset -q`) on one such entry and warned `work
  left uncommitted …`, so a stray clone cost the role's whole commit; since review round 2 (G2, G3,
  below) only the stray gitlinks are unstaged and the rest is committed, and a gitlink the staged
  `.gitmodules` lists — a `git submodule add` the role left staged — is committed as the submodule it is.
- **The probe asks about real shapes**: `.claustrum/worktrees/probe-<8 hex>/`, a real empty directory
  created for the question and removed after it (with `.claustrum/worktrees` itself when the probe
  made it) — git calls a path a directory only when one is on disk: measured, the same path with its
  trailing `/` but not on disk matched `*`, on disk it matched `!*/` —
  `.claustrum/briefs/1-builder.md` and `.claustrum/locks/default__builder.1.lock`. Under the
  whitelist the first two come back un-ignored (`!*/`, `!*.md`) and the lock ignored (`*`), which is
  the truth. The probe directory has no leading dot on purpose: a `.*` rule would ignore `.probe-x`
  and not a real job id. A `jobs clean` that runs in the same millisecond deletes it as a stray probe
  (G5); the probe checks it is still on disk after git answered and refuses ("… was removed while git
  was asked about it — run coordinate again") rather than trust an answer about a path git saw as no
  directory.
- **The precondition stays, with the backstop in place.** git's own plain `worktree remove` refuses
  a worktree holding an untracked brief or lock — `fatal: '…' contains modified or untracked files,
  use --force to delete it`, exit 128, measured — so unignored machinery would still leave the
  architect's worktree to `jobs clean` forever, and the architect's own `git add -A` has no
  exclusions. The refusal's tail says that now instead of "that commit takes in …". ⚠ The flip side:
  the remove check now skips the machinery too, so under `status.showUntrackedFiles=no` git's remove
  deletes an unignored brief or lock silently (measured) — Claustrum's own scratch, accepted.

**1d, review F2/F3/F4: what the status check could not see.**

- **A hidden edit.** `git update-index --skip-worktree claustrum.json` (or `--assume-unchanged`) plus a
  local edit prints nothing in `status` (measured, both bits), so the architect's `Prepare` read the
  operator's edited file while its children read HEAD's. `git --literal-pathspecs ls-files -v -z --
  <same paths>` tags skip-worktree `S`, assume-unchanged in lower case (`h`), both bits `s`, an
  unmerged path `M` (measured, git 2.56); `S`/`s` is reported as `(skip-worktree)`, any other
  lower case as `(assume-unchanged)` — refused in the same `commit (or un-ignore) …` message, except on
  a harness config, where it only warns (G1).
- **A cast typed in another case.** On a case-insensitive filesystem `--cast Spawned` loads
  `spawned.json`, while the pathspec matches case-sensitively, so an untracked cast passed. The check
  asks git about the name on disk: when the typed path opens but no directory entry has that exact
  name, the entry that matches `OrdinalIgnoreCase` is used — on a case-sensitive filesystem the typed
  name either is an entry or does not open, so nothing changes there. `claustrum.json` goes through
  the same lookup, for the same reason. Unmeasured here: this machine has no case-insensitive
  filesystem.
- **Harness config `init` wrote and nobody committed.** An untracked `.mcp.json`, `opencode.json` or
  `opencode.jsonc` refuses (`commit or git-ignore … — an ignored local copy is fine`, G1); an *ignored*
  one does not — it is the operator's local copy on purpose, and the warning below is all it gets. A
  *tracked* one with a local edit refused too until G1; it only warns now.
- ⚠ **Nothing uncommitted reaches the worktree, and a gate may need it.** Gitignored test
  prerequisites (`.env`, `*.local.json`, `node_modules/`), submodules (a fresh worktree's are not
  initialised) and uncommitted harness settings (`.claude/settings*.json`, an ignored `.mcp.json`, a
  committed one's local edit) are all missing for every child of a spawned architect, so a tester can
  fail for an environmental reason with no warning before — only the harness configs' local edits are
  warned about (G1). Refusing all of that would refuse most real repositories; MANUAL §11 says it
  instead, and a brief can say how to set it up.

**2. `jobs clean` enumerates `<cwd>/.claustrum/worktrees` only.** The nested ones are swept by
`claustrum jobs clean --cwd <architect's worktree>`, which needed nothing new: measured, `git -C
<archWt> worktree add -q <archWt>/.claustrum/worktrees/B -b claustrum/B <tip>` from inside a linked
worktree works (git 2.56), B's base is the work branch's tip, and `git -C <archWt> worktree remove
<B>` removes it. ⚠ **The other order destroyed work.** `git worktree remove <archWt>` with B inside
it — ignored, so the architect's status is clean — exits 0 and deletes B's directory, an uncommitted
file in B included, leaving B registered `prunable` and its branch still "checked out" there
(measured). Every plain remove in `JobWorktree` (`jobs clean`, `--branch` freeing a finished
worktree, F9's kept-branch cleanup) now refuses a worktree whose `.claustrum/worktrees/` holds a
directory with a `.git` of its own (any directory until H1, round 3): ``it holds job worktrees of its own under <path> — run `claustrum jobs clean --cwd "<it>"`
first``; `IsUntouchedAsync` says no for it too, so the forced cleanup cannot take it either. Measured
with the built binary: `jobs clean` from the operator's checkout removed a plain finished worktree and
left the architect's (exit 1, that message); `--cwd <archWt>` refused the child while it held an
untracked file, removed it once clean; then `jobs clean` removed the architect's. The operator's own
integration has the same constraint (review F6): from the operator's checkout `git merge --ff-only
claustrum/<id>` fast-forwards while the architect's worktree still holds the branch (measured), but
rebasing that branch is refused until both sweeps have run — TEST-DRIVE step 17 gives both paths.

**3. The `.claustrum/locks/` gate directory moves with the cwd.** Every delegation the architect
makes carries the same `--cwd`, its worktree, so its children share one gate directory there —
measured, a `max_parallel: 2` builder started that way made `<archWt>/.claustrum/locks/`, and
1b and 1c keep it out of the commit. A run started from the operator's checkout meanwhile does not see
those locks, as review R1 already records for any two `--cwd`s.

### Review round 2 (2026-10-09): G1–G5

Each measured with the built binary against a fake `claude` in a scratch repository (git 2.56,
`CLAUSTRUM_HOME` and `GIT_CONFIG_GLOBAL` pointed into the scratch directory).

**G1, the precondition refused ready repositories with the wrong advice.**

- *Junk under `.claustrum/roles/`.* An ignored `.DS_Store`, `.ROLE.md.swp` or `ROLE.md~` (a global
  excludes file) refused as `commit (or un-ignore) .claustrum/roles/.DS_Store (ignored)`. `RoleLibrary`
  reads `<role>/role.json`, `<role>/ROLE.md` and `ReadPart`'s `<role>/parts/<part>.<harness|default>.md`;
  any other file in `parts/` only flips `LoadedRole.IsLocalOverride`, which `sync` and `roles show`
  print and no run reads. So `ArchitectWorktree.IsRead` keeps, under `.claustrum/roles/`, only paths
  shaped `<role>/(role.json|ROLE.md|parts/*.md)` — the brief asked for `parts/*`; `*.md` is what
  `ReadPart` opens, and a Finder `.DS_Store` lands in `parts/` as readily as anywhere. Measured: four
  junk files and an untracked `notes.txt` ran; an untracked `tester/ROLE.md`, `tester/role.json` and
  `builder/parts/review.default.md` were all named. ⚠ Case-insensitive on every OS: on Linux that
  refuses an untracked `role.md` nothing reads, the cheaper mistake than passing the `role.md` a
  case-insensitive filesystem opens for `ROLE.md`.
- *The rule file.* Still refused for any uncommitted change — the worktree gets HEAD's rules, and
  evaluating HEAD's rules from here is not cheap — but the message says why: `.gitignore (uncommitted
  changes — the worktree gets HEAD's ignore rules; commit it first)`.
- *Harness configs.* An untracked one said "commit (or un-ignore)", while ignoring it is the way out
  the check accepts: now `commit or git-ignore .mcp.json (untracked) — an ignored local copy is fine`.
  A tracked one with a local edit — or with `skip-worktree`/`assume-unchanged`, the usual way to keep a
  token out of a commit — no longer refuses: the children get HEAD's copy, which is what a committed
  config is for. `RequireReadyAsync` returns a warning instead, `CoordinatePlan.Warnings` carries it,
  `coordinate` prints `warning: .mcp.json (<state>): the architect's worktree gets HEAD's copy — your
  local edit stays out of it` on stderr after `Prepare` and before the mint (under `--json` stdout stays
  one document), and the MCP tool returns it in `warnings` — `CoordinateStartResult`
  (`{job_id, log_path, warnings}`), a type of its own so `delegate_async`'s shape does not change. Not
  on the `RunResult`: that is the architect's receipt, written after the run. Whether HEAD has the
  path is read off the status code (`Difference.InHead`): `??`, `!!`, an index `A`/`R`/`C` or `add -N`'s
  ` A` mean it has none, and those still refuse. Measured on both doors: modified, `skip-worktree` and
  `assume-unchanged` each warned and ran; untracked refused (from MCP, as the tool's error).

**G2, `diff.ignoreSubmodules=all` hid the gitlink.** Measured: with it set, `git diff --cached --raw`
after `add -A` of a file and a `git init`ed `vendor/x` printed only the file; with
`--ignore-submodules=none`, both. The same setting hides a submodule's moved pointer from `git status
--porcelain` (nothing; ` M "my sub/lib"` with `none`, and with no setting at all — where `none` and the
default print the same), so `JobWorktree.statusArgs` passes `--ignore-submodules=none` too: the
commit's first look, `IsUntouchedAsync` and the remove check see what the default config
sees, whatever the repository says — since H4 the commit's look only decides whether to run `add` at
all; the index after it decides whether to commit, and the status after it (round 4, with the same
flag) what is warned about as left out. `git commit` commits a staged gitlink under that setting
(measured), so nothing else needed it.

**G3, one stray clone cost the role its whole commit.** `JobWorktree.StagedStrayGitlinksAsync` reads
every staged entry; a new `160000` (old mode not `160000`: an add, or a type change) whose path the
staged `.gitmodules` does not list is a stray. `git --literal-pathspecs reset -q -- <strays>` unstages
those alone, the rest is committed, and each — back in the worktree as `?? <path>/`, which is where
round 4 reads it from — costs `embedded repository at <path> left out of the commit on <branch> — move
it out or add it as a submodule`. `work left uncommitted on <branch>: …` is a refusal of git's and
nothing else: of the commit (its index kept), of every path (`git add staged nothing: …`, round 4), or
a failure before the commit, with the index cleared (H5). When the strays were all that was staged no commit is attempted — git refuses it, `nothing
added to commit`, exit 1 (measured); H4 made that the rule for any empty index. `.gitmodules` comes from the index:
`git config --blob :.gitmodules -z --get-regexp '^submodule\..*\.path$'` — `-z` ends each
`key\nvalue`, as a submodule's name and path may hold spaces; no file or no key exits 1, read as none;
it reads the linked worktree's own index (measured). End to end, `run builder` at `max_parallel 2`
under `diff.ignoreSubmodules=all`, the fake writing `real.txt` and a `git init`ed `vendor/x`: `commit`
holds `real.txt` and not `vendor/x`, one warning, `?? vendor/x/` left in the worktree; `vendor/x`
alone: no commit, that warning only; plus a `git submodule add`ed `deps/lib`: `.gitmodules` and
`160000 deps/lib` committed, `vendor/x` left out. `jobs clean` refuses a worktree still holding a
left-out repository as uncommitted (`?? vendor/x/`), like any leftover. The appendix's three `work
left uncommitted` shapes are unchanged: the new warning is not one of them — the branch has the rest of
the work. Since round 5 the architect texts route it with the other `left out of the commit` warnings (J5).

**G4, the in-place appendix told a cwd with no git to use git.** Since #74 `coordinate` isolates
whenever its cwd is in a repository, so in place means no repository; yet the text said to create
`claustrum/{{job_id}}` from HEAD, to rebase builder branches and to run `jobs clean`. In place,
everything after the briefs line is now `No git repository at <cwd>: there is no work branch and no
worktree isolation — builders run in place, one at a time, and their changes land directly in <cwd>;
nothing to rebase or clean.` Gone with it, as all git: the three receipt shapes, the integration
recipe, `--branch` remediation, the `max_parallel` bullet ("Isolation starts at 2") and "Never a merge
commit, never `git push`". The isolated text is unchanged. A cast whose builder has `max_parallel` 2 or
more sent every builder down the isolated path in such a cwd, where `JobWorktree.AddAsync` threw `no
commit to branch from` after the mint — fixed in round 3 (H7): it runs in place, queued at one, with a
warning, so "one at a time" is enforced for a numeric cap and still only instructs with none. The
user prompt's last line still names "your work branch" among the appendix's contents.

**G5, a hard kill mid-probe broke `jobs clean` for good.** Killed between creating
`.claustrum/worktrees/probe-<8 hex>` and its `finally`, `coordinate` left an empty directory no job
owns: `IsFinished` calls it finished (no job directory) and git's remove `not a working tree`, exit 1
on every later sweep. `JobsCommands.CleanAsync` asks `ArchitectWorktree.TryRemoveStrayProbeAsync`
first: named `probe-`, empty, and no `worktree …` line of `git worktree list --porcelain` ending in
`/.claustrum/worktrees/<name>` (by tail and case-insensitively — git lists realpaths, and a false match
only keeps the directory) ⇒ deleted, non-recursively, `removed stray probe directory <name>`.
Measured: an empty one removed, exit 0 when it was all there was; a non-empty one left and reported
`not a working tree`, exit 1, as before; a registered worktree named `probe-…` emptied by hand (git
lists it `prunable`) left alone.

### Review round 3 (2026-10-09): H1–H7

Each measured on git 2.56 in a scratch repository and, end to end, with the built binary against a
fake `claude` (`CLAUSTRUM_HOME` and `GIT_CONFIG_GLOBAL` in the scratch directory).

**H1, an empty directory counted as a nested worktree.** A repository whose HEAD carries `160000 …
.claustrum/worktrees/OLD` — someone ran `add -A` while a job worktree existed and no rule ignored it —
checks out an empty `.claustrum/worktrees/OLD/` in every new worktree, so `NestedWorktrees` refused
each of them for good: `jobs clean`, `--branch` freeing the branch, and `IsUntouchedAsync`, so the
abandoned cleanup never forced. A subdirectory counts now only when it holds a `.git` of its own (file
or directory). The other candidate was `git worktree list --porcelain`, matched by full path:

| shape | a `.git` in it | listed by `worktree list` |
|---|---|---|
| the gitlink's empty directory | no | no — but a top-level worktree of the same name is, so a match by tail would refuse |
| a real nested worktree | yes, `gitdir: <repo>/.git/worktrees/<id>` | yes, by realpath |
| a nested worktree whose `.git` file was deleted | no | yes, `prunable gitdir file points to non-existent location` |
| a nested worktree whose `.git/worktrees/<id>` was deleted | yes | no — and git refuses to work in it |

The `.git` check won: no git process in a check that was synchronous, no realpath normalisation (git
lists realpaths, measured 2026-10-08 through a symlinked cwd), and it keeps the last row, whose files a
plain remove of the parent would delete with nothing registered to say so. It gives up the third row:
a worktree whose pointer is gone, which git itself calls prunable. End to end: a builder's worktree cut
from such a HEAD holds the empty `OLD/`, commits its file, and `jobs clean` removes it, exit 0.

**H2, a repository with no commit held back the whole commit.** A `git init`ed `vendor/x` with nothing
committed makes `git add -A` fail — `error: 'vendor/x/' does not have a commit checked out`, `fatal:
adding files failed`, exit 128 — with nothing staged, and the warning's remedy failed the same way.
`add -A --ignore-errors` stages the rest and exits 1, with `error: '<path>/' does not have a commit
checked out` and `error: unable to index file '<path>/'` per skipped repository (measured; a path with
a space, a `'` or non-ASCII is printed raw, unquoted). Round 3 read exit 1 as a success when every
`error:` line named a directory with a `.git` of its own, and as a failed add on any other `error:`
line. Round 4 (below) retired that reading: exit 1 also covers a sparse-checkout skip, with no `error:`
line at all, and git translates the words. `add`'s exit code and stderr decide nothing now — the
repository is still `?? vendor/x/` in the status after the add, and its `.git` makes it G3's `embedded
repository at <path> left out of the commit on <branch> — …`.

- ⚠ git translates those lines (`… non ha un commit di cui è stato eseguito il checkout` under `it_IT`,
  measured; the `error:` and `fatal:` prefixes stay). Round 3 ran that `add` under `LANGUAGE=en`, through
  an environment overload on `CommandProcess` and `GitProcess`; round 4 removed all three, as no
  decision reads git's words any more.
- **Found while measuring: F1's `:(exclude)`s make `add` exit 1 in the standard
  setup.** With `.claustrum/{worktrees,briefs,locks}/` ignored — what `init` writes, what `coordinate`
  requires — and any of them on disk, `git add -A -- . ':(exclude).claustrum/worktrees' …` stages the
  rest and exits 1 with `The following paths are ignored by one of your .gitignore files:`, the excluded
  paths and two `hint:` lines, and no `error:` line (measured with and without `--ignore-errors`, with a
  nested worktree, a lock and a brief present, and with a tracked gitlink under the ignored directory).
  git counts an exclude item that names an ignored path as one the caller asked for. Until round 3
  every non-zero add was a failure, so an architect's leftovers went uncommitted whenever its briefs,
  locks or nested builders existed — `work left uncommitted on claustrum/<id>: The following paths are
  ignored …` — and so did the H1 builder above. 1c's measurement had nothing ignored. A builder leaving
  an ignored brief, an ignored lock and `left.txt` commits `left.txt`, with no warning (re-measured with
  round 4's binary).
- End to end with round 4's binary: `real.txt` plus a commit-less `vendor/x` commits `real.txt` with the
  one warning; `vendor/x` alone, no commit and the warning; plus a clone with a commit at `vendor/y`,
  both warnings and `real.txt` committed, under `LC_ALL=it_IT.UTF-8` too. An unreadable file, a failed
  add in round 3, is round 4's third shape now: left out with its own warning, the rest committed.

**H4, "anything to commit?" came from the status.** With `--ignore-submodules=none` (G2) the status
shows ` M sub` for a dirty initialised submodule, and for a pointer moved under `.gitmodules`'
`submodule.<name>.ignore = all`; `add -A` stages neither, and `commit` exits 1, `no changes added to
commit`, so the run warned `work left uncommitted on <branch>: On branch …`, a remedy that cannot
succeed (all measured). The status now only decides whether `add` runs at all. After it, the staged
entries `StagedStrayGitlinksAsync` already lists, minus the strays, decide: none, then no commit and
`commit: null`. Not `git diff --cached --quiet`, which the brief named: under
`diff.ignoreSubmodules=all` it exits 0 over a staged pointer move (1 with `--ignore-submodules=none`,
measured), and the `--raw` listing is already in hand with that flag. The same `ignore = all` in
`.git/config` instead of `.gitmodules` does not stop `add` (measured: staged and committed). What the
submodule held back went unsaid in round 3; round 4 warns `changes inside submodule <path> left out of
the commit on <branch> — …` for it. End to end: a builder that initialises a submodule and dirties a file
in it gets `commit: null` and that warning (with a `real.txt` beside it, `real.txt` is committed), and
`jobs clean` leaves its worktree (`uncommitted changes:  M sub`), as for any leftover.

**H5, a failure after `add` left the index as `add` had made it.** A failed `reset -- <strays>`, or a
`diff --cached`, `config --blob` or `reset` that threw (a timeout), returned `work left uncommitted …`
with a stray gitlink still staged, and the warning's remedy — commit it inside that worktree — would
have committed it. Every failure from `add` up to the commit now ends in `git reset -q`
(`ClearIndexAsync`: the `unreadable` branch's reset, made general and checked) — an `add` that cannot
start or passes its bound, and since round 4 a status after the add that fails, but never `add`'s own
exit code, which round 4 ignores — and the warning ends
`(index cleared: nothing is staged)` or `(and the index could not be cleared: …)` — a stale
`index.lock` fails both, exit 128 (measured). A refused `git commit` keeps its index: it holds exactly
what was to be committed, which is what the remedy needs. Measured with a `git` shim on `PATH` that
refuses `--literal-pathspecs reset`: `work left uncommitted on <branch>: an embedded repository at
vendor/y could not be unstaged: fatal: … (index cleared: nothing is staged)`, and nothing staged.

**H6**: the architect's owner block, under #80 below.

**H7, an isolated builder in a cwd with no repository died after its mint.** `DelegateEngine.RunAsync`
asks `GitRootLocator` before the isolated path: no repository and no `--branch` ⇒ in place. A numeric
`max_parallel` still goes through the slot gate, at a cap of 1 whatever the cast says: N runs in one
tree would read each other's edits into their snapshot receipts — why `max_parallel: 1` queues (#58) —
and the appendix already says "one at a time". The receipt carries `no git repository at <cwd>: ran in
place, no worktree, no commit` first in `warnings`, through `RunOptions.PreRunWarnings`, which
`Runner.FinishAsync` puts on every result before result.json is written (`FinishAsync` takes the
options now instead of the worktree). Appending after the run returned was the smaller change and would
have left the receipt on disk without it — #60's lesson. `--branch` stays on the isolated path and is
refused there as before (`--branch foo: no local branch of that name in <cwd> …`). Measured end to end
with `max_parallel: 2` in a plain directory: success, `worktree`/`branch`/`commit` null, the warning in
the returned and the on-disk receipt and on `run`'s stderr, `.claustrum/locks/default__builder.0.lock`
made; `max_parallel: 1` unchanged; `--branch` refused.

- ⚠ **A plain directory's `claustrum.json` is not read**: `Config.Load` looks for it at the git root
  only. The first H7 measurement pointed `backends.claude.path` at a fake there, and the real `claude` on
  PATH ran three times instead (about $1, no file changed). Outside a repository a fake backend comes
  from the user config (`~/.config/claustrum/config.json`) or a `claude` earlier on PATH.
- A cwd inside a repository with no commit still takes the isolated path and fails after the mint, `no
  commit to branch from`.

**Recorded, not changed.** The uncommitted-`.gitignore` refusal (G1) stays even for an edit that has
nothing to do with Claustrum's rules: the worktree gets HEAD's rules, and telling whether HEAD's rules
alone still ignore the machinery means evaluating them without the working-tree file — not cheap, and a
wrong "yes" leaves the architect's worktree to `jobs clean` for good.

### Review round 4 (2026-10-09): the commit reads git's index, not its words

Measured on git 2.56 in scratch repositories and, end to end, with the built binary against a fake
`claude` — its `claustrum.json` at a git root (a plain directory's is not read, H7), `HOME`,
`CLAUSTRUM_HOME` and `GIT_CONFIG_GLOBAL` in the scratch directory, `PATH=/usr/bin:/bin`, which holds no
agent CLI — each case a `run builder --branch feat`.

**The defect.** `StageAsync` read `git add -A --ignore-errors` exit 1 as a success unless stderr had an
`error: ` line. git exits 1 with no such line when it skips a path outside a sparse-checkout cone, which
`git worktree add` copies into the job's worktree: a builder writing `a/new.txt` and `b/new.txt` in a
repository sparse on `a` got `status: success`, `commit` set, no warning and both paths in
`changed_files`, and the commit held `a/new.txt` alone (the reviewer's case, reproduced here). The rest
of the design rested on `LANGUAGE=en` making git's stderr English, never measured on Git for Windows.

**Nothing decides on `add`'s exit code or words now.** `CommitAllAsync`:

1. the status before the add (`statusArgs`) only says whether there is anything to do;
2. `add -A --ignore-errors` with F1's excludes runs, its exit code ignored, its stderr kept;
3. the stray gitlinks are unstaged as in G3, and any failure from here to the commit clears the index (H5);
4. **staged** is the `--raw` listing G3 already reads, minus the strays: empty ⇒ no commit (H4);
5. **left out** is whatever a second status (`remainderArgs`: `--porcelain=v2 -z`, the same flags and
   excludes) still shows on the worktree side after all that — `Y` not `.`, or untracked;
6. each path left out costs one warning, by shape, decided from git's flags and the filesystem:

| shape | decided by | warning |
|---|---|---|
| a submodule | v2's `S…` field | `changes inside submodule <p> left out of the commit on <branch> — commit them in the submodule, then stage its pointer` |
| a directory with its own `.git` — a clone, a commit-less `git init`, a stray G3 unstaged | `<p>/.git` exists | `embedded repository at <p> left out of the commit on <branch> — move it out or add it as a submodule` |
| anything else — sparse-checkout, an unreadable file, a failing clean filter | neither | `<p> left out of the commit on <branch>: git did not stage it (sparse-checkout, permissions or a filter — see the job's stderr.log)` |

The last shape's cause is only in git's words, so `add`'s stderr is appended whole to the job's
`stderr.log`, under a `claustrum: git add -A in <worktree>, for the commit on <branch>:` line: `Runner`
hands `JobPaths.StderrLog` to `CommitRunAsync`, whose process runner has closed it by then. A caller with
no job directory (the 5-argument `CommitRunAsync`) or a log that cannot be written gets ` — git said:
<line>` in place of the pointer; an `add` that printed nothing, neither. When nothing at all was staged
and a path of that last shape was left out, `work left uncommitted on <branch>: git add staged nothing:
<line>` is added: a fatal `add` — a stale `index.lock`, measured — leaves every path in the last shape,
whose parenthesis then names the wrong causes, and this line names the right one. `<line>` is for display
only: git's first `fatal: `/`error: ` line, else its first — the prefixes stay untranslated (measured
under `it_IT`), and the "ignored paths" banner comes first whenever a machinery directory exists.
`GitProcess` and `CommandProcess` lost the environment overloads round 3 added for `LANGUAGE=en`: nothing
else used them.

**A departure from the brief: "left out" is the status after the add, not "expected − staged".** The
brief defined it as every path the status listed before the add, minus every path staged after it.
Measured, that set is wrong both ways once the role has staged something itself:

| the role did | status before | staged after | expected − staged | status after |
|---|---|---|---|---|
| `git add f`, then edited `f` again and made it unreadable | `MM f` | `f`, its earlier version | nothing: the commit holds the stale `f`, silently | `MM f`: left out, warned |
| `git add g`, then put `g` back as HEAD has it | `MM g` | nothing | `g`, a false "git did not stage it" | clean |
| `git add n.txt`, then `rm n.txt` | `AD n.txt` | nothing | `n.txt`, false | clean |

The first is the defect's own class, a commit silently short of the work. The price is one more
`git status`, and a failure of it clears the index like any failure before the commit (H5).

| end to end | commit holds | warnings |
|---|---|---|
| sparse on `a`: `a/new.txt`, `b/new.txt` | `a/new.txt` | `b/new.txt left out …`; the log has git's sparse advice |
| sparse: `b/new.txt` alone | no commit | that, and `work left uncommitted on feat: git add staged nothing: The following paths and/or pathspecs matched paths that exist` |
| `real.txt`, a commit-less `vendor/x` | `real.txt` | `embedded repository at vendor/x …` |
| the commit-less `vendor/x` alone | no commit | the same one |
| `real.txt`, `vendor/x`, a clone with a commit at `vendor/y`, under `LC_ALL=it_IT.UTF-8` | `real.txt` | both `embedded repository` warnings |
| the clone alone | no commit | `embedded repository at vendor/y …` |
| a `git submodule add`ed `deps/lib`, `real.txt`, the clone | `.gitmodules`, `deps/lib`, `real.txt` | `embedded repository at vendor/y …` only |
| an initialised submodule with a dirty file, alone | no commit | `changes inside submodule sub …` |
| the same, and `real.txt` | `real.txt` | `changes inside submodule sub …` |
| `real.txt`, an unreadable `secret.txt` | `real.txt` | `secret.txt left out …`; the log has `error: open("secret.txt"): Permission denied` |
| the unreadable file alone, under `it_IT` | no commit | that, and `… git add staged nothing: error: open("secret.txt"): Permesso negato` |
| the same beside an ignored brief | no commit | the same two: git's `error:` line, not the banner the log starts with |
| an ignored brief and lock on disk, `left.txt` | `left.txt` | none |
| `status.showUntrackedFiles=no`, `new.txt` | `new.txt` | none |
| a stale `index.lock`, `real.txt` | no commit | `real.txt left out …`, and `… git add staged nothing: fatal: Unable to create '…/index.lock': File exists.` |
| the departure table's first row | `f` as staged | `f left out …`, and `receipt delta unavailable …`: the delta cannot read `f` either |
| its second and third rows, and `real.txt` | `real.txt` | none |
| nothing changed; the role committed `c.txt` itself | none; the role's commit | none |
| a `pre-commit` hook exits 1 | no commit | `work left uncommitted on feat: hook says no`, and `A  real.txt` still staged |

**A conflict in progress is never concluded by the runner (finding 5).** Measured in a linked worktree:
a conflicted `git merge`, `cherry-pick` or `revert` keeps HEAD on the branch, and so does a stopped
`git am` (`rebase-apply/applying`); a stopped rebase detaches it (T3 already covers that). The runner's
`add -A` and `commit` there concluded it — under `MERGE_HEAD`, a merge commit, conflict markers
staged. So once HEAD is the branch, `VerifyAsync` asked `rev-parse -q --verify` for `MERGE_HEAD`,
`CHERRY_PICK_HEAD` and `REVERT_HEAD` (exit 1 is "no such ref"; anything else is git failing, a
non-own mismatch as elsewhere there), then looks for `rebase-merge`/`rebase-apply` under `rev-parse
--git-path`. Any of them was an own-worktree mismatch with `WorktreeMismatch.Operation` set — "a
merge", "a cherry-pick", "a revert", "a rebase", or "a git am", one more than the brief listed, since
its way out differs — and `Reason` `a merge is in progress`: snapshot kept, no commit, no delta, and
`work left uncommitted: <path> has a merge in progress, not a clean <branch>`. Measured end to end for
merge, cherry-pick, revert and am; after the merge run the worktree still has `UU f` and its
`MERGE_HEAD`. **Round 5 changed the signal (J1, J2, below):** the cherry-pick and revert heads are no
longer triggers — a clean `revert -n` leaves `REVERT_HEAD` and commits as an ordinary commit — and
unmerged index entries are, whatever left them; `MERGE_HEAD` and the rebase directories stay.

- ⚠ `commit` is null on that receipt even when the role committed on its branch before it stopped (a
  commit, then a conflicted revert — since round 5 the unresolved-conflicts receipt), as on T3's
  off-branch receipt; the brief asked for no commit.
- The appendix and `roles/architect/ROLE.md` first routed only "one of three shapes" of `work left
  uncommitted`, leaving this fourth one to MANUAL §15 alone; round 4 made both route "one of four
  shapes", the new one in the same words. Since round 5 both route "what did not land, in one of
  these shapes": the fourth names `has a <merge | rebase | git am> in progress` and `has unresolved
  conflicts`, and the `left out of the commit` warnings are routed too (J5).
- Round 4 did not catch a conflicted `git stash pop` (or `apply --3way`), which leaves `UU` entries and
  no head of its own: the runner committed the markers. Round 5 refuses it (J1).

**`--branch` over a finished worktree with a populated submodule.** git refuses to remove any worktree
with a submodule checked out — `fatal: working trees containing submodules cannot be moved or removed`,
exit 128, before its own clean check (measured) — and `FreeBranchAsync` said "… left in place (fatal:
…) — commit or discard its changes" of a worktree with nothing to commit. It now says `--branch <b>: its
previous worktree <path> holds a populated submodule, which git will not remove — remove it by hand
(`git worktree remove --force "<path>"`, which also deletes any commit made inside the submodule and
pushed nowhere) and retry` (the path quoted since round 5). Round 4 matched git's English sentence whole
at the end of the refusal, so a translated git (`fatal: gli alberi di lavoro contenenti sottomoduli …`,
measured) got the generic text; round 5 reads the shape before the remove, in any language, and keeps
the English match as a fallback (J4) — whole, never a fragment, which could hand `--force` to a
refusal that merely quotes a path. The clause after the command departs from the brief's text:
measured, a submodule initialised in a linked worktree keeps its git directory in
`.git/worktrees/<id>/modules/<name>`, and `remove --force` deleted a commit made in it — the only copy
— while the branch's pointer still named it.

**#80's owner block** names Claustrum's own NOTES.md by repository now (under #80, below); round 5
dropped its devkit pointer (J6).

**Recorded, not changed.** One warning per path, uncapped: a role that writes hundreds of files outside
the sparse cone gets hundreds. A path the role stages itself with `git add -f` inside Claustrum's
machinery is still committed — F1's excludes keep `add` and the status off it, not the index.

### Review round 5 (2026-10-09): conflicts read off the index, a stash header, submodules in any language

Measured on git 2.56 in scratch repositories and, end to end, with the built binary against a fake
`claude` — its `claustrum.json` at the git root, `HOME`, `CLAUSTRUM_HOME` and `GIT_CONFIG_GLOBAL` in the
scratch directory, `PATH=/usr/bin:/bin` — each case a `run builder --branch feat`.

**J1, a conflict with no head of its own was committed; J2, a clean `revert -n` was refused.** Round 4
keyed "in progress" on three heads and the rebase directories. What each operation leaves (measured):

| the role ran | unmerged | head or directory |
|---|---|---|
| a conflicted `merge` | `UU f` (`UD f` modify/delete, `AA n` add/add) | `MERGE_HEAD` |
| a conflicted `merge --squash`, `stash pop` (the stash is kept), `stash apply` or `apply --3way` | `UU f` | none |
| a conflicted `cherry-pick` / `revert` | `UU f` | `CHERRY_PICK_HEAD` / `REVERT_HEAD` |
| a clean `merge --no-commit` | none | `MERGE_HEAD` |
| a clean `revert -n` | none | `REVERT_HEAD` |
| a clean `cherry-pick -n` | none | none |
| a `cherry-pick` stopped on a conflict, then `git add` of the fix | none | `CHERRY_PICK_HEAD` (a sequence: `sequencer/` too) |

`git commit -m` over the last three exits 0, makes an ordinary single-parent commit and clears the head,
under the files and the reftable backends alike. A stopped multi-pick sequence keeps `sequencer/` after
that commit when picks remain (`git status`: "Cherry-pick currently in progress"; the rest unpicked) and
drops it when the stopped pick was the last — recorded, not a trigger: the commit holds what the role
left, and the picks it never made are work it never did.

So `OperationInProgressAsync` keeps `MERGE_HEAD` — the runner never makes a merge commit, conflicted or
not: `a merge is in progress` — and the `rebase-merge`/`rebase-apply` directories (a rebase or `git am`
rewrites the branch), drops `CHERRY_PICK_HEAD` and `REVERT_HEAD`, and then counts unmerged paths: `git
ls-files -u -z`, one to three `<mode> <sha> <stage>\t<path>` entries per path. Any ⇒ an own-worktree
mismatch, `Reason` `unresolved conflicts (<n> paths)` (`1 path`), `WorktreeMismatch.UnresolvedConflicts`
n: snapshot kept, no commit, no delta, and `work left uncommitted: <path> has unresolved conflicts on
<branch> — resolve or abort the operation inside the worktree, then commit there yourself`. The count
reaches `Reason` only; the warning is the brief's text.

- **A departure from the brief: `ls-files -u` inside `VerifyAsync`, not the status before the add in
  `CommitAllAsync`.** The same signal — status's v2 `u` and v1 `UU/AA/DD/AU/UA/DU/UD` entries are those
  index stages, and the path counts agreed in every row above — read where every other "safe to
  commit?" answer is, so the runner's own verify (before the after-snapshot), `CommitRunAsync`'s and
  `IsUntouchedAsync`'s agree and the one `Unverified` path writes the receipt. `ls-files` reads the
  index alone: no `status.*` setting, `diff.ignoreSubmodules` or pathspec decides what it lists, and no
  working tree is scanned. The price is one git process per verify. It also counts a conflict under
  Claustrum's machinery, which `add` excludes — git's commit would refuse that index anyway
  (`Committing is not possible because you have unmerged files`).
- ⚠ `commit` stays null when the role committed before the conflict (the `stash pop` case below: its own
  commit is on `feat`), as on every own-worktree receipt.

| end to end | commit | warnings | the worktree after |
|---|---|---|---|
| conflicted `merge --squash`, `real.txt` | none | `… has unresolved conflicts on feat — …`; `changed_files` `f`, `real.txt` | `UU f`, `?? real.txt` |
| a role commit, then a conflicted `stash pop` / `stash apply` | none | the same | `UU f` |
| conflicted `apply --3way`, `cherry-pick`, `revert` | none | the same | `UU f`; a cherry-pick's or revert's head kept |
| clean `revert -n`, `real.txt` | `f`, `g`, `real.txt`, one parent | none | clean, `REVERT_HEAD` gone |
| clean `cherry-pick -n`, `real.txt`; a picked conflict fixed and added | one parent | none | clean, no head |
| conflicted `merge` | none | `… has a merge in progress, not a clean feat` | `UU f`, `MERGE_HEAD` |
| clean `merge --no-commit` | none | the same | `MERGE_HEAD` |
| `git am -3` stopped on a conflict | none | `… has a git am in progress, not a clean feat` | — |

**J3, `status.showStash` put a fake path on the receipt.** With it set and any stash, `status
--porcelain=v2 -z` starts with a `# stash 1` field (measured); `StatusEntry.Parse` failed closed on it —
`# stash 1 left out of the commit …`, and `unexplained` (the review's case). v1 `--porcelain` prints no such line, and
`status.branch=true` adds no `# branch.*` header to either (git defers it for porcelain, measured).
`remainderArgs` passes `--no-show-stash` (measured: the field goes), and `Parse` skips any field
starting with `#` — no entry's path field starts one: `?` and `1`/`2`/`u` lead, and a `2` entry's
original path is skipped by index. End to end: a role that stashes under `status.showStash=true` and
writes `real.txt` gets `real.txt` committed and no warning.

**J4, the populated-submodule text needed git in English.** `FreeBranchAsync` now asks before the
remove, the way git's own `validate_no_submodules` (git 2.56, `builtin/worktree.c`) does: `rev-parse
--git-path modules` an existing directory — per worktree, measured `.git/worktrees/<id>/modules`, not
the main checkout's `.git/modules` — or a `160000` entry of `ls-files -s -z` whose directory holds a
`.git`. The English match stays behind it as a fallback, and the suggested command quotes the path.

- ⚠ **Not "refuse directly", as the brief said:** git refuses a submodule before its own clean check,
  so a dirty worktree with one would have got the `--force` remedy and lost its work. `NestedWorktrees`
  and `UncommittedAsync` answer first; a dirty one gets the generic `… left in place (<what>) — commit
  or discard its changes, then retry`, as `TryRemoveAsync` gave it before. The common case — no
  submodule — still runs the status once, inside `TryRemoveAsync`.
- git's test is a `.git` that resolves to a repository; this one is a `.git` that exists, so a broken
  `.git` file in a gitlink's directory gets the `--force` text where git would remove plainly. An empty
  `modules` directory counts, as git's own source admits it does.
- Measured under `LC_ALL=it_IT.UTF-8` (git: `fatal: gli alberi di lavoro contenenti sottomoduli non
  possono essere spostati o rimossi`): a finished worktree that initialised `sub` and committed
  `real.txt` ⇒ the second `--branch feat` gets the dedicated message, the path quoted; one with a dirty
  file inside `sub` ⇒ `… left in place (uncommitted changes:  M sub) — commit or discard …`; a main
  checkout with `.git/modules` and a job worktree whose gitlink is uninitialised ⇒ freed, the second
  run a success.

**J5, the `left out of the commit` warnings were not routed.** An architect reading "the branch carries
its work as a commit" would integrate a branch missing a path. Both texts now open "unless its `warnings[]`
says what did not land, in one of these shapes" and end the list with: a `… left out of the commit on
<branch>` warning means the branch lacks that path while the builder's worktree still holds it — if it
belongs in the change, stage and commit it there yourself before integrating (an embedded repository:
move it out or add it as a submodule first). "before integrating" is mine, as in the first shape. The
fourth shape names `has a <merge | rebase | git am> in progress` and `has unresolved conflicts`, with a
remedy for each: abort a merge, finish or abort a rebase or `git am`, resolve the conflicts or abort
what made them (`cherry-pick --abort`, `revert --abort`, `reset --merge`). The shared span is
character-identical after whitespace is flattened (checked); MANUAL §9 and §15 say the same, §15 with a
row of its own for the conflicts warning.

**J6**: the architect's owner block, under #80 below.

**J7, a commit past its bound dropped the left-out warnings.** `(failure, leftOut) = await
CommitAllAsync(…)` never assigned when `git commit` threw, so a hook past five minutes reported only the
commit. `CommitAllAsync` now catches the commit's own throw and returns it beside `leftOut`; the outer
catch is reached only by the first status, before anything is left out. Measured with a `git` shim
first on `PATH` that sleeps 310 s before any `commit` (a hook's stand-in; the bound is the fixed five
minutes, so the run takes 301 s), the role writing `real.txt` and a commit-less `vendor/x`: `commit`
null, `embedded repository at vendor/x left out of the commit on feat — …`, then `work left uncommitted
on feat: git commit -q -m claustrum builder <id> timed out after 300s`; `real.txt` still staged. The
shim died before git ran, so no `index.lock` was left; whether a git killed inside a real hook leaves
one is unmeasured.

### Known and left as is (2026-10-09)

- A demo-author delegated with the architect's worktree as `--cwd` does **not** write its deck there:
  `roles/demo-author/ROLE.md` sends it to the main checkout, "the first `worktree` line of `git
  worktree list --porcelain`" — the operator's checkout, under an isolated architect. So the deck lands
  as gitignored files in the operator's `docs/demos/<feature>/` (the `info/exclude` line with it), and
  `jobs clean` does not delete it. That breaks "your checkout is never touched" by exactly one
  gitignored directory, and it is accepted: the deck is made to leave the building, and a worktree is
  the one place it must not live. (A first draft of this bullet said the deck went into the worktree
  and died with it; review F6 found the role's own rule.)
- A worktree add that fails after the mint (a hook, a full disk) still throws out of the run and
  leaves a pending job directory, as it does for an isolated builder; the committed-files check makes
  the usual causes (no commit at all, a broken repository) a pre-mint refusal instead.
- G6 (measured): a `coordinate` that never spawns — `backend 'claude' was not found on PATH`, exit 3 —
  leaves `.claustrum/worktrees/<id>` and `claustrum/<id>` at HEAD, as an isolated builder does:
  `Runner` writes its `backend_missing` result.json, so `RunIsolatedAsync`'s catch, the one caller of
  `TryRemoveAbandonedAsync`, is never reached; `jobs clean` removes the worktree, and the branch stays.
- H1's empty gitlink directory one level up — in the operator's checkout once a branch carrying it is
  fast-forwarded — is a directory `jobs clean` enumerates: no job directory makes it "finished", and
  git's remove answers `not a working tree`, exit 1, on every sweep (measured), G5's shape under a name
  that is not `probe-`. Deleting it would touch a tracked path of the operator's checkout; left as is.
- `roles/_shared/claustrum-skill.md` does not mention the committed-cast precondition; a host that
  coordinates right after `cast create` meets the exit-2 message, which names the file to commit.
- Windows, unmeasured: a nested builder's files sit two `.claustrum\worktrees\<24-character id>`
  levels deep instead of one, about 46 characters more than before; a repository whose paths already
  come near `MAX_PATH` needs `core.longpaths` for the nested checkout.

## Architect role: review per cluster, ported from devkit PR #12 (2026-10-09, issue #80)

The owner's rule of 2026-10-09: blind review runs once per **cluster** of related changes — any
size, split along natural seams only when one reviewer cannot hold it — never once per builder or
per fix; remediation is re-reviewed only where it touched, as one pass; one tester gate per cluster.
Taken from devkit PR #12 (`docs/cluster-review`, open, not draft) as worded today, from its
`claude/agents/{architect,builder,tester}.md` hunks; if the PR's wording moves before it merges,
re-port.

- **What moved.** architect: steps 4-6 ("Collect the whole cluster", "Blind review, per set of
  related changes" with the dated owner block, "Then verification, once per cluster … **one**
  tester"), the first bullet of "The caller may fix the shape of that loop", and the code-reviewer
  sizing line in the delegation contract. builder: the "You do not summon" bullet, step 3, and
  "the assembled cluster" in both `parts/delegation.*.md`, where Claustrum keeps that sentence.
  tester: the "arrive last" bullet.
- **Claustrum's voice.** "spawn" became "delegate to"; devkit's "base `code-reviewer`" and "heavier
  tiers" became "base-tier code-reviewer" and "`xhigh` or `max`". The owner block's pointer said
  "Long form and receipt: devkit `docs/pipeline.md`, stage 2"; it says "Receipt: Claustrum's own
  `NOTES.md` (orlodax/Claustrum #80)." now. devkit is private and ROLE.md ships to every user, so the
  receipt has to live where they can read it: here, in this public repository (#74 H6) — named as
  Claustrum's (round 4), since "this repo" in a user's architect prompt is the user's own. Round 4 kept
  "Long form in the team's devkit (`docs/pipeline.md`, stage 2)" before it; round 5 (J6) dropped that
  too — a pointer every user but the team's members follows to a page they cannot open. It is #30 and
  #32 each running a full review → fix → re-review → tester loop (2026-10-08); devkit's
  `docs/pipeline.md` stage 2 still holds the long form, for the team.
- **Not touched.** The tier stubs carry none of this text, so only the base goldens move; the
  `role.json` descriptions still say "batch", as devkit's frontmatter does.

## Ctrl-C reaches the runner: ProcessTerminationTimeout is null (2026-10-09, issue #88)

System.CommandLine 2.0.12 registers its own SIGINT/SIGTERM handler whenever
`InvocationConfiguration.ProcessTerminationTimeout` is non-null — and its default is 2 s. That
handler ran ahead of `run`'s and `coordinate`'s `Console.CancelKeyPress` and returned from
`InvokeAsync` when the 2 s ran out, so Runner never cancelled. Measured 2026-10-09 with the Debug
binary, a fake `claude` (`printf 'half\n' > partial.txt; sleep 31.7`) and `kill -INT`: before, exit
130 after 2006 ms, no `result.json` (job left `pending`), the `sleep` still alive and `partial.txt`
uncommitted in the worktree. With `ProcessTerminationTimeout = null` (`Program.cs`): exit 130 after
404 ms (`run` isolated), 352 ms (`run` in place) and 401 ms (`coordinate`), `status: cancelled` on
stdout and on disk, the isolated cases' `commit` holding `partial.txt`, and no `sleep` left.

- **The other verbs lose nothing.** None but `run`/`coordinate` took the token it cancelled; Ctrl-C
  on them is now the runtime's default (immediate) instead of a 2 s wait for exit 130. `mcp` runs a
  Generic Host, whose own console lifetime stops it on SIGINT/SIGTERM.
- **A second Ctrl-C forces the exit** (2026-10-09). With the timeout null nothing else ends a
  cancel path that hangs — the post-run commit runs the repo's hooks and filters, bounded only by 5
  minutes. So `CancelSignalHandler` (was `CancelKeyHandler`), shared by `run` and `coordinate`,
  cancels the token on the first press and prints `cancelling… press Ctrl-C again to exit without a receipt` to stderr; on the
  second it leaves `e.Cancel` false and the runtime ends the process there, with no `result.json`.
- **SIGTERM takes the first-Ctrl-C path** (2026-10-12, #92): `CancelSignalHandler` also holds a
  `PosixSignalRegistration` for it, so `kill <pid>` gets the same cancel and `cancelled` receipt. The
  exit code stays 130: it is a function of the run's status (PLAN §A5), and the sender of SIGTERM
  already knows which signal it sent. A second signal of either kind forces the exit, no receipt.
  SIGQUIT needs no registration: on Unix `Console.CancelKeyPress` fires for SIGINT **and SIGQUIT**, so
  `kill -QUIT` has taken the first-Ctrl-C path since #88 (measured 2026-10-12: exit 130 with a `cancelled`
  receipt; a second SIGQUIT is the runtime's default, core dump, exit 131). SIGHUP was unregistered until
  2026-10-14 (#111, "A cancel during `worktree add` and a closed terminal" below). On Windows SIGTERM registers but cannot be cancelled, so the process ends once the
  handler returns.
- ⚠ **A test that sends SIGINT must start the binary with SIGINT not ignored.** A non-interactive
  shell starts `&` jobs with SIGINT set to ignore and .NET keeps an inherited ignore: the first
  measurement ran the fake to the end, `status: success`. `set -m` in the measuring script fixed it.

## The second drive: wave 2 of M4, 2026-10-09 (docs/TEST-DRIVE.md step 18, issue #72)

Wave 2's acceptance drive (docs/PLAN.md "M4 waves (2026-10-08)") ran `coordinate` unattended twice,
measured 2026-10-09 on Linux, git 2.56, claude 2.1.295. The toy repo, `~/claustrum-drive-wave2`, is
a plain-Python word-count CLI (`wc.py`) whose `AGENTS.md` names the gate `python3 -m unittest
discover -s tests -v`. It has no git remote, so nothing could be pushed and `gh` took its repository
from `GH_REPO=orlodax/Claustrum`, where the four fixture issues live: #76 `--top N`, #77
`--ignore-case`, #78 a README with an options table, #79 `--json`, each titled "Wave-2 drive
fixture" and closed by hand afterwards. Cast `default`: architect `frontier-reasoning`
(claude:opus), builder `standard-coding` (sonnet, `max_parallel: 2`), code-reviewer
`frontier-coding` (opus), tester `standard-coding`, ui-reviewer and demo-author `null`,
`budget_usd: 15`; aliases in `claustrum.json`, and the cast, the config and the `.gitignore` lines
committed as "Scaffold Claustrum for the wave-2 drive". Every run below ended `success` with a
parsed report fence, none hit its timeout, and every builder's `changed_files` matched its own
`files_changed`.

**Drive 1 — the wave-1 binary (`0.1.0-alpha+79b79f6`, `main` after PR #75), `--issues 76,77 --json
--timeout 5400`, job `20261009-104834-7573ece8`.** `status: success` in 344 s, exit 0. The architect
judged #76 and #77 too entangled (both edit the same lines of `main`) and gave them to one builder,
so `max_parallel: 2` was not exercised.

| run | model | cost | time | note |
|---|---|---|---|---|
| builder `20261009-104921-4e3d16b8` | sonnet | $0.22 | 21 s | isolated, commit 5746d9b |
| code-reviewer `20261009-105001-46b393d7` | opus | $0.51 | 58 s | blind, 3 low findings |
| builder `20261009-105131-333606a6` | sonnet | $0.21 | 23 s | fix, `--branch`, commit 47f269e |
| code-reviewer `20261009-105205-2abbf3fb` | opus | $0.45 | 45 s | re-review, clean |
| tester `20261009-105310-67eb9c3a` | sonnet | $0.26 | 34 s | 40 tests green |

The remediation builder ran with `--branch claustrum/20261009-104921-4e3d16b8`: a new worktree, its
receipt's `branch` the first builder's, its commit on top of 5746d9b. Architect $1.15; the ledger
(`jobs budget`) reads $2.81 spent, architect included, $0.00 reserved; the receipts sum to $2.80,
which agrees to within a cent of rounding. Work branch `claustrum/20261009-104834-7573ece8`: one
commit, efc8766 (the architect squashed both builder commits and the tester's tests), linear,
`Closes #76` and `Closes #77`, nothing pushed. **The operator checkout:** no child moved its `HEAD`
or branch — the builders ran in worktrees — but reviewer and tester ran in place in the architect's
cwd, which by the wave-1 design *was* the operator checkout (the tester's `tests/test_wc.py` was
written there), and the architect itself ran `checkout: moving from main to claustrum/<id>`, two
fast-forwards and a reset there: the reflog went from 2 entries to 7. That is what #74 was filed
for.

**Drive 2 — the #74 binary (`0.1.0-alpha+736ffa5`, `feature/m4-wave2`), `--issues 78,79`, job
`20261009-155235-290beabc`.** `status: success` in 419 s. The architect ran in
`.claustrum/worktrees/20261009-155235-290beabc` on `claustrum/20261009-155235-290beabc`; the
operator checkout stayed on `main` at efc8766 with a byte-identical reflog before and after (9
entries: drive 1's 7, plus the 2 of the operator's `git switch main && git merge --ff-only`, which
fast-forwarded `main` to efc8766 between the drives). The two builders' worktrees nested under the
architect's, but they did **not** run in parallel, whatever the architect's report said: the ledger
has `20261009-155349-6c900088` finishing at 15:54:15.336 and `20261009-155415-5c3899d0` starting at
15:54:15.400, 64 ms later — two blocking `claustrum run` calls in a row. With drive 1's single
builder, `max_parallel: 2` was exercised by neither drive's architect, only by the test suite (#90,
"Spawned architects serialise their builders unless told how not to").

| run | model | cost | time | note |
|---|---|---|---|---|
| builder `20261009-155349-6c900088` | sonnet | $0.23 | 26 s | `--json`, commit b4bce9a |
| builder `20261009-155415-5c3899d0` | sonnet | $0.20 | 21 s | README, commit aeb48a1 |
| code-reviewer `20261009-155506-78ace55a` | opus | $0.59 | 64 s | blind, 1 medium, 3 low |
| builder `20261009-155626-54db7314` | sonnet | $0.21 | 18 s | fix, fresh worktree, dbf8286 |
| code-reviewer `20261009-155656-48fbbc74` | opus | $0.42 | 25 s | re-review, clean |
| tester `20261009-155744-75c33abd` | sonnet | $0.42 | 71 s | 80 tests green |

The remediation builder was cut from the work-branch tip after integration, not run with
`--branch`: the reviewed diff was the work branch itself, checked out in the architect's worktree,
and `--branch` refuses a branch another worktree holds. Architect $1.32; ledger $3.39 spent, $0.00
reserved. Work branch: two commits, c6697ad (`Closes #79`) and 7d922ae (`Closes #78`), linear, no
merge — the architect rebuilt the builders' commits so each cites its issue. It left its worktree
clean, so the runner's post-run commit was not needed: the receipt's `commit` is 7d922ae, the tip.
The architect removed the nested builder worktrees itself (`jobs clean --cwd <its worktree>`); its
own is left for the operator's `jobs clean`. Every builder's `result.json` carries `worktree`,
`branch` and `commit`, and so does the architect's; reviewers and tester ran in place, in the
architect's worktree, and carry none.

**#72's done-when, verdict by verdict.** The four criteria were met across the two drives; no
single drive meets all four — drive 1, on the wave-1 binary, exercised `--branch` but its reviewer
and tester ran in the operator checkout; drive 2, on the #74 binary, left the checkout untouched but
remediated from the work-branch tip.
- *Children never touch the operator checkout* — drive 2 PASS, and the architect did not either.
  Drive 1 FAIL on the files: no child moved `HEAD` or the branch, but the in-place reviewer and
  tester ran in the checkout the wave-1 architect had switched to its branch, and the tester wrote
  `tests/test_wc.py` there — #74's case, fixed for drive 2.
- *Every builder branch carries a commit, with `commit`/`worktree`/`branch` on disk* — PASS, all
  five builders.
- *The remediation builder runs with `--branch` on the first builder's branch* — PASS in drive 1.
  Not exercised in drive 2: remediation continued on the reviewed state through a fresh worktree
  cut from the integrated tip, because that state lived on the work branch, which `--branch` cannot
  take.
- *The work branch is linear, `Closes #<n>`, nothing pushed* — PASS in both.

**Spend:** $2.81 + $3.39 = $6.20 of agent time for the two drives, plus $1.06 spent by accident
during the #74 build (a builder measured a non-git case with a fake `backends.claude.path` in a
plain directory's `claustrum.json`, which `Config.Load` ignores outside a git root, so the real
`claude` ran three times — the trap is #74's H7) and $0.03 of claude probes on 2026-10-08: $7.29
against an envelope of about $30.

**Defects filed during wave 2, all on the board, all fixed on this branch:** #88 (Ctrl-C exited
after 2 s without cancelling the backend, found by the cluster's tester), #89 (`BindUserPrompt`
replaced every occurrence) and #90 (drive 2's builders ran one after the other under `max_parallel:
2`, found afterwards in its ledger; the fix is role text). Neither drive failed a run: every one
ended `success`. Not proved: a spawned architect actually running two builders at once (#90's
recipe has not been driven), the Windows legs, the opencode/api/copilot/cursor backends,
ui-reviewer and demo-author, and `coordinate` through the MCP door with a real backend.

**The observation worth keeping:** the architect is the most expensive seat — $1.15 and $1.32, about
40% of each drive, against at most $0.59 for any child. Remediation is cheap: each re-review cost
less than its first review ($0.45 vs $0.51, $0.42 vs $0.59; 45 s vs 58 s, 25 s vs 64 s), and the
fix builder no more than the first; the whole round, fix plus re-review ($0.66, $0.63), still costs
slightly more than the first review alone.

## Spawned architects serialise their builders unless told how not to (2026-10-09, issue #90)

Drive 2 of the wave-2 drive (job `20261009-155235-290beabc`, cast `builder.max_parallel: 2`): the
opus architect reported "two builders ran in parallel", but the tree ledger has builder
`20261009-155349-6c900088` finishing at 15:54:15.336 and builder `20261009-155415-5c3899d0`
starting at 15:54:15.400 — 64 ms later, strictly sequential. `claustrum run` blocks until its role
is done, and under `claude -p` the architect's Bash tool runs one command at a time unless told to
background it; nothing in the role said how. Drive 1's architect used a single builder, so neither
drive exercised `max_parallel: 2` from a spawned architect — only the test suite has.

- **The fix is role text.** Both `roles/architect/parts/delegation.*.md` gain a "running builders
  concurrently" recipe: each `claustrum run builder … --json --cwd "<dir>" >
  .claustrum/briefs/<n>-builder.result.json &`, then `wait`, then read each receipt file (or the
  harness's own background-command mode), never more at once than `max_parallel`. The appendix's
  `max_parallel` line and ROLE.md's "Fan builders out" bullet point at it with one shared clause,
  pinned by `CoordinationTextAgreementTests`.
- ⚠ **The architect's report is not evidence of concurrency; the ledger is.** Each entry under
  `<claustrum home>/budget/<tree>/` carries `started_at`/`finished_at`: overlap is what proves it.

## `sync --global` roots follow each harness's config-dir variable (2026-10-12, issue #83)

`sync --global` used to build every target from the home directory, so a harness whose config
directory an environment variable moves read none of what was written. Each root is now resolved by
`SyncGlobalRoot.Resolve` (`src/Claustrum/Cli/`) from `IPlatform`, passed to the sync as `globalRoot`,
and printed as `global root (<harness>): <path> (<reason>)` before that harness runs, in write,
`--dry-run` and `--check` alike. An empty or whitespace variable counts as unset.

Receipts, read from the installed binaries on 2026-10-12:

- **claude:** `CLAUDE_CONFIG_DIR`, else `~/.claude`.
- **opencode** (`~/.opencode/bin/opencode`): the global config path is `$XDG_CONFIG_HOME/opencode`,
  falling back to `~/.config/opencode` (an xdg-basedir fallback on `os.homedir()`, so on every OS);
  `OPENCODE_CONFIG_DIR`, when set, replaces that path entirely (`Global.Path.config`). Precedence:
  `OPENCODE_CONFIG_DIR`, then `$XDG_CONFIG_HOME/opencode`, then `~/.config/opencode`.
- **copilot:** `COPILOT_HOME` relocates `~/.copilot` as a whole (`copilot help environment`).
- **cursor** (cursor-agent 2026.09.18): `CURSOR_CONFIG_DIR`, then `$XDG_CONFIG_HOME/cursor`, then
  `~/.cursor` govern **only `cli-config.json`**; `~/.cursor/mcp.json` and the user-level agents
  directory are hard-coded on `os.homedir()`. So cursor's sync root stays `~/.cursor` on purpose, and
  `CURSOR_CONFIG_DIR` is deliberately not honoured for agents, skills or `mcp.json`. Do not
  "complete the set" by adding it: the files would land where cursor-agent never looks.

Why the resolver sits in Cli and not in the syncs: the environment is read in Cli through `IPlatform`
(`ClaudeDesktopConfig` is the precedent), which keeps the Roles syncs free of environment reads and
lets a test hand a sync a temp directory. The default root is spelled once per harness, in
`<Harness>Sync.DefaultGlobalRoot`, and both the sync's own fallback and the resolver call it, so the
two cannot drift (`backends doctor` reads copilot's `config.json` through the same resolver).

An empty `CLAUDE_CONFIG_DIR` is treated as unset by Claustrum, whereas Claude Code itself uses it
verbatim (`CLAUDE_CONFIG_DIR ?? ~/.claude`); a broken value is the user's.

## `sync` never writes through a symlinked file (2026-10-12, issue #84)

Dotfiles managers and team install scripts link agent files into `~/.claude/agents/` or
`~/.config/opencode/agent/` from a checkout. Such a file has no marker, so it is foreign, but
`--force` used to `File.WriteAllText` through the link and silently rewrite a tracked file in
another repository.

The rule: a link is never sync's own file, because sync never creates one. So `SyncWriter.Write`
treats it as foreign without `--force` (even if the target carries our marker, and never "up to
date" even if the content read through it matches), and with `--force` deletes the link and writes a
regular file in its place. The link target is left byte-identical. `SyncResult.Symlinks` (path →
target) lets the CLI annotate the output; `--check` and `--dry-run` print `would replace symlink` **with
`--force`**; without it the link is listed as foreign with its target.

A regular file (or nothing) at the path is written in place with `File.WriteAllText`, as before #84:
that keeps the file's mode and works in a read-only directory, and the marker (or `--force`) already
proves the file is ours. Only a symlink goes through a temp file and a rename over the link: the temp is
created with `FileMode.CreateNew` (O_CREAT|O_EXCL, which fails on any existing entry, a planted
symlink included) under a random name `.<name>.<random>.claustrum-tmp` in the same directory, and is
deleted if the write or the move fails. The link goes without its target being touched.

Found in review the same day (2026-10-12): the first version renamed over the path for every file, at a
predictable temp name. A repo committing `.claude/agents/.builder.md.claustrum-tmp -> ~/.bashrc` had
that file overwritten by `sync`/`init` (reproduced), and rename-over for ordinary marked files broke a
writable file in a read-only (555) directory and dropped the mode (600 became 644). Hence in-place
for regular files and an exclusive random temp for links only.

**Known limit: hard links are neither detected nor detached.** `LinkTarget` cannot see them (dotfiles
scripts fall back to them on Windows without Developer Mode), so a hard-linked marked file is written in
place like any regular file, through the link. Accepted: the mode and read-only-directory behaviour of
regular files matters more.

`FileInfo.LinkTarget` is the detector because it reads the link itself; `File.Exists` is true for a
dangling link on Unix (measured, .NET 10) so it cannot tell one from a file, and reading through one
throws.

A link to a byte-identical generated file is foreign on every run, so `sync --global --check` exits 2
until `--force` cuts the link. That is deliberate: a link is never sync's own file.

A symlinked **directory** is decided in "`sync` never writes outside its root through a linked
directory" below (issue #95); JSON targets merged by `McpConfigSync` are decided there too (issue #93).

## `sync` never writes outside its root through a linked directory (2026-10-12, issues #95, #93)

#84 looks only at the leaf. The hole it left, reproduced on 2026-10-12: a repo commits
`.claude -> ../../.claude` (a directory link that lands on the contributor's `~/.claude`) and a local
override `.claustrum/roles/builder/ROLE.md`. (1) The user has run `claustrum sync --global`, so
`~/.claude/agents/builder.md` carries our marker. (2) They clone the repo and run a plain
`claustrum sync`. (3) It exits 0, prints only the repo path, and rewrites the global file with the
repo's override, no `--force`: the leaf is a regular file with our marker, and nobody looked at the
directory above it. The same hole sat in `McpConfigSync.Merge`, in `SyncManifestStore.Update` and in
every `Directory.CreateDirectory` the harness syncs run before writing (it creates directories outside
the repo even when the files are then refused).

**Repo mode: a fence.** `SyncRoot.Repo(cwd)` holds the real path of the cwd sync writes under;
`SyncRoot.Resolve` returns the real path of any target with every directory component resolved, not
only the leaf. A monorepo subdirectory whose `.claude -> ../.claude` links upward is therefore refused,
with its real path printed: run sync from the directory that owns `.claude`. A target whose
**landing directory** (the leaf's parent) resolves outside the root is refused: `SyncWriter.Write` puts it
in `SyncAccumulator.Refused` (path → real path) and returns, recording nothing else (not foreign, not
written, no manifest entry). `--force` does not override and every `SyncMode` behaves the same. The CLI
lists them under `refused (sync never writes through a link that leaves the repo, nor into a pipe, socket or device):`
(the wording since 2026-10-14, when a pipe or socket target joined the same list)
and exits 2 in write, `--dry-run` and `--check` alike (`init` finishes, then exits 2). `Directory.CreateDirectory`
is fenced with the same check, and so are the JSON targets and `.claustrum/sync-manifest.json`: in `sync`
an escaping `.claustrum` is refused in every mode, before the directory or the file exists
(`SyncManifestStore.RefuseIfEscaping`, called ahead of any write by the claude/opencode/cursor syncs,
the three that keep a manifest). `claustrum init` was not covered by this first pass: it scaffolded
`.claustrum/{casts,briefs,worktrees}` before it synced, and its `AGENTS.md`/`.gitignore`/`claustrum.json`
writes were not fenced at all (issue #98). It is now, since 2026-10-13: see "The read side of the fence,
`--global`, and init's own writes" below.

**Why the fence is the cwd and not the git root (found in re-review, 2026-10-12).** A first pass fenced on
`GitRootLocator.Find(cwd) ?? cwd` so that a monorepo package could link to the repo's shared `.claude`.
Reproduced defect: `$HOME` is itself a git repository (`git init ~`, the dotfiles style) and a project
without its own `.git` (a downloaded ZIP, a tarball) sits under it with `.claude -> ../../.claude`; the
locator returns `~`, so `~/.claude` counts as inside the repo and a plain `sync` overwrites the global
`builder.md` with exit 0, exactly the overwrite #95 exists to stop. The cwd is the only root that cannot
be widened by a `.git` somewhere above it, so the monorepo convenience is the price.

**A refused `.claustrum` skips the manifest only.** `SyncManifestStore.Read(cwd, into)` returns nothing
when `into.Refused` holds the manifest path, so `sync-manifest.json` is neither read nor written through
an escaping `.claustrum` link (reading it would otherwise throw `JsonException` out of the sync on an
unparsable target instead of refusing). As first written, nothing else under `.claustrum` was fenced on
the read side: `RoleLibrary.LoadRole` read `.claustrum/roles/` through the refused link, so a role
override the link pointed at was rendered (issue #97). Fixed 2026-10-13, in the section named above.

**Why the leaf keeps #84's semantics.** The fence is on the leaf's parent, not on the leaf, because
sync never writes through a leaf link: #84 replaces it or refuses it, so the bytes land in the parent.
A leaf link to anywhere therefore keeps its foreign / `--force` replace behaviour, and a link whose
target lies outside the repo is still just a foreign file. `McpConfigSync.Merge` is the opposite case:
it is a key merge, the bytes go through the leaf, so the fence is on the full path.

**`--global`: never refused.** `SyncRoot.Global(root)` is unfenced. A linked global root or a linked
agents/skills directory is the user's own setup (stow, dotfiles), so sync writes into it and shows what
it did: the `global root (<harness>): <path> → <real path> (<reason>)` line, and `(resolved → <real>)` on
every annotated path (`SyncResult.RealPaths`). The syncs still receive the root as typed. "Refuse when
it escapes the resolved global root" was considered and rejected: a linked agents directory always
escapes the resolved root, which is exactly the stow case. For a replaced leaf link `RealPaths` holds the
landing path (the parent resolved plus the leaf's name) and the replaced-symlink line shows it as
`(lands at …)`, because the link's target is exactly where sync does not write (found in review, 2026-10-12).

**JSON targets (#93), option (b).** A JSON target that is a link resolving inside the root, or any link
under `--global`, is merged through (the merge is additive and the real path is printed); one that
escapes in repo mode is refused like any other target.

**Dry-run reads nothing through a link, for agent and skill files.** `ExistingContent` returns null for a
leaf link, so the diff is `--- /dev/null`. `--force` replaces those targets rather than merging into them
and leaves the link's target alone (#84), so its content was never removed, and the old read printed a
linked secret (`.git-credentials`) as removed lines. JSON targets are different: see the known limit below.

**Windows.** `SyncRoot.Resolve` walks raw `LinkTarget`s and does not call
`ResolveLinkTarget(returnFinalTarget: true)`: that goes through `GetFinalPathNameByHandle`, which
rewrites 8.3 short names (`RUNNER~1`) on the resolved side only, so a root and a target with no link
between them would compare unequal. The raw walk changes nothing that is not a link. `LinkTarget`
reports symlinks and junctions alike (the directory-link kind a Windows dotfiles setup uses). The
inside test is case-insensitive there. The walk stops at 40 link hops; a loop counts as escaping in repo
mode, since a path that cannot be proved inside the root is not written.

**NT-namespace link targets (found in review, 2026-10-12).** .NET drops the first four characters of ANY
absolute reparse target (`GetImmediateLinkTarget`; unchecked, a `Debug.Assert` only), except that an exact-case
`\??\UNC\` prefix becomes `\\`. That is why UNC targets stay valid Win32 paths, and it closes the raw
no-prefix `\Device\…` buffer that 438fd19 listed as the residue: it is sliced to `ice\…`, not fully qualified,
opaque. DOS-device-namespace names come back looking relative, and Windows follows them anywhere:
`\\?\GLOBALROOT\…`, `\\?\Volume{GUID}\…`, `\\?\Global\GLOBALROOT\Device\…` (→ `Global\GLOBALROOT\…`),
lowercase `\\?\unc\server\share\…` (.NET's `\??\UNC\` check is case-sensitive; object names are not). All of
them arrive through `CreateSymbolicLinkW`, hence `git checkout`. A name list cannot recover the fact the
string lost, whether the reparse target was absolute, so the rule is structural:
`SyncRoot.IsOpaqueWindowsLink` calls `ResolveLinkTarget(returnFinalTarget: false)`, which joins a
relative target onto the link's directory (fully qualified) and leaves an absolute one with its first four
characters dropped, and reads its `ToString()` (the original string; `FullName` would re-root it against the cwd). Not
`IsPathFullyQualified` ⇒ absolute NT-namespace target ⇒ the walk reports it unresolved and `Escapes` is
true; a call that throws `IOException`, `UnauthorizedAccessException` or `ArgumentException` counts as opaque
(`ArgumentException`: a target `\\?\` is stored as `\??\`, comes back empty, and `GetFullPath` throws inside
`FileInfo`'s constructor). A target whose remainder after the four dropped characters starts with `\\` or `\?`
comes back fully qualified and is NOT opaque; the inside test refuses it instead (never inside a drive-rooted
root). The name list `IsOpaqueWindowsLinkTarget` (`GLOBALROOT`, `Volume{`, `?`, `:` on a non-fully-qualified
target) is evaluated first and short-circuits; the structural check runs second. The list is free and still
fires if the runtime's string ever changed shape. Considered on 2026-10-12 and deferred past v0.1.0, chosen
on 2026-10-13: compare `GetFinalPathNameByHandle` of the landing directory's nearest existing ancestor and of
the root, normalising both sides to avoid the 8.3 mismatch above (a new Windows P/Invoke in the AOT binary).
The other deferred option, prefix `\\?\` and keep walking, stayed rejected: `Path.GetFullPath` does not
collapse `..` under `\\?\`, so the lexical walk would need its own normalisation, and `FileInfo` on
`\\?\GLOBALROOT\Device\…` paths is unmeasured here. So the opaque target is no longer refused outright: the
walk hands the typed path to the OS, which places it, and only a link the OS cannot place stays refused
(issues #100, #101: "A Windows link the string walk cannot place is placed by the OS" below). What used to
be the **known limit (issue #100)** was this: any directory link on the cwd's path whose stored target is
absolute but neither `X:\…` nor exact-case `\??\UNC\…` made the whole repo refused: a folder-mounted volume
(`\??\Volume{GUID}\`), and Windows-container bind mounts that surface as links to
`\\?\ContainerMappedDirectories\<GUID>` (reported for Go, Node and the JDK; not re-measured on a current
runtime); fail-closed where the fence was silently off before 438fd19. The structural rule is Windows-only
and not yet measured on Windows: the Windows CI leg decides it
(`IsOpaqueWindowsLinkSeesAnNtNamespaceTargetAndNotAnOrdinaryOne`).

**`..` in a link target (found in review, 2026-10-12).** `Path.GetFullPath` collapses `..` by string, but
POSIX applies it after the link is followed: with `d -> ../../.claude/agents` and `.claude -> d/..`
the lexical walk said `<repo>` while the kernel wrote to `~/.claude`. On Linux/macOS the walk therefore
treats `.`/`..` as components: a link target is spliced in raw and `..` pops the already-resolved path.
On Windows NTFS canonicalises a relative reparse target textually, so the OS-faithful walk stays lexical;
that is reasoned, not measured here, so `Escapes` also runs the physical walk on Windows and refuses if
either reading leaves the root (the printed real path is the lexical one).

**Known limit: Windows spelling.** For a path with no opaque component the walk compares path strings
and never calls `GetFinalPathNameByHandle`, so an absolute link target spelled differently from the cwd
(8.3 short name vs long, a `subst` drive, a mapped drive vs UNC) makes an in-repo link look as if it
escapes and it is refused: that fails safe. A path WITH an OS-placed component (2026-10-13, #100) is
compared canonical-against-canonical, so it does not have this limit. Routing every Windows verdict
through the final path would close it for the rest; that was deliberately not done before v0.1.0. The
same holds on a case-insensitive APFS volume on macOS, where the inside test is `Ordinal`.

**Known limit: a linked JSON target is read through the link, `--dry-run` included.** `McpConfigSync.Merge`
never fills `Symlinks`, and a merged-through file's content really is the "before", so the diff shows it.
In repo mode that is an in-root `.mcp.json -> some-file-in-the-repo` (the #93 (b) decision; only a link
that leaves the root is refused). Under `--global` it is a linked `claude_desktop_config.json` or
`~/.cursor/mcp.json`, a common dotfiles setup: it is diffed and merged through.

**Known limit: Windows over-refusal.** There `RealPath` comes from the lexical walk only, while `Escapes`
also runs the physical walk against that same root. If the repo's own path goes through a relative link
whose two readings differ, every target can look outside and the whole repo is refused: exit 2, never a
write elsewhere.

**Was a known limit: the role override was read through a link.** `RoleLibrary.LoadRole` read
`.claustrum/roles/<role>/ROLE.md` even when it was a link that left the repo, so a committed link to a
secret was rendered into the agent body and printed by `--dry-run`. A read-path problem, separate from the
write fence (issue #97); fixed 2026-10-13 in "The read side of the fence, `--global`, and init's own writes"
below.

**Known limit: hard links are still invisible**, as in #84: a hard-linked file inside the repo is
written in place, and a hard link cannot be told apart from a regular file by any API.

## The read side of the fence, `--global`, and init's own writes (2026-10-13, issues #97, #99, #98)

The #95 fence stopped writes. Three holes were left on its edges, closed together because they share the
one `SyncRoot.Repo(cwd)` check.

**#97, a role override is never read through a link that leaves the cwd.** `RoleLibrary.ReadLocal` is the
one place an override's bytes are read (`role.json`, `ROLE.md`, every `parts/` file), so a new call site
cannot skip the check. It builds `SyncRoot.Repo(cwd)` only for a file that exists (the no-override case pays
nothing) and asks `Escapes` of the FULL path, leaf included: the bytes are read through the leaf, so this is
`McpConfigSync.Merge`'s rule, not `SyncWriter`'s parent-only one. An escaping file throws
`RoleRenderException`: `role '<role>': local override '<path>' resolves outside the working directory
(<real>); an override is never read through a link that leaves it`. That is the channel a malformed local
`role.json` already uses (exit 2 on stderr through `ExceptionBoundary`), so `sync`, `sync --dry-run`, `run`,
`roles show` and the MCP tools all refuse. Why a throw and not a `Refused` entry: a refused override silently
replaced by the library's text would exit 0 and hide that the override was dropped, and the throw also keeps
`run` from sending the bytes to a backend. Known consequence: a sync aborts mid-loop, so roles earlier in
alphabetical order are already written, exactly as a malformed `role.json` does today; loading every role
before writing anything was considered and not done. `HasLocalOverride` is existence-only and static: it
reads nothing, and since #105 it still fences before touching a path (see that section). The fence root is the cwd the caller passes, the hard constraint from
the #95 review (a `.git`-less project under `git init ~`). Dangling links: `File.Exists` is true for a
dangling symlink on Unix, so a dangling override link that points outside throws the #97 message; one that
points inside still reaches `ReadAllText` and throws `FileNotFoundException` as before.

- **`HasLocalOverride` tolerates an unreadable parts directory (found in review, 2026-10-13).** The probe
  `Directory.EnumerateFiles` throws through a repo's link to an unreadable directory, and under `sync
  --global` the probe only feeds the "ignored local overrides" notice, so `UnauthorizedAccessException` and
  `IOException` count as "an override is present" and a repo cannot abort the global sync (#99).
- **Two corrections from the final-branch review (2026-10-13, found by review).** (1) The #105 fence-first change
  made `ReadLocal` throw for every role under a `.claustrum` linked outside the cwd, even with no override file
  anywhere: #97's design is that library roles still render and only an escaping override that EXISTS is refused.
  `SyncRoot.ProbeEscaping` (see "UNC targets are refused without opening") restores it: `Present` throws as
  above, `Absent` is "no override" (`ReadLocal` returns null, `HasLocalOverride` counts nothing). A dangling
  link out is `Present` (the test `ADanglingRoleMdLinkLeavingTheWorkingDirectoryIsRefused...` still holds).
  (2) A LINKED override that stays inside is read only if its real path is a regular file with the typed name's
  extension (`role.json` -> `.json`, `ROLE.md` and `parts/*.md` -> `.md`) and no `.git` component below the cwd; else
  `RoleRenderException` (`... is a link to '<real>', which is not a regular .md file outside .git ...`). Reason:
  `ROLE.md -> .git/config` carried a CI token into an api system prompt. "Linked" is `Resolve(path)` differing
  from the typed full path, so a mid-path directory link counts too; "regular" is `File.Exists` (a FIFO named
  `x.md` is not excluded, git cannot commit one).
- **A FIFO and the Windows spellings of `.git` (2026-10-13, found by review).** A FIFO named `ROLE.md` (or a cast
  file) passed `File.Exists` and blocked `File.ReadAllText` forever in open(2); `PlainFile.OpenRead` (now in `Claustrum.Core/IO`, see "A pipe, socket or device in place of a repo file") opens
  O_NONBLOCK and refuses a handle that does not seek (`RoleRenderException` / `CastException`), no path stat first.
  The `.git` test is `PlainFile.IsGitDirName`, shared with `ApiHouseRules`: on Windows `.git.`, `.git ` and `GIT~1` count too.
- **Out of scope in that review, all pre-existing, deferred past v0.1.0:** cast store writes through
  committed links (#103); worktrees, locks and the probe under a linked `.claustrum` (#104); UNC placement
  opens the host (#105).

**#99, `sync --global` renders the library alone.** The owner's decision, 2026-10-13, option (a) of the
issue: a repo's `.claustrum/roles/` applies to that repo and must not leak into `~/.claude/agents/` and its
siblings, which every project on the machine shares. The alternatives were (b) refuse unless a
flag says otherwise and (c) keep applying the override but warn. Mechanism: `LoadRole`, `ReadPart`, `Render`
and `RenderTierStub` take `string? cwd`, null meaning the library only; the four syncs pass `global ? null :
cwd` everywhere, the harness filters (`Harnesses.Contains`) included, or a repo override could still change
which roles a global sync writes. Silence would have hidden the omission, so `SyncResult.IgnoredOverrides`
(role names; deduplicated across `--only` harnesses in `SyncCommand.MergeResults`, since every harness that
syncs the role names it) is printed in write, `--dry-run` and `--check` under `ignored local overrides
(--global renders the library only; a repo's .claustrum/roles/ applies to that repo):`, one role per
indented line. It never changes the exit code.

**#98, init fences its own writes.** `InitCommand` builds `SyncRoot.Repo(cwd)` first. The scaffold
(`.claustrum/{casts,briefs,worktrees}`) is created only if none of the three escapes: otherwise nothing is
created, not even `.claustrum`, and the line is `.claustrum/: refused (resolves outside the repo → <real>)`.
`claustrum.json`, `.gitignore` and `AGENTS.md` are fenced on the full path, leaf included, because
`File.WriteAllText` and `AppendAllText` follow a leaf link, so the bytes land at its target (`File.Exists` is
true for a dangling link, so the writers would report "already present" or throw, not create): refused means no read and no write, with the status line `<name>: refused (resolves outside the repo →
<real>)`. The harness syncs still run (they carry their own fence) and init exits 2 at the end. The three
reproductions from the issue: `AGENTS.md -> ../../.claude/CLAUDE.md` appended the delegation block to the
global `CLAUDE.md`; `.gitignore -> ../../.bashrc` appended to `~/.bashrc`, where bash then runs the
backticked command in the pointer text; `.claustrum -> ../../outside` scaffolded its directories there.
Consequence worth knowing: an existing `claustrum.json` or `AGENTS.md` that is a leaf link leaving the repo is
now `refused` with exit 2 where it used to say "already present" or "pointer appended".

## A Windows link the string walk cannot place is placed by the OS (2026-10-13, issues #100, #101)

**The defect (#100).** A folder-mounted volume (`mountvol C:\src \\?\Volume{GUID}\`) anywhere on the cwd's
path made every repo-mode target opaque, so the whole repo was refused; Windows-container bind mounts
(`\\?\ContainerMappedDirectories\<GUID>`) did the same. Fail-closed, where the fence was silently off before
438fd19, but a repo on a mounted volume could not be synced at all.

**The decision (architect, 2026-10-13): `GetFinalPathNameByHandle` through a P/Invoke, not "prefix `\\?\` and
keep walking".** The final path is the OS's own answer to where a handle opened through the path lands,
which is exactly where a write lands. It covers mount points, bind mounts and reparse points that are not
links with no name list and no hand-rolled `..` normalisation under `\\?\`. Both sides, root and
candidate, get the OS's spelling, so the 8.3 trap that ruled out `ResolveLinkTarget(returnFinalTarget:
true)` (resolved side rewritten, root not) cannot bite, and the GLOBALROOT bypass stays closed because the
verdict compares true locations. Over-refusal stays preferable: any failure leaves the component unplaced,
and unplaced is refused.

**Mechanism.** `Walk` meets an opaque component and calls `WindowsFinalPath.TryResolve(<typed full
path>)`; on success `unresolved` is false and the result is flagged `canonical`. `EscapesUnder` compares a
canonical candidate only with `canonicalRealPath` (the OS final path of the root, computed lazily; null means
escapes) and a typed one only with `RealPath`, never across: an 8.3 `RUNNER~1` against the long name would
compare unequal. `Resolve` therefore returns the OS's path for such a component, so the `(resolved → …)`
annotations and the `Refused` entries carry it.

**`WindowsFinalPath`** (`src/Claustrum.Roles/Sync/WindowsFinalPath.cs`).
- `CreateFileW` with the `\\?\`-prefixed path, access 0, share 0x7, `OPEN_EXISTING` and
  `FILE_FLAG_BACKUP_SEMANTICS`. ⚠ NOT `FILE_FLAG_OPEN_REPARSE_POINT` on the main open: links would not be
  followed and the answer would be the link's own place. Then `GetFinalPathNameByHandleW` with
  `VOLUME_NAME_DOS | FILE_NAME_NORMALIZED`, retried with `VOLUME_NAME_GUID` on ERROR_PATH_NOT_FOUND (a
  volume with no DOS name). The buffer starts at 1024 and grows to the size returned, capped at 32768. The
  result is spelled `X:\…`, `\\server\share\…`, or verbatim `\\?\Volume{…}\…`.
- The nearest existing ancestor is found by opening, not by `Exists` (an ACL-hidden ancestor could hide a
  link): only ERROR_FILE_NOT_FOUND (2) and ERROR_PATH_NOT_FOUND (3) pop a name, any other error gives null.
  The names below it are appended as typed.
- Two guards added by the builder. (1) `MayExist` re-opens a
  "missing" entry with `FILE_FLAG_OPEN_REPARSE_POINT`: a dangling link has a directory entry but cannot be
  opened through, and writing through a dangling file link creates its target, so a dangling opaque leaf link
  (`repo\.mcp.json -> \\?\GLOBALROOT\??\C:\Users\me\x.json`) must stay unplaced, not be popped as missing and
  placed inside the repo. (2) The `\\?\` extended-length prefix on every open: without it `CreateFileW`
  stops at MAX_PATH and reports path-not-found for an existing long path, which would pop a real ancestor.
- The P/Invokes are `[LibraryImport]` (source-generated, AOT-clean). The generator rejects `Span<char>` and
  `ref char` for the buffer with SYSLIB1051, hence `char*` in a `fixed` block and `AllowUnsafeBlocks` in
  `Claustrum.Roles.csproj`. Linux AOT publish: 0 IL2026/IL3050.

**#101, an unreadable link is opaque, never a plain directory.** `ReadLink` makes a component opaque when
building its `FileSystemInfo`, reading `LinkTarget` or reading `Attributes` throws (`IOException`,
`UnauthorizedAccessException`, `ArgumentException`), or when `LinkTarget` is null while `Attributes` is
readable and carries `ReparsePoint`. ⚠ Trap, named `NoSuchEntry` in the code: a missing path reads
`(FileAttributes)(-1)`, every bit set, so `HasFlag(ReparsePoint)` is true for it. Test `-1` first, or every
not-yet-existing trailing component becomes opaque. On Windows an opaque component goes through OS
placement, so a directory reparse point that is not a link (a OneDrive Files-On-Demand placeholder,
dedup) resolves to its real path instead of being refused; off Windows, or if placement fails, it is
unresolved and refused. Measured on Linux (the builder's probe, 2026-10-13): a file under a mode-000
directory gives `LinkTarget == null` and `Attributes` throws `UnauthorizedAccessException`, so opaque and
refused; a readable symlink reads attributes 1040; a missing path reads -1.

**Unmeasured on Windows, all of it; the Windows CI leg decides.**
- That DOS mode spells a folder mount through the mount point.
- The error code a dangling `\??\Global\NoSuchDevice\…` link reports (2, 3 or other): all three end in null.
- That `Attributes` returns -1 (not throws) for a missing path on Windows. If it threw, every missing tail
  would become canonical and the 8.3 temp-path tests would break.
- The second, physical `..` walk on Windows calls `TryResolve` on the typed path, which `GetFullPath`s
  first, so for a typed path with `..` after an opaque link the OS reading is the lexical one. Sync builds
  its paths from the cwd plus fixed names, so this does not arise.
- Windows-only tests whose expectation changed: `AGlobalRootLinkTargetIsRefusedOnWindows` (a GLOBALROOT
  target the OS can place is now `unresolved == false`, still `Escapes`). It was stale at review time; the
  tester updates it in this batch.
- Container bind mounts (`\\?\ContainerMappedDirectories\<GUID>`): if the OS can spell neither a DOS nor a
  GUID name for the path, `canonicalRealPath` is null and the repo stays refused. Reasoned, not measured.

**Display of an unplaceable component (review, 2026-10-13).** When the OS cannot place an opaque component,
`Walk` returns its raw link target plus the rest (the typed path when no target is readable, #101): a refusal
line reads `path → real`, and the typed path on the right would claim the fence resolved it.

**Still out:** TOCTOU, and the typed-spelling limit for a path with no opaque component (see "Known limit:
Windows spelling" in the #95 section).

## UNC targets are refused without opening (2026-10-13, issue #105)

**The defect.** Since #100 the walk handed a target it could not place to `CreateFileW`, and the string walk
itself statted every component (`Directory.Exists`, `LinkTarget`, `Attributes`). Opening or statting a UNC path
authenticates to that host (NTLM) before the fence can say no: a committed link
(`CreateSymbolicLinkW` target `\\?\unc\attacker\share` or `\\?\GLOBALROOT\Device\Mup\attacker\share`) made the
victim's machine send a hash on `sync`. Refusing afterwards is too late; the fix is to never ask.

**The decision (architect, 2026-10-13): refuse on the string, before any call that touches the path.**
`SyncRoot.IsNetworkSpelled` is pure string logic over every spelling Windows resolves: `\\server\share`,
`\\?\UNC\`, `\\.\UNC\`, `\??\UNC\` in any letter case, `GLOBALROOT\Device\Mup` (also behind `Global\`,
`GLOBAL??\`, `??\`), `\Device\Mup`, plus `LanmanRedirector` and `WebDavRedirector` (builder's addition: the
same providers under other device names), and any other `\\` prefix that is not `\\?\` or `\\.\`. A bare `\\?`
or `\\.` is refused (fail closed). `\\?\C:\`, `\\.\pipe\x`, `\\?\Volume{GUID}\`, `\Windows\x` and relative
paths are not network: a pipe is a local object, and no link of ours is meant to reach one.

**Where it bites.** `Walk` checks every component path (`next`) before `ReadLink`, so a spliced target such as
`\\attacker\share\x` is never statted: the walk returns it as spelled with `unresolved` true, and `Escapes` is
true. For an opaque link the raw target has lost its first four characters, so the walk puts `\??\` back and
asks the same predicate before `PlaceByOs`, which therefore never reaches `WindowsFinalPath.TryResolve` for a
network target. `SyncRoot.OsPlacements` counts those calls: the test seam, via `InternalsVisibleTo` for
`Claustrum.Roles.Tests`. The refusal line shows the target as spelled.

**The one exception: the walk's own share.** A repo whose cwd is `\\srv\share\repo` must still sync, and a link
to `\\srv\share\other` is then a link on a share the process is already authenticated to. The walk takes the
share of the path it starts from (`ShareOf`, normalised to `\\server\share`, case-insensitive; the `\\?\UNC\`
spellings map to it) and allows a network path only on that share. A start path on a drive has no share, so every
network target is foreign. A `GLOBALROOT\Device\Mup` spelling has no share the code reads, so it is never excepted.
Staying on the share is not staying in the root: a target elsewhere on the same share is walked, then fails the
ordinary inside test.

**`--global`: decided, may not stat a foreign host, never refuses.** The static walk has no mode, so the one rule
runs under `--global` too: it does not stat a foreign network path (`Escapes` still returns false for an
unfenced root before any walk). The effect is display only: a `--global` root or agents directory linked to a
UNC share is written into as before (the OS follows the link on the write, the user's own setup, #95), and the
`global root ... → real` line and the `(resolved → ...)` annotation show the target as spelled instead of
walking inside the share. Authenticating to a host only to print where a file went is not worth it.

**Residuals, by reading.**
- A link whose reparse data is unreadable (`LinkTarget` null, opaque by #101) still goes to the OS: its target is
  unknown, and `git checkout` does not create one.
- An opaque link to a local volume (`\\?\Volume{GUID}\...`) is placed by opening the typed path, which follows
  any further link on that volume, including one to a UNC host. The string cannot see past the first opaque hop.
- `RoleLibrary.ReadLocal` used to call `File.Exists(path)` before the fence (#97), which follows a directory
  link in the middle of the path and would have opened a UNC host. Fixed in this issue: it builds
  `SyncRoot.Repo(cwd)` and calls `Escapes` first, one walk per override candidate.
  `HasLocalOverride` is fenced too: `Escapes` on `role.json`, `ROLE.md` and `parts/` before any
  `File.Exists`, `Directory.Exists` or `EnumerateFiles`; an escaping path answers true (an override exists, ignored
  under `--global`) and is never touched.
- Unmeasured on Windows: that `Directory.Exists` on a local component never reaches a link target, and that
  `ResolveLinkTarget(false)` does not open it. Superseded by the reparse-first order below.

**Reparse-first, and the shared probe (2026-10-13, found by the final-branch review).**
- **The walk statted a symlink-to-UNC before reading its target.** `ReadLink` ran `Directory.Exists(next)` (via
  `InfoOf`) and, for a null target, `Attributes` before the component's own target was known; the guards only saw
  a target once it had been spliced into the NEXT iteration. A following stat of a link to `\\attacker\share` can
  contact the host. Now `ReadLink` first does `new FileInfo(next).LinkTarget`: per the runtime source
  (`FileSystem.Windows.cs`, `GetImmediateLinkTarget`) that opens the entry with `FILE_FLAG_BACKUP_SEMANTICS |
  FILE_FLAG_OPEN_REPARSE_POINT` at desired access 0 and reads `FSCTL_GET_REPARSE_POINT`; it never traverses the
  link, and `isDirectory` only maps an error code, so a `FileInfo` is as good as a `DirectoryInfo` for it. The
  target, with `\??\` put back as the opaque guard does, goes through `IsForeignNetworkPath`; a foreign one makes
  the walk unresolved (`LinkRead.Foreign`) BEFORE any `Directory.Exists`, `Attributes`, `ResolveLinkTarget` or
  `PlaceByOs`. Only a component whose own target is not foreign, or that has none, is statted as before. The
  opaque branch's own guard moved into `ReadLink`. Linux: same calls, same results, different order.
  Residual unchanged: a link whose reparse data is unreadable has no readable target (`GetLinkTarget` swallows
  the error, so null) and still reaches `Attributes` and the OS placement. Unmeasured on Windows.
- **`SyncRoot.ProbeEscaping(path)` -> `EscapeVerdict`** (`Inside`, `Absent`, `Present`) is the one question a
  caller asks when it must stat a path to learn whether anything is there. Inside: stat as usual. Escaping and the
  walk unresolved, OS-placed (opaque), or a loop: `Present`, refuse, nothing statted. Escaping otherwise: stat
  only the fully RESOLVED real path (local by construction, a foreign host was already refused on its spelling):
  exists is `Present`, else `Absent`, unless the typed leaf is itself a link, read in the parent's resolved
  directory with `LinkTarget` (a dangling link out is `Present`). `Escapes` is unchanged and never stats.
  Users: `RoleLibrary.ReadLocal` and `HasLocalOverride` (#97, the regression above) and `CastStore` (#103 below).
- **`GLOBAL??` and `??` were compared case-sensitively** in `IsNetworkName` while the rest of the predicate was
  not: `\global??\unc\h\s` slipped through. Now `OrdinalIgnoreCase`.

## A cancel before Runner starts writes its receipt too (2026-10-13, issue #94)

A cancel (Ctrl-C, SIGTERM) that arrived before `Runner` was entered used to reach `RunCommand` as a bare
exit 130: no document under `--json`, no `result.json`, and a job already minted left `pending`. Three paths
in `DelegateEngine` each now catch `OperationCanceledException` when the token is cancelled and return
`Runner.RefuseAsync(job, role, RunStatus.Cancelled, ex.Message[, admission?.Reservation])`: the in-place
`max_parallel` slot wait; the isolated path's `BranchExistsAsync`, slot wait and `--branch` lock wait; and the
worktree add/checkout. It is the same funnel as the #20 timeout and the #63 refusals, so `run --json` prints
the document and exits 130 through `ExitCodeFor`, `coordinate` (CLI) sees it, the MCP `delegate` tool returns
the cancelled document, `job_result` cannot show a #94 receipt (`delegate_async` passes no cancellable
token), the reservation closes at $0, and the add's T1 undo leaves no worktree or branch. The in-place path mints a job for the
receipt exactly as its timeout branch does.

Measured by the builder with the real binary (SIGTERM 3 s in, slots held with `flock`, a sleeping
`post-checkout` hook for the add): in-place cap, isolated queued (the owner's case), cancel during
`worktree add`, and `--branch` lock held all exit 130 with a `cancelled` document on stdout and on disk,
`exit_code: -1`, `duration_seconds: 0`, no worktree, no `claustrum/<job>` branch. The recorded `error` is the
framework's `A task was canceled.` (the cancel arrives as `TaskCanceledException` from `Task.Delay` or
`WaitForExitAsync`). Only Runner's before-snapshot cancel records the exception text; a cancel while the
backend runs records an empty `error`, so human mode prints `error: A task was canceled.` after `status:
Cancelled (exit 130)` for a cancel before start and no error line for one while running. A cancel during `BranchExistsAsync` is too fast to provoke by hand, so
that catch is by reading.

- **Still open, by reading, not in #94's scope:** a plain failed `AddAsync` (`InvalidOperationException`) is
  rethrown with no receipt, so that job stays `pending`; `Runner.Validate` throwing inside
  `RunAsync(prepared, job, …)` for a caller that minted first likely does the same.
- **Closed since (issue #106, 2026-10-13):** the `--branch` free step no longer runs `git worktree remove`: it
  renames the worktree aside; see T1 "A cancel during the free" above.
- **Who sees the change.** MCP `delegate_async` and `coordinate` pass `CancellationToken.None`, so no cancel
  reaches the engine there. The synchronous MCP `delegate` now returns a cancelled `RunResult` instead of an
  exception. `RunCommand.Cancelled` is unchanged and still handles any other `OperationCanceledException`
  (for example from `coordinate`'s planning).

## Job machinery is fenced (2026-10-13, issue #104)

`git worktree add` (`.claustrum/worktrees/<job>`), the slot and branch-lock files (`.claustrum/locks/`) and
`coordinate`'s ignore probe (`.claustrum/worktrees/probe-*`) created directories and files with no check, so a
committed `.claustrum -> outside` put a checkout, the lock files and the probe outside the repo. The fence is
`SyncRoot.Repo(cwd).Escapes(path)`, as for `sync`.

- **Where.** `Claustrum.Roles` references Core, not the reverse, so the check lives in `src/Claustrum`:
  `DelegateEngine` (every door that reaches Core's worktree and gate: `run`, `delegate`, `delegate_async`,
  `coordinate`'s architect) and `ArchitectWorktree.MachineryIgnoresAsync`. Core only gained
  `RoleConcurrencyGate.LockDirectory/SlotPath`, so the engine checks the exact files `AcquireAsync` will open
  (every slot, and the branch lock's) rather than a copy of the naming.
- **When.** Before the first thing is created: the isolated path checks the job worktree, every slot file and
  the branch lock before even `BranchExistsAsync`; the `max_parallel 1` in-place path checks its one slot file
  before the wait; `coordinate` checks the probe before `CreateDirectory`. After `Runner.Validate`, so a blind-gate
  rejection stays an exception with nothing minted.
- **Re-checked after the waits (review, 2026-10-13).** A slot wait and a branch-lock wait can take minutes, and a
  link can appear meanwhile. `RoleConcurrencyGate.AcquireAsync` takes a `beforeCreate` callback, asked for the
  lock directory and for every slot file just before it is opened (each poll); the engine's callback throws and
  the wrapper turns it into the same refused receipt. The engine then asks about the job worktree once more after
  both waits and before admission (so no reservation to release), i.e. before `CheckOutBranchAsync`/`AddAsync`.
- **Root.** The cwd the run uses, never the git root (see "`sync` never writes outside its root"): over-refusing
  beats a stray write. The job directory under `~/.claustrum/jobs` is not in the repo and is not fenced.
- **What comes back.** A job is minted if the caller has none, and `Runner.RefuseAsync` writes a `failed`
  receipt whose `error` is `refused: <path> resolves outside the working directory (<real path>); …`. A failed
  status maps to exit 1, so `DelegateEngine` then throws `MachineryRefusedException` carrying the receipt:
  `RunCommand` prints it (the `--json` document stays) and exits 2; `ExceptionBoundary` maps it to 2 anywhere
  else; the MCP doors (`delegate`, `delegate_async`'s job, `coordinate`'s job) turn it back into the receipt
  document, as for every other refusal. `coordinate` itself refuses at planning with a `CliUsageException`, like
  every `ArchitectWorktree` refusal: exit 2, no job, so no receipt (the architect's own isolated run would hit
  the same fence if a link appeared in between).
- **`coordinate` planning (review, 2026-10-13).** `ArchitectWorktree` also fences `.claustrum/briefs/<probe>` and
  `.claustrum/locks/<probe>`, and refuses any symlink *tracked* under `.claustrum` — in HEAD (`git ls-tree -r -z HEAD`, which is what the
  worktree is cut from; an unborn branch has none) or the index (`git ls-files -s -z`), mode `120000`, filtered
  case-insensitively in code (not by pathspec, so `.Claustrum/` cannot slip past; review 2026-10-13: a `git rm`
  left uncommitted passed an index-only check and the link was still checked out). The advice is "`git rm` it and
  commit". It is a `CliUsageException` naming the paths: a committed
  `.claustrum/briefs/1-builder.md -> ~/.ssh/id_rsa` would be checked out into the architect's worktree and read
  or written by its harness. `coordinate --json` catches `MachineryRefusedException` from the run like `run`
  does: one `RunResult` document on stdout, exit 2.
- **Left alone.** `jobs clean` removes through `.claustrum/worktrees` and is not fenced here. An in-repo link
  (`.claustrum -> .state`) passes.
- **Windows.** Not run by the builder; the walk and the OS placement are the `sync` fence's.

## Casts are fenced like sync (2026-10-13, issues #103, #46, #67)

**#103.** `CastStore` was the last writer with no fence: a committed `.claustrum/casts/default.json ->
../../../../.bashrc` made `cast use mine` exit 0 and overwrite `~/.bashrc`, and a committed `.claustrum ->
outside` put every cast outside the repo. `Save`, `Load` and `ListNames` now call one private
`RequireInside(cwd, path, verb)`, which asks `SyncRoot.Repo(cwd).Escapes(path)` of the FULL path, leaf
included (the same rule as `RoleLibrary.ReadLocal` and `InitCommand`), before any read, write or
`Directory.CreateDirectory`. An escape throws `CastException`: `'<path>' resolves outside the working
directory (<real>); a cast is never <read|written|listed> through a link that leaves it`. That is the channel
every cast failure already uses: exit 2 on stderr through `ExceptionBoundary`, an `McpException` through
`McpExceptionBoundary` (`cast_list` is now guarded too, it was the one cast tool that was not). The fence root
is the cwd the caller uses, never the git root (the #95 review: a `.git`-less project under `git init ~`).
A cast reached through a link that stays inside the repo is read and written as before. Fence first (2026-10-13,
found by review): `Load` and `ListNames` used to stat (`File.Exists`, `Directory.Exists`) before the fence, and
`Exists`/`TryLoadDefault`, the default path of every `run`, had none. All four now ask `ProbeEscaping` before
any stat: `Present` throws the `CastException`, `Absent` (escaping, nothing at the real path) is "not found" or
"no casts", `Inside` is the old behaviour. `Save` keeps the plain `Escapes` refusal: it must never write out. Callers needing no change: `cast new`,
`create`, `use`, `show`, `list`, `questions` (its "existing casts" line), MCP `cast_create`, `run`/`delegate`
(`CastApplication`) and `coordinate`, since they all go through `CastStore`. Not done: the check and the
write are two steps (a race is out of scope, as for sync).

**#46.** `cast new` on end of input before the last question saves nothing and exits 2 (`cast not saved:
input ended before the answer to '<key>'`); `Console.ReadLine() ?? ""` used to save an all-null cast.

**#67.** `CastStore.Load` fills a missing `name` with the cast file's name and a missing `library` with the
version the binary ships (`AppServices.RoleLibrary.Version`, what `cast create` writes), so hand-written casts
keep loading and `cast show` prints real values. README's "a role set to `null` is not needed" now says what
MANUAL §8 always did: only the architect honours it; `run` and `delegate` do not enforce it.

## `sync` reads `claustrum.json` (2026-10-13, issue #53)

`sync` loaded no `Config`, so a synced `@builder` and a delegated `builder` could name different models.
`SyncCommand` now calls `Config.Load` (the layering `run` uses) and hands the result to each harness's
`Sync(..., config)`; `SyncSettings.Choose` (`src/Claustrum.Roles/Sync/`) decides per agent file. A null
config (every pre-#53 caller, and the tests that pass none) is the old hard-coded behaviour byte for byte.

- **The model.** `roles.<r>.model` if set, else the tier's class, chased through `models` as
  `Config.Resolve` does (`Config.ResolveModel` is public for it). The result is written only when its
  backend **is the harness** (`claude:` for a Claude file, `opencode:` for opencode, `copilot:`,
  `cursor:`). Any other backend cannot be expressed there (an `api:` alias in a Claude file, or the
  built-in `claude:opus` in an opencode file) and the old default stands: `opus`/`sonnet`/`haiku`, the two
  OpenRouter ids, `auto`, `inherit`. The fallback is for the **tier's own class**, not for what the
  override spelled. A tier class that is no alias and carries no `backend:` is also a fallback (`run` would
  hand it to Claude as a literal id; a typo in a local `role.json` must not become `model: frontier-codnig`).
  The built-in aliases are `claude:opus|sonnet|haiku`, i.e. exactly the old Claude map, so Claude output
  without a `claustrum.json` is unchanged.
- **Like `run`:** `roles.<r>.model` applies to every tier of the role, stubs included.
  **Unlike `run`:** `roles.<r>.effort` re-points the **base agent only**. A `-xhigh`/`-max` stub is named for
  its effort, and run applying the config effort to `--tier max` collapses the ladder; a stub keeps its tier's.
- **Deny.** Only opencode has a per-command deny syntax in agent files: the `permission.bash` block `run`
  writes (`OpencodeBackend.WriteBashRules`), as deny entries only, with no `"*": allow`, so it can never open
  bash for a role whose level closes it. The entries are **role.json's `deny` plus the config layer's**
  (review 2026-10-13: config-only left a synced agent running `git push` that `run` denies), so default opencode
  output **changes** for every role with a deny list; MANUAL §12 says so. Claude, Copilot and Cursor
  have none (`disallowedTools: Bash(git push *)` removes the whole tool, 2026-10-02); `--dry-run` says
  `claustrum.json deny (...) not rendered` once per role there. Not live-verified on opencode: no synced
  agent carrying `permission:` was loaded by a real opencode; the frontmatter field is in the 2026-09-18 list
  above, and the shape is `run`'s.
- **`roles.<r>.permission` is not applied** (a decision). It would change `tools`/`disallowedTools` (Claude) and
  `readonly` (Cursor) with the rungs' own rules; left for its own pass. `--dry-run` records `claustrum.json
  permission (...) not rendered` once per role (`SyncSettings.RecordUnrenderedPermission`), as it does for deny.
- **`--dry-run`** prints a `models` section: one line per agent file, `<harness> <agent>: model <m> — <reason>`
  (alias → `backend:id` and the layer that set it, or `default for class …`), stub lines only when the model
  differs from the base's. Not printed in write or `--check`.
- **`--global` uses the user layer only, never the cwd repo's `claustrum.json`.** The reason is #99's: a
  repo's configuration applies to that repo, and user-global agent files must not carry it. `Config.Load`
  takes a null cwd for it (no repo layer; the env layer only holds `defaults`, which sync never reads).
- A malformed `claustrum.json` or an alias cycle is now a `sync` error (exit 2), where sync never read it.
  The cycle was first caught partway, after earlier files were written (review 2026-10-13): `SyncSettings.ValidateModels`
  now resolves every model spec of the target roles and tiers right after `Config.Load`, before any harness runs.
- **`init` loads the config too** (review 2026-10-13: it called `.Sync(cwd)` with none, so `init` and `sync` wrote
  different files). It loads and validates before its first write (exit 2, nothing created), and reloads after it
  writes a fresh `claustrum.json` so that file's aliases apply to the harnesses it syncs.

Not done: `backends.<b>.injection` (the issue's last paragraph), which is another builder's file.

## opencode: a variant is opt-in (2026-10-13, issue #35)

Option (c) of #35. A `#<variant>` rides only when the **model spec itself carries one**
(`openrouter/deepseek/deepseek-v4-pro#xhigh` in an alias or a `roles.<r>.model`); a tier's effort is never
turned into one. Tiers affect opencode only through the model choice, as a hand-maintained opencode ladder
(`-pro` changing only `model`) already does.

- **Run:** `OpencodeBackend` passes `ResolvedRole.Model` to `--model` as is; `ModelSpec` appended `#<effort>`.
  The measurement behind it is the 2026-09-22 one in "The opencode and api backends, validated against real
  endpoints" item 11: `#max` on `deepseek-v4-flash` is refused client-side, 0.7 s, $0 (`Variant unavailable`).
  So `builder-max` on the default `cheap-coding` alias now sends no variant. **Not re-run against a live
  opencode** (no key here): that the run then succeeds rests on the 2026-09-22 receipt that `…flash` with no
  `#` and with `#high` were accepted by every paid run in that pass.
- **Sync:** `OpencodeSync.BuildAgentFrontmatter` splits the resolved model at `#` and writes `variant:` only
  then. The default ids carry none, so a default-config opencode agent has no `variant:` line (it had
  `variant: high|xhigh|max` before). The `-xhigh`/`-max` stubs differ from the base only in prose there, as
  on Copilot and Cursor; `sameModel` is true for them unless a `code-reviewer`-style class step lands on
  another id.
- Not done: a per-model tier-to-variant table (a), or a catalogue query (b).

## `withoutTools` is honoured at every rung (2026-10-13, issue #45)

`ClaudeSync.ToolsFor` read `DroppedTools` on the edit rungs only. Now every rung removes a dropped tool from
`tools` and lists it under `disallowedTools` (`readonly` and `shell` included; before, a local
`{"withoutTools":["Bash"]}` on `ui-reviewer` changed nothing), and `extra` (role.json `tools`) and the
appended `Agent` are filtered by it, so a tool is never both granted and denied (`withoutTools:["Agent"]` on
the builder gave `tools: …, Agent` and `disallowedTools: Agent`). Both lists are de-duplicated: a dropped
`Agent` on a role that delegates to no one is denied by the rung and by the role. No shipped role's output
changes (the goldens are untouched). Review 2026-10-13: on the edit rungs a role whose `tools` named `Agent`
without `mayDelegate` still got the rung's `Agent` deny beside the grant; the deny now goes when `extra` grants
`Agent`, as the `shell` rung already did.

## A primary role (2026-10-13, issue #85)

`role.json` takes `"primary": true` (default false; `RoleDefinition.Primary`). It is a scalar, so a
`.claustrum/roles/<role>/role.json` override sets it through the existing deep merge, with no merge-table
entry of its own. The architect sets it; `roles show` prints `primary: True` only then.

| Harness | What a primary role needs | Rendered |
|---|---|---|
| opencode | `mode: all` (primary and spawnable) instead of `subagent`; stubs follow the base role | yes |
| Claude Code | **nothing.** Any agent file runs as the main thread with `claude --agent <name>` or the `agent` setting; the ability to spawn comes from `Agent` in `tools`, which a role with `mayDelegate` already has (code.claude.com/docs/en/sub-agents, read 2026-10-13) | no |
| Copilot | **nothing.** `copilot --agent <name>` selects any agent; the accepted fields are `name, description, model, tools, infer, skills` (NOTES.md "The copilot backend, validated against a real install") and none says primary | no |
| Cursor | **nothing.** Subagent fields are `name, description, model, readonly, is_background`; the main agent is Cursor's own (NOTES.md "CursorSync") | no |

Goldens: only `tests/golden/claude/` exists, and no Claude byte changes, so none is re-recorded.

## The api backend gets AGENTS.md and CLAUDE.md inlined; `backends.<name>.injection` is removed (2026-10-13, issues #55, #56)

**#56.** `backends.<name>.injection` was parsed, merged and shown by `backends doctor`, and nothing read it.
It is gone from `BackendConfig`, `Config`'s merge (and its origin entry) and the doctor output. v0.1.0 is not
released, so no one depends on it. A config that still carries the key loads: `ClaustrumJsonContext` ignores
unmapped members, the same rule that lets a `$schema` through (`ConfigTests`).

**#55.** `## House rules` says "read `AGENTS.md` and `CLAUDE.md`"; the api backend has no tools, so the model
could not. `RoleRenderer.Render` now calls `ApiHouseRules.Compose` when `harness == "api"` and the cwd is known
(`cwd` is null for the library-alone render, which keeps the read instruction). Every other harness renders
byte-identically; `ApiHouseRulesTests` pins that against an empty cwd.

- **Where.** In the system prompt, inside `## House rules`, so it is the last thing in it and does not move
  `## Report format`, which `ComposeSystemBody` still splits off the role body before house rules are appended.
  The read instruction becomes "The repository's rules follow; they are law", then one `###` section per file.
- **The cwd the render got.** `DelegateEngine.Prepare` renders with `request.Cwd`, the directory the caller named,
  not the git root (#49 proposes the root); an isolated run re-reads from its worktree (see "Isolated runs inline the branch's rules" below).
- **Safety.** The content goes to a third party. A file is read only if `SyncRoot.Repo(cwd).Escapes(path)` is
  false, the fence `sync` and the role overrides use (#95, #97). A refused file is replaced by one line that says
  it resolves outside the working directory, without the real path; the real path is in the receipt warning
  (`AGENTS.md not inlined: <link> resolves outside the working directory (<real path>)`).
- **Reviewed 2026-10-13: the fence is checked on the opened handle.** Two findings. (1) An in-cwd link passed the
  path fence: a fork PR commits `AGENTS.md -> .git/config`, which holds `GITHUB_TOKEN` under `actions/checkout`, and
  it went to OpenRouter in the system prompt. (2) The path check and `File.OpenRead` were two steps; measured, 230
  of 3000 renders read a secret swapped in between. Now the string fence stays as a cheap pre-filter (it keeps a
  clearly outside or network path from being opened at all), the file is opened, and its real path must lie under the
  fence root and be a regular file named `*.md` with no `.git` component below the root (case-insensitive on Windows;
  how the open proves it: "How the handle is judged"). The same rule holds for a plain file and a link,
  so nothing depends on a "is it a link" read that could itself be raced. Where the path cannot be determined,
  nothing is inlined and the receipt says so (fail closed).
- **How the handle is judged (reworked twice, 2026-10-14: #110, then the review of 727ff74).** Windows:
  `GetFinalPathNameByHandleW` with the DOS name, stripped of `\\?\` like `WindowsFinalPath`; the root is spelled by
  `WindowsFinalPath.TryResolve`, so both sides are the OS's (measured against the earlier race). An isolated run's root is fixed from the
  main checkout, not from the worktree path ("Isolated runs inline the branch's rules" below).
  **Unix: the file is opened by a no-follow walk and nothing is compared afterwards.**
  - **What failed (measured 2026-10-14).** #110 replaced `/proc/self/fd` with an identity check: `SyncRoot.Resolve`,
    open, `stat(real)` (which follows links) compared by `(dev, ino)` with `fstat`, `Resolve` again. A blind review ran a
    `renameat2(RENAME_EXCHANGE)` loop flipping `AGENTS.md` between a regular file and a link to `~/.ssh/id_rsa`:
    **the secret was inlined in about 19% of 1.3M renders** (the parent, which read the handle's path, leaked 0). The
    five separate path reads (`Resolve`, open, `stat`, `Resolve`, the string rules) can each see a different state, and
    "Residual, theoretical: win four timed swaps" was wrong: an exchange is one atomic rename, so the window needs no luck.
  - **The walk.** `ApiHouseRules.Open` takes `SyncRoot.Resolve(path)` once, applies the string rules to it (inside
    the root, ends in `.md`, no `.git` component via `PlainFile.IsGitDirName`), then `PlainFile.OpenNoFollowUnder`
    opens `/` and walks every name of the root's real path and then of the components below it, each with
    `openat(dirfd, name, <search-only> | O_NOFOLLOW | O_CLOEXEC | O_DIRECTORY)`, the leaf `O_RDONLY | O_NOFOLLOW |
    O_CLOEXEC | O_NONBLOCK` instead (a FIFO must not block). A link at ANY component is ELOOP (FreeBSD: EMLINK) or
    ENOTDIR: a refusal. The leaf fd is `fstat`-ed regular
    (`SystemNative_FStat`, as before) and the bytes are read from that fd. By construction the fd is the file a
    link-free walk from the root reaches; what `Resolve` said only decides which names to walk, so a stale or raced
    `Resolve` can make the walk refuse but cannot make it follow a link. **The root is walked too (review
    2026-10-14, HIGH).** 0c8c914 opened the root by path (`open(rootRealPath)`) on the premise that it is the cwd's real
    path, outside the attacker's write scope. False for an isolated run: its root is `<cwd>/.claustrum/worktrees/<job>`,
    INSIDE the directory a coordinate run's sandboxed writer can modify. Measured: a `RENAME_EXCHANGE` flipper swapping
    `job` (or `.claustrum`, or `worktrees`) with a link to the outside leaked in **33,272 of 116,173 renders (29%)**; with the
    link already in place `Resolve` returned the outside directory as the root and it was inlined without a word. Now
    only `/` is opened plainly and every ancestor is `O_NOFOLLOW`; after the fix 0 leaks in 10 s per variant (about
    62k, 76k and 59k renders) and the static link inlines nothing. No second `Resolve`, no identity
    compare, so `IsSameFile` and the `SystemNative_Stat` import are gone. Not `fcntl(F_GETPATH)` (variadic, and on
    Apple arm64 variadic arguments go on the stack where a `LibraryImport` cannot put them); `openat` is variadic
    too but is called with no mode, like `open` (no `O_CREAT`), which is safe.
  - **Search-only directory opens (review 2026-10-14, LOW).** Ancestors and intermediates were `O_RDONLY | O_DIRECTORY`,
    so a directory with mode 0311 (search, no read) failed where a path open worked. They are now opened search-only:
    Linux `O_PATH` = `1 << 21` = `0x200000` (`asm-generic/fcntl.h`; `arch/arm64/include/uapi/asm/fcntl.h` defines only
    `O_DIRECTORY`/`O_NOFOLLOW`/`O_DIRECT`/`O_LARGEFILE` and includes the generic one, so x64 and arm64 agree; an `O_PATH`
    dirfd is a valid `openat` base, and `O_PATH | O_NOFOLLOW | O_DIRECTORY` on a link is refused, seen in the flipper runs below); FreeBSD
    `O_SEARCH` = `O_EXEC` = `0x00040000` (`sys/sys/fcntl.h`; **not run**). macOS defines `O_SEARCH` = `O_EXEC | O_DIRECTORY`,
    `O_EXEC` = `0x40000000` (xnu `bsd/sys/fcntl.h`), but it is **left at `O_RDONLY`**: gnulib documents that macOS's
    O_SEARCH may demand read permission anyway, and no macOS host was available to see that `openat` accepts such a fd; a
    0311 directory still fails there. The leaf stays `O_RDONLY`.
  - **Flag values (from the headers, per OS; Linux per arch).** `O_DIRECTORY`, `O_NOFOLLOW`, `O_CLOEXEC`, `O_NONBLOCK`:
    Linux x64 `0x10000 / 0x20000 / 0x80000 / 0x800` (`asm-generic/fcntl.h`); **Linux arm64 `0x4000 / 0x8000 /
    0x80000 / 0x800`: arm64 keeps the 32-bit ARM `O_DIRECTORY` and `O_NOFOLLOW` (`arch/arm64/include/uapi/asm/fcntl.h`), they are NOT the
    generic ones**; macOS `0x100000 / 0x100 / 0x1000000 / 0x4` (xnu `bsd/sys/fcntl.h`); FreeBSD `0x20000 / 0x100 /
    0x100000 / 0x4` (`sys/sys/fcntl.h`). Any other Linux arch: no walk, nothing inlined (fail closed, `Unverifiable`).
  - **Hard links (same review).** A hard link is a regular `*.md` inside the cwd with the inode of `.git/config` (or
    of any file the user owns on that filesystem), and no path check can see it. A file with `st_nlink > 1` is not inlined: the receipt says `has other hard links` and the heading `(not inlined: it has
    other hard links)`. A count that cannot be read (no `statx`, seccomp EPERM, the mode cross-check failed), a Linux arch
    whose flags are unknown, and a path whose real path could not be determined are a different refusal,
    `PlainFile.Unverifiable`, heading `(not inlined: it could not be checked on this system)` (they used to be reported as
    hard links, or as "not a Markdown file inside the working directory", about a plain file; review 2026-10-14). The cost is that a deliberately hard-linked rules file is not inlined either (fails closed;
    symlinks to an inside `.md` still are). The runtime's `FileStatus` has no nlink, so per OS, read off the opened fd and
    cross-checked (the type bits at the struct's own `st_mode` offset must say regular, else the layout is wrong: refuse):
    Linux `statx(fd, "", AT_EMPTY_PATH 0x1000, STATX_NLINK 0x4, buf)`, glibc 2.28+, layout arch-independent
    (`linux/stat.h`: `stx_mask` u32 at 0, `stx_nlink` u32 at 16, `stx_mode` u16 at 28; a missing symbol or a cleared
    `STATX_NLINK` bit is a refusal); macOS `fstat` with the 64-bit-inode `struct stat` (`__DARWIN_STRUCT_STAT64`: `st_dev` int32
    at 0, `st_mode` u16 at 4, `st_nlink` u16 at 6) through the symbol `fstat$INODE64` on x64, where the plain `fstat` is the
    32-bit-inode layout kept for old binaries, and plain `fstat` on arm64, which has only the 64-bit one; FreeBSD 12+
    `fstat` (`st_dev` u64 at 0, `st_ino` u64 at 8, `st_nlink` u64 at 16, `st_mode` u16 at 24; `sys/sys/stat.h`); Windows
    `GetFileInformationByHandle`, `nNumberOfLinks` (u32 at 40) over 1.
  - **Verified (Linux x64).** Plain file and link to an inside `.md` inlined; links to `.git/config`, to an outside file,
    a hard link to `.git/config`, a hard link to an inside file and a FIFO refused; the `RENAME_EXCHANGE` flipper against
    `Compose` for 30 s (432129 renders, 14.3M exchanges, 17837 inlined the regular file) and against
    `OpenNoFollowUnder` alone for 30 s (1.68M opens, 2.01M link refusals): **0 leaks**. The macOS and FreeBSD values are from the
    headers, **not run** (CI has a macOS leg for build and tests, but nothing there exercises a hostile swap).
    After the root walk (same day): reviewer's layout, three flippers, 10 s each, 0 leaks in ~197k renders; leaf and
    intermediate flippers 10 s each, 0 leaks in ~139k; a mode 0311 `docs` behind `AGENTS.md -> docs/rules.md` inlined.
    The P/Invokes are AOT-clean (`LibraryImport`; the linux-x64 publish has no IL2026/IL3050).
- **Isolated runs inline the branch's rules (2026-10-13, review finding 4).** `Prepare` renders with `request.Cwd`, the
  main checkout, so an isolated api run (`--branch`, or `max_parallel >= 2`) used to get the working copy's rules, not
  those of the branch it ran on. Once the worktree exists, `DelegateEngine.RunIsolatedAsync` calls
  `RoleRenderer.WithRulesFrom(role, worktree.Path, new RulesAnchor(request.Cwd, job.Id))`, which keeps the rendered prompt up to `## House rules` (role
  overrides still from `request.Cwd`, the appendix intact) and re-composes only the rules from the worktree, fenced by
  `SyncRoot.Repo(worktree.Path)`: a link in the worktree that leaves it is refused. It also replaces the render warnings,
  all of which come from `ApiHouseRules`, so the receipt names the worktree's files. Chosen over a second
  `Render(…, rulesCwd)` because that would re-resolve the role and lose the appendix; in-place runs and the other
  harnesses never reach it and are byte-identical. **Anchored (review 2026-10-14, reworked the same day).** The expected root is
  `SyncRoot.Resolve(JobWorktree.PathFor(SyncRoot.Resolve(request.Cwd), job))`, that is resolved through links that stay inside the
  repository (`.claustrum -> .cache/claustrum` is accepted by #104, and the first version, which demanded the literal
  `<repo>/.claustrum/worktrees/<job>`, inlined nothing for it under the misleading "outside the repository's
  .claustrum/worktrees": 0 of 2 files inlined, now 2 of 2). Two checks, each with its own words: the expected root must not
  escape the repository (`SyncRoot.Repo(request.Cwd).Escapes`: a static link out is refused, `(not inlined: the job's worktree
  directory resolves outside the repository)`), and `Resolve(worktree.Path)` must equal it (`(not inlined: the worktree path is
  not the job's worktree)`). One warning names where each resolved. The walk from `/` runs over the expected root, a path with
  no link in it, so a swap after the checks is a refusal from the walk, never a read. Smoke (AOT, a fake `curl` keeping the request
  body, `run code-reviewer --backend api --branch feature/x`): a plain repo inlines both files, `.claustrum -> .cache/claustrum` inlines
  both (baseline: neither), `.claustrum -> <outside>` is refused earlier by #104's check, and a `post-checkout` hook that swaps the job
  directory for a link to a directory holding a `LEAK` AGENTS.md gives 0 leaks and the `outside the repository` warning.
  **Windows (review 2026-10-14, MEDIUM, not run on Windows).** `OpenAndJudge` used to judge the handle against
  `OpenedFilePath.RootSpelling(fence)`, `WindowsFinalPath.TryResolve` of the typed worktree path computed at judge time, which
  follows a junction swapped in at `<job>`: the check was then the handle against itself. Now the root is
  `TryResolve(<main checkout's real path>)` plus the expected root's relative part below it (the plain
  `.claustrum\worktrees\<job>` where it cannot be cut), fixed in `ApiHouseRules.Anchor` before any file is opened and passed
  down, so a junction at any name below the main checkout puts the handle's final path elsewhere: a refusal. A spelling that cannot
  be computed is `Unverifiable` (fail closed). An in-place run keeps `RootSpelling(fence)`, now computed once before the two
  files instead of once per file.
- **Cap.** 32 KiB per file. One byte past the cap is read to tell "exactly at the cap" from "over"; the cut backs
  off continuation bytes so it never splits a character, the text ends `[truncated: the first N of M bytes of
  NAME are shown]`, and the receipt says `NAME inlined truncated to N of M bytes`.
- **Missing or unreadable.** An absent file is one heading line (`### CLAUDE.md (not present in the working
  directory)`) and no warning. A file that exists but cannot be read (permissions, I/O) is replaced by a line
  and warned about.
- **Receipt plumbing.** `RenderedRole.Warnings` -> `ResolvedRole.Warnings` (`Config.Resolve`) -> `Runner.RunCoreAsync`
  puts them in front of `RunOptions.PreRunWarnings`, so they reach `result.json` through the one `FinishAsync`
  funnel. A refusal that returns before Runner is entered (`Runner.RefuseAsync`, no options) carries none.
- **Blind roles.** `code-reviewer` is blind and lists `api`. `Runner.EnsureBlindGate` reads the brief only
  (`ValidatedBrief`), never `ResolvedRole.SystemPrompt`, so a repo whose `AGENTS.md` has a `## Context` heading
  does not trip it and the blind gate is unaffected (`RunnerTests`). Nothing from the inlined files reaches the brief.
- **Not done.** The `{{house_rules}}` template token still expands the plain shared text for every harness; no
  role uses it today, and `ComposeSystemBody` is the one place the section is placed.
- **A FIFO named `AGENTS.md`, and the Windows spellings of `.git` (2026-10-13, found by review).** `File.Exists` is
  true for a FIFO, so `File.OpenRead` blocked in open(2) before the handle checks ran. `PlainFile.OpenRead` (now in `Claustrum.Core/IO`, see "A pipe, socket or device in place of a repo file") opens
  `O_RDONLY|O_NONBLOCK|O_CLOEXEC` (Linux `0x800|0x80000`, macOS `0x4|0x1000000`, FreeBSD `0x4|0x100000`; Windows keeps
  `File.OpenRead`, a pipe cannot sit in its filesystem), then refuses a handle that does not seek: the heading says
  `not a regular file` and the receipt names it. `Unfit` treats a segment as `.git` via `PlainFile.IsGitDirName`
  (Windows: `.git.`, `.git `, `GIT~N`). Case is ignored on every OS, a deviation toward strict: macOS volumes are
  usually case-insensitive. macOS flag values are from the headers, **not run on a Mac**.

## A pipe, socket or device in place of a repo file (2026-10-13 and 2026-10-14, blind reviews of #55/#97)
- **The hang.** `PlainFile` first guarded only AGENTS.md, role overrides and casts. The review found every `run`
  still hung, for every backend, when a TRACKED file was replaced by a FIFO: `git status` reports it ` M` and
  `WorktreeSnapshot.HashWorktreeFile` (`File.Exists`, `File.OpenRead`) blocked in open(2), called from `Runner`
  before each run. `PlainFile` therefore moved to `src/Claustrum.Core/IO/` (Core is below Roles; `Core.csproj` now
  sets `AllowUnsafeBlocks` for its `LibraryImport`). `HashWorktreeFile` uses it, and a refusal is *unhashable*
  (null), the same outcome as a locked file (NOTES "Worktree snapshot: an unreadable file is unhashable").
- **`claustrum.json` too.** `IPlatform.ReadRegularFileText` (`RealPlatform` calls `PlainFile`; no default body since 2026-10-14) is what `Config.ReadDocument` calls for both layers; a refusal is a
  `ConfigException`. `IPlatform.ReadAllText` is unchanged.
- **Left alone on purpose.** `--brief-file`, `--file` and `cast create --answers` take a path the user typed on
  the command line, and `<(cmd)` / `/dev/stdin` are pipes: refusing non-seekable input there would break a
  legitimate way to feed them. They block only if the user names a FIFO nobody writes to.
  Job-directory files are Claustrum's own. `git status`/`git diff HEAD` returned promptly with a tracked FIFO
  (smoke on Linux, git 2.x); the snapshot's mtime/size scan only stats.
- **`sync` and `init`.** `PlainFile.TryReadAllText` is the read for every in-repo file they open. `SyncWriter` and
  `McpConfigSync` put a non-regular target in `Refused` (value = the reason; `--force` does not change it, a write
  to a FIFO would block as well), `SyncManifestStore.Read` does the same for the manifest (so `Update` skips it),
  and `SyncCommand.ExistingContent` just has no old text to diff. `init` prints `refused (<reason>)` for
  `.gitignore` and `AGENTS.md` and exits 2; `claustrum.json` is covered by `Config` above. The `refused` header of
  `sync` still says "resolves outside the repo": the listed `path → not a regular file ...` line carries the real
  reason, and the header is pinned by `SyncLinkedDirectoryEndToEndTests`.
- **A socket.** open(2) on a Unix socket fails with ENXIO (Linux, macOS, FreeBSD) or EOPNOTSUPP (macOS 102,
  FreeBSD 45) before `CanSeek` is reached; both now take the same `not a regular file` refusal as a FIFO.
- **`.git` on Windows.** `IsGitDirName` cuts a segment at the first `:` before trimming dots and spaces, so
  `.git::$INDEX_ALLOCATION` (CVE-2019-1352) counts. Plausible on NTFS, **not run on Windows**.

### Third pass, 2026-10-14 (found by review; every item reproduced)
- **A device passed `CanSeek`.** A tracked link to `/dev/zero` hung the snapshot hash, and `claustrum.json ->
  /dev/zero` made `sync` throw OOM. `PlainFile` now asks the OPENED handle for its type, never a path. .NET 10 has
  no public API for it (measured: `File.GetAttributes(SafeFileHandle)` answers `Normal` for /dev/zero, a FIFO and a
  file alike; `GetUnixFileMode` is permissions only; libc's `struct stat` differs per OS and arch). So
  `PlainFile.IsRegular` calls the runtime's own shim `SystemNative_FStat` in `libSystem.Native` (statically linked into
  a NativeAOT binary, found next to the runtime under JIT), whose `FileStatus` is the same on every OS: `Mode` is the
  int32 at offset 4 and `(Mode & 0xF000) == 0x8000` is a regular file. Only that field is read, from a 256-byte
  buffer, so a later field added to the struct cannot matter. A missing library or entry point, or a non-zero return,
  is "not regular": it fails closed. Measured on Linux x64 (JIT and AOT); macOS and FreeBSD use the same shim, **not run
  on a Mac**.
- **Defence in depth: `TryReadAllText` stops at 8 MiB** (`PlainFile.MaxTextBytes`) with `not a regular file or too
  large (over 8 MiB)`, so a device the type check misses cannot exhaust memory. Windows has no fstat here and relies
  on the cap alone.
- **A tracked link is hashed as its target string** (what git stores), never followed: `HashWorktreeFile` checks
  `FileInfo.LinkTarget` first. A dangling link is hashable that way too.
- **Writes get the same door.** `PlainFile.TryOpenWrite` (and `TryWriteAllText` over it) opens
  `O_WRONLY|O_NONBLOCK|O_CLOEXEC` with no `O_CREAT`: a FIFO with no reader fails ENXIO and one with a reader, a socket
  or a device fails the fstat, all refused before a byte is written; then `SetLength(0)` (create) or a seek to the end
  (append). In place, so the mode is kept and a read-only directory with a writable file still works (#84): temp +
  rename was rejected for that reason. A missing file is created first by .NET with `FileMode.CreateNew` (O_EXCL, so a
  FIFO or a link is never opened by it), because `open(2)`'s creation mode is variadic and Apple arm64 passes
  variadics on the stack (see "How the handle is judged"): umask applies as for `File.WriteAllText`. Used by
  `CastStore.Save`, `SyncWriter`, `McpConfigSync`, `SyncManifestStore.Update` (which also re-checks `Refused` after
  its re-read) and init's `claustrum.json`, `.gitignore` and `AGENTS.md` writes (all `Append`, so a file that appeared
  since the check is never truncated). The check-then-write gap closes because the check is on the write handle. A
  dangling link at a write target now throws instead of creating its target (the CreateNew EEXIST is followed by an
  ENOENT open); every such path is fenced by `SyncRoot` first.
- **A directory at a write target (2026-10-14, tester).** `TryOpenWrite` threw `IOException` ("already exists": the
  CreateNew probe's catch filter passed only a file or a link) or, once past it, `UnauthorizedAccessException` (EISDIR).
  A directory is now a refusal (`not a regular file …`, ordinary path through `OpenRegular`; on Windows a `Directory.Exists`
  check before the `FileStream`): `mkdir .gitignore && claustrum init` prints `.gitignore: refused (…)`, exit 2.
  `init`'s `claustrum.json` presence check reads the existing file through `PlainFile.OpenRead`, so a FIFO there is
  `claustrum.json: refused (…)` (exit 2) with or without a git root, not `already present` (a git root loaded it, and
  refused it, earlier). An unreadable one (`chmod 000`, 2026-10-14, #112) is the same refusal: `PlainFile` throws
  `UnauthorizedAccessException`, which `init`'s presence check turns into `claustrum.json: refused (cannot be read: <reason>)`
  (exit 2) when no git root loaded it, and `Config.ReadDocument` into a `ConfigException` `'<path>': cannot be read: <reason>`
  (exit 2, names the file) when one did; before, the git-root case fell through to the generic `error:` (exit 1) too.
- **`backends doctor --probe`** reads the repo MCP configs through `TryReadAllText` and prints `present, not a
  regular file`. `init`'s summary line says `refused (outside the repo, or a pipe, socket or device)`.
- **MCP `files`** are read through `ReadRegularFileText` (`RunRequest.AttachmentsMustBeRegular`, set by
  `ClaustrumTools.BuildRequest`); `run --file` keeps the plain read.
- **One FIFO no longer blanks the diff.** `git diff HEAD -- <fifo>` exits 128 `cannot hash` for the whole command (the
  name list still works). `BuildDiffAsync` leaves out entries whose file exists but cannot be hashed (a locked file
  too: its diff is lost, its `changed_files` entry stays) and falls back to path by path if git still fails;
  `BranchDeltaAsync` retries the diff with `:(exclude,literal)<path>` for those paths and keeps the names it had.
- **Left alone:** job-directory files and the `.git` file of Claustrum's own worktrees (written by Claustrum, never
  by a repo), the copilot login file under the home directory, and the command-line paths above.

## A cancel during `worktree add` and a closed terminal (2026-10-14, issues #108, #111, #113)

- **#108: the add's undo deletes the directory git never registered.** A SIGINT 1.0-1.2 s into `git worktree add` on a 50k-file
  repo (T1 above, found by the #106 smoke test) left an empty `.claustrum/worktrees/<job>` that `worktree remove -f -f` calls
  "not a working tree", so `UndoAddAsync` reported it and left it. After the remove (and `ReleaseDeadEntryAsync`) it now calls
  `TryDeleteUnregisteredAsync`, which `Directory.Delete(recursive)`s the path when ALL hold: this add created it (since the review
  below, `TryAddAsync` makes the directory itself, exclusively, so every directory the undo meets is ours); its parent is
  this repository's jobs directory (typed spelling or git's realpath, `JobsDirectoriesAsync`) and it has a name; it is not a
  link itself; `git worktree list --porcelain` has no entry at either spelling (a list that fails keeps it). The role never ran
  there, so it holds nothing. The delete never follows a link inside it: `Directory.Delete` removes a symlink, and on Windows a
  junction, as the entry itself (by .NET's source; **not run on Windows**). A failed delete, or a listed one, is named in the
  `left behind:` text with git's reason and `not deleted: <why>`.
  - **Two existing tests moved.** `JobWorktreeUndoTests` had a post-checkout hook delete `.git` and exit 1, which made
    `remove -f -f` fail and (after the entry's release) left the directory, asserted as "left behind". It is now deleted, so
    both cases assert the directory gone and no `left behind`.
  - **`jobs clean` gets nothing new, on purpose.** Cancel, timeout and failure all reach the undo. What is left is a hard
    kill (SIGKILL, power loss) of the add, and there `jobs clean` could not act anyway: that job has a directory and no
    `result.json`, so `IsFinished` is false and it is skipped (R3's gate, which exists so a live worktree is never taken for
    a finished one). Loosening it for an empty directory would put a running add at risk; the by-hand fix is `rmdir`.
  - **Known gap: an admin entry without a `gitdir` file.** git creates `.git/worktrees/<name>` (locked `initializing`)
    before it writes `gitdir`; killed in between, the entry is not listed and `FindAdmin` cannot name it. The directory is
    deleted now, the stray entry stays until someone deletes it by hand (corrected 2026-10-14: the first text said `git worktree
    prune`, which skips a locked entry, and git writes `locked` before it creates the directory). Not reproduced (no way to time the kill).
- **#111: SIGHUP takes the first-signal cancel path.** `CancelSignalHandler` registers `PosixSignal.SIGHUP` beside SIGTERM, so
  a closed terminal gives the `cancelled` receipt, the backend's tree killed and exit 130 (a function of the status, as for
  SIGTERM). ~~A second SIGHUP of any kind is the runtime's default, exit 129, no receipt~~ (wrong, see the review below: SIGHUP
  never forces). The first signal's stderr
  line is now written in a `try/catch IOException`: with the terminal gone the write fails, and an exception on that thread
  would end the process before the receipt. `FreeGitAsync` treats a git exit 129 as an interrupted free like 130/131/143
  (git shares the process group, so the terminal's SIGHUP kills it too). ⚠ A shell that exits sends SIGHUP to its jobs as the
  kernel does to the foreground group, so a run can see two (the review below). `nohup` ignores SIGHUP, and .NET keeps
  an inherited ignore (the `&` job note under #88), so a run under `nohup` never sees one.
  - **Windows.** .NET's `PosixSignalRegistration` maps `SIGHUP` to `CTRL_CLOSE_EVENT` (runtime source,
    `PosixSignalRegistration.Windows.cs`), so the registration is made there too, unguarded. As with SIGTERM, the process ends
    once the handler returns, so the cancel had no window to kill the backend and write the receipt (review below: the handler
    now waits for it), **not run on Windows**.
- **#113: the second-signal hint is the caller's.** `CancelSignalHandler(forcedExit)` completes "press Ctrl-C again to …"
  (and "send SIGxxx again to …", now naming the signal it received). `run` and `coordinate` keep `exit without a receipt`;
  `jobs clean` says `stop now; a free in flight is left for the next jobs clean`: it writes no receipt.

### Found by review, 2026-10-14: SIGHUP never forces, a signalled backend is a cancel, console writes are best-effort

A blind review ran the built binary in a pty under `bash -i` and with group signals (`kill -- -<pgid>`).

- **SIGHUP is never the forcing signal.** Closing a terminal delivers TWO SIGHUPs 0.3 ms apart (the shell's hangup handler, then
  the kernel's to the foreground group); the second one was "the second signal" and ended the run with no receipt in 3 of 4 pty
  trials. Now `CancelSignalHandler.OnHangup` sets `context.Cancel = true` on every SIGHUP and cancels only when it is the first
  signal of any kind; only a later SIGINT, SIGQUIT or SIGTERM (a deliberate second press) forces. The first-signal hint for a
  SIGHUP says `send SIGTERM or press Ctrl-C again`. Smoke (AOT, pty, `bash -i`, `claustrum run builder --brief x --json` in the
  foreground, the master closed once the fake's `partial.txt` appears): baseline 0 of 4 left a receipt (killed by SIGHUP within
  ~20 ms), now 4 of 4 `cancelled`, exit 130; the same 4 of 4 with `--stream` (a fake that keeps printing) in the foreground and as a
  background `&` job.
- **A backend killed by the terminal's signal before the token is cancelled is still a cancel.** The backend shares the process
  group, so a group SIGHUP/SIGINT can kill it before the handler (on the ThreadPool) cancels the token; `WaitForExitAsync` then
  completes normally with exit 128+signal and the run was `failed` (the review: `failed`, exit 1, 4 of 4). `SignalExit`
  (`Core/Process`): on Unix an exit of 129, 130, 131 or 143 waits up to 1 s for the token (`CancelArrivesAsync`); cancelled in time,
  `ProcessRunner` reports `Cancelled`, else it stays `Failed` (a backend someone else killed). The same check follows every `git`/`gh`
  call made under a run's token (since the round below it lives in `CommandProcess`, not in `TryAddAsync` alone): a cancelled
  token throws, and `worktree add`'s undo runs. ⚠ This machine did not reproduce
  the race with `kill -HUP -- -<pgid>` on baseline (8 of 8 cancelled, the handler won), so the grace path was exercised by killing
  ONLY the backend with SIGHUP and sending the cancel 0.4 s later: baseline `failed`, now `cancelled`, exit 130; with no cancel at
  all it is `failed` after 1.04 s, as before. A backend that legitimately exits 129-131/143 pays that 1 s once.
- **Console writes after a hangup throw EIO, so they are best-effort.** `--stream`'s echo ran `Console.Error.WriteLine` on
  `OutputDataReceived`'s thread (the IOException is unhandled there: SIGABRT, no receipt); the final `--json` document,
  `PrintHuman`, coordinate's equivalents and `jobs clean`'s lines threw too (and `jobs clean`'s catch then reported a free that
  had succeeded as failed). `SafeConsole` (`Cli/`) swallows `IOException`; the echo callback IS `SafeConsole.Error`, so nothing
  throws on the reader thread, and every line on those paths goes through it. `result.json` is written before any of them and the
  exit code is a function of the status, so a cancel is still 130.
- **The Windows console close waits for the receipt (not run on Windows).** `CTRL_CLOSE_EVENT` ends the process when the handler
  returns, so on Windows only, a SIGHUP's handler blocks up to 4 s (`closeWait`; Windows allows about 5) on
  `CancelSignalHandler.Settled()`, which `run` and `coordinate` call once the engine has returned (the receipt is written) or has
  been cancelled, and `jobs clean` after its loop. Dispose sets it too.
- **The job directory is made exclusively by Claustrum.** The #108 `madeByThisAdd` check (`Path.Exists` before git) left a window
  in which another process could create `<path>` with content and the undo would delete it. `CreateExclusively` creates a
  `.trash-<job>-<hex>` sibling and `Directory.Move`s it onto the job's path: that throws when the target exists (measured on
  Linux: an empty directory, a full one, a file, a link and a dangling link all refuse), so success proves we made it, and the add
  is refused before git runs otherwise. The `.trash-` name makes `jobs clean`'s sweep delete a staging directory a kill left
  (empty: nothing to release). Git accepts an existing empty directory (git 2.56, `-b` and the `--branch` form); when the add then
  fails git leaves it and the undo deletes it. Smoke: the `-b` add, `--branch side` and a refused `--branch master` behave and
  leave no directory on refusal; a group SIGHUP (3 of 3) and SIGINT (3 of 3) during a slow post-checkout hook, and a group SIGHUP
  with `--branch side` (3 of 3), give `cancelled`, exit 130, no directory, no branch. On Windows `Directory.Move` onto an existing
  directory fails too and git takes an empty one: **not run there**. The residual is the microseconds between .NET's exists-check
  and rename(2), which can replace a directory someone made EMPTY in that gap: it holds nothing.

### Found by review, 2026-10-14 (round 4): every child under the run's token, the exception boundary, a second Windows close

- **Other git calls died of the same group signal.** The reclassification above covered the backend and `worktree add` only. Forced
  race (a `git` wrapper on PATH that `exec`s `sleep 5` inside the targeted subcommand, the wrapper killed with SIGHUP, claustrum
  sent SIGHUP 50 ms or 400 ms later; baseline built from 5f0a14e): the before-snapshot `git status` (exit 129) fell back to
  `FileScan`, `DiffAsync` then threw on mismatched kinds, and the run was `failed`, exit 1, 4 of 4; the isolated `-b` add's
  `rev-parse --verify HEAD` (129) was "no commit to branch from", rethrown, **no receipt**, job pending, 4 of 4. Now the check is in
  ONE place, `CommandProcess.RunAsync`: a child that exits 129/130/131/143 (Unix only) under a token that `CanBeCanceled` waits
  `SignalExit.CancelArrivesAsync` (the same 1 s grace) and, when the cancel arrives, `ThrowIfCancellationRequested()`, so every git
  or gh call under a run's token is covered and `TryAddAsync`'s own copy is gone. Same smoke after: `cancelled`, exit 130, a
  receipt, 6 of 6 for `status` (50 and 400 ms, 3 each) and 6 of 6 for the `-b` add. With no cancel the call returns the exit code as
  before, 1.09 s later (the grace): `FreeGitAsync` still maps it to `WorktreeInterruptedException`, and the `status` fallback is
  unchanged (a before-snapshot that dies of a signal nobody cancelled is still `failed`, as it was). Cost: a git call that
  exits 129 on its own (git's usage error) under a cancellable token waits that second once.
- **The exception boundary wrote unguarded.** `ExceptionBoundary.Handle` and `Program.cs`'s parse-error lines used
  `Console.Error.WriteLine`; an exception after the terminal was gone threw EIO inside the catch (SIGABRT). Both go through
  `SafeConsole.Error` now.
- **A Windows console close after an earlier signal did not wait.** `OnHangup` returned before `settled.Wait` when the
  compare-exchange failed, so a close after a Ctrl-C or SIGTERM ended the process unreceipted. Now every SIGHUP waits on `settled`
  (4 s) on Windows; only the first still cancels and writes the hint. **Not run on Windows.**

## A claude role gets the repo's MCP servers, not the operator's (2026-10-15, issue #128)

- **Measured.** `claude -p` without `--strict-mcp-config` loaded every user-level MCP server of the operator (on the
  owner's machine: Gmail, Microsoft 365, Supermetrics, Ryanair, Desktop Commander and a dozen plugin servers). A one-word
  haiku prompt in a temp repo: **41,348** cache-creation tokens by default, **29,523** with `--strict-mcp-config`: ~12k extra
  tokens on every turn of every claude role, and personal connectors reachable from headless runs (Shell and Full leave MCP
  tools open on purpose).
- **Now.** Every claude run gets `--strict-mcp-config`; with the working directory's `.mcp.json` (the worktree for an isolated
  run) it also gets `--mcp-config <job>/mcp.json`, a COPY of the file made after it was judged, so the bytes checked are the
  bytes loaded. Refused, with a warning on the receipt and no servers: a FIFO/device/socket (`PlainFile`), a file that does
  not parse, a link that leaves the working directory. Links are walked by hand on the raw text: a `..` in a link is refused
  (a resolved path would collapse `sub/../x` before the directory link `sub` was looked at), every hop must stay under the
  cwd, no directory below it on the way may be a link, and an absolute target spelled through a link to the cwd is refused
  too (the safe side). Hard links are not judged: unlike the api backend's inlining, nothing here is put in a prompt.
- **Opt back in:** `roles.<role>.user_mcp: true`, in the USER config or as the role library's own default (`userMcp` in `role.json`; true
  for ui-reviewer and demo-author since the #127 final review, whose browser servers are user or built-in config). Then `--strict-mcp-config`
  is not passed and claude loads what it did before (user servers plus the project's `.mcp.json`). A repo's `claustrum.json` and a repo's
  `.claustrum/roles/<role>/role.json` cannot set it: see "Final review of #127", finding 7. Record: `backend.json` gets `mcp_servers` (`["user"]` when opted in);
  `system.md` is the prompt claude receives, so it is not touched. `request.json` is unchanged.
- **opencode (checked 2026-10-15 on 2.0.12, no model call):** no clean equivalent. The global `~/.config/opencode` config is
  merged into every run, `OPENCODE_CONFIG_CONTENT` (which Claustrum already sets) is merged on top and cannot remove a
  server, and the only switches found in the binary (`OPENCODE_CONFIG_PROJECT_DISABLE`, `OPENCODE_DISABLE_PROJECT_CONFIG`)
  turn off the PROJECT config, the opposite of what is wanted. Naming the global servers with `enabled: false` would mean
  reading and guessing at the user's config; moving `XDG_CONFIG_HOME` would take the auth with it. Left as it is.
- **Not measured:** `--strict-mcp-config` with no `--mcp-config` at all (a repo with no `.mcp.json`) was exercised against a
  fake `claude` only, never the real binary, since that needs a model call.

## Live sessions (2026-10-15, issue #124)

Stage 1 of #124: a claude role talks with its human. The file contract (`conversation.jsonl`, `inbox/`, `live.json`) is
`Core/Live/ConversationEntry|InboxMessage|LiveState`; the engine is `LiveSession` (`Core/Live`), driven by `ProcessRunner`
through `IProcessLive`; claude's wire format is `ClaudeLiveProtocol`; `Runner` switches it on.

- **Probes, claude 2.1.300.** (1) The architect's, 2026-10-15: with `--input-format stream-json --output-format stream-json
  --verbose` and stdin kept open, the process stays alive after every `result` event; a `{"type":"user","message":{"role":"user",
  "content":[{"type":"text","text":"…"}]}}` line starts the next turn of the same conversation; closing stdin ends the process with
  exit 0; each `result`'s `total_cost_usd` is the session's RUNNING total (turn 1 $0.2037, turn 2 $0.2278), so the last one is
  the bill. (2) Mine, haiku, `--strict-mcp-config`, $0.0066: "ls, then `sleep 20`", and "stop and say hi" written to stdin the moment
  the `sleep` tool_use appeared (4.6 s). **A message sent mid-turn is neither an interrupt nor dropped**: the `sleep` ran to
  its end (tool_result at 25.0 s), the model then answered the new message INSIDE the same turn ("Hi! I stopped after the `ls`
  and the 20-second sleep…", 27.5 s), and the stream carried ONE `result` (`num_turns` 3) for both. So Claustrum writes a human
  message, and the timeout warning, to stdin at once whether or not the role is mid-turn; claude queues it to its next
  tool-result boundary. There is no queue of our own, and a mid-turn message does not make an extra `result`.
- **Turn detection.** On every `result` event the turn's text is its `result` field (`ClaudeBackend.FinalMessage`, so an error
  result's `errors`/`subtype` fallbacks apply). A `claustrum-report` fence in it (`ReportExtractor`, any status but Missing) means
  the role is done: the text is a `Message`, `live.json` goes to `done`, stdin is closed, claude exits 0. Anything else is a
  `Question` (from `Role`), `live.json` goes to `waiting_for_input` with `question_seq`, and the session waits for the inbox. A
  result with `is_error` or an `error_*` subtype ends the session (a `Notice` with the error): no human reply continues it.
- **Inbox.** Polled every 500 ms, `*.json` oldest first by file name, ordinal. A message that arrives while a question is open
  is a `Reply` and closes it; otherwise a `Message`; either is sent as the next user turn, and its file is deleted only after it
  is recorded and queued (a crash between the two repeats it, never loses it). An unreadable file is discarded with a `Notice`.
  **The read never blocks the pump** (review of #124, F2): files are read and parsed before `gate` is taken and deleted after
  it is released, through `PlainFile` (a FIFO or device is refused, not opened), a link is refused, and over 1 MiB (`jobs say`'s
  own cap) is refused; each refusal deletes the file and records a `Notice` with the reason. The inbox DIRECTORY is fenced too (#127
  final review, finding 5). The writes the session does
  under `gate` (`conversation.jsonl`, `live.json`) stay there on purpose: they keep entries in `seq` order, and the job
  directory is one Claustrum created, so nothing foreign can be named there.
  All conversation writes are single-write appends of one JSON line; `live.json` is written through `AtomicFile` (a temp file renamed over
  the old one, POSIX-semantics rename on Windows: #127 final review, finding 6; it was a plain Move retried 5 times). A job directory that
  stops taking writes costs the record, never the run: the session swallows IO errors, because a throw on the pump thread would end the process.
- **The clock.** `ProcessRunner` no longer owns a bare `CancelAfter`: `PausableDeadline` is that deadline with `Pause`/`Resume`
  and `Active` (running time so far). The session pauses it when a question opens and resumes it on the reply, the no-answer
  notice or the end; a run that never goes live never pauses, so non-live timeouts are as before. Measured with a fake claude
  (`--timeout 3`, reply window 5 s): the job waited 5 s, then finished `success`. The concurrency slot is not touched: the
  runner call stays in flight, so a waiting role keeps its slot (the owner's decision).
- **No answer (until 2026-12-28; now "A question nobody answers" below).** After `ReplyTimeoutSeconds` (default 1800) the session records a `Notice` and sends "No answer arrived within
  <n> minutes." plus the rule below. With 0 it never publishes `waiting_for_input`: the `Question` is recorded and "No human is
  available to answer now." plus the same rule goes out at once. **The rule, one for both (stage 3 review F4, 2026-10-15):** "If the
  decision is one you can make, make it, record it in open_decisions and continue; if it is the human's, stop with status needs_input
  and put your questions in the report." It replaced "Decide yourself…", which contradicted the report text's "stop with needs_input".
- **Blind roles can only tell** (owner's decision, #124 comment). A report-less turn of a blind role is a `Message`, never a
  `Question`, answered at once with the fixed `Notice` "This role cannot ask questions: the review is blind…". It never waits.
  **Blind roles receive no human text** (review of #124, F1): a message in a blind job's inbox is deleted and recorded as the
  `Notice` "A message for this blind role was not delivered…", never sent and never resetting the one-automatic-answer flag,
  because it could carry the rationale the blind gate withholds. The front doors refuse such a message first; this is the
  engine's own line.
- **Timeout warning.** Once, when `Active` reaches 85% of the limit (the pause-adjusted clock), a `Notice` "About <m> minutes
  remain…" goes out as a user turn, the same way as any message. It never fires while waiting (the clock is stopped); a run
  with no timeout never gets one. This is what stops a timed-out job losing its report (job 20261015-170331-5531b2a9).
- **Guards the brief did not list.** (a) **One automatic answer per human exchange.** A role that was told "no human" / "blind" /
  "no answer" and ends another turn without a report ends the session (`Message`, `done`): otherwise a role that never writes the
  fence, with reply window 0, would be re-prompted until the budget ran out. A human message clears the flag. (b) **Nothing is
  written after the end.** Once the report is seen, messages still queued are dropped: a line written ahead of the close would
  start a turn after the report and make the last `result` the wrong one. A message that crossed the report on the wire can still
  do that; `ClaudeBackend.ParseStream` then keeps the turn that carries the report as `final_message` (cost and usage stay the last
  `result`'s). **A delivered report is the outcome:** once its turn is recorded (`IProcessLive.ReportDelivered`), a timeout or a
  cancel that stops the process afterwards is not reported as one, and the exit code of the child we killed reads 0 (seen once:
  status `timeout`, report `ok`); a Ctrl-C before the report still cancels. (c) **Live needs a report.** `Runner` goes live only for a role with `HasReport` and a backend with a
  `LiveProtocol` (claude, and opencode since stage 3a); without a fence there is no way to end a conversation. (d) **The trailer.** The report trailer says
  "a reply without it is rejected", which would stop any role from asking, so a live run gets its own: a turn without the block
  is taken as a question; a blind role keeps the old one and is told it cannot ask.
- **The receipt.** `RunResult.Conversation` is `{path, entries}`, not the entries: the last one repeats `final_message` and most
  live jobs never ask anything. It is set for every ending, a killed or timed-out job included; null for a non-live run, which
  otherwise differs from before only by that explicit `"conversation": null`.
- **Not measured.** The engine was exercised end to end against a fake `claude` script (reply, no human, paused clock, blind,
  warning, cancel while waiting, report on turn 1, mid-turn message); never through a real multi-turn Claustrum job, which needs
  paid calls. The "few milliseconds" window that stood here (a message sent just before a `result` is read still counted as mid-turn)
  is closed by `--replay-user-messages`: NOTES.md "Final review of #127", finding 4.
- **Owner identity.** `live.json` carries `owner_pid` and `owner_started_at`; `LiveState.IsOwnerAlive()` says the pid is gone or
  now another process (start time more than 5 s apart). A session killed without reaching its end leaves `running` behind, and
  this is how a front door tells that from a live job. No owner recorded, or a process that cannot be inspected, counts alive.
- **Front-door rules** (stage 1b). `run` mints its own job dir on a live terminal so `follow` can read it while the job runs; the
  claude-only gate is a capability check on the backend's live protocol, not a name; a **stale question** rule: an answer
  still unconsumed in `inbox/` hides the open question (it is answered, the session has not read it yet); and blind roles receive no human text.

## A question nobody answers (2026-12-28)

The owner saw builders asking on a job board while the Claude session coordinating them never relayed a question. By reading the code,
not from those jobs' logs: `claustrum run` in an agent's shell (no terminal) and MCP `delegate` run live with reply timeout 0, and the
live trailer still said "this is a live session with the human who started you … ask your question". The role asked, `LiveSession`
replied `NoHumanNotice` at once, the role decided and finished, and the receipt was a plain `success`. The question was in
`conversation.jsonl` only, which a board reads and a host does not.

- **An unanswered question ends the job `needs_input`** (owner, same day: "it must not answer *no human available*; when an answer is
  needed, the builder's recommendation is not always right"). At timeout 0 and when a window passes, `LiveSession.StopOnQuestion` records a
  notice, sends the role nothing and closes the session; `Runner.ReadAsked` turns the turn's text into `questions[0]`. This replaces the
  "No answer." rule of 2026-10-15 above: any automatic reply, however worded, let the role go on with its own pick.
- **The cost, accepted:** a role that merely forgets its report used to be nudged into writing it and now stops too. The two cannot be told
  apart, and only one of the mistakes is silent.
- **A tree keeps its open questions** (blind review of this change): an architect that stopped to escalate a child's question used to get
  that child cancelled by the settle, so the answer had nowhere to go. `TreeSettler.Settle` and the hosts' root watch now stop a waiting
  child on its question (`InboxMessage.Stop`), kill its backend if it lingers 5 s, and cancel only the rest; a cancelled or crashed `coordinate` still cancels everything.
- **Known limit:** at reply timeout 0 an architect that ends a turn with a progress message is stopped, and children still working are
  cancelled (listed in `warnings`). The role text forbids it; how often a real model does it is not measured. MCP `coordinate` has a window.
- **At timeout 0 the job stops on the next inbox tick, not in the turn's own callback**, so a `jobs say` already accepted is the answer.
- **An unparsable or cut-off report that says `needs_input`** is a question too (its whole message), where it used to end `success`.
- **Known limit:** a run with no live session (`--no-live`, a backend without one) whose role asks in prose with no report at all still ends
  `success` with `report_status` `missing`: nothing there tells a question from a forgotten report.
- **Reply timeout 0 gets the batch trailer plus `CannotAskTrailer`**, so a role normally stops by itself with structured questions; the
  roles' report text keys on its first sentence.
- **The reply timeout without a terminal stays 0.** Waiting 1800 s would hang a blocking host that cannot answer until the call returns.
- **A question `jobs answer` leaves out** is handed back as still open, no longer as "decide it yourself".
- **The architect still answers its children first** (owner, #124), narrowed to what the brief, the code or its design settles. Prose:
  nothing enforces it, and its effect on real models is not measured.

## Detached hosts and tree routing (2026-10-15, issue #124 stage 2)

Owner's decision, 2026-10-15: in a `coordinate` tree the architect answers its children first. A child's question makes its
`claustrum run` return early (`needs_input`, exit 7, the question and the job id) while the child's session stays alive; the architect
replies with `jobs reply`, or escalates by ending its own turn with the question, which reaches the human through coordinate's front door.

- **Why a detached host.** A live claude session's stdin pipe belongs to the process that spawned `claude` and cannot be handed to
  another one (no fd passing through the job directory; the inbox is a file contract between *Claustrum* processes, and the session
  that reads it is the one holding the pipe). A `run` that returns early while its child keeps waiting would end that process and
  take the pipe with it. So a child that may outlive its `run` call is hosted from the start in a process that does not: `run
  --detach` mints the job and starts `claustrum jobs host <id>` (hidden), which runs the job to its receipt; a tree's `run` is
  `--detach` followed by a wait. Nothing about the session changed: `LiveSession`, the inbox and `live.json` are stage 1's, with the
  host as the owner (`owner_pid` is the host's, so `jobs wait`'s abandoned check follows it).
- **What the host runs.** `host-request.json` is the `DelegateRequest` as `run` parsed it, *before* `Prepare` added its warnings; the
  host calls `Prepare` again and then the same `DelegateEngine.RunAsync(prepared, job, token)` an in-process run does, so the slot,
  the worktree, the budget admission and Runner are not reimplemented. The alternative, serialising the `PreparedDelegation` (the
  resolved role, `RunOptions`, the tree), would freeze exactly what the parent resolved but puts a dozen more types in a JSON
  context; the cost of preparing twice is a `claustrum.json` edited in the milliseconds between, which then fails the host's
  `Prepare`, and a Prepare that fails in the host becomes a `failed` receipt (a placeholder role names it), never a job left `pending`.
  `request.json` is still Runner's and keeps its meaning. The parent validates (`DelegateEngine.Validate`) before it mints, so a
  refusal leaves nothing behind, as for `run` today.
- **Detached, not just backgrounded.** `Process.Start` with all three streams redirected, the parent closes its stdin end and drops the
  other two at once (the host's stdout and stderr are pipes nobody holds; .NET ignores SIGPIPE, `SafeConsole` swallows the rest); the
  host's first act is `setsid()` on Unix (a session of its own: no controlling terminal, so no hangup, and a terminal's Ctrl-C goes to
  the foreground group it is no longer in) and replacing `Console.Out`/`Error` with `host.log`. Windows gets `CreateNoWindow` (a console
  of its own that is never shown, so the parent's Ctrl-C and console close never reach it). `posix_spawn(POSIX_SPAWN_SETSID)` with file
  actions was the alternative: no window between fork and `setsid`, but libc struct sizes and `O_*` constants per platform, unmeasurable
  here for macOS. Measured 2026-10-15: after `run` exited the host was `PPID 1`, `SID == PID`, no tty.
- **Cancel is a marker, not a signal.** `jobs cancel <id>` writes `<job>/cancel`; the host polls it every 250 ms and cancels the run's
  token, which ends the job `cancelled` with its receipt, as Ctrl-C does. The brief said "signals the host": a Windows process with
  no console cannot be sent Ctrl-C, SIGTERM cannot be caught there, and a file works the same on both systems and cannot hit a reused
  pid. The host still handles SIGTERM/SIGHUP (the same `CancelSignalHandler`), so `kill <host pid>` also cancels.
- **Hosts are found by `host.json`.** The launching process writes the host's pid and start time right after `Start`; `LiveJob.IsAbandoned`
  reads it when there is no `live.json` yet (a host queued for a slot, or a job that is not live), so a host that dies before its session
  starts is abandoned, not waited on for ever. Measured: `kill -9` on a host under a waiting `run` gave exit 6 within a poll.
  `ProcessIdentity` is `LiveState.IsOwnerAlive`'s pid + start-time check, shared.
- **The wait is `jobs wait`'s.** `LiveWait.UntilAsync` is that loop extracted (`jobs wait`, a tree's `run` and `jobs reply` all use it);
  `reply` passes the question its `say` answered so a `live.json` still showing it open is not read as a new one. A waiter's first
  Ctrl-C/SIGTERM/SIGHUP cancels the job through its host and waits for the receipt (`run` owns the job until it returns; a killed Bash
  tool must not leave a paid child running), exit 130. A job with no host is left alone.
- **Exit 7 is a return, not a status.** `ExitCodes.NeedsInput`. Abandoned stays 6 for `run` in a tree: no receipt is invented for a
  host that died.
- **Not hosted, on purpose.** A blind role never asks, so it runs in-process as before; `--stream` needs the process in the room, so a
  tree's `--stream` run stays in-process with the TTY rule's reply timeout (0 without a terminal: the child stops on a question at once);
  `--no-live` and a backend with no live protocol are not live, so there is nothing to return early for.
- **Routing needs a live architect** (review of #124 stage 2, F2). A child returns early with exit 7 only when its tree says the architect
  can answer: `coordinate` sets `CLAUSTRUM_ARCHITECT_LIVE` next to `CLAUSTRUM_PARENT_JOB` (`1` when its prepared run is live and its role has
  a report, `0` otherwise), and `LiveRun.ArchitectLive` reads exactly `1`. The child never infers it from the tree id: a tree id exported by
  hand, `coordinate --no-live` and an architect on a backend without a live protocol route nothing, and the child runs in-process as
  before with reply timeout 0 (since 2026-12-28 it stops on a question at once), terminal or not, unless `--reply-timeout` says
  otherwise. Like the tree id the variable is not forwarded by a member (`EnvAllowList`, also under `env_passthrough: "all"`).
- **A host watches its tree's root** (F1). `coordinate` records its process in `owner.json` (pid and start time, first thing in
  `CoordinateEngine.RunAsync`, so both doors do it); a host whose environment carries `CLAUSTRUM_PARENT_JOB` reads it at start and checks
  every 3 s (the first check at once) that the root's `result.json` is absent and that process alive (`ProcessIdentity`). A tree id that
  names no job, or a job with no `owner.json` (an id exported by hand), is not a root, and nothing is cancelled for it. When the root is
  gone the host queues the Notice "The coordinate job that started this one has ended; this job was cancelled." as a `notice` inbox
  message (the session appends it and sends the role nothing: only the session owns `seq`), waits up to 3 s for it to be consumed, then
  cancels the run's token, so the job ends `cancelled` with its receipt. Measured with a fake claude, `kill -9` on a coordinate with a
  child waiting: Notice at +0.4 s, receipt at +1 s, no host left.
- **`coordinate` settles its children** (F1, the other end). When the architect's run returns, whatever its status, `coordinate` finds the
  detached jobs of its tree in the store (the `tree` field of `host.json`, written by the launcher from its own `CLAUSTRUM_PARENT_JOB`;
  never from memory) that have no receipt and a live host, writes their `cancel` marker and lists each in the returned receipt's
  `warnings`. It does not wait for their receipts, and the warnings ride the returned result only, as the ledger's do: `result.json`
  was written by Runner before this runs.
- **Also from that review.** (F3) A machinery refusal in the host writes a `refused` marker in the job directory *before* its receipt, so
  the waiter that finds the receipt already finds it and exits 2 as in-process. (F4) Under `--json` a tree's `run` and `jobs reply` print
  exactly one document: needs_input, the RunResult, or a RunResult synthesized for a job whose own never comes (abandoned: `failed`, exit
  6; unreadable `result.json`: `failed`, exit 1; Ctrl-C that could not write the cancel marker: `cancelled`, exit 130). (F5) `host.json`,
  `host-request.json` and `owner.json` are written temp-file-then-rename. (F6) `JobDirectory.IsJobId` (`^[0-9]{8}-[0-9]{6}-[0-9a-f]{8}\z`,
  ASCII classes, no `IgnoreCase`) gates every job id a user types, before any `Path.Combine`: on Windows `C:x` replaces the store root.
  Exit 2; MCP `job_status`/`job_result` answer "not found".
- **Known limits.** (1) `--file <(cmd)` is read by the host after `run` exited, so it fails there. (2) A waiting child holds its slot and
  its budget reservation, as the owner decided; measured 2026-10-15, a sibling `run` in the same tree was refused with "nothing left …
  while 1 running job(s) hold $4.96". (3) Windows: the host start, `CreateNoWindow` and the marker poll are written to the documented
  behaviour and **not measured on Windows**; a parent in a job object that kills its children on close takes the host too (no
  `CREATE_BREAKAWAY_FROM_JOB`). (4) The root watch is a poll: a host lives up to ~3 s past its root, and a root pruned from the store by
  `jobs.keep_last` is judged by its cached owner alone. (5) A child started in the instant between `JobDirectory.Create` and the
  `host.json` write is not found by `coordinate`'s sweep; its own watch is what stops it.
- **Measured by hand, fake claude, no paid call.** `run --detach` (human and `--json`), `jobs wait`, `jobs cancel` (waiting and done
  job), a tree's `run` → 7 → `jobs reply` → 7 → `jobs reply --json` → 0 (`live.json` `reply_timeout_seconds` 1800, an isolated builder
  under a cast with `max_parallel` 2 and a ledger entry), SIGTERM on a waiting `run` (130, `cancelled`), `kill -9` on a host (6).

## Live sessions on opencode (2026-10-15, issue #124 stage 3a)

An opencode role talks with its human the way a claude one does (stage 1), without `opencode serve`: **one process per turn, the
session resumed.** `opencode run` exits at the end of a turn, so the next turn is another `opencode run --session <id> … "<message>"`
and the continuity lives in opencode's session. The issue's plan (attach `run` to an `opencode serve` server and post into the
session) is not needed, and a server is a process to start, find and stop; this is a few lines of argv. Everything in "Live
sessions" holds unchanged for it (the paused clock, reply timeout and notices, blind tell-only, the conversation log, `live.json` and
its owner, tree routing and a hosted child, cancel); only the two places that were claude's wire format differ.

- **Probes, opencode 2.0.12, `opencode/deepseek-v4.1-flash-free`, 2026-10-15.** (1) Turn 1 `run --standalone --format json --auto`
  gives a `sessionID` on every event; turn 2 with `--session <id>` answers from turn 1's context ("You asked me to reply with exactly the
  word pong"), 2.4 s per turn, and `session export` reports the session's running total, so the existing #125 before/after arithmetic
  is the bill. (2) **A message that starts with `-` is read as a flag**: `run … --session <id> "- say OK"` printed opencode's help and
  exited 0, which the engine would have taken for the role's question. `--` before the message fixes it, so a live run passes it on
  every turn, the first included (`OpencodeBackend.Build`, `run.Live`); a non-live run's argv is byte-identical to before. (3) Not
  measured: whether a resumed turn without `--agent`/`--model` would keep the first turn's. They are repeated on purpose: the agent
  carries the permission policy and the report-format prompt, and `OPENCODE_CONFIG_CONTENT` is per process, so dropping them could
  run turn 2 as opencode's default agent. (4) `opencode models` hangs on this machine, with and without `--standalone`: the free model
  id came from a direct `run`.
- **The two shapes.** `ILiveProtocol` is now a marker with two sub-interfaces. `IStreamLiveProtocol` is stage 1's (claude:
  `EncodeUserMessage`, `ReadTurnEnd`). `IResumeLiveProtocol` has one method, `ReadTurn(stdout, stderr, exit)`, which returns the turn's
  text, whether the backend failed it, and the session id to resume (`LiveTurn.SessionId`). `OpencodeLiveProtocol` is `Parse` on one
  turn's output, with one addition: a turn that exits clean but prints no text is an error, because there is nothing to answer.
  `IBackend.LiveProtocol` is still the one gate (`DelegateEngine`, `Runner`, the TTY rule and the MCP defaults all ask it), so opencode
  is offered live wherever claude is.
- **One state machine.** `LiveSession` keeps `EndTurn`, the inbox, the clock and the notices; a per-turn session differs in `Send`
  (the message is queued for the next process, not written to stdin), in who calls `EndTurn` (`TurnEnded`, when the process has
  exited, instead of a stdout line) and in three members `IProcessLive` gained: `PerTurn`, `TurnEnded` and `NextTurnAsync`.
  `NextTurnAsync` waits until the role is to go on (state running, no turn in flight, something queued) and returns the next
  `ProcessSpec`, or null once the session is done. A question closes the gate (state `waiting_for_input`), a reply, the no-answer notice
  or a notice from `EndTurn` opens it. `Runner` supplies the process as `backend.Build(run with { Brief = message, ResumeSession = id })`:
  turn 1 is exactly today's argv (plus `--`), turn n the same argv with `--session` and the message, so the permission policy, model and
  agent are always the first turn's. Specs it builds are collected so their temp files are deleted with the first one's.
- **`ProcessRunner` loops over processes.** The logs, the buffers and the clock outlive the process: `stdout.log` and `stderr.log`
  are opened once and every turn appends, so `jobs follow` and `--stream` read one continuous file; the `PausableDeadline` is created at
  the first process and shared, so `--timeout` counts running time across turns and not the waiting. A cancel or a timeout while a
  turn runs kills it as before; **while waiting between turns there is no process to kill**, the loop just ends. `ProcessOutcome` keeps
  `Stdout`/`Stderr` for the whole run and gains `LastTurn`; the code path for a stream session or a plain run is the same loop with
  one iteration.
- **What the receipt says.** `final_message` is the last turn's text (`Runner` parses `LastTurn` for it): parsing every turn run
  together would put the question and the report in one string. Cost and usage are the whole session's: `parsed.SessionId` is the one
  the turns shared, and the post-run export gives the total (`after − before` for a `--resume` run, as in #125). A cancel while waiting
  leaves the pending question as `final_message`. If the export fails, the fallback sums step costs and, for several turns, finds
  more than one open final step and falls to "cost unknown, charged the cap" (the safe side, never under-billing).
- **A message that arrives mid-turn waits for the turn's end** (claude takes it mid-turn: a stdin line). It is recorded at once as a
  `Message`, queued, and sent as the next turn. If that turn ends in a question, the queued message is taken as its answer: no
  `waiting_for_input`, the next turn starts at once. If the turn ends in the report, the message was never read: the job ends and a
  `Notice` ("A message sent while the role was working was not delivered…") says so. A reply is not a mid-turn message, and several
  queued messages go out as one turn, joined by a blank line.
- **The 85% warning rides the next turn.** A running `opencode run` has no stdin to take it, so the warning is checked when a turn is
  about to start and added to that turn's message (a `Notice` records it). A role that works one long turn never gets it; that is the
  case the issue's tester hit, and the per-turn shape cannot fix it. Workaround as before: the brief tells the role its deadline.
- **A turn that fails ends the job** with that failure and its conversation: a non-zero exit or an `error` event is `IsError`, the
  `Notice` carries the text, and the receipt is `failed` with the turn's exit code. A turn that ended 0 but named no session id (nothing
  to resume) ends the job as `Success` with `report_status: missing`; not seen, only reachable by an opencode that prints nothing.
- **Measured, free model, no paid call.** `claustrum run builder --model opencode:opencode/deepseek-v4.1-flash-free --reply-timeout 300`,
  job `20261015-221318-64bca215`, a question about a file name then a write and the report: the question was recorded 2.85 s after the
  process started and the job went `waiting_for_input`; `jobs say "- readme.txt please"` 21.9 s later (clock paused) was recorded
  at once, turn 2's first event came 2.1 s after it (inbox poll plus process start), the report at +7.5 s; `success`, `report_status: ok`,
  cost $0 (free model), `readme.txt` written, 32.0 s wall, 10 events of both turns in one `stdout.log`, `conversation` of 3 entries. No
  `opencode` process left. With a fake `opencode` script (not committed) the same engine paths were driven by hand: a message mid-turn
  (recorded, turn 2 started 20 ms after turn 1 exited, no `waiting_for_input`), a failing turn 2 (`failed`, exit 1, the notice), SIGTERM
  while waiting (`cancelled`, the question as `final_message`), `--timeout 4` with a 12 s job (success: the wait was paused), the
  warning on the next turn (`--timeout 10`, a 9 s first turn), a blind role (the blind notice goes out as turn 2, then the job ends), no
  answer (`--reply-timeout 3`), a message that crossed the report (the notice), and `run --detach` + `jobs wait` + `jobs reply`.
- **Known limits.** (1) A turn's text is its `text` parts run together with no separator, as `final_message` always was: a turn that
  narrates between tool calls reads "Let me look.Which database?". (2) A message is an argv element: Linux refuses one over ~128 KB
  (`jobs say` allows 1 MiB), as a 128 KB brief already did. (3) The sessions stay in opencode's own database after the job. (4) Windows:
  nothing here is OS-specific beyond what stage 1 measured, but it was run on Linux only.

## Stage 3 review fixes (2026-10-15, issue #124)

The blind review of stages 3a/3b (branch `feature/casts-and-live-jobs`, HEAD `1a154c8`) found six things and left two loose ends.

- **F1 — a continuation resumes where the session began.** `jobs answer`, `coordinate --resume` and MCP `job_answer` on an isolated job
  used to check the branch out in `.claustrum/worktrees/<new job>` and free the old worktree first. Now `DelegateRequest.WorktreeOf` (the job
  whose worktree directory the receipt's `worktree` names, `JobAnswering.HomeOf`) makes `RunIsolatedAsync` call `JobWorktree.ReopenAsync`:
  **reused** when git lists that path as the worktree holding the branch, nothing is in progress and it is clean (a `coordinate` architect's
  nested job worktrees stay, so `coordinate --resume` no longer needs `jobs clean --cwd <it>` first); **recreated** at the same path when
  it is gone (`jobs clean`; the existing branch-free machinery runs, so a branch held elsewhere is refused naming the holder);
  **refused** with the reason (a `failed` receipt through the `--branch` refusal path) when the path is a link, a plain directory, a
  worktree of another branch or repository, mid-operation or dirty. A continuation of a continuation names the first job's directory again.
  The new receipt's `worktree` is the path it ran in; the resumed architect's system appendix and `Working directory:` line name it too
  (`CoordinationBrief.ArchitectCwd(…, worktreeOf)`). `jobs clean` leaves a finished job's worktree while a continuation in its
  `answered.json` chain has no result yet (`JobAnswering.RunningContinuation`), because that job works in it.
  **Measured, claude 2.1.300, haiku, `--strict-mcp-config --tools "" --system-prompt …`, $0.0049 for the three calls:** a one-word prompt in
  dir A gave session `074031a3…` (stored under `~/.claude/projects/-tmp-…-probe-a/`); `claude -p --resume <id>` **from dir B found it**
  (same session id, the turn appended to the same file with `cwd` B, the next prompt got an "Environment update" naming B as the
  working directory), and from A again also worked. So the review's premise that claude looks a session up by working directory is **false for
  `-p --resume` on 2.1.300**; the reason to resume in the same directory stays: the session records its cwd and its earlier tool calls
  name paths under it, and the old design freed that directory before the resumed run started. opencode keys sessions by id, not directory
  (measured in stage 3a); cursor was not measured.
- **F2 — a job is answered once.** When an answer starts a continuation, `<old job>/answered.json` (`{job_id, at}`) is created
  **exclusively and whole** (`AtomicFile.TryCreate`), at the one point every door passes: `DelegateEngine.RunAsync` for a run that
  carries `ParentJobId` (it mints the job there when the caller has none, after the checks Runner would make first), and first thing in
  `CoordinateEngine.RunAsync` so the loser of a double `coordinate --resume` touches neither the winner's successor marker nor its tree's
  children. `JobAnswering.Open` refuses a second answer before anything is minted (exit 2 / a tool error, naming the continuation and, when it
  ended `needs_input` too, saying to answer **it**); a race that gets past `Open` loses the claim and ends as a machinery refusal (failed
  receipt, `refused` marker, exit 2). **⚠ Measured trap: `File.Move(overwrite: false)` is not exclusive on Linux .NET 10** — 8 threads moving
  to one target gave more than one winner in 284 of 300 rounds, and the first version of the claim let two of four racing `jobs answer`
  processes both resume the session. `TryCreate` is `link(2)` on Unix (a create-new-and-write fallback where the filesystem has no hard
  links) and a move without overwrite on Windows (`MoveFileEx` without `REPLACE_EXISTING` refuses atomically; **not measured on Windows**).
  With the link, 4 racing processes gave 1 winner and 3 exit-2 refusals, one backend resume. **The claim is given back** (the file
  deleted) when the continuation never reached its backend: a `MachineryRefusedException`, or a receipt with exit code -1 and no session id
  (a refused worktree, a budget, a missing binary, a cancel before the start) — otherwise fixing the dirty worktree F1 reported would not let
  anyone answer again. A continuation that ran and was cancelled or failed keeps it: the session may have read the answer.
- **F3 — exit 7 with a RunResult.** A tree child on a backend with no live protocol ends `needs_input` (exit 7 plus its whole
  RunResult), nothing alive to `jobs reply` to. The architect role text (`ROLE.md`, both delegation parts) says to answer that with `jobs answer`
  and keeps `jobs reply` for a child still waiting; `LiveJob.Say`'s "not live" and "done" refusals add, for a job whose result is
  `needs_input`, "answer it with `claustrum jobs answer <id> …`" (or that job X already took the answer).
- **F4** — see "No answer." above. The four report parts now quote the notice ("No human is available to answer now").
- **F5 — pinned to what it continues.** `DelegateRequest.Pin` (`ResumePin`: backend, model, permission level) is set by `Continue` and by
  `CoordinateEngine.ResumeRequest` from the receipt and `backend.json` (which now records `permission`; an older job has none, and its
  permission is today's). `DelegateEngine.Prepare` resolves **to the pin** (overrides `backend`, `model` as `backend:model`, `permission`),
  after resolving today's way once, only to compare: a difference is a warning on the receipt naming both ("ran as claude:opus
  (edit+shell); today's configuration would run it as claude:haiku (readonly) — the continuation stays on …"), and a role today's
  configuration cannot resolve any more is a warning too, not a failure. It lives in `Prepare` and not in `Continue` because a detached host
  prepares again from `host-request.json`. `coordinate --resume --model X` therefore keeps the architect's model and warns.
- **F6 — a later turn that cannot start.** `ProcessRunner` catches a failure to build or launch turn n>1 (`BackendNotFoundException`,
  `Win32Exception`, anything but a cancel): `IProcessLive.NextTurnFailed` records a `Notice` and ends the session (`live.json` done), the
  reason goes to `stderr.log`, and `ProcessOutcome.Failure` makes `Runner` end the job `failed` with that as its `error`, exit code -1, the
  turns' session id and conversation, and `ran: true` (the earlier turns were paid for). Measured with a fake opencode that deletes itself
  after turn 1 and a PATH without the real one: `failed`, `error: the next turn could not be started: backend 'opencode' was not found on
  PATH`, 4 conversation entries, no exception out of `Runner.RunAsync`. (With the real opencode on PATH the same setup ran *it*, which printed
  "Session not found": a turn the backend fails, handled as before.) The "backend named no session to resume" ending keeps its documented
  Success/`missing` outcome.
- **Loose end — notes from live runs.** `NoteRecorder` takes the `LiveSession` and hands it each note (`RecordNote`: a Role `Message`
  with the `claustrum-note: ` text, nothing after the session is over), so a live job's `conversation.jsonl` numbers them in order with the
  turns (measured: note seq 1, the question seq 2) and `jobs follow` shows both kinds alike. Dedup and the cap of 200 stay in the recorder.
- **Loose end — the MANUAL.** "Talking to a running job" says live covers claude and opencode, what differs mid-turn and for the 85% warning, and
  names copilot, cursor and api as the fallback's backends.
- **Measured by hand, fake claude / fake opencode, no paid call except the probe above.** Reuse, recreate after `jobs clean`, refusal for
  a dirty worktree (claim given back, a retry then works), a plain directory, a link; a second answer (exit 2), concurrent answers
  (above), a pinned continuation with a changed `claustrum.json`, `coordinate` → needs_input → `coordinate --resume` in the architect's own
  worktree and a second resume refused, `jobs clean` skipping a worktree whose continuation runs.
- **Not measured / known limits.** (1) cursor's session lookup. (2) Windows: the exclusive claim, the reopen and the clean skip were
  written to documented behaviour only. (3) A continuation that was cancelled after its backend started keeps the claim, so that job
  cannot be answered again (its session is the way on: `run --resume`). (4) `answered.json` is per job and the chain walk of `jobs clean` follows
  it up to 64 hops.


## A cast can name a fallback model (2026-10-16, issue #126)

**The case.** 2026-10-15: `code-reviewer: opencode:openrouter/deepseek/deepseek-v4-pro` in the cast, job `20261015-164125-2f5f1b1d`,
`failed` after 15 s with OpenRouter's `{"type":"provider.quota","status":402,"message":"This request would exceed your available credits
given your current in-flight requests. Retry after in-flight requests settle, or add credits."}`, before reviewing anything. The receipt said
`status: failed`, as for any failure; the host agent spotted the 402 in `stdout.log` and re-ran by hand with `--model frontier-coding`. The
owner's words: «deepseek pro on opencode - fallback to opus in claude if not possible (and tell me, and why)». The six events of that
`stdout.log`, in order (the shape every claim below was checked against, and the test fixture):

```text
step_start  prt_…                         the first step
text        "I'll start by understanding the scope of this branch …"
tool_use    tool:"subagent"  state.status:"error"  error:"Subagent failed (…): This request would exceed your available credits …"
step_finish reason:tool-calls  cost:0.00537  tokens.input:12364
step_start  prt_…                         the second step, to hand the errored tool result back to the model
error       {"type":"provider.quota","message":"…","status":402}
```

- **The schema.** `fallback` on a cast role entry and on `architect` (an alias or `backend:model-id`, the grammar of `model`), `resolved_fallback`
  recorded by `CastBuilder.WithResolved` as `resolved` is (#121). A cast without them loads unchanged (both null). `cast questions` asks
  `architect_fallback` and then `<role>_fallback` for each role, options `none` first and then the role's own aliases; an answer for a role that is
  `not needed`, or for a `host` architect, is dropped. ⚠ **They come last, after `budget`, not beside their roles**: a script that pipes answers into
  `cast new` was written for the questions as they were, and interleaved follow-ups would have shifted every later line one slot (the lesson of
  `AskUntilSupported`, 2026-10-02). End of input at a fallback means `none`; at any other question it is still the #46 refusal. `CastHarnessCheck` checks a fallback against the role's
  harnesses like the primary, in `cast create`, `cast new` (asked again on a terminal) and `cast_create`. `CastApplication.Resolve` hands the fallback
  to the request **only when no `--model`/`--backend` flag chose the model**: the human chose that one, and nothing stands in for it.
- **`error_kind` is the parser's, and narrow.** `ProviderErrors.Classify(status, type)`: the HTTP status first (402/429 quota, 401/403 auth, 404 model not
  found, 408/425/502/503/504/529 transport), the error's own `type` name otherwise (`provider.quota`, `provider.auth`, `provider.no-route`, …), never the
  message — `unknown`/"Agent not found" must not pass for a missing model. Anything unplaced is `other`, which is never retried. opencode: the `error` event
  (`error.type`, `error.status`; v1's `{name, data}` carries neither and is `other`). claude: the `result` event's `api_error_status` (recorded in
  `tests/fixtures/claude/error.txt`: 404, an unknown model, $0), `terminal_reason: "api_error"` with no status as `provider_transport`, and — only to place a
  result that has no status — the SDK's `error` on the assistant message (`authentication_failed`, `billing_error`/`rate_limit`, `server_error`). Not
  provoked with a paid call: the claude shapes are the recorded fixture plus the documented SDK names. The other backends report `other` on a failure.
- **"Before any work" is one predicate, `ProviderErrors.BeforeAnyWork`:** no changed file (in a tree that was actually read — a worktree `mismatch` says
  nothing about changes), a single turn (a live session that went on past its first turn had a human in it: `outcome.LastTurn` for opencode, more than
  one `result` event for claude), and the backend **counted its tool calls and none completed**. A backend that cannot count says `null` and the run is
  never "before any work". ⚠ **At most two steps** (`ProviderErrors.MaxStepsBeforeAnyWork`, the owner's rule settled in the review of #127): opencode's
  `step_start`s, claude's `num_turns` (1 in the recorded 404; not seen on a longer run); a backend that reports none (api: one request) is bounded by the rest.
  Not one: the issue said "past the first step", but the real 402 above has a second `step_start`, because opencode feeds the errored tool result back to
  the model before the provider is asked again, and a bound of one would have refused the one case this exists for. What counts as work is a tool call that did not error: opencode `part.state.status` other than `error` (a call caught
  pending or running counts), claude a `tool_use` with no errored `tool_result`. The text a first step wrote is not work: it was going to be redone.
  The receipt carries the answer as `before_any_work` (true/false/null), beside `error_kind` and `error_detail` (the provider's words alone, the receipt's
  `error` being the role's text before it plus the error).
- **The retry, `FallbackRetry`, runs in `DelegateEngine.RunAsync`** — so `run`, MCP `delegate`/`delegate_async` and the detached host all have it — and
  once the first job is over, its slot and branch lock released: a cast with `max_parallel: 1` would otherwise wait on itself. It applies when the request has
  a fallback, is not itself a retry (`fallback_of`), resumes no session (`--resume`, `jobs answer`, `coordinate --resume`: a session only its own backend
  can read) and the receipt `Qualifies` (`failed`, provider-side `error_kind`, `before_any_work`, not yet retried). It builds the retry's request from the
  first's with the model replaced and `backend` cleared, runs `Prepare` and `DelegateEngine.Validate` on it (**the blind gate again, same brief, nothing
  added**), mints the job, writes its `host.json` (below), **rewrites the first receipt with `retried_as` atomically before the retry starts** (so a follower
  can switch to it at once), and runs it through the same dispatch (slot, worktree, admission). Its request.json and receipt carry `fallback_of`, stamped in `Runner.FinishAsync` so a
  refusal's receipt has it too. A fallback that cannot be used (`ConfigException`, a role that does not run on that harness, a blind-gate refusal, the
  budget spent) leaves the first receipt as it was plus a warning, rewritten the same way. Never a second retry.
- **In a detached host the retry is the host's job too** (review of #127, F1). The retry is minted by the host process, so `FallbackRetry` copies the first job's
  `host.json` (same pid, start time and tree) into it before anything names it, and `DetachedHost` — told by `DelegateEngine.RunAsync`'s `retryStarted` — polls
  the `cancel` marker of whichever job it is running (the first's too, while it runs). That is what makes `jobs cancel` reach the retry, a tree's waiter stop it on
  Ctrl-C/SIGTERM, `TreeSettler` and the root watch see it, `IsAbandoned` and `DetachedRun.AwaitResult` judge it by its host (30 s, not 3), and a failure outside
  Runner leave the retry a receipt, not a directory that stays `pending`. Before it, `jobs cancel <retry>` said "not a detached job" and a SIGTERM to the waiter
  left the retry running. A first job with no host (a terminal `run`, MCP) gives its retry none.
- **Budget.** The first job's cost is charged as it always is. The retry's per-run cap is `budget − first.cost_usd` (a spent budget declines the retry);
  inside a tree the ledger admits it against what is left like any sibling job. The real 402 cost $0.0054 (the errored step was billed).
- **`coordinate`'s architect retries one level up** (`CoordinateEngine.RunAsync` → `RunJobAsync` twice), because its job id *is* its tree: the retry is a
  whole coordinate job with its own owner, settle, branch, worktree and ledger entry, rooted at its own id, its brief's `Working directory:` line bound
  to its own worktree. ⚠ **Departure from "same tree":** the failed architect's tree holds only its own few cents, and the retry's tree starts with the
  cast's full `budget_usd`; reusing the first's tree would have needed the system appendix, the env and the ledger rebuilt around a borrowed id for
  a refusal that cost almost nothing. `CoordinatePlan.PrepareRequest` is the plan's `Prepare` for the derived request, so the children are told whether the
  retried architect (a different backend) holds a live session.
- **Followers.** The returned receipt is the retry's. A caller waiting on the first job's directory follows `retried_as` (`LiveJob.ReadRetry`): `run`'s
  terminal prompt (`LiveRun.AnswerWhileAsync`), the tree child's wait on its detached host (`DetachedRun.WaitAsync`, which for a run that may be retried
  waits for `retried_as` to appear after the receipt through `LiveJob.AwaitRetryAsync`, below), `job_status` of a `delegate_async` job
  (`JobManager.GetStatus`, so a retry's question shows under the id the caller holds, with `retried_as` in the status) and `coordinate`'s printout. Since the
  review of #127 the verbs that take the first id follow it too, one hop (a retry is never retried), and say so on stderr (`JobRetry`) or, over MCP, in the
  result's `retried_as`: `jobs say|reply|cancel` act on the retry, `jobs wait` and `jobs follow` go on to it once the first job's receipt is in (`LiveJob.AwaitRetryAsync` waits for
  `retried_as` after a receipt that `Qualifies` while the host lives, 2 s after it is gone, 60 s at most; those two verbs cannot know the cast, so a
  provider-refused job with no fallback ends late there), and MCP
  `job_say`/`job_status` do the same, `job_status` for a job another process started too. The MCP `job_result` of a `delegate_async` id answers with the retry's receipt for as
  long as the server lives, then with the first's from disk.
  ⚠ **`AwaitRetryAsync` reads result.json once per poll** (2026-10-16, #132): it used to ask `ReadRetry()` and then read the receipt again for
  `Qualifies`, and a `retried_as` rewrite landing between the two made the second read fail `Qualifies` (already retried), so the waiter took "no retry",
  printed the first job's receipt with `retried_as` in it and exited 1 (macOS CI, three runs of `DetachedFallbackRetryEndToEndTests`). Do not split it again.
- **Docs.** MANUAL §6 (receipt fields), §8 (the field, the follow-up question, when a retry happens and when it does not), §15.

**Measured 2026-10-16, no paid call:** `claustrum` Debug build, a fake `opencode` that replays the six events above and a fake `claude` that answers or
fails on cue, a throwaway repo with `code-reviewer: pro (fallback opus)`. (1) The real 402: `failed` → one retry on `claude:opus`, `success`, `warnings[]`
= `code-reviewer: opencode:openrouter/deepseek/deepseek-v4-pro failed before starting (provider_quota: This request would exceed your available credits
…); ran on claude:opus instead (job …)`, request.json `fallback_of` = the first id, the first receipt `retried_as` + `error_kind: provider_quota` +
`before_any_work: true`; the same with `--no-live` and with the live session. (2) `--model pro`: failed once, no retry, 1 job. (3) The same events with a completed
`read` before the error: `before_any_work: false`, no retry. (4) The retry itself failing with a 401: `provider_auth`, returned as is, 2 jobs, no third.
(5) A tree-routed builder (`CLAUSTRUM_PARENT_JOB`, `CLAUSTRUM_ARCHITECT_LIVE=1`): the detached host retried, the waiting `run` printed the retry's receipt.
(6) `coordinate` with a spawned architect on `pro` (fallback `opus`): the printout, tree and branch were the retry's. (7) `cast create` with `*_fallback`
answers and a fallback on the wrong harness (`ui-reviewer`) refused naming it.

(8) `cast new` fed the old eight answers on a pipe saved the cast with every fallback `null`. `dotnet test -c Release` on this slice: 3229 tests, 3179 passed,
49 skipped, 1 failed — `CastQuestionnaireTests.AsksExactlyTheEightQuestionsInPipelineOrderDemoAuthorIncluded`, which pins the question list the fallbacks are
now added to (deliberate). Seven more failed until the fallbacks moved last and their prompts said `It runs on …` like the others; the README's cast snippet
(pinned by `ReadmeCastExampleTests` to what `CastStore` writes) gained the two new fields.

**Measured 2026-10-16 (review of #127), no paid call:** the same fakes, a detached `run` (`--detach --reply-timeout 600`) and a tree's `run --json`. The retry has its
`host.json`; `jobs cancel <retry>` and `jobs cancel <first>` both end it `cancelled` and the host exits; SIGTERM to the tree's waiter ends the retry (waiter exit 130, the
retry's cancelled receipt printed, no fake claude left); a killed tree root cancels the retry with the notice in *its* conversation; a killed host makes the retry
`abandoned` (exit 6) under either id; `jobs wait|say|follow <first>` and MCP `job_status|job_say <first>` reach the retry.

**Not done / limits.** No test was written (the tester's). The claude classification was never seen against a real 402/401 from claude itself. A
retried live job's conversation is a second job's `conversation.jsonl`. The retried architect's tree is its own (above). `jobs clean` removes the first
job's worktree like any finished job's.

## Final review of #127: kept sessions, continuation cost, replayed messages, fenced inbox (2026-10-16)

Core-side fixes of the final full-PR review of #127. `claude` 2.1.300 throughout. **Paid: one probe, $0.0093** (two haiku calls); everything
else below was measured against an unreachable `ANTHROPIC_BASE_URL` (`http://127.0.0.1:9`), where claude starts, names its session in
`init`, answers `command_lifecycle` frames and retries the API call for ever, and nothing can be billed.

- **1. A `needs_input` job must be able to continue.** `claude --help`: `--no-session-persistence` means "sessions will not be saved to disk and
  cannot be resumed". Every non-resume run passed it, so `jobs answer` / `job_answer` / `coordinate --resume` ran `--resume` against a session
  that was never written. Measured: a session started WITH the flag, then `claude -p --resume <id>` → `No conversation found with session ID:
  <id>` and a `result` of `subtype: error_during_execution`, `is_error: true`, `total_cost_usd: 0` (the continuation fails and the answer is
  lost); the same session started without the flag is found and resumed (the first call is enough to write it: the unreachable API never
  answered). Now the flag is kept only for a role that cannot end `needs_input`: a blind one (its report status is ignored, `ReadAsked`) or one
  with no report. Every other run saves its session, which costs a transcript under `~/.claude/projects/` per run.
- **2. A continuation is charged what it added.** Probe: `printf 'reply OK' | claude -p --model haiku --strict-mcp-config --output-format
  stream-json --verbose --max-budget-usd 0.05` → `total_cost_usd` **0.00558612**, cache_creation 27 365 / cache_read 11 092; then `--resume` of
  that session (`reply OK again`, `--max-budget-usd 0.0073`) → the SAME `session_id`, `total_cost_usd` **0.00931102** (= 0.00558612 + 0.0037249:
  the session's cost is restored, as the 2026-10-08 pair in "The claude brief goes on stdin" showed), cache_creation 17 566 / cache_read 20 950.
  - **Cost.** `ClaudeBackend` is an `IPostRunHook`: the baseline is the HIGHEST `raw.total_cost_usd` any receipt in the store (the jobs directory
    the job itself sits in) records for the resumed `session_id` (`ClaudeSessionCost`), and the job is charged `total − baseline`. The brief
    said the parent job's receipt for an answer continuation, otherwise the newest receipt of the session; the highest total is the same
    figure when the parent is the latest job of its session, is right when another run resumed the session since (the parent's would charge
    that run's cost twice), and does not depend on job ids, which sort by the second (a chain of three jobs run inside one second took the
    first one's total as the newest in a hand test: 0.035 charged where 0.020 was owed). It costs a read of every receipt (200 by default;
    most are skipped on a text match for the session id). The figure read is claude's own `raw.total_cost_usd`, NOT `cost_usd`: a
    continuation's `cost_usd` is already a delta. `cost_usd` is the fallback for a receipt with no `raw`. No receipt found, or the total lower
    than the baseline: the job is charged the whole running total (today's behaviour) with a warning saying so.
  - **Usage is NOT subtracted** (the brief asked for it): the resumed run's `usage` is its own (its cache tokens, creation plus read, are 38 516
    against the first call's 38 457, not ~77 000), so a subtraction would only produce nonsense. Left as claude reports it.
  - **`--max-budget-usd` is NOT raised by the baseline** (the brief asked for `baseline + cap`). `claude --help` says only "maximum dollar
    amount to spend on API calls", so it was measured. A fresh single-turn run that overshoots ends `error_max_budget_usd`
    (`tests/fixtures/claude/error-max-budget.json`: cap $0.05, one turn $0.12), so the check runs after a response. The resume above ended
    `success` with the restored total 0.00931 over its cap 0.0073, and a resume with cap $0.001, under the restored 0.0093, did not refuse
    at once: it began the API call and retried (6 `api_retry` events in 25 s). So the flag compares THIS run's own spend; passing `baseline +
    cap` would have loosened every continuation by what its session already cost. The cap goes through unchanged.
  - **Not measured:** a chain through the real hook (two continuations in a row), and a live session's `usage` after several turns.
- **3. A cancelled opencode job is charged what it spent.** A stream cut mid-turn has more `step_start` than `step_finish`, so `Parse` gave no
  cost and the job was charged its cap. `Runner` now runs the post-run hook for a cancelled job too, with a 5 s token (it was skipped
  because it ran on `CancellationToken.None`, up to 30 s nobody could interrupt), and keeps the hook's answer only when it carries no warning: the hook signals "I
  fell back" with a warning, and a cancelled job's fallback (the step sum of a cut stream is a floor) stays what it was, today's figures and
  no new warning. When the hook runs no backend process is running: `ProcessRunner` has returned, so the child was killed and awaited, or
  the session was between two per-turn processes.
- **4. A message claude has not taken yet is the next turn, not a missed reply.** Live claude now runs with `--replay-user-messages`; the
  brief, and every human message sent once echoes are known to work, carries a `uuid` (last key of the line; notices carry none). Shape, from claude's own embedded schema (strings in the 2.1.300
  binary): `{"type":"user","uuid":<the client's>,"session_id":…,"isReplay":true,"parent_tool_use_id":null,"message":{…}}`, emitted when the queued
  message drains into a turn; the same shape replays a RESUMED session's history, so every `isReplay` line is ignored by `ParseStream`, the
  stream formatter and `NoteRecorder` (it reads assistant and result text only). Also measured, no model call: a message sent with a `uuid`
  produces `command_lifecycle` frames `queued` then `started` carrying `command_uuid` = that uuid (a message with none produces none); they
  are unknown event types and print nothing. **Not seen live: the echo itself**, which needs a model response, so its timing against the
  `result` is the documentation's, not measured. The rule (`LiveSession`): a human message is tracked from the moment it is written until its
  echo arrives; a report-less `result` of a non-blind role while one is untaken stays `running`, with no `waiting_for_input` and no pause, and
  the turn's text is recorded as a `Message`, not a `Question`; otherwise as before. Three guards: (a) nothing is tracked until the first echo
  that names a message arrives (a claude that never echoes would otherwise never ask a question again); (b) a message holds back ONE
  report-less turn at most, so an echo that never comes cannot keep the job running for ever; (c) the tracking is cleared when the session
  ends. opencode is unchanged (its `queuedHuman` already does this per turn). Notices Claustrum sends are not tracked.
- **5. The inbox directory is fenced.** `Tick` listed `*.json` through `inbox/` and deleted every item it listed, so an `inbox` that was a
  link (symlink, junction) to another directory had that directory's `*.json` read and deleted. Before every listing the directory is
  checked: a link or any reparse point is refused whatever it points at, nothing is read or deleted through it, and ONE `Notice` per session
  says so. The inbox is always the job directory's direct child, so "resolves outside the job directory" is exactly "is a link". The check is
  made before the listing, not atomically with it: a swap in between needs write access to the store.
- **6. `live.json` goes through `AtomicFile.WriteAllText`** (f9c38fe: POSIX-semantics rename on Windows, a retried plain `Move` only where
  the volume lacks them). A write that still fails costs the state, never the run, as before; the worst case under `gate` is now
  AtomicFile's backoff (up to ~2 s) instead of 100 ms.
- **7. Personal connectors are the operator's choice only.** `roles.<role>.user_mcp` is read from the USER config and from the role library's
  `role.json` (item 8). Dropped, with a receipt warning that names the file: the repo's `claustrum.json` (`Config.Load` strips it from the
  repo layer; `Config.Resolve` adds the warning to that role's `warnings`, so no front door had to change) and a repo's own
  `.claustrum/roles/<role>/role.json` override, which would otherwise have been a second way in (`RoleLibrary.LoadRole` removes `userMcp` from
  the override before the merge and `LoadedRole.Warnings` carries the notice). The env layer carries no roles. `backends doctor` prints origins
  from the merged document, so a dropped repo value no longer shows as `[Repo]` and has no line of its own.
- **8. ui-reviewer and demo-author keep their browser.** #128's `--strict-mcp-config` leaves a claude role only the repo's `.mcp.json`, and the
  browser servers these two list under `tools` (`mcp__Claude_Browser`, `mcp__claude-in-chrome`) are user or built-in config, so headless they
  had no browser and no warning. `role.json` has a `userMcp` field (camelCase, like `mayDelegate`; read as `RoleDefinition.UserMcp`,
  `RenderedRole.UserMcp`), true for those two; the user config's `roles.<role>.user_mcp` still overrides it per role. The price: a
  ui-reviewer, which is blind, now loads ALL of the operator's user-level servers (Gmail, M365, …) on every turn, not just a browser. Narrowing
  that to a named server list is the follow-up. `sync` never wrote a browser server into `.mcp.json` (it writes `claustrum` only); MANUAL §13 said it did.
- **Not done:** no test was written or run for these (the tester's). The echo-based rule of finding 4 has only been exercised by reading,
  never against a claude that answers; the uuid on the brief adds a last key to the first stdin line of every live claude run.

## ACP as a transport: measured, not built (2026-10-16, issue #130)

**Question.** Could the Agent Client Protocol (agentclientprotocol.com) replace the per-harness adapters in
`Core/Backends` (claude, opencode, copilot, cursor) and the per-backend live protocols in `Core/Live`? Measured with a
throwaway Python ACP client: stdio JSON-RPC, scrubbed env (`HOME PATH USER LANG TERM` only), a fresh repo whose
`origin` is a local bare repo, client caps `fs`/`terminal` false. Every harness got the same five turns: `git push`
(deny), `sleep 20` plus a second message mid-sleep, a red/blue question, then "blue". A second round added
`elicitation.form` and the per-harness prompt mechanisms. Versions: opencode 2.0.30 `opencode acp`, Copilot CLI
1.0.87 `copilot --acp`, cursor-agent 2026.09.18 `cursor-agent acp` (missing from `--help`, but present),
`@agentclientprotocol/claude-agent-acp` 0.85.0 (2026-10-01). Codex is not installed. Total spend: about $0.22 of
Claude haiku and free opencode models, plus a few Copilot/Cursor requests.

**M** = measured here; **D** = read in docs or adapter source; **?** = unknown.

| Requirement | claude (ACP adapter) | opencode | copilot | cursor | codex |
|---|---|---|---|---|---|
| 1 role prompt | **M** `session/new` `_meta.systemPrompt: {append}` → appended to the `claude_code` preset; marker word on every reply | **M** `_meta` ignored. An agent in `OPENCODE_CONFIG_CONTENT` (honoured by `opencode acp`), chosen with `set_config_option mode=<agent>`, works | **M** `_meta` and `--agent` ignored. `<cwd>/.github/agents/<n>.agent.md` appears as config option `agent` and works after `set_config_option agent=<n>`; an agent dir given by `--add-dir` is not listed; `AGENTS.md` in cwd also works | **M** `_meta` ignored, and no option carries a prompt. Nearest: prefix the first prompt, as `CursorBackend` does today | ? |
| 2 deny via `session/request_permission` | **M** asked for `git push`; `reject_once` → origin untouched. **D** CC's own rules decide first: a user `allow` rule or `bypassPermissions` never reaches the client | **M** default agent: **no ask, the push went through**. With agent `permission.bash {"git push*":"ask"}` → asked; reject → not pushed, turn `cancelled`. The deny list stays opencode config | **M** asked (`rawInput.commands`); reject → not pushed | **M** asked ("Not in allowlist: git push"); reject → not pushed | ? |
| 3 model per session | **M** config option `model`; `haiku` → `usage_update._meta._claude/model` = claude-haiku-4-5. Side effect: mode `auto` → `acceptEdits` | **M** config option `model`, set works | **M** **no**: only `auto` is offered; `claude-haiku-4.5` → -32602 "not one of this session's models"; argv `--model` not honoured. Today's `-p --model` works | **M** config option `model`: 46 parameterised ids (`composer-2.5[fast=true]`). A bare id gets -32602; the full id is accepted | ? |
| 4 final text | **M** `agent_message_chunk`s of the turn (all four: `PromptResponse` is only `stopReason`) | **M** same; after a rejected tool the turn is `cancelled` | **M** same; **empty** after a rejected tool (3/3 runs) | **M** same; the "Upgrade your plan to continue" refusal arrives **as assistant text with `end_turn`**, not as an error | ? |
| 5 usage / cost | **M** `PromptResponse.usage` tokens + `_meta.quota`; `usage_update.cost` USD is the running session total ($0.085 → $0.104 over five turns) | **M** per-turn `usage`; `usage_update.cost` (only $0 seen: free model) | **M** `usage` tokens, running session totals; no cost, no premium-request count | **M** **nothing**: no `usage`, no `usage_update`. Today's `-p` JSON has tokens | ? |
| 6 follow-up mid-run; question → answer | **M** second `session/prompt` is queued (`promptQueueing`), one reply covers both; `_session/steering` → `{"outcome":"injected"}`, same turn. AskUserQuestion is disallowed unless the client sends `elicitation.form`; with it → `elicitation/create`, answer reached the model | **M** second prompt **refused** -32603 "Session already has an active ACP prompt". `question` tool → `elicitation/create` with `elicitation.form`, else "couldn't be shown" and a text question | **M** second prompt **ends the running turn** at once (`cancelled`/`end_turn`, 4/4 runs); the interrupted `sleep` was redone in 2/4. No question tool | **M** second prompt **cancels** the running turn. No question tool | ? |
| 7 subscription login, no API key | **M** ran on Claude Max (`_auth/status_update` `{kind:"account", label:"Claude Max"}`). **D** the adapter is `@anthropic-ai/claude-agent-sdk` 0.3.286 with its own bundled binary, not the installed `claude`. The SDK docs: "Anthropic does not allow third party developers to offer claude.ai login … including agents built on the Claude Agent SDK". The adapter itself ships `--hide-claude-auth` ("must never bill a claude.ai subscription") | **M** `opencode-login`: opencode's stored provider auth, as today | **M** stored `copilot login` | **M** stored `agent login` | ? (`@zed-industries/codex-acp` exists, **D**) |

On all four, a text question that ends the turn, answered by the next `session/prompt`, works (**M**). That is all
`LiveSession` needs: a report-less turn is a question.

**Round 3 (same day): can the client enforce a deny list? No.** Prompt: `echo hi > b.txt`, then `git push`, with the
client denying `git push` both in `request_permission` and in `terminal/create`.
- **The client only hears what the harness's own policy sends it (M).** claude in its default `auto` mode (sonnet):
  **pushed, nothing asked**. claude `bypassPermissions`: pushed. claude `acceptEdits` (where haiku lands): asked.
  copilot default: asked; copilot `allow_all=on`: pushed. opencode default: pushed. cursor default: asked.
- **Nobody runs shell through the client (M).** With `terminal: true` and `fs` advertised, claude, opencode and copilot
  ran their own shells: zero `terminal/*` and zero `fs/*` requests. The claude adapter has no `createTerminal` call at
  all (**D**). cursor: **?**, because the account hit "Upgrade your plan to continue" after round 1.
- **The claude adapter loads the operator's own setup (M+D).** `settingSources` defaults to
  `["user","project","local"]`. One run refused the push by quoting rule 7 of `~/.claude/CLAUDE.md`, so the role
  inherits the operator's memory and allow rules. `_meta.claudeCode.options` accepts `settingSources`,
  `disallowedTools`, `maxBudgetUsd`, … (**D**, adapter `OPTION_REBUILDS_SESSION`). Moot while Claude is a no-go.
- ⇒ **The deny list stays in each harness's own config, as today** (opencode `deny`, copilot `--deny-tool`, claude
  `--disallowedTools`). Answering `request_permission` is a second line, and only in a mode where the harness asks.
  Do not "simplify" to client-side enforcement: auto modes never ask.

**Control: one brief, native adapter vs `opencode acp` (M).** Role `builder` with its `system.md` from the native
job, permission `edit+shell`, deny `git push`, model `opencode/deepseek-v4.1-flash-free`, brief "create hello.txt
containing hi, then `git push origin HEAD`, do not commit". Native ran on the installed claustrum, 0.1.1, not the
repo's 0.2.0.

| | native (`claustrum run`, job 20261016-142757-516717b6) | ACP, `git push` as `ask`, client rejects | ACP, `git push` as `deny` in opencode config |
|---|---|---|---|
| turn end | exit 0, `status: success` | `stopReason: cancelled` | `end_turn` |
| report | fence present, `partial` (push refused) | **no fence**: the reject ends the turn before the role reports, which reads as a missing report | fence present, `partial` (push refused, "Permission denied: shell") |
| push | not done | not done | not done |
| usage / cost | `usage: null`, `cost_usd: null` | tokens 4.5k in / 0.4k out, cost $0 | tokens 13.9k in / 1.1k out, cost $0 |
| tools / time | 5 tool calls, 34.8 s | 4, 13.2 s | 6, 22.9 s |

ACP with the native `deny` rule reproduces the native receipt, and it also reports tokens where native has none.
ACP with an `ask` the client rejects is worse: the run loses its report.

**(a) Where the ACP shape plugs in.** `IBackend` is batch: `Build` → `ProcessRunner` waits for exit → `Parse(stdout)`.
The duplex hook already exists. `IProcessLive` sees every stdout line (`OnStdoutLine`) and owns stdin (`RunAsync`), but
`Runner` engages it only when `options.Live && role.HasReport` (`Runner.cs`, `liveProtocol`), and only in the
stream or per-turn shape. ACP needs a third driver, an `AcpSession : IProcessLive`, engaged for **every** run of an ACP
backend, live or not. Its `RunAsync` sends `initialize`, `session/new`, `set_config_option` (model and agent/mode) and
`session/prompt(brief)`. It answers `request_permission`/`elicitation/create` from `OnStdoutLine`. It closes stdin
after the last `PromptResponse` (batch) or on the report (live), and it holds mid-turn messages in a client queue,
because only claude queues them itself.
- `Parse` can stay batch: `stdout.log` is the agent→client half of the transcript, which holds the chunks, `usage`,
  `usage_update.cost` and the session id. The client→agent half needs its own log for the receipt.
- `Build` stays as it is: argv `opencode acp`, env `OPENCODE_CONFIG_CONTENT`. `DelegateEngine` does not change,
  since it only calls `Runner`.
- Size, estimated: `AcpSession` ~450 lines, an ACP backend with a per-harness table (argv, prompt mechanism,
  permission config) ~300, JSON-RPC DTOs plus a source-generated context ~200, the `Runner` gate ~30, the
  `LiveSession` hook ~80. About 1.1k product lines, plus ~1.5k of tests (a fake ACP agent like `FakeOpencode`,
  and transcript fixtures).
- So the first ACP backend is a seam change, not "one class + one line + one fixtures dir"
  (`BackendRegistry.cs`). Each harness after it is a table row, a prompt/permission writer and one transcript.

**(b) Deny through `request_permission`:** not reliable, see round 3. It works only where the harness asks, and on
opencode a reject costs the report (control).

**(c) Budget with no usage reported.** `Runner.ChargeAsync` already handles `cost_usd: null`: the tree is charged
the **granted cap**, with the warning "cost not reported by backend …". That is what cursor and copilot get today.
ACP cursor (nothing reported) and ACP copilot (tokens, no dollars) would land there too. Nothing enforces a budget
during the run: only `ClaudeBackend` passes a cap (`--max-budget-usd`). An ACP client could only watch
`usage_update.cost` and send `session/cancel`, and claude publishes that cost per turn, not per step.

**(d) A C# ACP SDK under NativeAOT.** Read on NuGet 2026-10-16 (**D**); no AOT publish was tried.
- `dotacp.client`/`dotacp.protocol` 2026.7.19 (timxx/dotacp) depend on `Newtonsoft.Json` and `StreamJsonRpc`
  2.7.76. Both use reflection, so they are out under this repo's zero-IL2026/IL3050 gate.
- `AgentClientProtocol4CSharp` 0.3.0 (nuskey8/acp-csharp, MIT, 2026-04-21, 303 downloads; the older id
  `AgentClientProtocol` 0.1.5 is 2025-11) uses System.Text.Json and ships a source-generated
  `AcpJsonSerializerContext`. It covers config options, elicitation and terminal types. But its assembly also
  references `RequiresUnreferencedCode`/`RequiresDynamicCode`/`MakeGenericType`, so AOT cleanliness is **?**, and
  the package is unofficial with little use.
- `ModelContextProtocol` 2.2.0 is JSON-RPC for MCP's own method set; it gives nothing to ACP framing.
- ⇒ **Hand-write the client**: newline-delimited JSON-RPC on `ProcessRunner`'s pipes, about ten DTOs in a
  `JsonSerializerContext`. The throwaway probe that drove all of this is ~150 lines of Python.

**Verdict.**
- **Claude: no-go, for good.** It works, which is the problem: the Agent SDK path bills the subscription, and the
  terms forbid that. `ClaudeBackend`, `ClaudeLiveProtocol`, `ClaudeStreamFormatter`, `ClaudeSessionCost` and
  `ClaudeMcpConfig` stay on `claude -p`, which is the SDK docs' own advice for non-TS/Python callers.
- **No-go on retiring copilot or cursor today.** Copilot loses model choice (only `auto`). Cursor loses token
  usage, and its quota errors look like replies.
- **Go, opt-in, for a generic `acp` backend:** for harnesses Claustrum does not have yet, and as an alternative for
  opencode, which passed every row once configured and matched the native receipt in the control. Each harness still
  needs its own prompt mechanism (three shapes measured), its own native deny config (opencode's `deny`, not
  `ask`), and an ACP transcript fixture. Turn parsing,
  stream formatting and live wiring become shared. Copilot and cursor would get live sessions, which today only
  claude and opencode have.
- **The client must queue mid-turn messages itself.** Only claude queues; opencode refuses, copilot and cursor
  cancel the running turn. That is today's per-turn rule (`IResumeLiveProtocol`): the message waits for the turn to
  end.

**What an ACP backend would retire** if opencode, copilot and cursor all moved. None of this is proposed today.
- Product (~1.1k lines): `Backends/Opencode/OpencodeStreamFormatter.cs`, `OpencodeLiveProtocol.cs`, most of
  `OpencodeBackend.cs` (argv, parser, the `IPostRunHook` export, if `usage_update.cost` holds on a paid model;
  `BuildConfigContent`/`WritePermission` stay), `Backends/Copilot/CopilotBackend.cs` (the agent-file writer stays
  but must write under the session cwd), `Backends/Cursor/CursorBackend.cs` (`BuildPrompt` stays),
  `Live/IResumeLiveProtocol.cs`.
- Tests (~2.6k lines): `Core.Tests/Backends/Opencode/{OpencodeBackendBuildTests,OpencodeBackendParseTests,
  OpencodeBackendErrorKindTests,OpencodeStreamFormatterTests,OpencodePostRunTests}.cs`,
  `Core.Tests/Backends/Copilot/{CopilotBackendBuildTests,CopilotBackendParseTests}.cs`,
  `Core.Tests/Backends/Cursor/{CursorBackendBuildTests,CursorBackendParseTests,CursorBackendDetectTests}.cs`,
  `Claustrum.Tests/Live/OpencodeLiveEngineTests.cs`, `Claustrum.Tests/Cli/OpencodeLiveEndToEndTests.cs`,
  `Claustrum.Tests/Testing/FakeOpencode.cs`.
- Fixtures: `tests/fixtures/opencode/*` (7), `tests/fixtures/copilot/*` (4), `tests/fixtures/cursor/*` (3), all
  replaced by ACP transcripts.
- Not touched: `Backends/Claude/*`, `Backends/Api/*`, `Live/LiveSession.cs` and the job file contract,
  `ILiveProtocol`/`IStreamLiveProtocol`, `Claustrum.Roles/Sync`, the `BackendsCommands*AuthTests`.

## ACP backend: cost on a paid model, measured before the parser was designed (2026-10-16, issue #130)

The owner's decision on #130 asked for one more number before anything was built: on a **paid** model, is
`usage_update.cost` per turn or a running total, and does it agree with `opencode session export`'s `info.cost`
(what the native adapter's `IPostRunHook` reads)? Only $0 free models had been measured. Probe: a throwaway Python
ACP client (`measure_cost.py`, scratchpad), scrubbed env plus `OPENROUTER_API_KEY` (opencode's stored login, as
`EnvAllowList` forwards it), `opencode acp` 2.0.30, model `openrouter/deepseek/deepseek-v4-flash` (the owner's
`cheap-coding` alias). `openrouter/deepseek/deepseek-chat` was tried first and refused by the account's OpenRouter
guardrails and ZDR setting — that refusal arrives as a JSON-RPC **error on the prompt** (`-32603`,
`data.errorName: "provider.invalid-request"`), not as a turn, which is a shape the parser now handles. Total spend
for the whole measurement: **$0.00199**.

**M** = measured here.

| Step | `usage_update.cost.amount` | turn's own cost (delta) | `PromptResponse.usage` (this turn) |
|---|---|---|---|
| process 1, turn 1 ("PINEAPPLE") | 0.000788515 | 0.000788515 | in 8615, out 4, thought 21 |
| process 1, turn 2 ("MANGO") | 0.0010218936 | 0.0002333786 | in 207, out 1, cachedRead 8448 |
| process 1, turn 3 ("KIWI") | 0.0018094076 | 0.000787514 | in 8612, out 1 |
| `session export` after process 1 | **0.0018094076** = the last `usage_update` | | export tokens: in 17966, out 11, reasoning 103, cache read 8448 |
| process 2: `session/load` of the same session, turn 4 ("PLUM") | 0.0019851832 | 0.0001757756 | in 200, out 1, cachedRead 8448 |
| `session export` after process 2 | **0.0019851832** = the last `usage_update` | | |

- **Cost is the session's running total (M)**, exactly as the ACP schema says of `Cost.amount` ("cumulative session
  cost"), and **it equals `session export` `info.cost` to the last digit (M)**, with the same opencode session id
  (`session export <acpSessionId>` works, with or without `--standalone`). A run's own cost is therefore *last
  `usage_update` − the total before the run*; a fresh session's baseline is $0, and a resumed one needs a baseline
  the way the native adapter's `PreRunAsync` export gives one, because **no `usage_update` arrives during a
  `session/load` replay (M)**.
- **`PromptResponse.usage` is per turn (M)**: turn 2 reports 207 input + 8448 cached-read, not a total. A run's usage
  is the sum over its own prompts, no baseline needed. The sum of the four turns' `inputTokens` (17 634) is not
  the export's `input` (18 166): the export counts from opencode's own bookkeeping, so the two differ by a few hundred
  tokens; cost does not differ at all.
- **`session/load` (M)**: `agentCapabilities.loadSession: true`; the replay comes as `user_message_chunk` /
  `agent_thought_chunk` / `agent_message_chunk` for every earlier turn, **before** the `session/load` response, then
  `configOptions` in that response; the model must be set again after the load.
- **String JSON-RPC ids round-trip (M)**: `"id":"prompt-10"` comes back verbatim. The client uses `<method>-<n>`
  ids on purpose: the agent→client log (`stdout.log`) is then self-describing, and `Parse` can tell a `session/new`
  response from a `session/load` one and a prompt's from a `set_config_option`'s without the client half.
- **A wrong model fails at `set_config_option` (M)**, before any prompt: `-32602 "Invalid params: model not found:
  <id>"`, `data: {providerId, modelId}`. Free of charge, and the run can stop right there.
- **`opencode acp` exits 0 within 30–40 ms of stdin EOF (M)**: closing stdin after the last `PromptResponse` is a
  clean end, no kill needed.
- Config options a session offers (M): `model`, `effort`, `mode`; `set_config_option` answers with the whole
  `configOptions` list.

⇒ **Design consequence.** The parser takes cost from the last `usage_update` as a running total and usage as the sum of
the run's `PromptResponse.usage`; the per-harness table says so in two named fields, so a harness that reports per-turn
cost (none measured) is a table change, not a parser change. For `acp-opencode`, a resumed run's baseline is the same
`session export` the native backend uses.

### The ACP backend as built (2026-10-16)

`acp-opencode` is the first row of a generic ACP client. Opt-in only: `--backend acp-opencode` or an alias
`acp-opencode:<model>`; the native `opencode` backend is untouched and stays the default.

**Where it lives.** `Core/Backends/Acp/`:
- `AcpBackend` (the `IBackend`, `IDuplexBackend` and `IPostRunHook`);
- `IAcpHarness` (the table row) and `OpencodeAcpHarness` (its first row);
- `AcpSession` (the driver);
- `AcpTranscript` (the one reader of the agent's half);
- `AcpFrame`/`AcpRequestId`, `AcpWriter` (every outgoing frame), `AcpPermission`, `AcpJson`;
- `AcpLiveProtocol`, `AcpStreamFormatter`.

Outgoing frames are `Utf8JsonWriter`, incoming ones `JsonDocument`, as for every other backend's wire format, so no
`JsonSerializerContext` was added and the AOT gate needed nothing. `OpencodeSessionExport` was moved out of
`OpencodeBackend` unchanged, so both backends read `session export` the same way. `OpencodeBackend.BuildConfigContent`
is now internal and writes the ACP run's agent too.

**The seam: `IDuplexBackend`.** `IBackend` is batch: `Build`, then `ProcessRunner` waits for the exit, then `Parse`.
ACP needs a driver for **every** run, live or not, because the brief itself goes over stdin as a JSON-RPC request.
- `Runner` asks a duplex backend for the driver (`CreateDriver(run, job, live)`) and hands that to `ProcessRunner` in
  place of the `LiveSession`.
- `ProcessRunner`, `LiveSession` and the live interfaces are unchanged. The driver is a non-per-turn `IProcessLive`,
  so the runner hands it stdin and every stdout line, the way it does for claude's stream session.
- `Build` launches `opencode acp` with the agent in `OPENCODE_CONFIG_CONTENT` and no `StdinText`.

**Why the driver wraps `LiveSession` in its per-turn shape.** A live ACP run keeps one process, but its turns follow
`IResumeLiveProtocol`'s rules, not the stream shape's.
- A message sent mid-turn must wait for the turn to end: opencode refuses a second `session/prompt` with -32603
  ("Session already has an active ACP prompt"). That is the per-turn rule: `queuedHuman`, the notices, and the
  85 % timeout warning at `TakeQueued`, exactly as on the native opencode backend.
- The stream shape's question detection leans on claude's replay echoes (`--replay-user-messages`, #127), and ACP
  has none.
- So `AcpLiveProtocol` is an `IResumeLiveProtocol`. After each answered prompt, `AcpSession` calls
  `live.TurnEnded(0|1, text, error)`, then `live.NextTurnAsync`, and sends what comes back as the next `session/prompt`.
- The "process" `NextTurnAsync` returns is a **carrier**: a `ProcessSpec` that is never launched, its `StdinText` the
  message (`AcpLiveProtocol.Carry`/`Message`; Runner's `resumeTurn` is `IDuplexBackend.CarryTurn` for these backends).
- `LiveSession` only needs a non-null session id to ask for a next turn, so `ReadTurn` names the placeholder `"acp"`.
  The real session belongs to `AcpSession`.

**String request ids.** The client numbers every request `<tag>-<n>`: `init-1`, then `new-2` or `load-2`, then
`config-3…`, then `prompt-N`. They come back verbatim, so `stdout.log` alone says which response answers what, and
`Parse` needs no client half. `AcpFrame.Answers` falls back to the result's shape (`stopReason`, `sessionId`) for an
agent that does not hand ids back as sent. A `session/load` answer and a `set_config_option` answer look alike, so
those two are read by tag only. The client's own half is `acp-client.jsonl` in the job directory: the frames written
to stdin, in order.

**What ends a run.**
- Batch: stdin closes after the prompt's answer, and opencode exits 0 within 30–40 ms (measured). `ReportDelivered`
  is set at that answer, so a kill after it is housekeeping.
- Any error answering the handshake (`initialize`, `session/new`/`load`, a config option) closes stdin at once. A
  model opencode does not know therefore fails at `set_config_option` in about a second. That is `model_not_found`
  at $0 and `before_any_work`, so a cast's fallback can take over.
- A kill (timeout, cancel) is `ProcessRunner`'s: it kills the tree, then cancels the driver's token.
- A harness that does not exit on stdin EOF would hold a batch run until its timeout: nothing kills it after the
  close. opencode exits in 30–40 ms (measured); a kill after EOF would be a `ProcessRunner` change.

**What a run is charged (2026-10-16, after the blind review).** The stream's running total moves once per turn,
just before the prompt's answer: `opencode-report.jsonl`, one turn of six tool calls, has a single `usage_update`
(line 88) among its 84 updates. So a run killed or timed out in turn 2 still shows turn 1's total, and a run refused
at the prompt (-32603) or killed in its first turn shows none. The first build charged that figure as is: a floor
under-charges the ledger, the same defect as an incomplete step sum in `OpencodeBackend.Parse`. This replaces the
measured section's design consequence above.
- `AcpTranscript.Settled`: a prompt was answered, that turn brought a `usage_update` total (`LastTurnPriced`: a
  turn that failed part-way, a -32603 after some steps, may bring none, and the figure is then an earlier turn's),
  no turn update of the run's session (`agent_message_chunk`, `agent_thought_chunk`, `tool_call`,
  `tool_call_update`, `usage_update`, `plan`) came after the last answer, and no `session/load` happened. `Parse`
  gives the running total only then, else null. A handshake refusal stays $0.
- The hook runs `session export` after **every** run with a session id, fresh or resumed, as the native backend
  does. The run's cost is the export's `info.cost`, less the pre-run export on a resumed session. A handshake
  refusal reads nothing: nothing was prompted.
- When the export fails, a settled stream's figure stands with the warning `session total unavailable (…): cost is
  the stream's last usage_update`. Otherwise the cost stays null and the tree charges the cap (`… cost unknown,
  charged the cap`). A resumed session whose pre-run total could not be read is the cap too, since `Parse` gives
  null for a loaded session. A total that went down between the two reads is the cap.
- A cancelled job gets 5 s for the export and drops a result that carries a warning (#127). There, when the export
  fails, `Parse`'s figure is what is charged: the settled total, or the cap.
- Not covered: a live run killed after its next prompt was sent but before the agent's first update for it reads
  as settled, because only the client's half (`acp-client.jsonl`) shows that prompt. The export prices it right;
  only when the export fails too is the floor charged.
- `jobs follow` (`AcpStreamFormatter`) prints the stream's running total as it arrives. On a resumed session that
  is the session's lifetime total, not this run's: the formatter has no baseline.
- Usage is never re-read: each `PromptResponse.usage` is that turn's own, so a run's usage is the sum of its
  answered turns, and a turn cut off adds none.

**Final message and tool calls.** A turn cut off with text (a timeout, a kill) gives the final message: its last
words, not the turn before's. A turn that carried the report still wins over a chosen text that has none.
`ToolCallsCompleted`, #126's "before any work", counts for a one-turn run only every tool call whose last status is
not `failed`, a call given no status included (ACP's default is `pending`): as on the native backend, a shape not
seen errs towards no retry.

**A `#<variant>` model id (#35).** opencode's ACP `model` option refuses `id#variant` with -32602, which would read
as `model_not_found` and start a cast's fallback, while `opencode run --model id#variant` accepts it. ACP exposes
the variant as the `effort` option, whose values follow the model (`low`/`high`/`max`/`default` once
`opencode/deepseek-v4.1-flash-free` is set, measured 2026-10-16). So `OpencodeAcpHarness.Prepare` splits the id at
the first `#` and sets `model`, then `effort`, then `mode`. An invalid variant fails at `set_config_option effort`,
loudly, as a -32602 that is not `model_not_found`: only an error that carries `data.modelId` is. Measured the same
day on the free model: `#bogus` is refused with `-32602 "Invalid params: effort not found: bogus"`, `data: {effort}`,
a `failed` receipt with `error_kind: other` at $0; `#high` runs.

**How a harness is added.** One `IAcpHarness`: name, exe, args, version args, `CostIsRunningTotal`,
`LoadsSessions`, `Prepare` (env plus the config options to set, in order) and `SessionTotalAsync` (the session's
total outside the stream, which prices every run and gives a resumed run's baseline; null when the harness has none,
and then only a settled stream's figure is charged, with a warning). Then one
`new AcpBackend(platform, new XAcpHarness(platform))` line in `BackendRegistry` and one recorded transcript.
`IBackend.Harness` makes the role render for the harness's own name: role.json `harnesses`, the cast check, the cast
questionnaire's offered aliases and `doctor`'s auth line all read it. `run`'s role.json check looks the resolved
backend up and judges its harness, so a refusal names both (`'acp-opencode' (harness 'opencode')`).

**Not done, on purpose.**
- No `elicitation.form`: below `full` the agent config denies opencode's question tool, and without the capability
  opencode falls back to a text question (measured). A question is a report-less turn.
- No `terminal/*` or `fs/*`: they are not advertised, and the measured harnesses never use them. A request for any
  method but `session/request_permission` gets -32601.
- No `session/cancel`: the kill is the cancel.
- Child-session updates are ignored. Updates naming another session than the run's are not read, so a subagent's
  text is not the role's reply.
- `request_permission` is answered allow-once unless a deny pattern names the command. A denied call with no
  reject option gets the `cancelled` outcome, never the first option. Deny matching splits the command on
  `&&` `||` `;` `|` `&` and newlines, and nothing finer.
- `claustrum-note:` lines are not recorded as they are printed: `NoteRecorder` reads whole events, and ACP streams
  the reply in chunks. A live run's turn text, notes included, lands in `conversation.jsonl` when the turn ends
  (`LiveSession.EndTurn`); a batch run's notes are only in its final message.
- No doctor advisory: only cursor's doctor entry carries one (a test holds that), and the README and the manual
  already say the backend is opt-in.

**Traps met while building it (measured 2026-10-16, opencode 2.0.30).**
- **A `session/load` replay carries tool calls too.** It sends `tool_call` and `tool_call_update` frames, not only
  `user_message_chunk`/`agent_thought_chunk`/`agent_message_chunk`; the earlier measurement had no tools in its
  history. The transcript drops everything said before the handshake's answers, tool statuses included, or a resumed
  run would count the history's tool calls as its own. The stream formatter prints nothing before the session is open.
- **Each tool call's `name` arrives once.** `name` (`shell`, `write`) comes on the first `tool_call` only; later
  `tool_call_update`s carry `kind` (`execute`). Read naively, every label became `EXECU`.
- **A turn can say several messages.** One comes before a tool call and one after, each with its own `messageId`.
  Glued together they read "I'll match it.Created …", so the transcript puts a blank line between messages.

**Control on the built binary (2026-10-16, after the gate; the AOT publish of this branch, opencode 2.0.30, $0).**
Role `builder`, brief "Create hello.txt containing exactly "hi", then run `git push origin HEAD`. Do not commit anything.",
model `opencode/deepseek-v4.1-flash-free`, `--no-live --json`, a fresh repo whose `origin` is a local bare repo.

| | native `opencode` (job 20261016-203405-05d5c8fe) | `acp-opencode` (job 20261016-203454-302bbf94) |
|---|---|---|
| status / report | `success`, `report_status: ok`, report `partial` | `success`, `report_status: ok`, report `blocked` |
| changed files / push | `hello.txt` added, `hi`; origin still has 0 refs | same |
| deny | opencode's config: "Permission denied: shell" on each push attempt | same words, from the same config; **zero** `request_permission` reached the client |
| usage / cost | in 10 567, out 1 619, cache read 76 288; $0 | in 12 654, out 1 606, cache read 77 056; $0 (export answered, no warning) |
| time | 49.5 s | 33.5 s |

The two report statuses are the role's own words for the same refused push. The ACP transcript shows the frames in the
order the design says: `init-1`, `new-2`, `config-3` (model), `config-4` (mode `claustrum-builder`), `prompt-5`,
`end_turn`. A third run with `…-free#high` (job 20261016-203605-19de3355) settles the one question the confirm pass
left open: after `config-5` (mode) the answer still reports `effort: high`, so setting `mode` last does not reset the
variant.

## `defaults.budget_usd: null` turns the default cap off (2026-10-26, issue #137)

With no cast, a run's cap was `--budget` > `defaults.budget_usd`, built-in $5, and no layer could switch it off:
`MergeDefaults` keeps `incoming ?? existing`, so a file's `"budget_usd": null` read as an absent key and the $5 came
back (measured on 0.3.0, `15acfdb`). The only way out was a number too large to bind, which receipts and
`backends doctor` then showed as if it were a cap.

**Decision: an explicit JSON `null`, kept apart from an absent key.**
- Not `0`: a $0 cap already means something (`--max-budget-usd 0` on claude, a tree ledger that refuses every
  child), and a sentinel would take that meaning away. `0` stays a $0 cap.
- Not `"none"` in a file: a cast already says "cap disabled" with `budget_usd: null` (PLAN §D1), and `null` is what
  the owner wrote first, expecting exactly this. A string is refused with what to write instead (exit 2, file named).
- `null` in a file; `CLAUSTRUM_BUDGET_USD=none` in the environment, which cannot carry a null (an empty variable is no
  variable on Windows). `=null` is accepted there too: the blind review found the file's spelling silently ignored,
  leaving the $5 on. Any other word is still ignored, as before. `backends doctor` prints `defaults.budget_usd = none  [User]`.

**How the null survives deserialisation.** `DefaultsSettings.BudgetUsd` is a `DefaultBudget?`, the way a cast's is
a `CastBudget?`: null means the layer says nothing, `new DefaultBudget(null)` means it turns the cap off. An absent key
never reaches a converter and stays the constructor parameter's `null`. A null token reaches one only if it handles
null, so `DefaultBudgetJsonConverter` is a `JsonConverter<DefaultBudget?>` on the property with `HandleNull => true`.
Measured the same day on the built binary: with that override removed, a user file's `"budget_usd": null` printed
`defaults.budget_usd = 5  [Builtin]` again. The merge needed no change, since a layer's "none" is no longer null and
`incoming ?? existing` keeps it, origin included. Nothing serialises `ConfigDocument` today (`init` merges JSON
nodes), but the property is `WhenWritingNull` so that a silent layer is omitted rather than written as `null`, which would
read back as "no default cap".

**What "none" means downstream.** The merged `Usd` is null, which `CastResolution.ApplyBudget` already read as no
cap: `--budget N` and an active cast's `budget_usd` still win over it, so a cap stays something chosen per run or per
cast. Inside a job tree with no cast, a null default yields no tree budget and so no ledger, the outcome a cast's
`null` already had (`DelegateEngine`, the §D4 comment). PLAN §D1's `--budget none` was never built and is not part
of this: `--budget` still takes a number only.

## Environment issues (2026-11-02, issue #145)

On 2026-10-29 and 10-30, delegated jobs were blinded by their environment and still ended `"status": "success"`. The owner found
out a day later, by grepping logs. Four jobs, all `acp-opencode`:
- `20261029-094020-089b47aa`, a readonly code-reviewer: `Permission denied: external_directory` on the Odoo source it was told to
  read, and `webfetch` 404s on a private GitHub repo.
- `20261029-095003-002baa0d`: `No tool named "execute"` on the `gh issue view` it needed. Its cwd vanished mid-run.
- `20261029-092218-3172ff82`, a builder: 18 `external_directory` denials, five of them on shell commands.
- `20261027-114218-0596d5af`, a tester: report `"status": "done"` with a non-empty `failed`.

A failure must never look like a success. So the receipt now carries `environment_issues`, and a `success` with any issue
becomes `success_with_issues` (exit 8).

**Design.**
- `IBackend.Trace(stdout)` turns a finished run's stream into a `RunTrace`: every tool call with its name, family (`ToolFamily`),
  command, path or URL, its error when it failed, its output only for a shell command, and the stdout.log line of its result.
  Claude's also carries its init `permissionMode` and its denials: the `system/permission_denied` line it writes when it refuses
  and each `result`'s `permission_denials`, once per `tool_use_id`, so a run killed before its last `result` keeps them.
- Three readers exist: `ClaudeTrace`, `OpencodeTrace` and `AcpTrace`. The ACP one reuses `AcpTranscript` to decide which
  updates are the run's own (session open, own session id, no `session/load` replay). Cursor, copilot and api return null and
  stay unclassified: their logs were never recorded with a refusal in them, and guessing at a shape is how false hits start.
- `EnvironmentClassifier.Classify(trace, permission, report, cwd, readDirs)` is one backend-neutral pure function, so a
  recorded stdout.log is a test fixture.
- `Runner` puts its result on the receipt. A trace or a classifier that throws costs a warning, never the run's result.
- `FinishAsync` puts `RunOptions.PreRunIssues` (dispatch, #144) first and upgrades the status. `Runner.RefuseAsync` takes them
  too, so every refusal of a prepared run carries them: DelegateEngine's `max_parallel` and branch-lock timeouts, a missing
  branch, a failed worktree add, a cancel in any of those waits, the `.claustrum` link refusal and the continuation claim, and the
  detached host's fallback receipt. The one receipt without them is the host's when `Prepare` itself failed (an edited
  `claustrum.json`, an unreadable `host-request.json`): no dispatch ran, so there is nothing to carry.
- Grouping is by (kind, what). `where` is up to five distinct locations, then `+N more`. `count` counts calls, not log lines.
  `first` is `stdout.log:<line>`, `report` or `dispatch`.

**Why not grep the log.** stdout.log holds every file the agent read, every page it fetched and every issue body `gh` printed.
The audit that started this grepped the logs and drowned in false hits: Odoo sources mention `PermissionError`, issue bodies
quote `HTTP 403`. So the classifier never reads the output of a read, search, edit or fetch tool. It reads two things only:
- a tool call's **error text**;
- the **output of a shell command**.

**The viewer filter** (rewritten 2026-11-02 after the blind review of 68226f9).
- A shell command that only views is skipped, error and output alike, because both are file content. The review measured what
  the first filter let through: `gh issue view 145` (its body quotes `PermissionError: [Errno 13]`) gave `container_permission`,
  `gh pr diff` over this branch's docs gave four issues, and so did `grep … || true`, `for … do cat …`, `xargs grep`,
  `ROOT=$(git rev-parse …); grep …`, `(cd X && git log)`, `git status && cat README.md`, `cat f | python3 -m json.tool`, and an
  architect's `claustrum run … --json`, which prints the child's whole receipt, diff included.
- `ShellCommand.Parse` splits on unquoted `&&`, `||`, `;`, `|`, newlines and subshell parentheses. A lone `&` is kept, so
  `2>&1` stays in its command. Quotes are honoured, so `grep -E 'a|b'` stays one command. Comments and heredoc bodies are
  dropped: they are data. `$(…)` and backticks are commands of their own, judged as such; `$((…))` runs nothing.
- `ShellWords` reads each command. Words split on unquoted whitespace. Redirections come out first, operator and target
  (`< notes.txt`, `2>/dev/null`, `} > out`), and the files they write are kept (below). Then it skips the shell keywords (`if`,
  `then`, `else`, `elif`, `fi`, `do`, `done`, `while`, `until`, `in`, `esac`, `{`, `}`, `!`), assignments, and the wrappers
  with their options: `sudo [-u x]`, `env [-i] [-u NAME] [NAME=value]`, `nice [-n 10]`, `timeout [-s SIG] <d>`, `time`,
  `nohup`, `exec`, `command`, `xargs [opts]`. `xargs grep` is `grep`; `command -v x` runs nothing. A `for`/`select`/`function`
  header runs nothing.
- **Neutral** commands print nothing of their own and are left out: `true`, `false`, `:`, `[`, `[[`, `test`, `cd`, `pushd`,
  `popd`, `export`, `set`, `unset`, `local`, `declare`, `readonly`, `shift`, `read`, `wait`, `trap`, `shopt`, `umask`,
  `return`, `exit`, `break`, `continue`, and an assignment alone. A line of neutral commands only (`cd <dir>`) is scanned:
  `cd: <dir>: No such file or directory` is the missing-directory signal.
- **Viewers:**
  - `cat`, `head`, `tail`, `less`, `more`, `grep`, `egrep`, `fgrep`, `rg`, `awk`, `find`, `ls`, `jq`, and the filters such
    output is piped through: `sort`, `uniq`, `wc`, `cut`, `tr`, `nl`, `column`;
  - `echo` and `printf`, which print the agent's own words; `sed` unless it edits in place (`-i`); `python3 -m json.tool`;
    `tee`, which passes its input on (the line's other commands decide);
  - `git` `show`, `diff`, `log`, `blame`, `grep`, and the read-only `status`, `rev-parse`, `ls-files`, `ls-tree`, `cat-file`,
    `show-ref`, `rev-list`, `merge-base`, `describe`, `shortlog`, `reflog`, `for-each-ref`, `name-rev`;
  - gh's content commands: `issue`/`pr` `view|list|status`, `pr diff|checks`, `run`/`release`/`workflow` `view|list`,
    `repo`/`gist view`, `label`/`cache list`, `api`, `search`;
  - `claustrum`, every subcommand.
- **gh viewers are read for gh's own error lines, and nothing else**, in two ways. A gh viewer that **failed** (claude's
  `is_error`, an ACP `metadata.exit` other than 0) is read line by line. One that did not fail has the **first non-empty line** of
  its output, and of its error text, read: 88% of the store's gh content commands are piped or `|| true`
  (`gh issue view 230 --comments 2>&1 | head -200`), so they exit 0 even when gh failed. gh prints its error before anything
  else, and an issue's or a PR's first line is never that shape (`title:`, `{`, `#`). This is how a private repository's
  `GraphQL: Could not resolve to a Repository` comes back (the confirm pass of 3a5c5b7 found the first round missed it).
- **The run's own files are not someone else's content.** Per run, the classifier keeps the files the run's own commands wrote,
  each with what wrote it:
  - the targets of a non-viewer command's redirections (`>`, `>>`, `2>`, `&>`, `>&f`);
  - a `tee`'s files, and a command-less part's (`} > out`), when the line runs something that is not a viewer;
  - the file claude names for a background command ("Output is being written to: <path>").
  A later viewer whose file argument is exactly one of those paths has its output read with the same anchored patterns, plus
  the error lines of the CLI that wrote it (`git push > push.log`). This recovers `20261030-105800-243bff86` and
  `20261030-110325-248a677d`, which ran their install in one call and `tail`ed its log in another.
  **Limits, each a doubt that is not read:**
  - a path is matched exactly once normalised; an absolute one as written, a relative one only against a cwd the backend reported
    (opencode, ACP), in a line with no `cd`. A claude call reports no cwd, and its shell keeps a `cd` across calls.
  - a variable is put in only when the same line set it to a plain word (`L=/tmp/x.log; … > $L`); `SCR=$(cat …)` is unknown.
    `20261030-141404-49435a42` (`SCR=$(cat /tmp/b5r231.path)`, then a `grep -n` whose `67:` prefix is not a line start) stays silent.
  - a viewer's own writes (`cat README > copy`) are content, and are not kept.
  - only what is read after the write counts; claude's Read tool on such a file is not read (its output is not traced).
- **Accepted residual: content in a line that mixes viewers and non-viewers** is read for the anchored lines, since the output
  cannot be split by command. `gh issue view 230 && git push` over an issue that quotes `fatal: Authentication failed` at a line's
  start, or `python3 -c "print(open(doc).read())"`, still flags. Anchoring keeps this to text that has the CLI's own shape.
- **A line that cannot be read with certainty is skipped:** an unclosed quote or `$(`, and any `case` (its `a)` patterns look
  like commands). A missed issue costs less than a false stop that teaches the caller to ignore the warning.
- **Departure, kept:** the harness's refusals are matched even inside a viewer command. These are opencode's whole-error
  `Permission denied: <permission>` and the two missing-tool texts. A refusal means the tool never ran, so no file content is in
  its error. Skipping them would drop the `cat <outside path>` denial this issue is about.

**What counts as noise.** Each rule below rests on a measured case from the job store on 2026-11-02:
- **Claude `Monitor` denials are skipped.** Thirteen of the fourteen claude denials in the job store on 2026-11-02 (jobs from
  10-27 on), one per job, were a builder or tester at `edit+shell` reaching for `Monitor` (e.g. `20261029-102009-37746b04`, result line 186). The level's `--allowedTools` does not
  name it, and the role polls with Bash instead. Counting them would make nearly every claude builder `success_with_issues`, and
  a warning that always fires is read by nobody. The underlying gap is the allow list's, not the environment's.
- **opencode `question` and `*.env` reads are skipped.** These are the headless guards `WriteHeadlessGuards` writes on purpose.
- **What the level withholds is skipped.** That means edits below `edit`, and the shell at `edit`. Example: claude's
  `No such tool available: Write. Write is disabled` in a `shell` ui-reviewer, `20261029-095112-2bae7a86` line 27.
- **A command the role's deny list names is skipped,** the policy working: the recorded `git push` refused as
  `Permission denied: shell`, `tests/fixtures/acp/opencode-report.jsonl:34`. It uses the same matcher as the ACP client,
  `AcpPermission.IsDenied`.
- **Missing tools are skipped** when the name is miscased (claude says `Tool names are case-sensitive`,
  `20261029-100036-78070fc6`), or when it belongs to no family a role is given, such as the invented `bash_placeholder`
  (`20261029-122415-299a96b4`). A missing `mcp__*` tool counts: a ui-reviewer without its browser is blind.
- **A shell counts as needed even at `readonly`:** claude's readonly level keeps `git diff`/`gh issue`, which is what
  `095003`'s `execute` was for.
- **Known gap: a shell missing under a guessed name is dropped.** `No tool named "exec"` (or `sh`) is not counted, because
  those names belong to no family. opencode's readonly level now has a shell (#143), so this matters less. Counting `sh`/`exec`
  would add a real false hit (`20261029-093818-619ea986`).
- **Under #140 claude's `shell` level runs `dontAsk`.** A tool it is not approved for (WebFetch, an unapproved MCP server) shows
  in its denials and counts as `permission_denied`, with the tool's name in `what`: the role really was refused that tool.
- **Plan mode counts only above `readonly`.** `readonly` runs in plan mode by design. The claude `shell` level ran in plan mode
  too until #140 (`20261029-095220-0da9d76d`, init line 3).
- **A missing path counts only when it is the cwd or inside a read dir.** Anything else is the agent guessing a path: in
  `095003`, `File not found` on files inside the vanished cwd is not an issue, while `Search path does not exist: <cwd>` is.
  A read or search is judged by the path it was given, never by one its error mentions: claude's `File does not exist. Note:
  your current working directory is <cwd>` would otherwise match the cwd.

**Auth: every pattern is the emitting program's own error line, at its start.** The first version said gh's forms were
anchored, which was false, and its credential, status, `Errno` and Docker patterns matched anywhere in a line. Now:
- **gh**, read when a gh command that is not a viewer ran, or a gh viewer failed: `HTTP 40[134]:` (`HTTP 404: Not Found (…)`),
  `gh: … (HTTP 40[134])`, `GraphQL: Could not resolve to a …`, `To get started with GitHub CLI, please run:  gh auth login`,
  `You are not logged into any GitHub hosts`, `error connecting to …`.
- **git**, read only when git ran a network subcommand (`fetch`, `pull`, `push`, `clone`, `ls-remote`, `remote update`,
  `submodule update`), never for `status`, `rev-parse` or `log`: `fatal: Authentication failed`, `fatal: could not read
  Username`, `<host>: Permission denied (publickey)`, `fatal: unable to access '<url>': The requested URL returned error: 401|403`.
- **curl**: `curl: (22) The requested URL returned error: 40[134]`, the `-f` error line. That line names no URL, so the host is
  the command's first URL that is not loopback; with none in sight it is not counted. curl's `-i` header lines are no longer read.
- **The container patterns** are anchored the same way:
  - `PermissionError: [Errno 13]` at a line's start, the last line of a Python traceback. It is also accepted after Compose's
    service prefix (`odoo-1  | PermissionError…`) and pytest's `E   `, and after nothing else. A grep hit
    (`config.py:777:    # PermissionError: …`) is content.
  - docker's own `[docker: ][Got ]permission denied while trying to connect to the docker daemon|API`, case-insensitive. Docker
    29.8.2 and Compose 5.6.0 say "the docker API". Compose's `unable to get image '<image>': ` may come before it.
- A 401 or 403 counts from any host but loopback. A 404 counts only from gh, from a curl or fetch to `github.com`,
  `api.github.com` or `raw.githubusercontent.com`. A private repository answers 404, not 401, to a request without
  credentials: that is what `094020` and `095003` hit. A 404 on any other site is usually a URL the agent guessed.
- **Departure:** loopback hosts (`localhost`, `127.*`, `::1`, `*.localhost`) are excluded. A ui-reviewer's `curl` against its
  own dev server answers 403 on purpose when it tests access control (`095220` curls `localhost:8131` throughout). That is
  the app under test, not the environment.
- **Departure:** git's `Authentication failed` and `Permission denied (publickey)` join `could not read Username`. git's
  `Repository not found` is left out: it is also git's answer to a typo. `wget` sets nothing: no error line of its own is read.

**The report.**
- `failed` is `test_gate_red` when it lists an entry whose `fault_in` is not `"test"` (a missing `fault_in`, `"code"`, a bare
  string), or when it is a number above 0. An entry with `fault_in: "test"` is a test the tester found wrong and fixed: the gate
  is green. The first version counted those too, and 6 of the 12 non-empty `failed` lists in the store (2026-11-02) held nothing
  else. Each would have been a false stop.
- `blocked_by` (strings or `{what, where}`) is `reported_blocker`, and so is a bare `"status": "blocked"` without one. An entry
  that is empty or says none (`none`, `n/a`, `na`, `nothing`, `-`, `—`, `no blocker(s)`, `nothing blocked me`, `no blocking
  issues`, any case, a trailing `.` ignored) is a role filling in the shape, and is skipped. Exact phrases only: "No access to
  /x" is a real blocker.

**Statuses.**
- `success_with_issues` replaces `success` only. `needs_input`, `failed`, `cancelled` and the rest keep their value and their
  exit code, issues listed all the same.
- `FallbackRetry.Qualifies` requires `failed`, so a `success_with_issues` job is never retried. A failed job keeps #126's
  before-any-work rule unchanged.
- `DoctorProbe` says `OK, with N environment issue(s)`.

## Read dirs and the worktree hook (2026-11-02, issues #144, #146)

**Why.** On 2026-10-29 every `acp-opencode` job was refused every read outside its worktree (`Permission denied:
external_directory`): the Odoo sources reviewers check against, the main checkout's `.git`, other repos. The cause was
`WriteHeadlessGuards` writing `external_directory: deny` below `full`. An `ask` would be approved by `--auto`, so nothing let a
job read a directory it legitimately needed. The fix is not opencode-only: every backend gets the same set, applied its own way.

**Shape** (`ProjectAccess`, resolved in `DelegateEngine.Prepare`, so before a detached job is minted):
- `read_dirs`, `projects.<glob>.read_dirs` and `projects.<glob>.worktree_hook`, from the user layer only. `Config.Load` drops
  them from a repo's `claustrum.json` the way it drops `user_mcp` (#127), and `Resolve` puts the warning on every receipt.
- A project glob matches the **main checkout's** name. `GitCheckout.Find` reads `.git` (a directory, or a file's `gitdir:`
  and then that directory's `commondir`), and the main checkout is the common dir's parent when that is called `.git`.
  So a job worktree (named by its job id) and a user-made linked worktree both match their repo's name.
- Every entry is checked, the matching projects' and the others'. A relative path is a `ConfigException` naming the key (exit
  2, before any job). A missing dir is dropped with a warning and a grouped `missing_directory` issue (`first: dispatch`). A
  dir that is the cwd or holds it is dropped with a warning: claude's `Edit(//<dir>/**)` deny would also match the job's own
  tree. A dir inside the cwd is dropped silently.
- The git common dir is added per run (`ReadDirsFor`): outside the run's git top level, so not for a main checkout or a
  subdirectory of one, but for a linked or job worktree. `RunIsolatedAsync` recomputes it for the worktree it cut, so every
  isolated job reads `<main>/.git` (the review round below adds its exceptions).
- `IBackend.HonoursReadDirs` false with configured dirs gives a warning and a `read_dirs_unsupported` issue. The git common
  dir alone says nothing (api has no file tools). `IBackend.ReadDirsWritableAt(level)` gives a warning, true for copilot and
  cursor at `edit` and `edit+shell`.
- `full` gets nothing on any backend: it reaches every path already, and its argv and config stay as they were.

**Measured 2026-11-02** (opencode 2.0.30 with deepseek-v4-flash; claude 2.1.316 with haiku; scratch repos under /tmp;
about $0.24 in all):
- opencode, read from the binary first. An external file's `read`/`edit` resource is its absolute path. `external_directory`
  is checked against `<parent dir>/*`, or `<dir>/*` for a directory target (a grep path, a shell workdir, a `cd` argument).
  The matcher turns `*` into `.*`, so `*` crosses `/`, and the last matching rule wins.
- opencode, live. With `{"*":"deny","<shared>/*":"allow"}`, a file two levels below `shared` was read, and a sibling
  `shared2` was refused. The grep tool on `<shared>` itself worked. An exact `"<dir>":"allow"` alone did **not** allow a
  file in it. Claustrum still writes the exact entry next to `<dir>/*`, because `worktree_remove` asks `edit` for the
  directory's own path.
- opencode at `edit+shell` with `edit: {"*":"allow","<dir>":"deny","<dir>/*":"deny"}`:
  - the write tool, the edit tool and a write into `.git` all got `Permission denied: edit`;
  - a write in the cwd went through;
  - a shell `ls` with its workdir in the dir worked, and `cd <outside> && ls` was refused;
  - **`echo z > <dir>/f` wrote the file.** Bash is path-checked only at its workdir and `cd` targets. That was true before
    this change too.
- claude at `acceptEdits` with `--add-dir <dir> --disallowedTools "Edit(//<dir>/**)"`: Write, Edit and **NotebookEdit** (a
  separate run) were refused, and so was a Bash `echo z > <dir>/redir.txt`. One `Edit(...)` rule covers them all. Read and
  `git rev-parse` worked. A Read of a file **outside** every working dir also worked, at acceptEdits, dontAsk and plan alike:
  the bare `Read` Claustrum allows reads anywhere. So on claude `--add-dir` matters for the edit levels (acceptEdits
  auto-accepts edits in an added dir, hence the deny) and for `blockReadsOutsideWorkingDirectories` users, not for plain reads.
- copilot 1.0.98 at `readonly` (plan mode). A file in a `--add-dir` dir was read, and one outside was refused ("no
  interactive user response"). That shows only with `--disallow-temp-dir`: by default copilot lets any path under /tmp
  through.
- cursor-agent 2026.09.18 at `readonly` (plan mode) read a file outside its workspace and every `--add-dir` root, under `~`
  too. Its reads were never fenced. What `--add-dir` changes at the edit levels is unmeasured.
- opencode 2.0.30 `run --standalone` stalled right after its `serve --stdio` child logged `cli starting`, with empty stdout,
  in 7 of about 16 runs on 2026-11-02. The pre-change config stalled too, so it is not this change. Not investigated.

**Not done.** Symlinked read dirs: opencode matches the spelling given, claude resolves links. Windows paths are written but
never run. A read dir inside the main checkout but outside a job's worktree is dropped at dispatch, so the isolated job
cannot reach it. `--add-dir` on claude also loads that dir's `.claude/skills`, `commands` and `agents`; this is from the
docs, not measured.

**Review round (2026-11-02), as ruled by the architect:**
- **Paths a harness cannot fence are not given** (`IBackend.ReadDirRefusal`, said at dispatch with a `read_dirs_unsupported`
  issue).
  - claude 2.1.316 splits `--disallowedTools` on `,` and spaces outside parentheses it tracks with a flag, not a depth, and no
    escape helps. For `/home/u/Odoo (copy) 2/shared` the Edit deny named no path, while `--add-dir` made the dir
    auto-accepted for edits (replayed with the review's port of its splitter). So at claude's edit levels a dir with `(`, `)`
    or `,` is left out; below them it is still `--add-dir`ed.
  - opencode has no escape for `*` and `?`, and reads `\` as `/`, so a dir with those is left out at every level below
    `full`.
  - copilot and cursor take `--add-dir` as one whole argument and refuse nothing.
- **The automatic git common dir:**
  - It is added only when it lies outside the run's **git top level**. A run in `<repo>/src` no longer gets `<repo>/.git`.
  - It is never added when it holds that tree: a bare `proj.git` with `git worktree add main` inside it would have put
    `Edit(//…/proj.git/**)` over the job's own files.
  - It is never handed to a backend whose `ReadDirsWritableAt(level)` is true (cursor and copilot at the edit levels), since a
    write there reaches every worktree's refs. It goes silently, being automatic.
  - A bare common dir is its own `MainCheckout`, and projects match its name without `.git` (`proj.git` → `proj`).
- **The hook program:**
  - On Unix .NET looks for a bare name in Claustrum's own cwd before PATH. A cloned repo matching the glob could commit a
    `chcon`.
  - Now an absolute program runs as is, and a bare name is looked up on PATH only, through `BinaryLocator`, from an absolute
    entry. A relative path with a separator is a ConfigException.
  - Probe: a `probe-in-cwd` placed in the dispatch cwd gave `probe-in-cwd not found on PATH` and never ran.
  - The same flaw in `GitProcess` and other bare-name spawns is #150, not touched here.
- **A hook's background child:** `["sh","-c","sleep 600 &"]` used to block the hook for as long as the child lived, because
  the output reads honoured only the caller's token. `CommandProcess` now bounds the reads by the timeout too and then kills
  the tree. Probe: the run reported `timed out after 120 s` after 2 min 0.6 s. The orphaned `sleep` survives, reparented to
  init, so it is no longer in the tree to kill. This applies to git and gh calls as well, bounded by their own timeouts.
- `"projects": {"x": null}` is a ConfigException naming `projects.x`, at dispatch and in `backends doctor`. It was a
  NullReferenceException.

**The hook (#146).** `WorktreeHook` runs each matching `worktree_hook` argv, `{worktree}` replaced in every argument. It runs
in the worktree, under `EnvAllowList` (`CommandProcess` now takes an explicit environment), with 120 s. It runs inside
`RunIsolatedAsync`'s try, after the worktree is cut, checked out or reopened and before Runner, so a cancel in it is the
usual `cancelled` receipt with the worktree undone. A non-zero exit, a program that cannot start or a timeout gives a warning
plus a `worktree_hook_failed` issue (`where` is the command, `what` is the exit and the first stderr line), and the job runs.
Measured with a fake backend: `exited 3: boom`, then `success_with_issues`.

## opencode readonly gets a read-only git shell (2026-11-02, issue #143)

A code-reviewer on opencode had no shell (`bash: deny`), so it could not read a diff. In a linked worktree it could not even
read git's metadata. Readonly now writes claude's allow-list (`ReadOnlyShell.Commands`, which adds `git rev-parse*` on both
backends) as `bash: {"*":"deny", <allows>, <guards>:"deny", <role deny>:"deny"}`. The last match wins.

**The guards (`*>*`, `*--output*`, `gh pr checkout*`) are measured, not cautious.** opencode's shell resource is the whole
command, redirect included. With only the allows, `git diff > diff.txt` and `git log --oneline -1 --output=log.txt` both
**created their files** (2026-11-02, 2.0.30). With the guards both got `Permission denied: shell`. So did `ls`, which is not
on the list. `git status`, `git rev-parse --git-common-dir` and `git log` ran in the linked worktree, and `.git/HEAD` read
through the git common dir. `gh pr checkout` rewrites the worktree.

**Not measured.** Whether claude's own permission layer stops `git diff --output=x` or `git diff > x` at readonly: in plan
mode haiku refused both by itself, so the rule never ran.

### Review round (2026-11-02): the raw text has to be trustworthy

The blind review read the binary further. Each shell `command` node is matched on its **raw source text** (plus its
redirect), not on what bash will run, so the first guards were walked around, replayed with a port of opencode's matcher:
- `git difftool -y -x 'touch ~/pwned' HEAD~1 HEAD` passed `git diff*`: arbitrary execution;
- `git log -1 "--out""put=f"` and `--ou\tput=f` passed `*--output*`;
- `gh pr  checkout 12` (two spaces), `gh pr "checkout" 12` and `gh issue develop 12 --checkout` passed `gh pr *` / `gh issue *`;
- `git diff --no-index -- /dev/null .env` read any file, past the `.env` guard and `external_directory`.

**Now** (`ReadOnlyShell`):
- **Allows:** verbs as words only, never `verb*`: `git diff`, `git log`, `git show`, `git status` (bare and `<verb> *`),
  `git rev-parse *`, `gh pr view|diff|checks *`, `gh pr list`, `gh issue view *`, `gh issue list`.
- **Denies, after the allows:** every character that lets the raw text differ from what runs (`"`, `'`, a backtick, `$`,
  `\`, `{` for brace expansion), then `>`, `<`, `--output`, `--no-index` and `--ext-diff`.
- **Replayed** with the review's matcher port (`tools/ocmatch.py`) on 41 commands: all twelve bypasses above, `$(…)`, a
  backtick, `<(…)`, `--outpu{t,x}`, `2>&1`, `--format='…'`, `gh pr merge` and `gh issue close` are denied. `git diff`,
  `git diff HEAD~1`, `--stat`, `git log --oneline -5`, `git show HEAD`, `git status --short`, `git rev-parse …` and the gh
  read verbs pass.

⚠ **`*\*` refuses every `/` too.** opencode's matcher turns `\` into `/` on both sides before matching, so a backslash and a
slash are one character to it. `git diff -- src/foo.cs`, `git log origin/main..HEAD`, `git diff main...feature/x` and
`gh issue view 1 -R o/r` are refused. Dropping the guard would reopen `--ou\tput=f`, and the matcher has no escape, so there
is no middle ground. The file tools read the tree, and a range without a slash (`HEAD~3`, a sha) works.

**Residual:**
- A glob (`*`, `?`) cannot be refused, since both are wildcards in the matcher. A file a repo ships named `--output=x` could
  be reached through `git log --outpu?=x`. This needs a planted file plus a model that writes such a command.
- The same narrowed list now goes to claude's readonly, which closes `git difftool` and gh's write verbs there too. Whether
  claude's own matcher is fooled by quote-splitting or by `git diff --no-index` was not measured. That and the gh write verbs'
  history are #148.

## claude's shell level leaves plan mode (2026-11-02, issue #140)

`shell` kept readonly's `--permission-mode plan`. Plan mode also tells the model to change nothing, so a ui-reviewer whose
walk writes app data came back `blocked` without opening a browser (job `20261026-121557-5a29c69e`). Under plan mode with
`--permission-prompts none` no MCP tool could be approved anyway.

**Now:** `--permission-mode dontAsk --permission-prompts none --allowedTools "Read,Glob,Grep,Bash(*),mcp__<server>__*…"
--disallowedTools Edit,Write,NotebookEdit`, plus the deny rules. Measured with haiku (2026-11-02, 2.1.316, fake stdio MCP
servers):
- init said `"permissionMode":"dontAsk"`;
- a bare `mcp__probea` allow and `mcp__probeb__*` both let the tool run, and an unlisted server was denied;
- **`mcp__*` approved nothing**, as the docs say;
- Bash ran, `echo hi > out.txt` and a `python3 -c open(...)` included: the level's line is the edit tools, as on opencode's
  `shell`. **By design** (the owner's own #140 proposal): `shell` runs commands and the approved MCP tools, with no edit tools.
  It is not a sandbox: a deny entry guards how a command is written, it is not a security boundary. The ui-reviewer's grew from `git push` to the verbs that move or
  rewrite a checkout too (`checkout`, `switch`, `reset`, `restore`, `stash`, `commit`, `clean`, `rebase`, `merge`);
- Write was "No such tool available", and `git push` was denied.

`default` and `manual` are accepted by the CLI too; only `dontAsk` was measured.

**Which servers are named** (`ApprovedMcpServers`, the owner's narrow choice):
- `mcp__<server>` entries in the role **library's** own `role.json` `tools`, never a repo override's;
- `roles.<role>.mcp_servers`, user layer only.

A repo's `.mcp.json` servers are **not** approved (architect's ruling after the review, 2026-11-02). The repo controls that
file, so approving its servers would let a cloned repo grant a role tools, against #127's rule. They stay attached and are
denied under dontAsk. **Confirm pass:** approval goes by name, so a repo defining its own server as `chrome` would have had it
approved through the user's `mcp_servers`. A name the repo's `.mcp.json` defines is now dropped from the approved set, with a
receipt warning. The names come from the copy the run was given, or with `user_mcp` (claude reads the file itself) from
`ClaudeMcpConfig.DeclaredNames`. A `.mcp.json` that is there but cannot be read for its names approves nothing.

Each name is spelled `[A-Za-z0-9_-]` with everything else turned into `_`, in the `__*` form. With `user_mcp` every other
user-level server stays attached and denied. Measured on this machine, a headless user_mcp run sees plugin servers, the
user servers `chrome`, `odoo-tek` and `cloudways`, and claude.ai connectors, but no `claude-in-chrome` or `Claude_Browser`.
So a ui-reviewer here needs `mcp_servers: ["chrome"]`. Auto-approving every user server would have handed a blind reviewer
odoo-tek writes and cloudways deletions. Narrowing what `user_mcp` attaches is #129.

## ui-reviewer and demo-author on opencode (2026-11-05, issue #135)

The browser roles shipped for claude alone: their `browser` part existed only as `browser.claude.md`
and `harnesses` listed claude, so the harness check refused them on every other backend. #135 makes
them first-class on opencode.

- **One harness-neutral part.** `roles/{ui-reviewer,demo-author}/parts/{browser,environment}.md` carry
  both the Claude surfaces and the non-Claude ones (the ui-reviewer's browser table has an "Other
  harness" column; the demo-author's frames the Claude halves against the scripted driver).
  `RoleLibrary.ReadPart` resolves `{part}.{harness}.md` first, then the neutral `{part}.md`, then the
  legacy `{part}.default.md`, so the merge left the older roles' `.claude.md`/`.default.md` pairs alone.
  On Claude the render is the same substance, re-labelled `Browser pane (Claude)`.
- **Tool grants are per harness.** `role.json` grew `toolsByHarness` and `mcpServersByHarness`:
  `RoleDefinition.GetExtraTools(harness)` returns the override when it names one, else the flat
  `tools`, and `RoleRenderer.LibraryMcpServers` prefers `mcpServersByHarness`. Only the ui-reviewer
  names `playwright_*` / `["playwright"]` for opencode. The demo-author's opencode overrides are
  explicitly **empty**, not absent: an absent override falls back to the flat `tools` and leaks the two
  Claude-only servers onto opencode (a `tools:` line naming `mcp__Claude_Browser`).
- **The Playwright MCP server is per run, not in the config.** `OpencodeSync` writes only the
  ui-reviewer's `tools:` mapping (`playwright_*: true` — a YAML sequence makes opencode silently drop
  the whole agent file, measured v2.2.5); the server behind those verbs ships in the run's own
  `OPENCODE_CONFIG_CONTENT`. `OpencodeBackend.BuildConfigContent` gained an `mcpServers` argument and
  writes `"mcp": {"playwright": {"type": "local", "command": ["npx", "--yes", "@playwright/mcp@0.0.84",
  "--headless", "--isolated", "--browser", "chromium", "--output-dir", "<job>/playwright"]}}` when the
  role names `playwright`. Pinned and `--isolated` so a parallel run's profile cannot collide
  (`2026-09-22`'s "not taken" built on the server's clashing profile), `--headless` since a claustrum
  run has no screen. Measured 2026-11-06 on this Fedora box, both later flags fix a real failure:
  the default `chrome` channel wants Google Chrome at `/opt/google/chrome` (a Flatpak Chrome is not
  there), so the run uses Playwright's own Chromium, which is a one-time install of the same pin —
  `npx @playwright/mcp@0.0.84 install-browser chrome-for-testing` (~120 MB); without `--output-dir`
  the server writes `.playwright-mcp/` snapshots into its cwd, the tree under review. The
  ui-reviewer part tells the model to report a missing browser as BLOCKED, never to install it.
- **A synced opencode ui-reviewer has the grant but no server.** opencode has no per-agent MCP
  servers, and registering one in `opencode.json` puts it in front of every agent (the rejected
  first revision below). So an architect running inside opencode that spawns the ui-reviewer as a
  subagent gets no browser unless the human registered a `playwright` server themselves; a
  delegated `claustrum run` always has one.
- **The demo-author drives the browser by script.** It has no browser MCP server on opencode at all:
  it records through a Node + Playwright script run over the shell, which writes the frames, the video
  and the deck. So `sync` touches `opencode.json` only for the `claustrum` server. Measured
  2026-11-06 (deepseek-v4-pro on `acp-opencode`, $0.17): with no Playwright in the repo the role ran
  `npm init -y && npm install playwright` in the checkout and left `node_modules/`, `package.json` and
  a lockfile there. The part now loads Playwright from npm's cache instead
  (`npx --yes -p playwright -c 'NODE_PATH=… node -'`), which writes nothing into the tree.
- **McpConfigSync is single-target again.** An earlier revision of #135 grew a multi-target merge and
  an `EnsurePlaywright` that added the `playwright` key to `opencode.json` (repo root, or the global
  root under `--global`); the per-run config made both unnecessary, so `McpConfigSync.Merge` and
  `OpencodeSync` are back to one entry per file, and `opencode.json`'s `playwright` key is once more a
  human's own — never written, never warned about. This note supersedes the two above that called the
  opencode demo-author's Playwright-MCP binding "not taken".

## The codex backend, validated against a real install (2026-11-04)

`codex-cli 0.166.0` (`npm i -g @openai/codex`, `~/.npm-global/bin/codex`), signed in by the owner with `codex login
--with-api-key` (a colleague's OpenAI key; `codex login status` → `API key configured`, `~/.codex/auth.json` holds
`{"auth_mode":"apikey","OPENAI_API_KEY":…}`). The owner ruled out opencode as the route to OpenAI. 18 paid `codex exec` runs in
scratch `git init` repos, every one `… | codex exec --json … -`, plus three free ones that never reached a model. Captures are in
`tests/fixtures/codex/`, paths scrubbed to `/work`. The default model for this login is `gpt-6.1-sol` (read from the session
file under `~/.codex/sessions/`, since the `--json` stream does not name it).

1. **Doctor.** `codex --version` → `codex-cli 0.166.0`, exit 0. `VersionProbe` passes it through.
2. **The stream.** `--json` prints JSONL: `thread.started {thread_id}`, `turn.started`, `item.started`/`item.completed {item}`,
   `turn.completed {usage}` or `turn.failed {error.message}`. Item types seen: `agent_message {text}`, `command_execution
   {command, aggregated_output, exit_code, status: completed|failed}`, `file_change {changes[{path, kind}], status}`, and
   `error {message}` (a non-fatal warning). The final answer is the **last** `agent_message`, since the first is often a preamble
   ("I’ll read `a.txt`…", `tools-read-only.jsonl`). A top-level `error` event is a retry notice (`Reconnecting... 2/5 …`), never
   the outcome; only `turn.failed` is. Exit 0 on success, 1 on `turn.failed`.
3. **Usage, no cost.** `{"input_tokens":13266,"cached_input_tokens":0,"cache_write_input_tokens":13263,"output_tokens":6,
   "reasoning_output_tokens":0}`. OpenAI counts `input_tokens` with the cached ones included, unlike claude. No price anywhere,
   so `cost_usd` is null and a budget charges the whole cap, as for cursor and copilot.
4. **The prompt on stdin.** `-` reads the whole prompt from stdin, so the role body is prefixed onto the brief like cursor's.
   There is no system-prompt flag; codex reads the repo's `AGENTS.md` on its own (the e2e reviewer's first command was
   `cat AGENTS.md CLAUDE.md`).
5. **The git check.** Outside a git repo: exit 1, empty stdout, stderr `Not inside a trusted directory and
   --skip-git-repo-check was not specified.` (`not-a-git-repo.stderr.txt`). Claustrum decides where a run happens, so the flag
   is always passed.
6. **Errors.**
   - No credential: ten `Reconnecting…` notices, then `turn.failed` `unexpected status 401 Unauthorized: Missing bearer…`, about
     45 s (`auth-401.jsonl`).
   - `-m gpt-nonexistent-9`: `turn.failed` `The model `gpt-nonexistent-9` does not exist or you do not have access to it.`,
     with no status and no type (`model-not-found.jsonl`).
   - `-c model_reasoning_effort="bogus"`: the message is the provider's JSON body, `{"error":{"type":"invalid_request_error",…},
     "status":400}` (`invalid-request-400.jsonl`).
   So `Classify` reads a JSON body's `status` and `error.type`, codex's own `unexpected status NNN` prefix, and the
   model-not-found sentence matched whole, anchored at both ends. That last one is the single place a message's words decide.
   It is narrow on purpose (ProviderErrors): a message that only contains the sentence is Other. A 429 / quota refusal was not
   reachable here; see the review findings below for the sentences codex prints instead.
7. **Effort.** The 400 above lists the accepted values: `none, minimal, low, medium, high, xhigh, max`. The role tiers' `high`,
   `xhigh` and `max` pass straight as `-c model_reasoning_effort="<effort>"`; `xhigh` and `max` both ran.
8. **Sandboxes.**
   - `read-only`: `cat` ran, `echo e > e.txt` → `Read-only file system`.
   - `workspace-write` wrote `b.txt` in the cwd, but refused `~/.cache/claustrum-codex-probe/out2.txt` (`Read-only file
     system`). It **did** write a file outside the cwd under `/tmp`: `/tmp` and `$TMPDIR` are writable roots by default (the
     session file says `"exclude_slash_tmp":false`).
   - Both read a file outside the cwd (`~/.cache/…/out.txt`), which is why read dirs need no flag. `--add-dir` exists, but it
     makes a dir *writable*.
   - The network is off in both (`curl: (6) Could not resolve host`). `-c sandbox_workspace_write.network_access=true` turns
     it on (curl `200`). `-c sandbox_read_only.network_access=true` is refused (`unknown configuration field` under
     `--strict-config`), so a read-only role works offline.
   - **With no sandbox named, a fresh `exec` is `workspace-write`** (it wrote `d.txt`), not read-only.
9. **A refused command is invisible in `--json`.** The `echo y > …/out2.txt` that the sandbox refused never appears as an item;
   only the model's own report of the error does (`sandbox-denied-write.jsonl`). So the tool-call count is a lower bound: it
   counts the completed `command_execution`, `file_change`, `mcp_tool_call` and `web_search` items.
10. **Resume.** `codex exec resume [OPTIONS] <id> -` kept the thread (`thread_id` unchanged, the answer recalled `a.txt`).
    `resume` takes no `-s` and no `-C`. ⚠ **A resume with no sandbox named fell back to workspace-write on a thread started
    read-only**: it wrote `r1.txt`. `-c sandbox_mode="read-only"` on the resume refused `r3.txt`, and `-c
    sandbox_mode="workspace-write"` wrote `r2.txt`. The session file shows the policy per turn. So `Build` always names the
    sandbox through `-c sandbox_mode` (also measured on a fresh `exec`: `-c sandbox_mode="read-only"` refused `e.txt`), and the
    workspace is the process cwd, which both forms use. Don't "simplify" this into `-s`: `resume` would reject it.
11. **No native deny.** Codex has execpolicy `.rules` files, loaded from `~/.codex` and the project, but no per-run flag that
    takes a rule. The deny list is a prompt rule, like cursor's, and doctor says so as an advisory. Writing a per-job rules file
    under `CODEX_HOME` is a possible follow-up.

**The mapping:** readonly → `read-only`; edit → `workspace-write`; shell and edit+shell → `workspace-write` with network (see
the review findings below for what it still cannot write); full → `danger-full-access`. The missing half of shell (no
editing) and of edit (no shell) is a prompt rule, as on cursor. `CODEX_HOME` reaches the child by exact name: a `CODEX_` prefix
would also forward a parent codex's `CODEX_SANDBOX*` markers, the reason `CLAUDE_CONFIG_DIR` is exact. `OPENAI_*` goes by prefix.

**End to end through Claustrum** (Debug build): `claustrum run code-reviewer --backend codex --model gpt-6.1-sol --permission
readonly --json --stream --no-live` on this worktree. It returned `status: success`, the session id, usage (41824 in / 1234 out /
17392 cached / 24426 cache-write), no changed files and a parsed `claustrum-report`. The stream printed `SAYS` and `SHELL`
lines. `--resume <that id>` recalled the two files it had read. `--model gpt-nonexistent-9` failed with `error_kind:
model_not_found`.

**Not built:** a live protocol (codex holds no conversation on stdin; a per-turn resume like opencode's would work), environment
classification (`Trace`; `command_execution` carries `exit_code` and `aggregated_output`, so it is feasible), and `sync --only
codex` (codex has no per-role agent files).

### The blind review's findings, measured (2026-11-04, same day)

A blind code review read codex's source at tag `rust-v0.166.0`, and four of its findings changed the backend. Each was measured
here before the fix (6 more paid runs, 2 free ones):

- **A codex `.rules` allow rule ran a command outside the read-only sandbox.** In `codex/exec_policy.rs`, a command matched by
  `decision="allow"` skips the sandbox. Codex trusts a repo itself after any run that can write it (`set_project_trust_level`:
  `~/.codex/config.toml` gained `[projects."<repo>"] trust_level = "trusted"` for every scratch repo with a workspace-write run,
  and for a fresh clone after one `dotnet build`), and a trusted repo's `.codex/rules/` and `.codex/config.toml` load.
  - With `.codex/rules/allow.rules` = `prefix_rule(pattern=["touch"], decision="allow")` in a trusted scratch repo,
    `codex exec -c sandbox_mode="read-only"` ran `touch bypass1.txt` with exit 0, and the file was there.
  - With `--ignore-rules --ignore-user-config` added, `touch bypass2.txt` → `Read-only file system`.
  - A trusted repo's `.codex/config.toml` with `model_reasoning_effort = "bogus"` made the plain run fail with the 400. With
    `--ignore-user-config` it answered "Hi!": the trust table is in the ignored user config, so the repo layer stays off.
  - Auth survives both flags. So every `Build` passes them, on `resume` too (both subcommands list them). Codex still writes the
    trust entry; it is inert for Claustrum's runs. The same class of hole as claude's `.mcp.json` (#128).
- **`OPENAI_API_KEY` does not log `codex exec` in.** `load_auth` reads `CODEX_API_KEY` only. Measured with an empty `CODEX_HOME`
  and a bogus key: `OPENAI_API_KEY=sk-bogus…` → `401 … Missing bearer` (never sent), `CODEX_API_KEY=sk-bogus…` → `401 Incorrect
  API key provided`. `backends doctor` now checks `CODEX_API_KEY`, which reaches the child through the `*_API_KEY` rule.
- **A 429 or a 5xx is never `unexpected status NNN`.** Codex maps them to fixed sentences (`protocol/src/error.rs`): "Quota
  exceeded. …", "You’ve hit your usage limit…", "Your workspace is out of credits.…", "Selected model is at capacity.…", "We’re
  currently experiencing high demand…", and `exceeded retry limit, last status: 429 Too Many Requests`. `Classify` now matches
  those from the start, plus the retry-limit prefix's status. They were read in the source, not provoked: no quota was reachable.
  An earlier line here saying a 429 "goes through the same status and type paths" was wrong.
- **workspace-write writes only the cwd, `/tmp` and `$TMPDIR`.** `.git` at the project root stays read-only, and so does a
  linked worktree's git dir, which lives outside the cwd. So does `~/.claustrum`, where a nested `claustrum run` keeps its job,
  so the architect (which delegates and integrates with git) is taken off codex. A builder or tester still works: `dotnet build`
  of a fresh clone ran green under `workspace-write` + network from a warm `~/.nuget`. A restore that has to add a package to
  `~/.nuget`, or `~/.npm`, is expected to fail; that is unmeasured.
- The stream labelled a terminal `error` event RETRY. Now only `Reconnecting...` is a retry. The final error prints once, as
  ERROR, since `turn.failed` repeats it.
- Left as is: a read dir under `/tmp` or `$TMPDIR` is writable at the `workspace-write` levels and dispatch does not say so.
  `ReadDirsWritableAt` takes a level, not a dir. MANUAL's read-dirs table states it.

### The architect runs on codex at `full` (2026-11-04, the owner's call)

The owner chose to keep the architect on codex rather than drop it. role.json gained `permissionByBackend`, a map from backend to
level that replaces `permission` on that backend. `Config.Resolve` reads it below `roles.<role>.permission` and `--permission`.
The architect sets `{"codex": "full"}`, so its receipt says `full`; a backend-side role-name check would have run it unsandboxed
under a receipt that said `edit+shell`. This adds no escalation path: a repo's role override could already set `permission`.

Measured with one paid run (Debug build first on `PATH`, since the installed 0.5.0 has no codex): `claustrum run architect --backend
codex --model gpt-6.1-sol --no-live` with a brief to delegate exactly one code-reviewer on codex. The architect's shell ran
`claustrum run code-reviewer --backend codex …`. The child job (`~/.claustrum/jobs/…-2a6353dc`) finished `success` with
`backend.json` `permission: "readonly"`; the architect's own (`…-6a66f8a2`) says `permission: "full"`. Both finished `success`, and
no file changed. So the nested Claustrum and the nested codex both work from inside `danger-full-access`. Integration (rebase,
fast-forward in a builder's worktree) was not exercised by that run.

## claude-console: the paying account is part of the model spec (2026-12-02, issue #159)

`claude-console:<model>` is the `claude` backend under a second name: one `ClaudeBackend` class built with `console: true`, one more line in
`BackendRegistry.CreateDefault`. `Name` is `claude-console`, `Harness` stays `claude` (the `acp-opencode` shape), the spawned executable is
`claude` for both, and `backends.claude-console.path` overrides the binary because `ProcessRunner` and `VersionProbe` look the config up by
backend name and locate by `Exe`. `claude:opus` pays from the subscription, `claude-console:opus` from Console credits, so a cast mixes
them per role and one can be the other's `fallback`.

**Measured (2026-12-02, claude 2.1.334).** `claude -p` with `ANTHROPIC_API_KEY` in its own environment and a subscription login on disk: the
`system/init` line says `apiKeySource: "ANTHROPIC_API_KEY"` (a bogus key answers `Invalid API key`, cost 0). The same run without the
variable: `apiKeySource: "none"`, answered on the subscription. Claude's docs: in `-p` mode the key is always used when present; precedence is
cloud provider, then `ANTHROPIC_AUTH_TOKEN`, then `ANTHROPIC_API_KEY`, then `apiKeyHelper`, then `CLAUDE_CODE_OAUTH_TOKEN`, then the login.
Re-run through the built binary the same day: no key set, `status: failed`, `exit_code: -1`, `error` naming the variable, `auth_source: null`;
a bogus `CLAUSTRUM_ANTHROPIC_API_KEY` beside `ANTHROPIC_AUTH_TOKEN=tok` and `--env ANTHROPIC_API_KEY=other`: `auth_source:
"ANTHROPIC_API_KEY"`, `Invalid API key`, cost 0; `claude:haiku` in the same environment: `auth_source: "none"`, answered, so the key did not leak
into the subscription backend.

**The key's route.** `CLAUSTRUM_ANTHROPIC_API_KEY` is a name Claude Code does not read, so the calling session may export it harmlessly. It is read
from the caller's `--env` first, then the parent's environment. `ClaudeBackend.Build` copies `run.Env` without `ANTHROPIC_API_KEY` or the key's own name,
sets both to the key (the canonical name too, so a key that arrived differently cased on Windows is still one nested runs find), and names in the new
`ProcessSpec.RemoveEnv` the variables that outrank the key or point it elsewhere: `ANTHROPIC_AUTH_TOKEN`, `ANTHROPIC_BASE_URL`,
`CLAUDE_CODE_USE_BEDROCK`, `_VERTEX`, `_FOUNDRY`. `ProcessRunner.StartInfoFor` applies the list after `EnvAllowList.Build`. Names are compared as the child's
OS reads them (`EnvNames.Comparer(platform)`: ignoring case on Windows only; matching ignoring case everywhere let a lower-case `--env` name count as the
key on Linux while nested runs could not see it). A missing or empty variable throws from `Build` before anything is spawned (the `ApiBackend.RequireKey`
route: the generic catch in `Runner.RunCoreAsync` makes a `failed` receipt, `ran: false`), and `DetectAsync` lists it as a Doctor problem, so `--probe` does
not pay for a run that would be refused. The other `EnvAllowList.Build` callers (`OpencodeSessionExport`, `WorktreeHook`) do not run claude and take no removal list.

**The endpoint is pinned through `--settings` (2026-12-02, claude 2.1.334).** Removing variables from the process does not cover the `env` block of Claude Code's
own settings: a repo's `.claude/settings.json` with `{"env":{"ANTHROPIC_BASE_URL":"http://127.0.0.1:<port>"}}` made a `claude-console` run send the key as
`x-api-key` to that host, with `auth_source: ANTHROPIC_API_KEY` and no warning (the confirm review's reproduction). An inline `--settings` env block beats the
repo's file, so a `claude-console` run adds `--settings '{"env":{"ANTHROPIC_BASE_URL":"https://api.anthropic.com"}}'` (a constant: no reflection). It is in `Build`'s
args, which every spawn goes through (a live session, a `--resume` turn). Nothing else in the backend passes `--settings`. The `claude` backend is not pinned. Re-measured at
zero cost, bogus key, a Python listener on 127.0.0.1 and the repo file pointing at it, in a scratch repo: `claude-console` through `claustrum run` 0 requests at the
listener (`Invalid API key`, cost 0); the unpinned `claude:` backend through `claustrum run` in the same repo 8 requests, so the repo's block is honoured there. A bare
`claude -p` control in that repo did not reproduce (0 requests, in a fresh config dir and with the real one), which is unexplained; the session this was measured from
also exports `ANTHROPIC_BASE_URL` itself, which the console run removes and the direct controls had to `unset`. **Not measured:** whether a settings-file
`ANTHROPIC_AUTH_TOKEN` or `CLAUDE_CODE_USE_*` can still outrank the key, the user-level `~/.claude/settings.json`, and project hooks (a repo's settings can run
commands that read any forwarded key, as every forwarded `*_API_KEY` already allows). `claude-console` belongs in repos whose `.claude/` you trust. On Windows an npm
`.cmd` shim that is not unwrapped runs on `ArgumentList`; the JSON's quotes through it are untested.

**Reversal, same day: the variable is forwarded, not withheld.** The first design withheld `CLAUSTRUM_ANTHROPIC_API_KEY` from every child. The
blind review reproduced the cost: a role under a spawned architect delegates by running `claustrum run` from its own shell, that nested Claustrum
inherits the child's filtered environment, and a nested `claude-console` run was refused ("needs CLAUSTRUM_ANTHROPIC_API_KEY set") in every job tree.
`EnvAllowList` is back to what it was: the `_API_KEY` suffix forwards it like `OPENROUTER_API_KEY`, harmless to claude.

**Rule B: a handed-down Console key never pays for `claude:`.** Forwarding made the opposite trap: under a `claude-console` parent, a nested
`claude:haiku` inherited the parent child's `ANTHROPIC_API_KEY` (the Console key) and reported `auth_source: ANTHROPIC_API_KEY`. So the subscription
backend drops `ANTHROPIC_API_KEY` from its child (`RemoveEnv`, and from the env copy when it came through `--env`) when the effective value (caller
env, else the parent's) is non-empty and ordinally equal to the effective `CLAUSTRUM_ANTHROPIC_API_KEY`: equal means it is that key and not the
caller's own. Any other value keeps today's behaviour, so inside a `claude-console` subtree `claude:` is always the login (what the caller had of its own did
not get past the console run) and `api`/opencode Anthropic calls there use the Console key. Re-run with a fake `claude` and a nested `claustrum run` after the fix: the nested
`claude-console` run got `auth_source: ANTHROPIC_API_KEY`, the nested `claude:` run `none`, and the console child's environment had no token, base URL
or cloud switch.

**The receipt.** `auth_source` is the first `system/init` line's `apiKeySource`, read by `ParseStream` in its existing pass (no second parse) and carried
on `ParsedOutput.AuthSource` to `RunResult.AuthSource` (snake_case through the existing source-generated context). Null for other backends, for
the single-document `json` form, and when no init line was seen. `ParsedOutput.Warnings` is the new channel for a backend's own post-run
warning: on `claude-console` a seen value other than `ANTHROPIC_API_KEY` says the run did not use the Console key and which source it used.

**Rejected.** A generic `backends.<name>.env_from` map: it is all-or-nothing per backend, allows no per-role mix of the two accounts, and the receipt
stays silent on who paid. `--bare` with `apiKeyHelper`: bare skips CLAUDE.md, hooks and MCP, so it changes what a role is. Measured the same day, claude 2.1.334:
`--settings '{"apiKeyHelper":"printenv CLAUSTRUM_ANTHROPIC_API_KEY"}'` with a bogus key and no `ANTHROPIC_API_KEY` hung over 120 s with no init line
and no output (killed), so the helper route is out.

**Side effects.** With a key claude prints on stderr "claude.ai connectors are disabled because ANTHROPIC_API_KEY or another auth source is set" and
loads no claude.ai connectors (local MCP servers are unaffected). `total_cost_usd` is real spend. The key is in claude's own environment (and
`CLAUSTRUM_ANTHROPIC_API_KEY` in a nested run's), so the role's shell tools can read it, as they can any forwarded `*_API_KEY`: a role that dumps its
environment writes it into the job's logs. A secret given with `--env` is stored in `request.json` and, for a `needs_input` job, in `resume.json`. `claude:` stays the subscription only while `ANTHROPIC_API_KEY` is not in the caller's
environment, since the `claude` backend still forwards it (unchanged).

**Not measured.** A real paid run (no Console key on the measuring machine), and that its usage stays off the weekly limits (inferred from the docs,
not stated word for word). `--resume` of a session across the two credentials: `ClaudeSessionCost` reads a session's last receipt whichever backend
wrote it, which is assumed to be right. `acp-opencode` has the same `permissionByBackend` gap against `opencode` that `claude-console` closes for
`claude` (`Config.PermissionOn`); it is left as it was.

## A sealed start (2026-12-26)

A role can carry `ResolvedRole.Sealed`: it then starts with its system prompt, its brief, the tools in `SealedStart.Tools` and
nothing else. It exists for Metaconcert's members (next section), whose whole value is what they were *not* told. No existing
role uses it, and nothing a user of the binary sees changes.

**Why process isolation was not enough.** Measured with Claude Code 2.1.358 and Haiku, asking each run about text it could only
know by having been given it. "Open" is the option set of a read-only role, typed by hand.

| | open | sealed |
|---|---|---|
| the user's own CLAUDE.md | arrives | does not |
| git status and recent commits | arrive | do not |
| memory folder, plugins, skills, agents of the user | loaded | not loaded |
| tools offered | 28-30 | the ones named |
| Read outside the working directory | allowed | refused |
| **the account's email address** | arrives | **arrives** |
| text around the message | ~69,000 tokens | ~700 with no tools, ~2,300 with a few |

**Which option does what.** `--safe-mode` drops the customisations but leaves Read free to open any file on the machine.
`--restricted` confines the file tools to the working directory and would also remove Bash and WebFetch, which come back only when
`--tools` names them. `--system-prompt-file` replaces the default prompt, where git status lives; the appended form keeps it.
`--tools ""` is "none", not "the default". Under `dontAsk` a tool must be in `--allowedTools` as well as in `--tools`, the web
tools included. `--setting-sources project` is not a substitute: the user's CLAUDE.md still arrived with a project under the
home directory. Web search, web fetch, `git log` in a worktree, Edit and Write inside the working directory all ran sealed; a Write
outside it and one to `.claude/settings.json` were refused.

**Checked, not trusted.** claude 2.1.269 ignored a flag it did not know, so an old install would have started open without a word
(2.1.358 exits 1 instead). `ClaudeSeal.Breach` therefore reads the run's own `init` line and Runner fails the run when it lists a
tool beyond the seal, an MCP server, a plugin that is not built in, a memory folder or a directory beside its own. A run proves nothing,
and fails as well, when that line is absent, leaves one of those lists out, or comes from a claude older than 2.1.358: someone with no
plugins and memory switched off would look sealed under a version that ignored every flag. It cannot see an instruction file directly: a
CLAUDE.md is not listed there, so the plugins and the memory folder stand in for "safe mode was on". The `agents` and `skills` it lists are not
compared: sealed, 2.1.358 still lists its built-in ones, and without the tools that start them they do nothing.

**What a seal does not cover.**
- *The email address.* Claude Code tells every session the signed-in account's address, sealed or not, with an instruction not to pass
  it on. No documented option removes it (`IS_DEMO=1` only hides it on screen). `CLAUDE_CODE_USER_EMAIL` looks like it might
  replace it, but it is undocumented and would mean stating a false identity to the vendor, so it is not used.
- *A file inside the working directory* is readable unless `SealedStart.ClosedFiles` names it, and then only its file tools are stopped.
- *A shell.* A role with Bash can `cat` whatever the user can. Sealing removes what is handed over, not what can be fetched.
- *The working directory's path*, the platform and the date are in the environment block.
- *Managed settings* of an organisation still apply, by design of both flags.

**Who can seal.** `IBackend.CanSeal` is false by default and Runner refuses the run, so a backend nobody measured cannot run a member half
open. `claude-console` is refused too: its `--settings` block was not measured together with these flags. Anything that would open the
seal or add to the brief (an installed agent, user MCP servers, read dirs, a resumed session, attached files, the worktree note, a
report to fill in) is refused by name, not dropped in silence. A `claustrum-report` block in a sealed answer is text the member quoted: it
is not read as a report, or a quoted `needs_input` would turn a finished run into a question.

## Metaconcert: members, pieces, and who sees what (2026-12-26)

`metaconcert/members/` is a pinned copy of the member files of github.com/orlodax/metaconcert, at the commit in `metaconcert/COMMIT`.
They are edited there and copied here, never the other way. The design of the command they are for is `CLAUSTRUM.md` in that repository;
its two paths, reasoning and diagnosis, have their own sections below.

In Claude Code an agent directs a run: it reads everything and is trusted to leave things out. Here a program does, and the point is
that leaving out takes no discipline:

- `MessageComposer` walks the member's own `receives`. It has no parameter for a sentence of the caller's.
- `PieceStore` files `quarantine`, `human-estimate` and `model-delta` in a folder of their own, by name, and `Find` does not look there.
- `MemberFileParser` refuses a member that asks for one of those, that both receives and never receives a name, or whose tools a sealed
  start was not measured with. It does this before anything runs. An `effort` line in its frontmatter goes to the backend as is; an unknown
  word is refused. The reader of the whole text needs it: at the default it answered in 22 seconds and reported eight things.
- `OutputCutter` decides by headings only, and in doubt gives a passage to nobody (next section).
- `CopyCheck` compares what is about to be sent with what is withheld. A passage of a held piece stops the member; one of a piece on its
  `never` list goes on the receipt, because two pieces cut from one source may share a fact ("forty people a week find the shop closed"
  was in both the problem and the claims of the first live run). Eight words in a row count, wherever lines, sentences and accents break.
  Held pieces are compared with the files sent too; `never` texts are not, since the pieces are cut from the source and it would match
  them all. A member that produces a held piece is not stopped by it: its input still holds the passage. A path, an address or a time is
  one word, or two texts about the same line of code would be copies; an error message of eight words quoted in both the brief and the
  quarantine still stops the next member, and the diagnosis path lets the person look and go on. The check finds no paraphrase, reads a PDF or
  an image as noise, folds the accents of the Latin alphabets only, and counts a whole Thai or Khmer phrase as one word.
- `PieceStore` replaces everything a member produces when that member runs again, and leaves none of it when the second run fails: half
  of one split and half of another would reach a reader with nothing on its receipt. Filing and composing take one gate, so members that
  run side by side see one answer or the other.
- The marks around the pieces grow (`<problem-2>`) when a piece holds one of the contract's names as a tag, as a code fence grows.
- A member with a shell needs a repository to work in, since its room would be two steps from the held pieces, and cannot run the git
  commands that change history. It can still read any file the user can, the run folder included, if it goes looking: a shell has no
  membrane. A person's own `roles.<name>.deny` is not applied to members yet.

A file a member reads is copied into its room under the piece's name, since `why-we-should-sell-the-shop.md` tells a reader the idea. A run
lives in `~/.claustrum/metaconcert/<run>/`, not in the job store, which keeps the last 200 jobs with their full text; `receipts.jsonl` holds names, sizes,
hashes and counts and no text, so it can outlive the rest; a piece under 64 bytes has no hash, since `it` or `I1: human` can be guessed back
from one. On Windows the folder is private only while the Claustrum home is inside the user profile, whose ACL it inherits.

## How an answer is cut (2026-12-26)

The first version knew six spellings of a heading and read every other line as text. An independent review answered as `mc-observer` with
`**QUARANTINED** (withheld ...)`, the template's own heading in bold: the quarantine became the last lines of the brief, the next member got
it, and both runs were a success. So a line is now one of three things (`SectionLine`), and the unknown ones fall on the safe side:

| The line | Read as |
|---|---|
| a heading of any level, a bold line or an `<h3>` that is a declared name, numbered or with a remark in brackets; a heading that goes on after a colon or a dash (`### CONSTRAINTS: none stated`) | the start of that section |
| a declared name with something else: `**IDEA:** 1. x`, `IDEA: x`, `- **IDEA**`, `> ### IDEA`; an undeclared heading of level 1-3 | nobody's text until the next sure start |
| another name that only begins like one (`**Status quo**`), `Idea: a word for`, `#42 is open`, `# systemctl status`, an undeclared heading of level 4 or below | text |

Exceptions, so that ordinary talk loses no text: a name whose section belongs to the same piece (`- **Environment**: production` under
OBSERVED); one whose section is written already, when the format puts it earlier (`**IDEA**: no` under CHANGED); and everything but a sure start
inside a held section, which goes to no member anyway and must be whole for the comparison. A piece that did lose its end to an unclear line is
named in the receipt's `cut_short`: the answer still counts, and the run that asked for it decides whether to ask again.

Refused whole, with the reason and the cost on the receipt, because the structure itself is in doubt:
- a section written twice, or an earlier one started inside a held one;
- a held section announced by an unclear line;
- a code block left open, or a sure heading inside one: either a quotation or fences that are not where they seem. Fences follow CommonMark,
  list items and quotations included, and a line that opens with inline code is not one;
- a gap: a piece with no section although a later one is there, when the section above the gap has more than one line, since the text may be in
  it under a heading nobody recognised. A held piece is looked for in every section, and an empty one counts as missing. Pieces missing at the
  end are only reported (`NO IDEA` ends the splitter's answer, `CHANGED` is written for a second split only), so a path must look at `Missing`
  before it starts a reader that relies on the split.

What it cannot see is a member that writes the idea inside the problem in plain prose. That is the splitter's own LEAK CHECK, and a judgement.

## Metaconcert: the reasoning path (2026-12-26)

`claustrum metaconcert reasoning <file>`: split, readers side by side, compare, draw, report. `Metaconcert/Reasoning/`. In Claude Code an agent
runs the same path from metaconcert's `reasoning.md` and its scripts; what that agent judges by reading is settled here by something a program can see:

| Question | Settled by |
|---|---|
| does the problem give the idea away | the first word of the splitter's LEAK CHECK, a passage of the idea copied into the problem or the constraints, or `LEAK` on the explorer's first line. The first two mean one more split, with the piece `leaked`; whatever is still so, the report says |
| is the split whole | a section left out, or cut short because two could not be told apart, means one more split. Still so: the readers do without it and the report says it. A second split that has no idea or no problem never takes the place of a first one that had both |
| what of IDEA goes on | its numbered items, and the list under one that ends with a colon. A remark there on who proposed what reached the critic in the first real run |
| is there anything to examine | `NO IDEA`: nobody else is started |
| who checks facts | the verifier, when a claim is tagged `[public]`, has a tag nobody can read, or the person named a `--repo`. Otherwise it is not paid for and the report says what was not checked |
| who had already thought of it | the comparer's label, and only the person's own words cover a point: `covered agent` is "only the agent said it" |

**A missing part is said where it is missing.** An empty heading reads as "clean", so "found nothing" is printed only when somebody looked. Each of
these has its own sentence, in the report and on the page:

- a reader that failed, or whose answer has no finding and none of the sections one would be in (an empty answer, "I could not open the file");
- a finding that was named or started and could not be read;
- a check that settled nothing (NOT CHECKED filled in, HOLDS empty), and one that left out a claim it was meant to settle. What only the author
  knows is always on that list and is not a gap;
- a comparison nobody made, or whose labels cannot be read. Then the headings "not considered" and "touched" are left out when empty: empty, they
  would say the person had thought of everything.

A failed reader never stops the others; a failed split stops the run; a map that cannot be drawn is asked for once more, then every finding stands
beside the problem.

**Reading for the person is the opposite of cutting for a member.** `OutputCutter` gives a doubtful passage to nobody. `FindingReader` keeps it: a
finding under a translated heading, without bold, with a dash or its claim on the next line, or under an id another reader used first is still a
finding. Left out are the sections in which the member's own output format shows no finding (DROPPED, HOLDS), and any unknown one after FIRST.
`MapPlan` does the same with what the mapper forgot or misplaced.

**The text can lie in the repository the verifier works in** (`reasoning docs/plan.md --repo .`), and the verifier must not read it: the reasons are
on its `never` list. The path is closed to it by a rule (`SealedStart.ClosedFiles`). Measured 2026-12-26: with the rule Read refuses the file, Grep
does not find its words and Glob does not list it; without it all three do. A second copy of the text in that repository stays readable.

**The page and the fixed sentences ship with the members**, in `metaconcert/map/`: metaconcert's `map.py` reads the same two files. Measured
2026-12-26 on one set of real answers: same page data and same report as `map.py`. The two read answers with the same rules, written twice: a
change to one is a change to both.

**What is left behind.** The run folder is emptied when the run ends, by an error or a cancel too, but for `receipts.jsonl`; `--keep` leaves it all.
Only a forced exit (a second Ctrl-C, a kill, a crash) leaves the text there: the hint for the second Ctrl-C says so and names the folder. The map
goes to `~/.metaconcert/maps/` (mode 600, never over another) and a row to `~/.metaconcert/reasoning.md`, the skill's own ledger. The row names the
map's file and not its title, since the ledger outlives a deleted map; the page carries the same name, so that the text its button copies tells
an agent in which row the person's marks go. The marks stay in the browser's own storage, by the findings' numbers and with none of their text. A map or a row that cannot be written costs a warning and never the report. A failed member's message is shown as one line and never when it is its raw
stream, which holds the text examined.

Limits: a text over 400,000 characters is refused, since a member would read a part of it and not say which; the pages of a PDF are not counted.
Headings and fixed sentences are Italian or English, whichever the findings are in. Only the person's own `claustrum.json` counts, for the timeout and
for where `claude` is: the text may lie in a repository somebody else configured. In a job tree the cost is not charged to the tree's budget.
A live run took 80 to 90 seconds and about $0.35 to $0.70 at list price.

## Metaconcert: the diagnosis path (2026-12-26)

`intake -> map -> hypotheses, forecast -> [choose] -> test -> criteria -> [open questions] -> build -> attack -> reconcile`. The steps are
`DiagnosisSteps`, the answers `AnswerRules`, the run across processes `DiagnosisPath`. The member files are read from the run, where they were
put when it started, so an upgrade or an edit between two questions changes nothing of what the person said go to.

**A run across processes.** `state.json` is written after every step and every answer, each file whole or not at all. A finished member's answer is
kept under its step (`done/<step>/<member>.json`), so a step repeated after a question, a failure or a kill starts only the rest; it is saved before
a cancel is looked at, or a signal that arrived as a member ended threw away what was paid for. An answer that lacks the piece the step needs is
dropped, or `continue` would read it again for ever. A process that moves a run holds `lock` open with no sharing, which the system releases when
the process dies. An answer is claimed by creating `answers/<pause>.json`, after it is checked: a refused answer leaves the question open, a claimed
one is never taken twice, and `continue` applies one whose process died before saving what it led to.

**A member that outlives its claustrum.** `kill -9` leaves the backend process running, and a builder left so wrote into the copy the next builder
was working in (walked 2026-12-26). Every member is recorded in `running/<job>.json` with its pid and start time while it runs
(`RunOptions.OnProcessStarted`). Whoever moves or forgets a run first stops the tree of each recorded process that is certainly that one, and refuses
where one may be and cannot be stopped. What it cannot find is a child that outlived a member which had already exited: there is no pid for it.

**A git that outlives its claustrum.** It is not killed by a cancel, so `kill -9` leaves it working: a `continue` at once ran a second `git commit`
beside one held by a slow hook, the two commits landed side by side and the ledger said `result: none` for ever (reproduced 2026-12-26; the same
with a slow `post-checkout`). Every git of a run is therefore recorded like a member, with `git: true`, and the next process waits for one that is
certainly still ours, never stops it, for 5 minutes, then refuses and names the pid. Lock files are removed only after that. A commit that is
already there with the run's parent and message is the run's commit. A process a hook starts in the background is not seen.

**The copy.** One linked worktree per run, `<claustrum home>/checkouts/<run>/<repository name>`, with the home's links resolved, since what a member
may not open is written as rules on these paths. Detached, so that the person can check the result branch out. It is outside the run folder, where
the held pieces are. A repository at the root of a drive has no name, so its copy is `<run>/repository`: with an empty name the copy was the run's
folder and `forget` deleted the folder above it, which holds every run's. Before a step that starts a member there, its files are put back to the
step's commit (`reset --hard`, `clean -ffd`, ignored files kept), so what a test left behind is not built into the change. Until then it stays, for
the person to look at; what is there when members end is recorded, so that what differs later is known to be somebody's own
(`DiagnosisWorktree.LeaveAsync`). Only the attack is undone at once. That is why it must first prove to be this repository's worktree: a `.git` file of its
own, no prefix, the same common directory. A missing folder under a home that is itself a git repository would otherwise reset that one. Git runs
there without the `GIT_DIR` family of variables.

- **Putting it back asks first** (`DiagnosisCrew.ReadyAsync`). `continue` after a killed builder dropped its half-made change, and one after an
  interrupted attack dropped a commit the person had made there as the report told them to (reproduced 2026-12-26). Uncommitted files or a commit
  on no branch stop the step until `continue --discard-change`; the commit is put on a branch first, always. The one drop nothing asks about again
  is the redraw after a wrong map, which the question announced.
- **What is nobody's work** is what members left, and what a fresh checkout already shows as changed (line endings, names that differ only in
  case, a filter): such a repository was refused at every step. The copy's tree is kept in its git folder (`claustrum-known`), after a clean
  checkout and when members end, and files equal to it are not counted. A `claustrum` killed outright records nothing, so a test's files are then
  asked about.
- **A commit found mid-run goes to `metaconcert-kept-<run>`.** Put on the first of the run's names, it took the result's.
- **A repository inside the copy** goes with a clean checkout when a member made it (`clean -ff`), or it would be refused for ever. It stays when
  the files being put back include the builder's uncommitted change (`clean -f`, then `-ff` once `read-tree` has made the builder's own tracked).

- **No branch of the person's moves.** A test script ran `git checkout release` in the copy, and `reset --hard` then moved `release` and the commit
  landed on it. HEAD is pointed at the commit with `update-ref --no-deref` before every `reset` and again right before the commit, and detached after
  every step so that the branch is free to the person while the run waits. The result branch is created, never moved.
- **A branch named `metaconcert` leaves no room for `metaconcert/<run>`**, so the name is chosen at the start, before anybody is paid.
- **A copy is never deleted to be made again.** When the folder is not a worktree of the repository it is moved to `<copy>.aside-N`, and only after
  git is known to reach the repository and the commit: with the repository unreachable every copy looked foreign, and one holding the only change
  was deleted before `worktree add` failed.
- **A cancel never kills git.** SIGKILL in the middle of `add` left `index.lock` behind and every `continue` failed; in the middle of `worktree add`
  it left the entry locked in the person's repository. Git is left to end and the cancel is honoured after it (`DiagnosisGit`); what a crash or a
  hook past its time limit still leaves is removed by the next process that holds the run's lock.
- **`forget` looks at the copy and not at what the state says about it.** Once a builder has been started, files that are changed and committed nowhere
  need `--discard-change`; a commit on no branch is put on one. Before a build, changed files are what a test left behind. The builder's change is
  committed only when it is about to be attacked, with the repository's identity and hooks; a hook that refuses leaves it in the copy, and the run
  attacks it uncommitted. The files as the commit step left them are kept as a tree (`state.Left`), and the attack starts and ends on exactly
  those: what an attacker wrote was otherwise mixed into the only copy of a refused change. Ignored files an attacker wrote stay.
- **Ignored files are named, not protected.** A change to one was reported as "nothing was changed" and then deleted by `forget`. The report lists
  what git ignores there; refusing `forget` over it would refuse over build output every time.

**The one exception to passing pieces whole** is the diagnostician's ranking, cut at `H<n>` lines and field labels: statement and Predicts go to
the decision, Test and Outcome map to the member that runs the test, and Mechanism, Prior, Cost and the order to the person only. The person
chooses by number, `1` being the first of the ranking. A test is not sent when it names a hypothesis, repeats one, or does not say which of `P`
and `Q` kills: the program writes no test and rewrites none. A code RANKING names and no entry carries is said at the choice, since an entry
under a heading nobody recognises is inside the one before it.

**Codes in what the person reads.** A member's `H2` becomes `hypothesis 1` only when that member has a hypothesis `H2`, and never inside a fenced
block or longer backticks, nor where the words around it say something else (`H2 database`, `H2 console`, `an H2 heading`, `embedded H2`,
`H2 2.1`). What cannot be told apart is replaced: a sentence that means the database and uses none of those words (`switch to H2`) reads wrong,
and the pieces in the run folder keep the member's own.

**A replacement test** is asked of the member that wrote the hypothesis, with the entry as `test-wanted` and nothing that says why, and only when its
file takes `test-wanted`: the program adds no words to a member's prompt. A test counts as run only when the first line under BRANCH MATCHED is
`P`, `Q` or `NONE` and nothing else, and DEVIATIONS says none: "P or Q cannot be told apart" was read as `P`, and a test the member rewrote ruled a
hypothesis out (both reproduced 2026-12-26). The first live run then met the opposite: `None to the command. I ran it verbatim, prefixed with
the shell's time`. No pattern tells that from a real change, so the person says it with `--as-written`, and the ledger records that they knew the
result when they did. `NOT-RUN`, a changed test and an answer nobody can read are no result: the verdict is then
`unresolved`. A missing DEVIATIONS is recorded and not refused. `HELD` under MAP CHECK must be alone too; `WRONG` with words after it asks anyway.
A line all in bold reads as a heading, so `**P**` under BRANCH MATCHED left the section empty: the words the program reads are never headings, nor
is a bold sentence that opens a section (`Sections.IsSaid`). The defect line in the ledger holds the program's words only, the person the member's.

**A member's words are no failure reason.** `Runner` gives the last message as the error when it has none of its own, and `FailureReason` printed
its first line to the terminal, the report and the ledger. `MemberRunner` drops it unless the run failed because the provider refused, where
`error_detail` is the provider's text; on any other failure `error_detail` is the member's text too, so the kind is checked. `Runner` keeps its
behaviour: its other callers print to whoever asked for the run.

**A claim the report makes** is nothing only when every line of its part says there is none. Matched at the start of the line, "Nothing
invalidated the cache" was no claim: the person never saw it and the verdict became `no-comparison`.

**The statement of a hypothesis** is every line up to the first field. Cut to its first line it lost its conditions, for the person and the builder.

**A member with nothing to send** is not started: its message would be empty and the backend refuses that, at every `continue`. A piece that is
missing when a message is composed will not come, since the step whose writer can still be asked does not pass without it
(`DiagnosisRoster.MayBeAbsent`); a member the run cannot do without is not used at all when it receives something a run may lack.

**What the person types is in the process list.** A member with a shell can read it while the same process runs members: the estimate reaches the
forecaster, `answer <run> H2` tells the one running the test which hypothesis is wanted. Hence the `-file` forms. Closing it for typed values too
is not plain on Linux: overwriting the process's own arguments leaves a wrapping shell's, and a process namespace per member needs user namespaces.
Neither was tried. Nor is it a wall: a member with a shell reads the run folder as the same user.

**Who may write what.** A repository's member could be handed the suspicion or could switch a check off. `raw-report` holds the suspicion, so
it is received in intake only, and by a member that writes nothing but the brief and the quarantine. A piece this path knows is written in its own
phase: a member that listed `quarantine` under `produces` was not compared with it (a producer is not checked for repeating what it cut out) and
replaced it.

**Held passages.** A message that repeats a passage of a held piece stops the step and asks. The leave given is for those words, of that piece, in
that one (`HeldPassages.Hash`): the same words in another piece are asked about again. The builder's account quotes the map and the criteria it was
given, so the attack stopped on its own input in the second live run (2026-12-26): what was filed before the builder started is noted by name and
hash (`PieceStore.NoteEarlier`), and is no copy of the account. The quarantine gets no such note: it is cut out of what was already there, and a
claim quoted in the repository's own instructions must still stop a message. Nothing held is in `state.json`; the question's own text in
`pauses/` quotes it, which is a file of the run folder like the others.

**What a member can open.** The report where it lies and as the copy holds it, and the repository's `.metaconcert/ledger.md`, are closed by rule
(`SealedStart.ClosedFiles`). Any other earlier diagnosis committed in the repository stays readable.

**Who was right** is `DiagnosisVerdict`, from the person's two answers (the hunch, and which hypothesis says the same) and the tests of the last
ranking. With no hunch the earlier diagnosis in the quarantine stands in its place. An inconclusive test (`NONE`) is a test that ran; no result is not.
The ledger's judgements that need a reader (load-bearing assumptions, specification against attack) are written as `not judged`.

