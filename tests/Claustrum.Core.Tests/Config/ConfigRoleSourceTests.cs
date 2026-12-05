using Claustrum.Core.Config;
using Claustrum.Core.Tests.Testing;
using CoreConfig = Claustrum.Core.Config.Config;

namespace Claustrum.Core.Tests;

public sealed class ConfigRoleSourceTests
{
    private static readonly string repo = Path.Combine(Path.GetTempPath(), "claustrum-fake-repo");
    private static readonly string home = Path.Combine(Path.GetTempPath(), "claustrum-fake-home");

    private static CoreConfig Load(string? user, string? project, string? env)
    {
        FakePlatform platform = new() { HomeDirectory = home };
        platform.ExtraExistingPaths.Add(Path.Combine(repo, ".git"));
        if (user is not null)
            platform.Files[Path.Combine(home, ".config", "claustrum", "config.json")] = user;
        if (project is not null)
            platform.Files[Path.Combine(repo, "claustrum.json")] = project;
        if (env is not null)
            platform.EnvironmentVariables["CLAUSTRUM_ROLE_SOURCE"] = env;
        return CoreConfig.Load(platform, repo);
    }

    [Theory]
    [InlineData(null, null, null, "claustrum", ConfigLayer.Builtin)]
    [InlineData(/*lang=json,strict*/ "{\"role_source\":\"harness\"}", null, null, "harness", ConfigLayer.User)]
    [InlineData(/*lang=json,strict*/ "{\"role_source\":\"harness\"}", /*lang=json,strict*/ "{\"role_source\":\"claustrum\"}", null, "claustrum", ConfigLayer.Repo)]
    [InlineData(/*lang=json,strict*/ "{\"role_source\":\"harness\"}", /*lang=json,strict*/ "{\"role_source\":\"claustrum\"}", "harness", "harness", ConfigLayer.Env)]
    public void TheLastLayerWins(string? user, string? project, string? env, string expected, ConfigLayer layer)
    {
        CoreConfig config = Load(user, project, env);

        Assert.Equal(expected, config.RoleSourceFor("builder"));
        Assert.Equal(layer, config.Origins["role_source"]);
    }

    [Fact]
    public void PerRoleSourceWinsEvenOverTheEnvironment()
    {
        CoreConfig config = Load(
            /*lang=json,strict*/ """{"roles":{"builder":{"source":"harness"},"tester":{"source":"claustrum"}}}""",
            /*lang=json,strict*/ """{"roles":{"builder":{"source":"claustrum"},"tester":{"effort":"high"}}}""", "harness");

        Assert.Equal("claustrum", config.RoleSourceFor("builder"));
        Assert.Equal("claustrum", config.RoleSourceFor("tester"));
        Assert.Equal("harness", config.RoleSourceFor("architect"));
        Assert.Equal(ConfigLayer.Repo, config.Origins["roles.builder.source"]);
        Assert.Equal(ConfigLayer.User, config.Origins["roles.tester.source"]);
    }

    [Theory]
    [InlineData(/*lang=json,strict*/ "{\"role_source\":\"wrong\"}", null, "harness", "User", "role_source")]
    [InlineData(null, /*lang=json,strict*/ "{\"roles\":{\"builder\":{\"source\":\"wrong\"}}}", "harness", "Repo", "roles.builder.source")]
    [InlineData(null, null, "wrong", "Env", "CLAUSTRUM_ROLE_SOURCE")]
    public void InvalidSourceNamesItsLayerAndKey(string? user, string? project, string? env, string layer, string key)
    {
        ConfigException exception = Assert.Throws<ConfigException>(() => Load(user, project, env));

        Assert.Contains($"{layer} layer: unknown {key} 'wrong'", exception.Message, StringComparison.Ordinal);
    }
}
