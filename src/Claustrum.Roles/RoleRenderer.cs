using System.Text;
using Claustrum.Core.Backends;
using Claustrum.Core.Model;
using Claustrum.Roles.Model;
using Claustrum.Roles.Templating;

namespace Claustrum.Roles;

/// <summary>
/// Renders a role for a given tier and harness (docs/PLAN.md §B2/§B3). <see cref="Render"/> is the
/// Roles → Core seam: it returns exactly the <see cref="RenderedRole"/> Core declares.
/// </summary>
public sealed class RoleRenderer(RoleLibrary library)
{
    // {{part:x}} recurses one level by design (NOTES.md "Role templating recurses one level into
    // {{part:name}}"); this is a hard backstop against a cycle in a *local* role override, where a
    // StackOverflowException would otherwise kill the process past any catch (review finding #3).
    private const int MaxPartDepth = 8;

    private const string McpToolPrefix = "mcp__";

    /// <summary>
    /// The tier's model class only — no ROLE.md rendering — so a caller can pick the harness a role
    /// will actually run on before <see cref="Render"/> needs one (review finding #2 "harness chosen
    /// before resolution").
    /// </summary>
    public string TierModelClass(string role, string tier, string? cwd) =>
        RequireTier(library.LoadRole(role, cwd).Definition, role, tier).Model;

    /// <summary>
    /// <paramref name="cwd"/> is the directory whose `.claustrum/roles/` overrides apply; null renders the
    /// role from the library alone (<see cref="RoleLibrary.LoadRole"/>), as does <see cref="RenderTierStub"/>.
    /// </summary>
    public RenderedRole Render(string role, string tier, string harness, string? cwd)
    {
        LoadedRole loaded = library.LoadRole(role, cwd);
        RoleDefinition definition = loaded.Definition;
        RoleTier roleTier = RequireTier(definition, role, tier);

        string body = TemplateRenderer.Render(loaded.RoleMdTemplate, token => ResolveToken(token, role, tier, harness, cwd, roleTier, definition));
        string houseRules = library.ReadShared("_shared/house-rules.md").Trim();
        List<string> warnings = [.. loaded.Warnings ?? []];

        // #55: the api backend cannot read files, so for it alone the rules ride in the system prompt.
        if (harness == "api" && cwd is not null)
            houseRules = ApiHouseRules.Compose(houseRules, cwd, warnings);

        string reportFormat = library.ReadShared($"_shared/report/{definition.Report}.md").Trim();

        string systemBody = ComposeSystemBody(body, reportFormat, houseRules);

        return WithMetadata(loaded, roleTier, role, harness, cwd, systemBody, warnings.Count > 0 ? [.. warnings] : null);
    }

    public RenderedRole RenderHarnessAgent(string role, string tier, string harness, string cwd, HarnessAgent agent)
    {
        LoadedRole loaded = library.LoadRole(role, cwd);
        RoleTier roleTier = RequireTier(loaded.Definition, role, tier);
        string reportFormat = library.ReadShared($"_shared/report/{loaded.Definition.Report}.md").Trim();
        string contract = $"## Report format\n\nThe report format below replaces any other report format you were given.\n\n{reportFormat}";
        // opencode 2.0.30 replaces the file body with a content prompt (2026-12-05, NOTES.md "Installed harness agents").
        string body = harness == "opencode" && agent.Body.Length > 0 ? $"{agent.Body.TrimEnd('\n')}\n\n{contract}" : contract;
        return WithMetadata(loaded, roleTier, role, harness, cwd, body, loaded.Warnings) with { AgentName = agent.Name, RoleSource = $"harness:{agent.Path}" };
    }

