using System.Globalization;
using System.Text.Json;
using Claustrum.Core.Backends.Claude;
using Claustrum.Core.Git;
using Claustrum.Core.Json;
using Claustrum.Core.Model;
using Claustrum.Core.Platform;

namespace Claustrum.Core.Config;

// Layered load per docs/PLAN.md A7: built-in defaults -> user file -> repo file -> CLAUSTRUM_* env
// -> caller-supplied ConfigOverrides, later wins per key, deny lists concatenate. Origins records
// which layer last touched each key, for the future `doctor` command.
public sealed class Config
{
    public required ConfigDocument Merged { get; init; }

    // Dictionary, not IReadOnlyDictionary: Resolve records ConfigLayer.Flag entries for the same
    // instance after Load hands it back, so `backends doctor` (and any future caller) sees flag
    // overrides too, not just the four file/env layers (review finding #2).
    public required Dictionary<string, ConfigLayer> Origins { get; init; }

    // The paths of the two file layers (or the ones that would have been used — a layer never sets a
    // key when its file is absent). Exposed so Describe's source strings and #121's "looked in …"
    // messages name real paths instead of re-walking the git root for every caller (CLI and MCP).
    public string UserConfigPath { get; init; } = "";

    // The model aliases the user file itself defines. Origins keeps only the winning layer per key, so a repo
    // claustrum.json overriding an alias hides it there, and Merged.Models always holds the built-ins: "defined by the user" is answered from this set (2026-10-15).
    public IReadOnlySet<string> UserModelAliases { get; init; } = new HashSet<string>();

    // The same for the repo's claustrum.json: a committed alias wins at run time, so `init` has nothing to ask for it.
    public IReadOnlySet<string> RepoModelAliases { get; init; } = new HashSet<string>();

    // The roles whose `user_mcp` the repo's claustrum.json set and Load dropped (#127): Resolve says so on that role's receipt.
    public IReadOnlySet<string> RepoUserMcpIgnored { get; init; } = new HashSet<string>();

    // #140, the same rule: the roles whose `mcp_servers` the repo's claustrum.json set and Load dropped.
    public IReadOnlySet<string> RepoMcpServersIgnored { get; init; } = new HashSet<string>();

    // #144/#146, the same rule: the user-only keys (`read_dirs`, `projects`) the repo's claustrum.json set and Load dropped.
    public IReadOnlyList<string> RepoUserOnlyIgnored { get; init; } = [];

    /// <summary>The repo's <c>claustrum.json</c>, or null when there is no git root or no such file.</summary>
    public string? RepoConfigPath { get; init; }

    /// <summary>The candidate repo path (<c>&lt;git root&gt;/claustrum.json</c>), or null when there is no git root — unlike <see cref="RepoConfigPath"/> which is set only when the file exists. Used for messages that need the path regardless.</summary>
    public string? RepoPath { get; init; }

    /// <summary>True when the user config file exists <b>or</b> the repo's <c>claustrum.json</c> exists: the minimal requirement for every command that needs configuration (exit 2 otherwise, with a message naming both paths).</summary>
    public static void RequireInitialized(IPlatform platform, string? cwd)
    {
        string userPath = UserConfigFilePath(platform);
        if (platform.FileExists(userPath))
            return;

        string? gitRoot = cwd is null ? null : GitRootLocator.Find(cwd, platform);
        if (gitRoot is not null)
        {
            string repoPath = Path.Combine(gitRoot, "claustrum.json");
            if (platform.FileExists(repoPath))
                return;

            throw new ConfigException($"this repo isn't initialized: no user config at {userPath} and no claustrum.json at {repoPath}; run `claustrum init`");
        }

        throw new ConfigException($"this repo isn't initialized: no user config at {userPath} and no claustrum.json at <no git root>; run `claustrum init`");
    }

