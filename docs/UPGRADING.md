# Upgrading Claustrum

## 0.8.x → 0.9.0

- **Nobody answers a role's question but you.** With no one to reply (`claustrum run` from an agent's shell, MCP `delegate`, or 30 minutes
  without an answer), Claustrum used to tell the role "No human is available" and to decide by itself; the receipt then said `success` and
  did not mention the question. The job now stops on the question: `needs_input`, exit 7, the question in `questions[]`. Continue it with
  `claustrum jobs answer` or `job_answer`. Scripts that relied on such a run finishing by itself will see exit 7 instead of 0. A role
  that forgets its report stops the same way; answer it to go on. In a `coordinate` tree, a child waiting on a question when the architect
  ends is no longer cancelled: it stops on its question too, and `jobs answer` reaches it.
- **The coordinating session is told not to answer for you.** The `/claustrum` skill has it put a role's question to you and show you the
  report's `open_decisions`; the architect answers a child only what the brief, the code or its design already settles. Rerun
  `claustrum sync` (with `--global` if you synced globally) to get the new texts. An architect definition of your own is not touched.
- **`jobs answer` keeps open what you leave open.** A question missing from `--answers` goes back to the role as not answered yet, never as
  its own to decide, and a blank answer is refused (exit 2). A `needs_input` report that is cut off or not valid JSON now ends
  `needs_input` with the whole message as the question, where it used to end `success`.

## 0.7.x → 0.8.0

