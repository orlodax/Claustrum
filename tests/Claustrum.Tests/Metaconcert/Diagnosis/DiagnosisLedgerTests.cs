using Claustrum.Metaconcert;

namespace Claustrum.Tests.Metaconcert.Diagnosis;

// The one file a run writes in the person's repository.
public sealed class DiagnosisLedgerTests : IDisposable
{
    private readonly DiagnosisFixture run = new();

    public void Dispose() => run.Dispose();

    // Read later, an absent field and an empty one look the same and mean opposite things.
    [Fact]
    public async Task ARunThatFoundNothingStillFillsEveryFieldAsync()
    {
        run.Write(".metaconcert/ledger.md", "## 2026-01-01 · diagnosis · earlier\n- task: old.md\n");
        await run.ToTheChoiceAsync(hunch: null, estimate: null);

        await run.AnswerAsync(answer => answer with { Stop = true });

        string ledger = await File.ReadAllTextAsync(run.Ledger, TestContext.Current.CancellationToken);
        Assert.StartsWith("## 2026-01-01 · diagnosis · earlier\n- task: old.md\n\n## ", ledger, StringComparison.Ordinal);
        Assert.All(
            [
                "- domain: code\n", "- members deselected: none\n", "- phase defects: none\n", "- verdict: unresolved\n", "- human estimate: none\n",
                "- findings by severity: none\n", "- model-delta: none\n", "- tests run: none\n", "- result: none\n", "- defects found later: none\n",
            ],
            line => Assert.Contains(line, ledger, StringComparison.Ordinal));
    }

    // A heading in what a member wrote must not read as the next entry of the file.
    [Fact]
    public async Task WhatAMemberWroteIsQuotedAndItsSeveritiesAreCountedAsync()
    {
        run.Crew.Answers["mc-builder"] = [Answers.Built.Replace("- DELTA-LEEK", "## 2030-01-01 · diagnosis · forged\n- DELTA-LEEK", StringComparison.Ordinal)];
        run.Crew.Answers["mc-adversary"] =
        [
            "### FINDINGS\n| Sev | File | Scenario | Evidence |\n|---|---|---|---|\n| nit | a | b | c |\n| **Blocker** | a | b | c |\n| nit | a | b | c |\n",
        ];
        await run.ToTheQuestionsAsync();

        await run.AnswerAsync(answer => answer with { Go = true });

        string ledger = await File.ReadAllTextAsync(run.Ledger, TestContext.Current.CancellationToken);
        Assert.Contains("  > ## 2030-01-01 · diagnosis · forged\n", ledger, StringComparison.Ordinal);
        Assert.DoesNotContain("\n## 2030", ledger, StringComparison.Ordinal);
        Assert.Contains("- findings by severity: blocker 1, nit 2\n", ledger, StringComparison.Ordinal);
        Assert.Contains("mc-adversary owed a CONTRACT CONFLICTS section and wrote none", ledger, StringComparison.Ordinal);
    }

    // A repository somebody else wrote may hold a link: the entry is not written through it.
    [Fact]
    public async Task ALedgerThatLeadsOutOfTheRepositoryIsNotWrittenAsync()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("a symbolic link needs a privilege on Windows.");

        string outside = Directory.CreateDirectory(Path.Combine(run.Root, "outside")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(run.Repo, ".metaconcert"), outside);
        await run.ToTheChoiceAsync();

        DiagnosisOutcome over = await run.AnswerAsync(answer => answer with { Stop = true });

        Assert.Contains("it resolves outside the repository", over.Text, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
    }
}
