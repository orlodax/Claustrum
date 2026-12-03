namespace Claustrum.Core.Backends;

// Exe is the logical command name ("claude"), not a resolved path — BinaryLocator (Process/) owns
// turning that into an actual spawnable target, including the npm-shim unwrapping on Windows.
// StdinText is null for every backend that takes its prompt on argv (opencode, copilot). cursor sets
// it because `cursor-agent -p` has no prompt-file flag and reads stdin when given no positional prompt
// (measured 2026-09-21, issue #14 — NOTES.md "The cursor backend, validated against a real install");
// claude does the same since #68 (measured 2026-10-08), so a brief never shows in a process listing.
// McpServers is what the backend decided the run may reach (null: the backend does not decide, as
// every one but claude); Warnings are the build's own refusals, which Runner puts on the receipt (#128).
public sealed record ProcessSpec(
    string Exe,
    string[] Args,
    string Cwd,
    Dictionary<string, string> Env,
    string[] TempFiles,
    string? StdinText = null,
    string[]? McpServers = null,
    string[]? Warnings = null,
    // Names the child must not see even when the allow-list, passthrough-all or --env would give them
    // (claude-console's token, base URL and cloud switches; claude's ANTHROPIC_API_KEY when it is the Console key): ProcessRunner drops them last.
    string[]? RemoveEnv = null);
