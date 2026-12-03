using Claustrum.Core.Config;
using Claustrum.Core.Model;
using Claustrum.Core.Platform;
using Claustrum.Core.Tests.Testing;
using CoreConfig = Claustrum.Core.Config.Config;

namespace Claustrum.Core.Tests;

// RenderedRole.PermissionByBackend sits below config and flags: it replaces role.json's own `permission` on its backend only.
public sealed class ConfigPermissionByBackendTests
{
    private static readonly string repoDir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "claustrum-fake-repo"));
    private static readonly string homeDir = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "claustrum-fake-home"));

    private static readonly RenderedRole architect = new(
        "architect", "body", "frontier-reasoning", "high", "edit+shell", [], "architect", Blind: false,
        PermissionByBackend: new Dictionary<string, string> { ["codex"] = "full" });

    private static CoreConfig Load(string? user = null)
    {
        FakePlatform platform = new() { Os = ClaustrumOs.Linux, HomeDirectory = homeDir };
        if (user is not null)
            platform.Files[Path.Combine(homeDir, ".config", "claustrum", "config.json")] = user;
        return CoreConfig.Load(platform, repoDir);
    }

    [Theory]
    [InlineData("codex:gpt-6.1-sol", PermissionLevel.Full)]
    [InlineData("claude:opus", PermissionLevel.EditShell)]
    [InlineData("opencode:openrouter/deepseek/deepseek-v4-pro", PermissionLevel.EditShell)]
    public void TheEntryAppliesOnItsBackendOnly(string model, PermissionLevel expected)
    {
        ResolvedRole resolved = Load().Resolve(architect, new ConfigOverrides(Model: model));

        Assert.Equal(expected, resolved.Permission.Level);
    }

    // #159: claude-console is claude with another payer, so a role's `claude` entry plays on it unless it has its own; no other backend borrows claude's.
    private static RenderedRole WithEntries(params (string Backend, string Level)[] entries) => architect with
    {
        PermissionByBackend = entries.ToDictionary(entry => entry.Backend, entry => entry.Level, StringComparer.Ordinal),
    };

    [Fact]
    public void ClaudeConsoleTakesItsOwnEntryFirst()
    {
        RenderedRole role = WithEntries(("claude", "readonly"), ("claude-console", "full"));

        Assert.Equal(PermissionLevel.Full, Load().Resolve(role, new ConfigOverrides(Model: "claude-console:opus")).Permission.Level);
        Assert.Equal(PermissionLevel.ReadOnly, Load().Resolve(role, new ConfigOverrides(Model: "claude:opus")).Permission.Level);
    }

    [Fact]
    public void ClaudeConsoleWithoutItsOwnEntryTakesClaudes()
    {
        RenderedRole role = WithEntries(("claude", "readonly"));

        ResolvedRole resolved = Load().Resolve(role, new ConfigOverrides(Model: "claude-console:opus"));

        Assert.Equal("claude-console", resolved.Backend);
        Assert.Equal(PermissionLevel.ReadOnly, resolved.Permission.Level);
    }

    [Fact]
    public void ClaudeConsoleWithNeitherEntryTakesTheRolesOwnPermission()
    {
        Assert.Equal(PermissionLevel.EditShell, Load().Resolve(architect, new ConfigOverrides(Model: "claude-console:opus")).Permission.Level);
    }

    [Theory]
    [InlineData("codex:gpt-6.1-sol")]
    [InlineData("opencode:openrouter/deepseek/deepseek-v4-pro")]
    [InlineData("acp-opencode:openrouter/deepseek/deepseek-v4-pro")]
    public void NoOtherBackendInheritsClaudesEntry(string model)
    {
        RenderedRole role = WithEntries(("claude", "readonly"));

        Assert.Equal(PermissionLevel.EditShell, Load().Resolve(role, new ConfigOverrides(Model: model)).Permission.Level);
    }

    [Fact]
    public void AFlagAndAConfigLevelStillWinOverClaudesEntryOnClaudeConsole()
    {
        RenderedRole role = WithEntries(("claude", "readonly"));
        CoreConfig config = Load(/*lang=json,strict*/ """{"roles":{"architect":{"permission":"edit"}}}""");

        Assert.Equal(PermissionLevel.Edit, config.Resolve(role, new ConfigOverrides(Model: "claude-console:opus")).Permission.Level);
        Assert.Equal(PermissionLevel.Full, config.Resolve(role, new ConfigOverrides(Model: "claude-console:opus", Permission: "full")).Permission.Level);
    }

    // The prefix is validated by the same split everywhere: `claude-console:<model>` is backend `claude-console`, through an alias too.
    [Fact]
    public void AClaudeConsoleSpecResolvesToItsBackendAndModelDirectlyAndThroughAnAlias()
    {
        CoreConfig config = Load(/*lang=json,strict*/ """{"models":{"standard-coding":"claude-console:sonnet"}}""");

        Assert.Equal("claude-console", config.ResolveModelBackend("claude-console:opus"));
        Assert.Equal("claude-console", config.ResolveModelBackend("standard-coding"));
        Assert.Equal("claude", config.ResolveModelBackend("claude:opus"));
        Assert.Equal("sonnet", config.Resolve(architect, new ConfigOverrides(Model: "standard-coding")).Model);
    }

    [Fact]
    public void AConfigLevelAndAFlagBothWinOverIt()
    {
        CoreConfig config = Load(/*lang=json,strict*/ """{"roles":{"architect":{"permission":"edit"}}}""");

        Assert.Equal(PermissionLevel.Edit, config.Resolve(architect, new ConfigOverrides(Model: "codex:gpt-6.1-sol")).Permission.Level);
        Assert.Equal(PermissionLevel.ReadOnly, config.Resolve(architect, new ConfigOverrides(Model: "codex:gpt-6.1-sol", Permission: "readonly")).Permission.Level);
    }
}
