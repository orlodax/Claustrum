using System.Globalization;
using System.Text.Json;
using Claustrum.Core.Model;

namespace Claustrum.Core.Backends.Claude;

// A sealed claude start and the check that it held (measured 2026-12-26, Claude Code 2.1.358; NOTES.md "A sealed start").
// Each option closes something the others leave open: --safe-mode the instruction files, memory, hooks and plugins, but it still
// reads any file on the machine; --restricted confines the file tools; --system-prompt-file replaces the default prompt that
// carries git status; --tools is the exact list. Do not swap --safe-mode for `--setting-sources project`: a personal
// CLAUDE.md still arrived when the project sat under the home directory.
internal static class ClaudeSeal
{
    private const string BuiltinPlugin = "@builtin";

    public static string[] Args(ResolvedRun run, SealedStart seal)
    {
        string tools = string.Join(',', seal.Tools);
        List<string> args =
        [
            "-p", "--output-format", "stream-json", "--verbose", "--model", run.Role.Model,
            "--system-prompt-file", run.SystemPromptFilePath,
            "--safe-mode", "--restricted", "--strict-mcp-config", "--tools", tools,
            "--permission-mode", "dontAsk", "--permission-prompts", "none",
        ];

        // dontAsk denies what is not allowed by name, the web tools and Bash included.
        if (tools.Length > 0)
            args.AddRange(["--allowedTools", tools]);
        if (run.Role.Permission.Deny.Length > 0 && seal.Tools.Contains("Bash"))
            args.AddRange(["--disallowedTools", ClaudeBackend.BashDenyRules(run.Role.Permission.Deny)]);

        args.Add("--no-session-persistence");
        if (run.BudgetUsd is { } budget)
            args.AddRange(["--max-budget-usd", budget.ToString(CultureInfo.InvariantCulture)]);
        if (!string.IsNullOrEmpty(run.Role.Effort))
            args.AddRange(["--effort", run.Role.Effort]);

        return [.. args];
    }

    /// <summary>
    /// What the run's own `init` line lists beyond the seal, or null. An old claude ignored a flag it did not know (2.1.269) and would have
    /// started open without a word, so the line is read rather than the flags trusted; no such line at all is a breach too.
    /// </summary>
    public static string? Breach(string stdout, SealedStart seal)
    {
        List<string> found = [];
        bool declared = false;
        foreach (string line in stdout.Split('\n'))
        {
            if (!line.Contains("\"init\"", StringComparison.Ordinal))
                continue;

            try
            {
                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement root = document.RootElement;
                if (Text(root, "type") != "system" || Text(root, "subtype") != "init")
                    continue;

                declared = true;
                Add(found, "tools", Names(root, "tools").Except(seal.Tools));
                Add(found, "MCP servers", Names(root, "mcp_servers"));
                Add(found, "plugins", Plugins(root));
                if (root.TryGetProperty("memory_paths", out JsonElement memory) && memory.ValueKind == JsonValueKind.Object && memory.EnumerateObject().Any())
                    found.Add("the user's memory");
            }
            catch (JsonException)
            {
                // Not an event: a line of plain output, or one cut short.
            }
        }

        return !declared ? "the seal is not proven: claude did not say what it loaded"
            : found.Count > 0 ? $"the seal did not hold: claude also loaded {string.Join("; ", found)}"
            : null;
    }

    private static void Add(List<string> found, string what, IEnumerable<string> names)
    {
        string[] listed = [.. names];
        if (listed.Length > 0)
            found.Add($"{what} {string.Join(", ", listed)}");
    }

    private static IEnumerable<string> Plugins(JsonElement root) =>
        Items(root, "plugins")
            .Where(plugin => Text(plugin, "source")?.EndsWith(BuiltinPlugin, StringComparison.Ordinal) != true)
            .Select(plugin => Text(plugin, "name") ?? "unnamed");

    // `tools` is a list of names, `mcp_servers` one of objects with a name.
    private static IEnumerable<string> Names(JsonElement root, string property) =>
        Items(root, property).Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : Text(item, "name") ?? "unnamed");

    private static JsonElement[] Items(JsonElement root, string property) =>
        root.TryGetProperty(property, out JsonElement list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray()] : [];

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
