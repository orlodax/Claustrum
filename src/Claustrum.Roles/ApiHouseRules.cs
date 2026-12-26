using System.Text;
using Claustrum.Core.IO;
using Claustrum.Roles.Sync;

namespace Claustrum.Roles;

// #55: the api backend has no file access, so "read AGENTS.md" cannot be obeyed there; the files ride in the
// system prompt instead, read behind RepositoryRules' fence.
internal static class ApiHouseRules
{
    public const int CapBytes = RepositoryRules.CapBytes;

    private const string ReadInstruction = "Read `AGENTS.md` and `CLAUDE.md` in the working directory first; they are law";
    private const string InlineInstruction = "The repository's rules follow; they are law";

    /// <summary>
    /// <paramref name="houseRules"/> with its read instruction replaced and the cwd's rule files appended under
    /// their own headings; what could not be inlined as it should is named in <paramref name="warnings"/>. An isolated
    /// run passes its <paramref name="anchor"/>: a worktree that is not exactly the job's directory under the main
    /// checkout inlines nothing, and the walk is rooted there, not at wherever <paramref name="cwd"/> resolves now.
    /// </summary>
    public static string Compose(string houseRules, string cwd, List<string> warnings, RulesAnchor? anchor = null)
    {
        if (!houseRules.Contains(ReadInstruction, StringComparison.Ordinal))
            throw new RoleRenderException("_shared/house-rules.md no longer carries the read instruction the api rendering replaces");

        string root = Path.GetFullPath(cwd);
        SyncRoot fence = SyncRoot.Repo(root);
        StringBuilder builder = new(houseRules.Replace(ReadInstruction, InlineInstruction, StringComparison.Ordinal));
        // The worktree's own spelling is computed only without an anchor: on Windows it opens the path and follows links,
        // which for an isolated run would reach a share before the anchor refuses it (#105; review 2026-10-14).
        RuleRoot rules;
        if (anchor is null)
            rules = new(fence.RealPath, OpenedFilePath.RootSpelling(fence));
        else
        {
            (RuleRoot? anchored, string warning, string reason) = Anchor(anchor, root);
            if (anchored is null)
            {
                warnings.Add($"rule files not inlined: {warning}");
                foreach (string name in RepositoryRules.FileNames)
                    builder.Append("\n\n### ").Append(name).Append(" (not inlined: ").Append(reason).Append(')');

                return builder.ToString();
            }

            rules = anchored;
        }

        foreach (string name in RepositoryRules.FileNames)
            builder.Append("\n\n").Append(Inline(RepositoryRules.Read(name, Path.Combine(root, name), fence, rules, warnings)));

        return builder.ToString();
    }

    // The root a run was promised (#55, review 2026-10-14): `.claustrum/worktrees` under the main checkout, resolved through
    // links that stay inside the repository (#104 accepts `.claustrum -> .cache/claustrum`), plus the job id NOT resolved,
    // so a linked job directory (to the repo root, another job, `.git`) is "not the job's worktree" (second review). The
    // walk from `/` over this link-free path then proves there is no link at open time.
    private static (RuleRoot? Root, string Warning, string Reason) Anchor(RulesAnchor anchor, string worktree)
    {
        SyncRoot main = SyncRoot.Repo(anchor.MainCheckout);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string trimmed = Path.TrimEndingDirectorySeparator(main.RealPath);
        string worktrees = SyncRoot.Resolve(Path.Combine(main.RealPath, ".claustrum", "worktrees"), out bool unplaced);
        string? below = worktrees.StartsWith(trimmed + Path.DirectorySeparatorChar, comparison) ? worktrees[(trimmed.Length + 1)..] : null;
        if (unplaced || main.Escapes(worktrees) || below is null
            || below.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(PlainFile.IsGitDirName))
            return (null, $"the job's worktrees directory resolves to {worktrees}, outside the repository {main.RealPath}", "the job's worktree directory resolves outside the repository");

        string expected = Path.Combine(worktrees, anchor.JobId);
        string resolved = SyncRoot.Resolve(worktree, out bool unresolved);
        if (unresolved || !resolved.Equals(expected, comparison))
            return (null, $"the worktree {worktree} resolves to {resolved}, not the job's worktree {expected}", "the worktree path is not the job's worktree");

        // Windows judges the handle's final path against the MAIN checkout's spelling plus this relative part, never a
        // spelling recomputed from the worktree path (a junction swapped in at the job's directory would be followed).
        return (new(expected, OpenedFilePath.RootSpelling(main.RealPath, Path.Combine(below, anchor.JobId))), "", "");
    }

    private static string Inline(RuleFile file) => file switch
    {
        { Present: false } => $"### {file.Name} (not present in the working directory)",
        { Text: null } => $"### {file.Name} (not inlined: {file.NotRead})",
        _ => Section($"### {file.Name} (inlined; the api backend has no file access)", file.Text),
    };

    private static string Section(string heading, string content) =>
        content.Length == 0 ? $"{heading}\n\n(the file is empty)" : $"{heading}\n\n{content}";
}