    // A null cwd loads no repo layer: `sync --global` is the user's config alone (#53, as #99 made it the library alone).
    public static Config Load(IPlatform platform, string? cwd)
    {
        Dictionary<string, ConfigLayer> origins = [];
        ConfigDocument merged = TrackDefaults(BuiltInDefaults(), ConfigLayer.Builtin, origins);

        string userPath = UserConfigFilePath(platform);
        HashSet<string> userModelAliases = [];
        if (platform.FileExists(userPath))
        {
            ConfigDocument userDocument = ReadDocument(platform, userPath);
            if (userDocument.Models is { } userModels)
                userModelAliases.UnionWith(userModels.Keys);
            merged = MergeLayer(merged, userDocument, ConfigLayer.User, origins);
        }

        string? gitRoot = cwd is null ? null : GitRootLocator.Find(cwd, platform);
        string? repoPath = null;
        string? repoCandidate = null;
        HashSet<string> repoModelAliases = [];
        string[] repoUserMcpIgnored = [];
        string[] repoMcpServersIgnored = [];
        string[] repoUserOnlyIgnored = [];
        if (gitRoot is not null)
        {
            repoCandidate = Path.Combine(gitRoot, "claustrum.json");
            if (platform.FileExists(repoCandidate))
            {
                repoPath = repoCandidate;
                ConfigDocument repoDocument = WithoutUserOnlyKeys(WithoutUserMcp(ReadDocument(platform, repoPath), out repoUserMcpIgnored, out repoMcpServersIgnored), out repoUserOnlyIgnored);
                if (repoDocument.Models is { } repoModels)
                    repoModelAliases.UnionWith(repoModels.Keys);
                merged = MergeLayer(merged, repoDocument, ConfigLayer.Repo, origins);
            }
        }

        if (ReadEnvLayer(platform) is { } envLayer)
            merged = MergeLayer(merged, envLayer, ConfigLayer.Env, origins);

        return new Config { Merged = merged, Origins = origins, UserConfigPath = userPath, UserModelAliases = userModelAliases, RepoModelAliases = repoModelAliases, RepoUserMcpIgnored = new HashSet<string>(repoUserMcpIgnored), RepoMcpServersIgnored = new HashSet<string>(repoMcpServersIgnored), RepoUserOnlyIgnored = repoUserOnlyIgnored, RepoConfigPath = repoPath, RepoPath = repoCandidate };
    }

    public string RoleSourceFor(string role) => Merged.Roles?.GetValueOrDefault(role)?.Source ?? Merged.RoleSource ?? "claustrum";

    // Model class -> alias -> "[backend:]model-id" (docs/PLAN.md A7); role.json's Permission
    // string form composes with the config-layer and flag string forms via PermissionLevelParser.
    public ResolvedRole Resolve(RenderedRole role, ConfigOverrides overrides)
    {
        RoleSettings? roleSettings = Merged.Roles is not null && Merged.Roles.TryGetValue(role.Name, out RoleSettings? found)
            ? found
            : null;

        string modelSpec = overrides.Model ?? roleSettings?.Model ?? role.ModelClass;
        (string backendFromModel, string modelId) = ResolveModel(modelSpec);
        string backend = overrides.Backend ?? backendFromModel;

        string effort = overrides.Effort ?? roleSettings?.Effort ?? role.Effort;

        string permissionString = overrides.Permission ?? roleSettings?.Permission
            ?? PermissionOn(role, backend);
        if (!PermissionLevelParser.TryParse(permissionString, out PermissionLevel level))
            throw new ConfigException($"unknown permission '{permissionString}'");

        string[] deny = [.. role.Deny, .. roleSettings?.Deny ?? [], .. overrides.Deny ?? []];

        RecordFlagOrigins(role.Name, overrides);

        string[]? warnings = RepoUserMcpIgnored.Contains(role.Name)
            ? [.. role.Warnings ?? [], $"{RepoConfigPath}: roles.{role.Name}.user_mcp ignored: your personal MCP servers are attached from the user config ({UserConfigPath}) only, never from a repo"]
            : role.Warnings;
        if (RepoMcpServersIgnored.Contains(role.Name))
            warnings = [.. warnings ?? [], $"{RepoConfigPath}: roles.{role.Name}.mcp_servers ignored: which MCP servers a run may call unasked is set in the user config ({UserConfigPath}) only, never from a repo"];
        if (RepoUserOnlyIgnored.Count > 0)
            warnings = [.. warnings ?? [], $"{RepoConfigPath}: {string.Join(" and ", RepoUserOnlyIgnored)} ignored: the directories a job may read outside its tree and the hook run on its worktree come from the user config ({UserConfigPath}) only, never from a repo"];

        return new ResolvedRole(role.Name, role.SystemBody, backend, modelId, effort, new PermissionPolicy(level, deny), role.Blind, role.ReportSchema is { Length: > 0 }, warnings, roleSettings?.UserMcp ?? role.UserMcp,
            McpServers: [.. (role.McpServers ?? []).Union(roleSettings?.McpServers ?? [], StringComparer.Ordinal)], AgentName: role.AgentName, RoleSource: role.RoleSource);
    }

