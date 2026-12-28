# Claustrum

## First time in this repo (or asked to set up/change a cast)
If a command exits 2 saying "this repo isn't initialized", ask the user with the host's
question mechanism (e.g. `AskUserQuestion` in Claude Code) whether to run `claustrum init`.
If yes:
1. Run `claustrum init questions --json` (CLI only — there is no MCP tool for it) — one question per built-in
   model alias the user config does not yet define.
2. Ask each question with the host's native question mechanism. Write the answers to a
   JSON file keyed by each alias.
3. Run `claustrum init --answers <file>` (or the same programmatically) to write the
   aliases to the user config (`~/.config/claustrum/config.json`).

Then (or if already initialized), run `claustrum cast questions --json` (or the MCP
`cast_questions` tool) and ask the user each question with your host's native question
mechanism. Write the answers to a file keyed by each question's `key`, then
`claustrum cast create --answers <file>` (or the MCP `cast_create` tool). The identical
questions are asked in every harness this library supports; only the picker fidelity
differs.

The cast is per-developer (stored in `.claustrum/casts/`, git-ignored) and the model
aliases live in the user config.

## Delegating
Write the brief to a file first — fixed H2 sections `## Task`, `## Scope`,
`## Must still work`, `## Diff`, `## Access` (ui-reviewer and demo-author: how to start and
reach the running app — command, URL, viewports, credentials), `## Context` (non-blind roles
only); see this repo's `docs/PLAN.md` §B3 for the exact convention — then invoke:

```
claustrum run <role> --brief-file <path> --json [--cast <name>]
```

Parse the single JSON document Claustrum prints to stdout for `status`, `changed_files`,
`diff`, and `report`. When the `claustrum` MCP server is connected, use the `delegate`
tool instead of the shell command: `{role, brief, cwd?, backend?, model?, effort?, tier?,
permission?, cast?, ...}`, still with the brief written to a file first if you already
have one. With no `--cast`/`cast` given, a repo's `.claustrum/casts/default.json` applies
itself automatically if present.

A result whose `status` is `success_with_issues`, or whose `environment_issues` is not empty,
is not a clean result: the job's environment refused it something (a path outside its
directory, a missing tool, a failed login, plan mode, a red test gate, a blocker its report
names), and stderr says so in one `warning: environment issues` line. Stop, tell the user what
the job could not reach (each issue's `kind`, `what` and `where`), and do not use its verdict
as if it were clean.

A role can stop to ask the user something. **The question is the user's, not yours:** put it to
them with the host's question mechanism, in the role's own words and naming the role, wait, and
send back what they said. Never answer it yourself, not even when the answer looks obvious or the
user is slow, and never with the role's own recommendation: show that to the user as what it is. The one exception is a fact the user already stated in this conversation or in the
brief: pass that on, and tell the user the question and the answer you gave. Where it shows up:
- `job_status` (after `delegate_async`) shows `state: waiting_for_input` and the `question`: the
  role is alive and waits up to 30 minutes. Send the answer with `job_say {job_id, text}`. Prefer
  `delegate_async` for any role that is not blind, and keep polling `job_status` until it is done:
  a question you do not poll for is a question the user never sees.
- A result with `status: needs_input` (exit code 7): the blocking `delegate` and
  `run` cannot be answered while they run, so the role stopped with its `questions[]`.
  Ask them all, then continue the job with `job_answer`, or
  `claustrum jobs answer <job_id> --answers <file> --json`.
- The last message of a role that ended without its report is taken as its question (`warnings[]`
  says so). When it asks nothing (a progress message, a forgotten report), tell it to go on and
  finish with its report: that is the one reply you may give by yourself.

Whatever the status, show the user the report's `open_decisions`: they are choices the role made
in their place.

## Coordinating (a spawned architect)
If the cast's `architect.mode` is `spawned`, or the user asks Claustrum to coordinate issues
end-to-end, run `claustrum coordinate --cast <name> --issues <n,m> --json` (or `--brief-file
<path>`), or the MCP `coordinate` tool, which returns `{job_id, log_path}` at once; poll the
`job_status` tool and fetch the `job_result` tool when it reports `done`. When you run `coordinate` through the
MCP tool, its architect may escalate a question to you: `job_status` then shows `waiting_for_input` with the
question. It is the user's to answer, as above: ask them, then send the answer with `job_say {job_id, text}`. Prefer the MCP tool:
started from a shell with no terminal, `coordinate` has nobody to escalate to while it runs, and its architect stops with
`needs_input` instead (continue it with `claustrum coordinate --resume <job_id> --answers <file>`). When it is done, show the user the
answers it gave its children (its report's `summary`). The architect runs
headlessly on the cast's model, delegates builders → blind reviewer → tester (→ demo-author,
for a browser-facing feature) itself, and leaves its work on branch `claustrum/<job_id>`;
`claustrum jobs budget <job_id>` shows what the tree spent. `coordinate` no longer needs the
cast committed — an untracked or git-ignored cast works, provided the `.gitignore` rule for
`.claustrum/casts/` (`claustrum init` writes it) is committed. If `architect.mode` is `host`, you
are the architect: adopt the synced `architect` role and delegate with `--cast` yourself.