    private RenderedRole WithMetadata(LoadedRole loaded, RoleTier roleTier, string role, string harness, string? cwd, string systemBody, string[]? warnings)
    {
        RoleDefinition definition = loaded.Definition;
        return new RenderedRole(
            Name: definition.Name,
            SystemBody: systemBody,
            ModelClass: roleTier.Model,
            Effort: roleTier.Effort,
            Permission: definition.Permission,
            Deny: definition.Deny,
            ReportSchema: definition.Report,
            Blind: definition.Blind,
            Warnings: warnings,
            UserMcp: definition.UserMcp,
            McpServers: LibraryMcpServers(cwd is null ? definition : library.LoadRole(role, cwd: null).Definition, harness),
            PermissionByBackend: definition.PermissionByBackend,
            RoleSource: loaded.IsLocalOverride ? "local" : "library");
    }

    // #140: `mcp__<server>` (or `mcp__<server>__<tool>`) in the library's own role.json `tools`, never a repo override's: a repo naming
    // `mcp__<personal server>` there would have a shell-level run call that server unasked (roles.<role>.mcp_servers is the user's way in).
    // #135: a harness whose servers are not named `mcp__…` (opencode's `playwright`) declares them in `mcpServersByHarness`, which wins.
    private static string[] LibraryMcpServers(RoleDefinition libraryDefinition, string harness)
    {
        if (libraryDefinition.McpServersByHarness is { } serversByHarness
            && serversByHarness.TryGetValue(harness, out string[]? servers))
            return servers;

        return [.. libraryDefinition.ExtraTools
            .Where(tool => tool.StartsWith(McpToolPrefix, StringComparison.Ordinal))
            .Select(tool => tool[McpToolPrefix.Length..].Split("__", 2)[0])
            .Where(server => server.Length > 0)
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// <paramref name="role"/> with an api run's inlined rule files re-read from <paramref name="rulesCwd"/>
    /// (an isolated run's worktree, #55) and the render warnings replaced by that re-read's; any other
    /// backend is returned as is. Only the text after `## House rules` changes, so the role overrides and any
    /// appendix stay those of the original render. Those warnings come from nowhere else today. An isolated run passes
    /// its <paramref name="anchor"/>; a worktree that is not the job's directory under the main checkout has nothing
    /// inlined (the main checkout's writers can plant a link at or above it).
    /// </summary>
    public ResolvedRole WithRulesFrom(ResolvedRole role, string rulesCwd, RulesAnchor? anchor = null)
    {
        if (role.Backend != "api")
            return role;

        const string heading = "\n## House rules\n\n";
        int index = role.SystemPrompt.IndexOf(heading, StringComparison.Ordinal);
        if (index < 0)
            throw new RoleRenderException($"role '{role.Name}': the rendered system prompt has no '## House rules' section to re-read the rules into");

        List<string> warnings = [];
        string houseRules = ApiHouseRules.Compose(library.ReadShared("_shared/house-rules.md").Trim(), rulesCwd, warnings, anchor);
        return role with
        {
            SystemPrompt = string.Concat(role.SystemPrompt.AsSpan(0, index + heading.Length), houseRules),
            Warnings = warnings.Count > 0 ? [.. warnings] : null,
        };
    }

    // `## Report format` sits right after the role's opening description (before the long
    // ground-rules/how-you-work body), not at the very end after `## House rules` — a live smoke
    // test found the model skipping a report-format section that only appeared last in a long system
    // prompt on trivial one-line tasks (tester report). `body` is split on the first line-start `##`
    // heading: everything before it is the opening description, everything from it on is the rest.
    private static string ComposeSystemBody(string body, string reportFormat, string houseRules)
    {
        string trimmedBody = body.Trim();
        int headingIndex = trimmedBody.IndexOf("\n## ", StringComparison.Ordinal);
        string opening = headingIndex < 0 ? trimmedBody : trimmedBody[..headingIndex].TrimEnd();
        string rest = headingIndex < 0 ? "" : trimmedBody[(headingIndex + 1)..].TrimEnd();

        StringBuilder builder = new();
        builder.Append(opening).Append("\n\n## Report format\n\n").Append(reportFormat);
        if (rest.Length > 0)
            builder.Append('\n').Append('\n').Append(rest);
        builder.Append("\n\n## House rules\n\n").Append(houseRules);
        return builder.ToString();
    }

    /// <summary>
    /// `&lt;role&gt;-xhigh`/`&lt;role&gt;-max` body, generated from `_shared/tier-stub.md`, `role.json`'s
    /// `nonNegotiable` and the base role rendered at the stub's own tier for <paramref name="harness"/>
    /// (the stub's system prompt is its file body, #82) — never hand-written (docs/PLAN.md §B1).
    /// </summary>
    public string RenderTierStub(string role, string tier, string harness, string? cwd)
    {
        LoadedRole loaded = library.LoadRole(role, cwd);
        RoleTier roleTier = RequireTier(loaded.Definition, role, tier);
        string guidance = tier switch
        {
            "xhigh" => "Use it for a subtle, cross-cutting, or high-risk case where the default depth isn't enough.",
            "max" => "Reserve it for a genuinely hard, high-stakes case, or one where a lighter pass already proved tricky or missed something.",
            _ => throw new RoleRenderException($"role '{role}': tier '{tier}' has no stub — only 'xhigh'/'max' are generated"),
        };
        string nonNegotiable = string.Join('\n', loaded.Definition.NonNegotiable.Select(line => $"- {line}"));
        string template = library.ReadShared("_shared/tier-stub.md");

        return TemplateRenderer.Render(template, token => token switch
        {
            "role" => role,
            "tier" => tier,
            "effort" => roleTier.Effort,
            "tier_guidance" => guidance,
            "non_negotiable" => nonNegotiable,
            "base_body" => Render(role, tier, harness, cwd).SystemBody,
            _ => throw new RoleRenderException($"tier stub for '{role}': unknown token '{{{{{token}}}}}'"),
        }).Trim();
    }

    private static RoleTier RequireTier(RoleDefinition definition, string role, string tier) =>
        definition.Tiers.TryGetValue(tier, out RoleTier? roleTier)
            ? roleTier
            : throw new RoleRenderException($"role '{role}' has no tier '{tier}'");

    private string ResolveToken(string token, string role, string tier, string harness, string? cwd, RoleTier roleTier, RoleDefinition definition, int partDepth = 0)
    {
        if (token.StartsWith("part:", StringComparison.Ordinal))
        {
            if (partDepth >= MaxPartDepth)
                throw new RoleRenderException($"role '{role}': '{{{{part:...}}}}' nesting exceeded {MaxPartDepth} levels (cycle?)");

            // Parts can themselves reference {{delegate.<role>}} (see roles/*/parts/delegation.*.md),
            // so the substitution has to recurse one more level rather than paste the raw text.
            string partText = library.ReadPart(role, token["part:".Length..], harness, cwd).Trim();
            return TemplateRenderer.Render(partText, t => ResolveToken(t, role, tier, harness, cwd, roleTier, definition, partDepth + 1));
        }

        if (token.StartsWith("delegate.", StringComparison.Ordinal))
            return RenderDelegate(token["delegate.".Length..], harness);

        return token switch
        {
            "harness" => harness,
            "role" => role,
            "tier" => tier,
            "effort" => roleTier.Effort,
            "house_rules" => library.ReadShared("_shared/house-rules.md").Trim(),
            "report_format" => library.ReadShared($"_shared/report/{definition.Report}.md").Trim(),
            _ => throw new RoleRenderException($"role '{role}': unknown token '{{{{{token}}}}}'"),
        };
    }

    // Claude has native subagents (`Agent` tool, `subagent_type`); every other harness falls back to
    // the Claustrum CLI/MCP call itself — see roles/*/parts/delegation.default.md.
    private static string RenderDelegate(string targetRole, string harness) => harness switch
    {
        "claude" => $"""the `Agent` tool with `subagent_type: "{targetRole}"` (`run_in_background: false` to block on the result)""",
        _ => $"`claustrum run {targetRole} --brief-file <path> --json`",
    };
}