    // #127: `user_mcp` attaches the operator's personal connectors to a headless run, which a repo's file must not decide: a cloned
    // repo could otherwise ship `user_mcp: true`. Only the user layer (and the role library's own default) is honoured. #140's
    // `mcp_servers` the same: a repo naming a personal server there would have a shell-level run call it unasked.
    private static ConfigDocument WithoutUserMcp(ConfigDocument document, out string[] ignored, out string[] mcpServersIgnored)
    {
        if (document.Roles is not { } roles)
        {
            ignored = [];
            mcpServersIgnored = [];
            return document;
        }

        ignored = [.. roles.Where(entry => entry.Value.UserMcp is not null).Select(entry => entry.Key)];
        mcpServersIgnored = [.. roles.Where(entry => entry.Value.McpServers is not null).Select(entry => entry.Key)];
        return ignored.Length == 0 && mcpServersIgnored.Length == 0
            ? document
            : document with { Roles = roles.ToDictionary(entry => entry.Key, entry => entry.Value with { UserMcp = null, McpServers = null }) };
    }

    // #144/#146: a cloned repo could otherwise grant its jobs reads of `~/.ssh`, or run a command of its choosing on every
    // job worktree. Dropped from the repo layer like `user_mcp`, and Resolve says so on every receipt.
    private static ConfigDocument WithoutUserOnlyKeys(ConfigDocument document, out string[] ignored)
    {
        List<string> dropped = [];
        if (document.ReadDirs is not null)
            dropped.Add("read_dirs");
        if (document.Projects is not null)
            dropped.Add("projects");

        ignored = [.. dropped];
        return ignored.Length == 0 ? document : document with { ReadDirs = null, Projects = null };
    }

    // Exposes the alias chase for callers that only have a bare model spec, not a role — the cast
    // questionnaire (docs/PLAN.md §D2) needs to know which of claustrum.json's own model aliases
    // resolve to a backend that is actually installed, before it can offer them as live options.
    public string ResolveModelBackend(string modelSpec) => ResolveModel(modelSpec).Backend;

    // Mirrors Resolve's model-spec precedence (flag > per-role config > the role's own tier class)
    // without duplicating the alias chase, so the CLI can pick the harness a role will run on
    // *before* it has anything to Render (review finding #2 "harness chosen before resolution") —
    // Render needs a harness up front, but the backend that harness implies needs this config.
    public string ResolveBackend(string roleName, string tierModelClass, ConfigOverrides overrides)
    {
        RoleSettings? roleSettings = Merged.Roles is not null && Merged.Roles.TryGetValue(roleName, out RoleSettings? found)
            ? found
            : null;

        string modelSpec = overrides.Model ?? roleSettings?.Model ?? tierModelClass;
        (string backendFromModel, _) = ResolveModel(modelSpec);
        return overrides.Backend ?? backendFromModel;
    }

    private void RecordFlagOrigins(string roleName, ConfigOverrides overrides)
    {
        if (overrides.Backend is not null)
            Origins[$"roles.{roleName}.backend"] = ConfigLayer.Flag;
        if (overrides.Model is not null)
            Origins[$"roles.{roleName}.model"] = ConfigLayer.Flag;
        if (overrides.Effort is not null)
            Origins[$"roles.{roleName}.effort"] = ConfigLayer.Flag;
        if (overrides.Permission is not null)
            Origins[$"roles.{roleName}.permission"] = ConfigLayer.Flag;
        if (overrides.Deny is { Length: > 0 })
            Origins[$"roles.{roleName}.deny"] = ConfigLayer.Flag;
        if (overrides.BudgetUsd is not null)
            Origins["defaults.budget_usd"] = ConfigLayer.Flag;
        if (overrides.TimeoutSeconds is not null)
            Origins["defaults.timeout_seconds"] = ConfigLayer.Flag;
    }

    // §A7 aliases resolve recursively to depth 3: {"a":"b","b":"c","c":"claude:opus"} must resolve
    // ("a" is 3 hops from its terminal value). The loop below chases up to 3 hops and only then
    // checks whether the landing spot is itself still an alias — checking termination inside the
    // same bounded loop (as a first build did) needs a 4th iteration to notice hop 3 was terminal,
    // silently capping real resolution at 2 hops.
    public (string Backend, string ModelId) ResolveModel(string spec)
    {
        (string backend, string modelId, _, _, _) = ChaseModel(spec);
        return (backend, modelId);
    }

