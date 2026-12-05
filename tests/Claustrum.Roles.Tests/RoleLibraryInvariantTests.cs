using Claustrum.Core.Model;
using Claustrum.Roles.Model;

namespace Claustrum.Roles.Tests;

// Whole-library invariants, one test each, driven by RoleLibrary.ListRoles() rather than a
// hardcoded role name list — so a role added later (M4's "architect" is the first case) is covered
// automatically instead of silently skipped the way a fixed InlineData set would have left it.
public sealed class RoleLibraryInvariantTests : IDisposable
{
    private const string SkillsParagraphOpening = "Treat a skill named in your brief as part of the brief: load it before you start.";

    private readonly string cwd = Directory.CreateTempSubdirectory("claustrum-role-invariants-").FullName;
    private readonly RoleLibrary library = new();

    public void Dispose() => Directory.Delete(cwd, recursive: true);

    // RoleRenderer.ComposeSystemBody is the only place these two headings belong (docs/PLAN.md §B2):
    // a role's own ROLE.md hand-authoring one would either collide with the renderer's own section or
    // — since ComposeSystemBody splits on the first `## ` heading — get folded into "the opening
    // description" and silently misplaced.
    [Fact]
    public void NoRoleMdHandAuthorsTheReportFormatOrHouseRulesHeadings()
    {
        foreach (string role in library.ListRoles())
        {
            string roleMd = library.LoadRole(role, cwd).RoleMdTemplate;
            Assert.DoesNotContain("## Report format", roleMd, StringComparison.Ordinal);
            Assert.DoesNotContain("## House rules", roleMd, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void EveryRolesReportSchemaHasASharedReportFile()
    {
        foreach (string role in library.ListRoles())
        {
            RoleDefinition definition = library.LoadRole(role, cwd).Definition;

            // Throws RoleRenderException (embedded resource not found) rather than returning null/
            // empty, so a missing `_shared/report/<name>.md` fails loudly here instead of at the
            // first real render of that role.
            string reportFormat = library.ReadShared($"_shared/report/{definition.Report}.md");
            Assert.False(string.IsNullOrWhiteSpace(reportFormat), $"role '{role}': report schema '{definition.Report}' is empty");
        }
    }

    [Theory]
    [InlineData("architect")]
    [InlineData("builder")]
    [InlineData("code-reviewer")]
    [InlineData("demo-author")]
    [InlineData("tester")]
    public void SharedReportTemplatesCarryAnOptionalSkillsField(string report)
    {
        string template = library.ReadShared($"_shared/report/{report}.md");

        Assert.Contains("\"skills\": [", template, StringComparison.Ordinal);
        Assert.Contains("`skills` (optional):", template, StringComparison.Ordinal);
    }

    [Fact]
    public void SharedHouseRulesTellRolesHowToUseSkills()
    {
        string paragraph = SharedSkillsParagraph();

        Assert.Contains("choose by fit from the skill descriptions", paragraph, StringComparison.Ordinal);
        Assert.Contains("Follow `AGENTS.md`, `CLAUDE.md` and your role's rules over any skill", paragraph, StringComparison.Ordinal);
        Assert.Contains("Use the report's `skills` field for skills you loaded and any named skill that was unavailable.", paragraph, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryRoleAndHarnessRendersTheSharedSkillsParagraphInItsHouseRules()
    {
        string paragraph = SharedSkillsParagraph();
        RoleRenderer renderer = new(library);

        foreach (string role in library.ListRoles())
        {
            RoleDefinition definition = library.LoadRole(role, cwd).Definition;
            foreach (string harness in definition.Harnesses)
            {
                string body = renderer.Render(role, "high", harness, cwd).SystemBody;
                int heading = body.IndexOf("## House rules", StringComparison.Ordinal);
                Assert.True(heading >= 0 && Prose.Flatten(body[heading..]).Contains(paragraph, StringComparison.Ordinal),
                    $"role '{role}' harness '{harness}': skills paragraph missing from house rules");
            }
        }
    }

    private string SharedSkillsParagraph()
    {
        string houseRules = library.ReadShared("_shared/house-rules.md").ReplaceLineEndings("\n");
        return Assert.Single(houseRules.Split("\n\n").Select(Prose.Flatten),
            paragraph => paragraph.StartsWith(SkillsParagraphOpening, StringComparison.Ordinal));
    }

    [Fact]
    public void EveryRoleRendersForEveryHarnessItLists()
    {
        RoleRenderer renderer = new(library);

        foreach (string role in library.ListRoles())
        {
            RoleDefinition definition = library.LoadRole(role, cwd).Definition;
            foreach (string harness in definition.Harnesses)
            {
                RenderedRole rendered = renderer.Render(role, "high", harness, cwd);
                Assert.False(string.IsNullOrWhiteSpace(rendered.SystemBody), $"role '{role}' harness '{harness}': empty system body");
            }
        }
    }

    // Since #82 a stub renders the base role for its own harness, so each harness the role lists has to render too.
    [Fact]
    public void EveryRolesXhighAndMaxTierStubRendersForEveryHarnessItLists()
    {
        RoleRenderer renderer = new(library);

        foreach (string role in library.ListRoles())
        {
            RoleDefinition definition = library.LoadRole(role, cwd).Definition;
            foreach (string harness in definition.Harnesses)
            {
                foreach (string tier in new[] { "xhigh", "max" })
                {
                    if (!definition.Tiers.ContainsKey(tier))
                        continue;

                    string stub = renderer.RenderTierStub(role, tier, harness, cwd);
                    Assert.Contains($"effort `{definition.Tiers[tier].Effort}`", stub, StringComparison.Ordinal);
                    Assert.Contains("## Non-negotiable", stub, StringComparison.Ordinal);
                }
            }
        }
    }
}
