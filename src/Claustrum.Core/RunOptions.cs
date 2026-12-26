using Claustrum.Core.Config;
using Claustrum.Core.Git;
using Claustrum.Core.Jobs;
using Claustrum.Core.Model;

namespace Claustrum.Core;

// Per-call knobs that are not part of the persisted RunRequest: the diff cap differs between the
// CLI (200 KB) and MCP (64 KB) front doors (docs/PLAN.md A2), and OnStreamLine is how `--stream`
// reaches Claustrum's own stderr (A4) — both are call-site concerns, not request data. BackendConfig
// and EnvPassthroughAll are the caller's resolved `claustrum.json` values (`backends.<name>.path`,
// `defaults.env_passthrough`) for the same reason: Runner does not read Config itself (NOTES.md
// "Backend config and env passthrough are call-site data, not RunRequest fields"). `Tree` and
// `Admission` are the same category and carry §D4: the job tree this run belongs to, and — when the
// caller had to admit before Runner — the answer it already holds, documented where they live.
public sealed record RunOptions(
    int DiffByteCapBytes,
    BackendConfig? BackendConfig = null,
    bool EnvPassthroughAll = false,
    Action<string>? OnStreamLine = null,
    bool StreamRaw = false,
    JobTreeBudget? Tree = null,
    BudgetAdmission? Admission = null,
    // Isolated runs only: the run's cwd is this worktree, and Runner stamps it on the receipt (#60),
    // tells the role where it is (#62) and commits its leftovers on its branch (#61).
    JobWorktreeInfo? Worktree = null,
    // What the caller decided before the run and the receipt must say, first in `warnings` — on disk too,
    // which a caller appending to the returned result would miss (#60's lesson): DelegateEngine's in-place
    // fallback with no git repository (#74 H7).
    string[]? PreRunWarnings = null,
    // #124: keep a claude session open as a conversation (Claustrum.Core.Live). ReplyTimeoutSeconds is how
    // long an open question waits for the human; 0 tells the role at once that nobody is there to answer.
    bool Live = false,
    int ReplyTimeoutSeconds = 0,
    // #126: the job this run retries on its cast's fallback; stamped on every receipt it leaves, a refusal's included.
    string? FallbackOf = null,
    // #144: the extra read-only directories the run may read (configured read_dirs plus the git common dir), already absolute and existing.
    string[]? ReadDirs = null,
    // #145: what the caller found before the job started (a read dir that is missing or a backend that cannot honour read_dirs,
    // a worktree hook that failed): Runner puts them first in the receipt's environment_issues.
    EnvironmentIssue[]? PreRunIssues = null,
    // Told the pid and start time of each backend process, for a caller that may be killed before it and has to find it again
    // (`metaconcert diagnosis`). Called on the run's thread, so it must not throw.
    Action<int, DateTimeOffset>? OnProcessStarted = null);