    // #121: expose what an alias — or any bare 'backend:model-id' spec — to the CLI and MCP callers,
    // the same chase ResolveModel uses, with the first-hop layer and the "did any hop fall through to
    // a built-in default?" flag that DescribeWarnings and the cast models table need.
    public ModelResolution Describe(string spec)
    {
        (string backend, string modelId, ConfigLayer? layer, bool fromBuiltin, string? builtinHop) = ChaseModel(spec);
        return new ModelResolution(spec, backend, modelId, layer, SourceFor(layer), fromBuiltin, builtinHop);
    }

    // Shared by ResolveModel and Describe: the §A7 alias chase to depth 3, plus (for Describe alone)
    // the first hop's layer, whether any hop came from the built-in defaults and the name of the first
    // such hop. ResolveModel discards those extra fields.
    private (string Backend, string ModelId, ConfigLayer? FirstLayer, bool FromBuiltin, string? BuiltinHop) ChaseModel(string spec)
    {
        HashSet<string> seen = [spec];
        string current = spec;
        ConfigLayer? firstLayer = null;
        bool fromBuiltin = false;
        string? builtinHop = null;
        for (int hop = 0; hop < 3; hop++)
        {
            if (Merged.Models is null || !Merged.Models.TryGetValue(current, out string? next))
                return (SplitBackendModel(current).Backend, SplitBackendModel(current).ModelId, firstLayer, fromBuiltin, builtinHop);

            ConfigLayer layer = Origins.GetValueOrDefault($"models.{current}", ConfigLayer.Builtin);
            firstLayer ??= layer;
            fromBuiltin |= layer == ConfigLayer.Builtin;
            if (layer == ConfigLayer.Builtin)
                builtinHop ??= current;

            if (!seen.Add(next))
                throw new ConfigException($"model alias '{spec}' has a cycle at '{next}'");

            current = next;
        }

        if (Merged.Models is not null && Merged.Models.ContainsKey(current))
            throw new ConfigException($"model alias '{spec}' did not resolve within 3 levels");

        (string backend, string modelId) = SplitBackendModel(current);
        return (backend, modelId, firstLayer, fromBuiltin, builtinHop);
    }

    // role.json `permissionByBackend` is keyed by backend name. claude-console is claude with another payer (#159), so absent its own
    // entry it takes claude's. acp-opencode has the same gap against `opencode` and is left as it was.
    private static string PermissionOn(RenderedRole role, string backend)
    {
        Dictionary<string, string>? byBackend = role.PermissionByBackend;
        if (byBackend is null)
            return role.Permission;

        if (byBackend.TryGetValue(backend, out string? own))
            return own;

        return backend == ClaudeBackend.ConsoleName && byBackend.TryGetValue("claude", out string? shared) ? shared : role.Permission;
    }

    private static (string Backend, string ModelId) SplitBackendModel(string value)
    {
        int colon = value.IndexOf(':');
        return colon < 0 ? ("claude", value) : (value[..colon], value[(colon + 1)..]);
    }