- **`claustrum metaconcert reasoning <file>` shows what a piece of reasoning did not consider and where it bends.** For an idea, a plan, a
  conversation or any text or PDF. [Metaconcert](https://github.com/orlodax/metaconcert)'s members run on `claude`, each seeing only its own
  part: one gets the problem and is not told an idea exists. It prints the path of a map to open in a browser and a report. `--repo <folder>` lets facts about code be checked there;
  `--focus`, `--language`, `--not-mine`, `--members`, `--timeout` and `--keep` are in its `--help`. The text is not kept: the map and a receipt
  that quotes nobody are. Nothing to migrate.
- **`claustrum metaconcert diagnosis <file>` is Metaconcert's older path: it diagnoses a bug whose cause is unknown, and builds the fix.** For
  most bugs a plain request is quicker and cheaper. Run it in the repository. It stops
  to ask you which hypothesis to test and, before any file changes, what the criteria leave open; `claustrum metaconcert answer`, `show`,
  `continue` and `forget` work on the run. Your checkout is not touched but for `.metaconcert/ledger.md`; the change lands on a branch,
  `metaconcert/<run>` (`metaconcert-<run>` where a branch named `metaconcert` leaves no room for that). The members of the repository under
  diagnosis (`.claude/agents/mc-*.md`) join it. Nothing to migrate.

## 0.6.x → 0.7.0

- **Roles now follow skill instructions in briefs (#165).** Name a skill in your brief to have the role load it
  before starting. When none is named, roles choose only skills that fit the task. Reports carry a `skills`
  field for loaded skills and any named skill that was unavailable. The architect passes general-purpose
  skill names to the stage that needs them. Synced Claude agents now get the `Skill` tool. Rerun
  `claustrum sync --only claude,opencode` (replace the example list with the harnesses you previously synced),
  using a separate run with `--global` for any harnesses you synced globally.
- **Run an installed agent in place of Claustrum's role text (#166).** Opt in with `role_source: "harness"`,
  `CLAUSTRUM_ROLE_SOURCE=harness`, or `roles.<name>.source: "harness"`. Runs on `claude`,
  `claude-console`, `opencode`, and `acp-opencode` look for an agent of the base role's name.
  Isolated runs search their own worktree. Missing agents, `sync`-generated agents, and unsupported
  harnesses use the existing render with a warning. Omitting the setting keeps the existing render. `roles show`
  previews lookup; run receipts add `role_source` (`library`, `local`, or `harness:<path>`).

## 0.5.x → 0.6.0

### What's new

- **A `claude-console` backend runs Claude Code on Console API credits (#159).** `claude-console:<model>` (`--model
  claude-console:opus`, or an alias) is the same `claude` binary as `claude:<model>`, but billed to a Console API key while
  `claude:` and the Claude Code session that calls Claustrum stay on the subscription. Set `CLAUSTRUM_ANTHROPIC_API_KEY`; a run
  without it is refused before anything is spawned, never answered from the subscription. It plays claude's roles, and a
  role's `permissionByBackend.claude` entry applies to it unless it has its own `claude-console` one. `backends doctor
  claude-console --probe` shows whether the variable is set, never its value. `cost_usd` is real spend on it, and claude
  loads no claude.ai connectors (it says so on stderr).
  - **A new receipt field: `auth_source`.** Which credential Claude Code reported using (its init line's `apiKeySource`:
    `ANTHROPIC_API_KEY`, `none` for the login, ...), on `claude` and `claude-console` receipts; `null` elsewhere. On
    `claude-console` any other value adds a warning that the run did not use the Console key.
  - **Which key a claude run gets.** `CLAUSTRUM_ANTHROPIC_API_KEY` is forwarded like any `*_API_KEY` (so a run nested in a job
    tree can start `claude-console` runs); Claude Code does not read that name. The `claude-console` child has
    `ANTHROPIC_AUTH_TOKEN`, `ANTHROPIC_BASE_URL` and `CLAUDE_CODE_USE_BEDROCK`/`_VERTEX`/`_FOUNDRY` removed, and its endpoint
    pinned to `https://api.anthropic.com` with an inline `--settings` env block (which beats a repo's `.claude/settings.json`;
    that file's other entries and hooks are still honoured, so use it in repos you trust). A `claude:` run
    drops `ANTHROPIC_API_KEY` from its child when it equals `CLAUSTRUM_ANTHROPIC_API_KEY` (the Console key a nested run
    inherited); any other `ANTHROPIC_API_KEY` is passed as before.
- **ui-reviewer and demo-author now run on opencode (#135).** The browser roles list `opencode` in their `harnesses`
  and ship harness-neutral `browser.md` and `environment.md` parts (a harness-specific `browser.<harness>.md` still
  wins, then the neutral file, then a legacy `browser.default.md`). Synced for opencode the ui-reviewer carries a
  `playwright_*` tool grant; its Playwright MCP server is supplied per run in the run's own `OPENCODE_CONFIG_CONTENT`,
  so `sync` writes nothing for it into `opencode.json` (where only the `claustrum` server is registered). The
  demo-author drives the browser with a scripted Node + Playwright driver instead, so it carries no tool grant and no
  MCP server on opencode. A repo's `claustrum.json` that pinned either role to a claude-only alias may need updating;
  the harness-refusal message now reads `runs on claude, opencode only`. **First use on opencode:** the ui-reviewer's
  server runs Playwright's own Chromium, a one-time ~120 MB install —
  `npx @playwright/mcp@0.0.84 install-browser chrome-for-testing`; until then the role reports BLOCKED rather than
  downloading it. Inside an interactive opencode session (an architect spawning the ui-reviewer) there is no
  server unless you register a `playwright` one yourself; `claustrum run` always brings its own. The Claude render is unchanged in substance —
  the demo-author's browser text was merged into one part and the ui-reviewer's table now labels its first column
  `Browser pane (Claude)`.
- **The `api` backend reaches OpenAI directly.** A model `openai:<id>` (so `--model api:openai:gpt-5.1`, or an alias
  `api:openai:<id>`) posts to OpenAI's chat completions with `OPENAI_API_KEY`, billed to that key's account. Like the
  other `api` providers it has no tools, so it suits the text-report roles (code-reviewer), not builder or tester. The
  receipt shows tokens and a null cost: OpenAI's answer carries no price.
  - An OpenAI refusal is now classified: `invalid_api_key` is `provider_auth`, `insufficient_quota` is
    `provider_quota`, `model_not_found` is `model_not_found`, so a cast's `fallback` takes over as for OpenRouter.
  - `backends doctor` accepts any of the three keys, and its problem line now reads "none of OPENROUTER_API_KEY,
    OPENAI_API_KEY or ANTHROPIC_API_KEY is set".
- **A `codex` backend runs OpenAI's Codex CLI.** `--backend codex`, or an alias `codex:<model>` (`codex:gpt-6.1-sol`), runs
  `codex exec` headless. Builder, tester, code-reviewer and architect list it in their `harnesses`, so a cast can put
  tool-using roles on OpenAI models. Install it with `npm i -g @openai/codex`, then sign in once with `codex login` (a ChatGPT
  plan) or `codex login --with-api-key` (an OpenAI API key), or set `CODEX_API_KEY`. An `OPENAI_API_KEY` alone is not read by
  `codex exec`: pipe it into `codex login --with-api-key` once.
  - Each permission level is a codex sandbox. `readonly` is `read-only`: writes fail and there is no network. `edit` is
    `workspace-write`, `shell` and `edit+shell` are `workspace-write` with network, and `full` is `danger-full-access`.
    `workspace-write` writes the working directory, `/tmp` and `$TMPDIR` only: a build that has to add a package to `~/.nuget`
    or `~/.npm`, or a `git` command that writes a linked worktree's git dir, fails there. A codex builder cannot consult the
    architect for the same reason.
  - **The architect runs on codex at `full`** (`danger-full-access`). It delegates through `~/.claustrum` and integrates
    with git, so it cannot work inside `workspace-write`. The new role.json key `permissionByBackend` (`{"codex": "full"}`)
    sets this; `roles.architect.permission` or `--permission` still win. The roles it starts keep their own levels.
  - Every run passes `--ignore-rules --ignore-user-config`: no codex `.rules` allow rule can lift a command out of the
    sandbox, and neither your `~/.codex/config.toml` nor a repo's `.codex/` folder applies. Codex still writes a
    `[projects."<repo>"] trust_level = "trusted"` entry into `~/.codex/config.toml` after a run that can write; Claustrum's runs
    ignore it.
  - The deny list, and the half of a level the sandbox cannot express (no shell at `edit`, no editing at `shell`), are
    rules in the prompt. `backends doctor codex` says so as an advisory.
  - The receipt carries tokens and a null `cost_usd`: codex prints no price, so a budget charges a codex run its whole cap.
  - `--resume <session_id>` continues the thread, under the role's own sandbox.
  - A refusal is classified for a cast's `fallback`: a 401 is `provider_auth`, an unknown model `model_not_found`.
  - `CODEX_HOME` and `OPENAI_*` now reach every backend's environment.
  - There is no `sync --only codex`: codex has no per-role agent files to write.

## 0.4.x → 0.5.0

A script that checks `status == "success"`, or exit code 0, now also sees `success_with_issues` and exit 8 for a job whose
environment got in its way. Read the first item below. The role library's text changed: synced repos show drift under
`claustrum sync --check` until you run `claustrum sync` again.

### What changes

- **A new status and exit code: `success_with_issues`, exit 8 (#145).** A job that finished while its environment refused it
  something used to say `success`. Examples: a directory it was not allowed to read, a missing tool, a failed `gh` login,
  plan mode, a red test gate in its own report. It now says `success_with_issues` and `run` exits 8. Every other status
  and exit code is unchanged.
  - Treat such a result as not clean: tell the user what the job could not reach before you use it. The `/claustrum`
    skill tells the main session so.
  - A cast's fallback never retries it, because it did work.
- **A new receipt field: `environment_issues` (#145).** `[{kind, what, where, count, first}]`, or `null` when nothing got in
  the way. It appears on any status, a `failed` one included.
  - `run --json`, `jobs show`, MCP `delegate`, `job_status` and `job_result` carry it, and so does the document
    `jobs wait --json` prints.
  - `run`, `jobs show`, `jobs wait`, `jobs follow` and `coordinate` print one `warning: environment issues (N): …` line on
    stderr.
  - The MANUAL's §6 *Environment issues* lists every kind and what triggers it.
  - Only `claude`, `opencode` and `acp-opencode` runs are read for them; `cursor`, `copilot` and `api` receipts list only
    what was found at dispatch and what the report says.
- **The report shapes gain an optional `blocked_by` (#145).** It holds what in the environment stopped the role: strings,
  or `{what, where}`. Each entry becomes an issue.
- `jobs list` gives the status column three more characters, so `success_with_issues` fits.
- **A claude `shell` job can now write and delete through Bash (#140).** The `shell` level (the ui-reviewer's) no longer runs
  claude in plan mode. Plan mode told the model to change nothing, so a walk that writes app data was refused, and it also
  stopped a command that writes. It runs in `dontAsk` mode now: `Read`, `Glob`, `Grep` and every `Bash` command run, and the
  edit tools stay off. A command can write and delete files, as on opencode's `shell`. `shell` is not a sandbox: a deny
  entry guards how a command is written, it is not a security boundary. The ui-reviewer's deny list now also has
  `git checkout`, `switch`, `reset`, `restore`, `stash`, `commit`, `clean`, `rebase` and `merge`.
- **A ui-reviewer on claude can use its browser, if you name it (#140).** An MCP server's tools run only when its server is
  named: in the role library's `tools`, or in your user config, e.g.
  `"roles": { "ui-reviewer": { "mcp_servers": ["chrome"] } }`. Without it the role's browser calls are denied. A repo's
  `.mcp.json` servers stay attached and are denied too, a name the repo's `.mcp.json` defines is never approved even when
  you name it (the receipt says so), and a repo's `claustrum.json` cannot set `mcp_servers`.
- **opencode's `readonly` gets a narrow read-only git shell (#143).** A code-reviewer on `opencode` or `acp-opencode` can run
  `git diff`, `git log`, `git show`, `git status`, `git rev-parse`, `gh pr view`/`diff`/`list`/`checks` and
  `gh issue view`/`list`, as words. Everything else is denied. Those commands are refused too when they hold a quote, `$`,
  a backtick, a `\` or a `/`, `{`, `<`, `>`, `--output`, `--no-index` or `--ext-diff`. So pipes into other commands,
  `2>&1`, `--format='…'` and any path (`git diff -- src/x.cs`, `origin/main`) do not work there.
  - claude's `readonly` uses the same narrowed list: it adds `git rev-parse`, and it drops `git difftool` and gh's write
    verbs, which `git diff*` and `gh pr *` used to allow. A command claude's own matcher still lets through is #148.
- **Jobs can read directories outside their tree (#144).** There are three new user-config keys: `read_dirs`,
  `projects.<glob>.read_dirs` and `projects.<glob>.worktree_hook` (#146). See the MANUAL §7 "Directories a job may read".
  - A job in a linked worktree, which is every isolated job, can also read the main checkout's `.git`, except on copilot
    and cursor at `edit` and `edit+shell`, which would make it writable.
  - A repo's `claustrum.json` cannot set these keys: they are ignored, with a warning.
  - A relative path in `read_dirs`, a relative `worktree_hook` program or a `null` project stops the dispatch with exit 2.
  - On `copilot` and `cursor` at `edit` and `edit+shell` the dirs are read-write, and the dispatch says so.
  - A dir whose path claude (`(`, `)`, `,`, at the edit levels) or opencode (`*`, `?`, `\`) cannot fence is not given,
    and the dispatch says so.
  - A read dir's own agent config is loaded (claude: `.claude/skills`, `commands`, `agents`; copilot: `.github/skills`,
    `agents`). List directories you trust.

## 0.3.x → 0.4.0

Nothing to do, unless a config file of yours says `"budget_usd": null` or you set `CLAUSTRUM_BUDGET_USD=none`: read the
first item below. The role library stays `1.1.0`, so synced repos show no drift.

### What changes

- **A `null` budget in a config file now turns the default cap off (#137).** `"defaults": {"budget_usd": null}` in
  your user config or a repo's `claustrum.json` used to read as an absent key, so the earlier layer's cap still
  applied: the built-in $5, or the number your user config set. It now means no default cap, so a hand-written `null`
  goes from that cap to none. `claustrum init` only ever writes numbers.
  - `CLAUSTRUM_BUDGET_USD=none` (or `=null`) does the same from the environment. Before, a non-number there was
    ignored, so a variable already set to `none` goes from a cap to none too.
  - `--budget` and a cast's `budget_usd` still win over it.
  - `backends doctor` shows it as `defaults.budget_usd = none  [User]`.

## 0.2.x → 0.3.0

Nothing to do. 0.3.0 adds one backend and fixes one race. Every existing backend, cast and receipt
behaves as it did, and the role library stays `1.1.0`, so synced repos show no drift.

### What's new

- **`acp-opencode`, an opt-in backend.** It drives `opencode acp` over the Agent Client Protocol
  instead of `opencode run`. The role prompt and the deny list are the same as on the native
  `opencode` backend. Nothing resolves to it by default. Pick it with
  `--backend acp-opencode --model opencode/<id>`, or a model alias `acp-opencode:<model>`.
  - Batch runs and live sessions (`jobs say`, `answer`, `follow`) work through it.
  - It reports token usage, and its cost comes from `opencode session export` like the native
    backend's.
  - Each job also keeps `acp-client.jsonl`: what Claustrum sent, next to `stdout.log`.
  - See the MANUAL's "ACP backends" paragraph.
- **A detached fallback retry is no longer lost.** Before, a waiter could print the first job's
  receipt and exit 1 while the retry ran unwatched (#132).

## 0.1.x → 0.2.0

0.2.0 changes how a repo is set up, and some runs that used to work silently now stop and ask. Read
this once before upgrading. The role library goes from `1.0.0` to `1.1.0` at the same time.

### What you have to do

1. **Run `claustrum init` once on every machine.** Claustrum now refuses to run on its built-in
   model defaults without saying so. With neither a user config nor a repo `claustrum.json`,
   `run`, `delegate`, `cast questions/new/create` and `coordinate` exit **2** and tell you to run
   `claustrum init`.
   - `init` asks what each model alias (`frontier-coding`, `cheap-coding`, …) should map to, and
     writes the answers to **your user config**: `~/.config/claustrum/config.json`, or
     `%APPDATA%\claustrum\config.json` on Windows.
   - It never overwrites an alias you already have, and it no longer writes a repo `claustrum.json`.
   - From an agent or a script: `claustrum init questions --json`, answer, then
     `claustrum init --answers <file>`.
   - An existing repo `claustrum.json` still loads and still counts as "initialized".
2. **Make your cast your own.** A cast (who plays which role) is per-developer now and lives in a
   git-ignored `.claustrum/casts/`. `init` adds the ignore rule. If your repo committed a cast before,
   `init` says so, and you untrack it with:

   ```bash
   git rm --cached -r .claustrum/casts
   ```

   Commit the `.gitignore` change. `coordinate` needs that rule committed to accept an untracked
   cast, which it copies into the architect's worktree.
3. **Opt back in to your personal MCP servers only where a role needs them.** claude roles now run
   with `--strict-mcp-config` and get only the repo's own `.mcp.json`, not the servers in your user
   configuration (Gmail, Microsoft 365, …). A role that needs one gets them back with
   `"roles": { "<role>": { "user_mcp": true } }` in **your user config**. A repo's `claustrum.json`
   can't turn this on for you. ui-reviewer and demo-author have it on by default so they keep their
   browser (narrowing that to the browser alone is #129).

### What changed under you

- **Exit codes.** `6` = abandoned: the claustrum process running a live job is gone (`jobs wait`,
  and a tree child's `run`). `7` = needs input: the role stopped with a question (or a tree child's
  `run` returned early with one). `0`–`5` and `130` mean what they did.
- **A run can stop with `needs_input`.** A role that can't reach anyone to ask stops with structured
  questions instead of guessing at a decision that's yours. Continue it with
  `claustrum jobs answer <id> "<answer>"` (or `--answers <file>`). It's answered once.
- **Live sessions.** On claude and opencode, a running role can ask you, and you answer with
  `claustrum jobs say <id> "…"`, inline in a terminal `run`, or from `claustrum jobs follow <id>`.
  `--no-live` restores the old one-shot behaviour, and `--reply-timeout <s>` sets how long a question
  waits. See the MANUAL's "Talking to a running job".
- **claude sessions are kept** (no more `--no-session-persistence`, except for blind reviewers), so
  `jobs answer` can resume them. They appear among your claude sessions.
- **Receipts carry more.** `result.json` gains `conversation`, `questions`, `error_kind`,
  `error_detail`, `before_any_work`, `fallback_of` and `retried_as`. Casts gain `resolved`,
  `fallback` and `resolved_fallback`. Old casts and old receipts still load. A strict parser of these
  documents will see the new keys.
- **Fallback models.** A cast role may name a `fallback`. A provider refusal before any work (quota,
  auth, unknown model, transport) retries once on it, and the receipt says why.
- **Cost.** opencode jobs record the session's real cost (no longer `null`, which charged the cap).
  A resumed claude or opencode session is charged only its own spend.
- **Readable progress.** `--stream` prints one sanitized line per event, and `--stream-raw` is the old
  raw echo. `claustrum jobs follow [<id>]` tails a job from another terminal.
- **The role library is 1.1.0.** Repos synced from 1.0.0 show drift under `claustrum sync --check`
  until you run `claustrum sync` again.