    private string? SourceFor(ConfigLayer? layer) => layer switch
    {
        null => null,
        ConfigLayer.Builtin => "built-in default",
        ConfigLayer.User => UserConfigPath,
        ConfigLayer.Repo => RepoConfigPath,
        ConfigLayer.Env => "environment",
        ConfigLayer.Flag => "flag",
        _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, null),
    };

    // One alias per class in roles/library.json, so `claustrum run <role>` resolves a real model
    // without `--model` and without a `claustrum.json` (builder brief item 2); claustrum.json's
    // `models` layer still overrides any of these per key (MergeLayer runs after this).
    private static ConfigDocument BuiltInDefaults() => new(
        Models: new Dictionary<string, string>
        {
            ["frontier-reasoning"] = "claude:opus",
            ["frontier-coding"] = "claude:opus",
            ["standard-coding"] = "claude:sonnet",
            ["cheap-coding"] = "claude:haiku",
            ["fast"] = "claude:haiku",
        },
        Roles: [],
        Backends: [],
        Defaults: new DefaultsSettings(TimeoutSeconds: 1800, BudgetUsd: new DefaultBudget(5m), EnvPassthrough: "allowlist"),
        Jobs: new JobsSettings(KeepLast: 200),
        RoleSource: "claustrum");

    private static ConfigDocument TrackDefaults(ConfigDocument doc, ConfigLayer layer, Dictionary<string, ConfigLayer> origins)
    {
        foreach ((string modelClass, _) in doc.Models ?? [])
            origins[$"models.{modelClass}"] = layer;
        if (doc.Defaults?.TimeoutSeconds is not null)
            origins["defaults.timeout_seconds"] = layer;
        if (doc.Defaults?.BudgetUsd is not null)
            origins["defaults.budget_usd"] = layer;
        if (doc.Defaults?.EnvPassthrough is not null)
            origins["defaults.env_passthrough"] = layer;
        if (doc.Jobs?.KeepLast is not null)
            origins["jobs.keep_last"] = layer;
        TrackRoleSource(doc.RoleSource, "role_source", layer, origins);

        return doc;
    }

    private static ConfigDocument MergeLayer(ConfigDocument baseDoc, ConfigDocument overlay, ConfigLayer layer, Dictionary<string, ConfigLayer> origins)
    {
        Dictionary<string, string> models = new(baseDoc.Models ?? []);
        foreach (KeyValuePair<string, string> entry in overlay.Models ?? [])
        {
            models[entry.Key] = entry.Value;
            origins[$"models.{entry.Key}"] = layer;
        }

        Dictionary<string, RoleSettings> roles = new(baseDoc.Roles ?? []);
        foreach (KeyValuePair<string, RoleSettings> entry in overlay.Roles ?? [])
            roles[entry.Key] = MergeRole(roles.GetValueOrDefault(entry.Key), entry.Value, entry.Key, layer, origins);

        Dictionary<string, BackendConfig> backends = new(baseDoc.Backends ?? []);
        foreach (KeyValuePair<string, BackendConfig> entry in overlay.Backends ?? [])
            backends[entry.Key] = MergeBackend(backends.GetValueOrDefault(entry.Key), entry.Value, entry.Key, layer, origins);

        // Only the user layer reaches these (WithoutUserOnlyKeys), so a later layer replaces them whole rather than merging per key.
        if (overlay.ReadDirs is not null)
            origins["read_dirs"] = layer;
        foreach (KeyValuePair<string, ProjectSettings> project in overlay.Projects ?? [])
            origins[$"projects.{project.Key}"] = layer;
        TrackRoleSource(overlay.RoleSource, "role_source", layer, origins);

        return new ConfigDocument(
            models, roles, backends, MergeDefaults(baseDoc.Defaults, overlay.Defaults, layer, origins), MergeJobs(baseDoc.Jobs, overlay.Jobs, layer, origins),
            overlay.ReadDirs ?? baseDoc.ReadDirs, overlay.Projects ?? baseDoc.Projects, overlay.RoleSource ?? baseDoc.RoleSource);
    }

    private static RoleSettings MergeRole(RoleSettings? existing, RoleSettings incoming, string name, ConfigLayer layer, Dictionary<string, ConfigLayer> origins)
    {
        if (incoming.Model is not null)
            origins[$"roles.{name}.model"] = layer;
        if (incoming.Effort is not null)
            origins[$"roles.{name}.effort"] = layer;
        if (incoming.Permission is not null)
            origins[$"roles.{name}.permission"] = layer;
        if (incoming.UserMcp is not null)
            origins[$"roles.{name}.user_mcp"] = layer;
        if (incoming.McpServers is not null)
            origins[$"roles.{name}.mcp_servers"] = layer;
        TrackRoleSource(incoming.Source, $"roles.{name}.source", layer, origins);

        string[]? deny = existing?.Deny;
        if (incoming.Deny is { Length: > 0 })
        {
            deny = [.. existing?.Deny ?? [], .. incoming.Deny];
            origins[$"roles.{name}.deny"] = layer;
        }

        return new RoleSettings(
            incoming.Model ?? existing?.Model, incoming.Effort ?? existing?.Effort, incoming.Permission ?? existing?.Permission, deny, incoming.UserMcp ?? existing?.UserMcp,
            incoming.McpServers ?? existing?.McpServers, incoming.Source ?? existing?.Source);
    }

    private static void TrackRoleSource(string? source, string key, ConfigLayer layer, Dictionary<string, ConfigLayer> origins)
    {
        if (source is null)
            return;
        if (source is not ("claustrum" or "harness"))
        {
            string setting = layer == ConfigLayer.Env ? "CLAUSTRUM_ROLE_SOURCE" : key;
            throw new ConfigException($"{layer} layer: unknown {setting} '{source}'; expected 'claustrum' or 'harness'");
        }
        origins[key] = layer;
    }

    private static BackendConfig MergeBackend(BackendConfig? existing, BackendConfig incoming, string name, ConfigLayer layer, Dictionary<string, ConfigLayer> origins)
    {
        if (incoming.Path is not null)
            origins[$"backends.{name}.path"] = layer;

        return new BackendConfig(incoming.Path ?? existing?.Path);
    }

    private static DefaultsSettings? MergeDefaults(DefaultsSettings? existing, DefaultsSettings? incoming, ConfigLayer layer, Dictionary<string, ConfigLayer> origins)
    {
        if (incoming is null)
            return existing;

        if (incoming.TimeoutSeconds is not null)
            origins["defaults.timeout_seconds"] = layer;
        if (incoming.BudgetUsd is not null)
            origins["defaults.budget_usd"] = layer;
        if (incoming.EnvPassthrough is not null)
            origins["defaults.env_passthrough"] = layer;

        return new DefaultsSettings(incoming.TimeoutSeconds ?? existing?.TimeoutSeconds, incoming.BudgetUsd ?? existing?.BudgetUsd, incoming.EnvPassthrough ?? existing?.EnvPassthrough);
    }

    private static JobsSettings? MergeJobs(JobsSettings? existing, JobsSettings? incoming, ConfigLayer layer, Dictionary<string, ConfigLayer> origins)
    {
        if (incoming?.KeepLast is null)
            return existing ?? incoming;

        origins["jobs.keep_last"] = layer;
        return new JobsSettings(incoming.KeepLast);
    }

    private static string UserConfigFilePath(IPlatform platform) => platform.Os == ClaustrumOs.Windows
        ? Path.Combine(platform.GetEnvironmentVariable("APPDATA") ?? Path.Combine(platform.HomeDirectory, "AppData", "Roaming"), "claustrum", "config.json")
        : Path.Combine(platform.HomeDirectory, ".config", "claustrum", "config.json");

    private static ConfigDocument ReadDocument(IPlatform platform, string path)
    {
        // A repo's claustrum.json swapped for a FIFO would block here forever (review 2026-10-13).
        string? json;
        string? refusal;
        try
        {
            json = platform.ReadRegularFileText(path, out refusal);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // An unreadable file (chmod 000) is a named refusal, exit 2, not a generic error (#112).
            throw new ConfigException($"'{path}': cannot be read: {e.Message}", e);
        }

        if (json is null)
            throw new ConfigException($"'{path}': {refusal}");

        try
        {
            ConfigDocument? document = JsonSerializer.Deserialize(json, ClaustrumJsonContext.Default.ConfigDocument);
            return document ?? throw new ConfigException($"'{path}' does not contain a JSON object");
        }
        catch (JsonException ex)
        {
            // ex.Message already carries the line/byte position; naming the file here is what a bare
            // JsonException wouldn't do (review finding #1).
            throw new ConfigException($"'{path}': {ex.Message}", ex);
        }
    }

    private static ConfigDocument? ReadEnvLayer(IPlatform platform)
    {
        int? timeoutSeconds = ParseInt(platform.GetEnvironmentVariable("CLAUSTRUM_TIMEOUT_SECONDS"));
        DefaultBudget? budgetUsd = ParseBudget(platform.GetEnvironmentVariable("CLAUSTRUM_BUDGET_USD"));
        string? envPassthrough = platform.GetEnvironmentVariable("CLAUSTRUM_ENV_PASSTHROUGH");
        string? roleSource = platform.GetEnvironmentVariable("CLAUSTRUM_ROLE_SOURCE");

        return timeoutSeconds is null && budgetUsd is null && envPassthrough is null && roleSource is null
            ? null
            : new ConfigDocument(null, null, null, new DefaultsSettings(timeoutSeconds, budgetUsd, envPassthrough), null, RoleSource: roleSource);
    }

    private static int? ParseInt(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) ? result : null;

    // #137: a variable cannot carry JSON's null, so "none" (doctor's word) or "null" (the file's) turns the default cap off.
    private static DefaultBudget? ParseBudget(string? value) =>
        value?.Trim().ToLowerInvariant() is "none" or "null" ? new DefaultBudget(null)
        : decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal usd) ? new DefaultBudget(usd)
        : null;
}
