using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Claustrum.Metaconcert;

// What a person reads at each pause: hypotheses by their statements and a number to choose them by, never a member's own code, and last
// the commands that answer.
internal static partial class DiagnosisText
{
    private const int LongestObservation = 4000;

    private static readonly string[] phases = ["intake", "map", "hypothesise", "falsify", "specify", "build", "attack"];
    private static readonly string[] forecastParts = ["DISTRIBUTION", "CONFIDENCE"];

    public static string Start(DiagnosisContext context, DiagnosisState state, string subject, string[] uncommitted)
    {
        StringBuilder text = Opening(state, "nothing has run yet");
        text.Append($"Report: {state.Report}\n");
        text.Append($"Repository: {state.Repository}, at commit {state.Base[..Math.Min(12, state.Base.Length)]} \"{subject}\"\n");
        text.Append("The members work in a copy of that commit. Your checkout is not touched: the one file written in it is\n");
        text.Append(".metaconcert/ledger.md, when the run ends.\n");
        text.Append($"A change, if one is built, is left on the branch {state.Branch}.\n");
        if (uncommitted.Length > 0)
        {
            text.Append("\nNot committed, so no member will see it:\n");
            foreach (string path in uncommitted.Take(20))
                text.Append($"  {path}\n");
            if (uncommitted.Length > 20)
                text.Append($"  and {uncommitted.Length - 20} more\n");
        }

        text.Append($"\nMembers, every one on an Anthropic model, from {context.Roster.Origin} unless a line says otherwise:\n");
        foreach (DiagnosisMember member in context.Roster.Members.OrderBy(member => Order(member.File.Phase)).ThenBy(member => member.Name, StringComparer.Ordinal))
            text.Append($"  {member.Name} ({member.File.Phase}): {member.File.Model}, {Can(member.File)}{From(member)}\n");
        Listed(text, "\nNot used", context.Roster.NotUsed);
        Listed(text, "\nMissing, and nothing stands in for it", context.Roster.Missing());

        text.Append("\nIt stops for you again to choose the hypothesis to test, before any file changes, and when it cannot go on as planned.\n");
        text.Append("\nBefore it starts: what do you suspect is the cause, and what do you expect it to cost? Both are kept from every\n");
        text.Append("member. \"I don't know\" is a complete answer to either.\n");
        text.Append("A member that runs commands can see a command line: --hunch-file and --estimate-file keep these out of it.\n");
        return Commands(text, state, "--go --hunch \"<what you suspect>\" --estimate \"<your guess>\"", "--go", "--stop");
    }

    /// <summary>The question of a pause that was asked by a step or an answer. The start's and a held passage's have their own.</summary>
    public static string For(DiagnosisContext context, DiagnosisState state)
    {
        return state.Pause!.Kind switch
        {
            PauseKind.Choose => Choose(context, state),
            PauseKind.TestFailed or PauseKind.Inconclusive => Untested(context, state),
            PauseKind.Questions => Questions(context, state),
            _ => Map(context, state),
        };
    }

    public static string Held(DiagnosisState state, string stopped, HeldPassage[] passages)
    {
        StringBuilder text = Opening(state, "a message would repeat something you are keeping from the members");
        text.Append($"{stopped}.\n");
        foreach (HeldPassage passage in passages)
        {
            text.Append($"\nThis, word for word, is both in {Side(passage.Withheld)} and in the piece \"{passage.SentIn}\" about to be sent:\n");
            text.Append(TextBlocks.Quoted(passage.Passages.Length > 0 ? string.Join("\n[...]\n", passage.Passages) : "(it could not be picked out)"));
            text.Append('\n');
        }

        text.Append("\nAn error message quoted both as a fact and inside a suspicion counts too. Look, then say whether it may be sent.\n");
        return Commands(text, state, "--go", "--stop");
    }

    /// <summary>
    /// A member's prose with the codes of its own hypotheses turned into the numbers the person chooses by. Code, fenced or in backticks,
    /// and a code that reads as the H2 database or an HTML heading stay as written (NOTES.md "Metaconcert: the diagnosis path").
    /// </summary>
    public static string Plain(string prose, string member, Hypothesis[] hypotheses)
    {
        CodeFences fences = new();
        return string.Join('\n', prose.Split('\n').Select(line => fences.Outside(line) ? Code().Replace(line, Named) : line));

        string Named(Match match) =>
            match.Groups["code"] is { Success: true } code && hypotheses.FirstOrDefault(one => one.Member == member && one.Code == code.Value) is { } named
                ? $"hypothesis {named.Number}"
                : match.Value;
    }

    private static string Choose(DiagnosisContext context, DiagnosisState state)
    {
        PieceStore pieces = context.Folder.Pieces;
        Dictionary<string, string> held = pieces.Held();
        bool hunch = held.ContainsKey("hunch");
        StringBuilder text = Opening(state, "which hypothesis to test");

        if (state.Tests.LastOrDefault() is { Outcome: TestOutcome.Died } died && died.Round == state.RankedRound)
        {
            // What was observed when this one was tested, and not whatever a later test saw.
            text.Append($"The test ruled this one out: {TextBlocks.Hanging(died.Statement)}\n");
            if (died.Seen is { } seen)
                text.Append($"What was seen:\n{Observation(context, seen)}\n");
            text.Append('\n');
        }

        text.Append(hunch ? $"What you suspect:\n{TextBlocks.Quoted(held["hunch"])}\n" : "You named no suspicion.\n");
        if (QuarantineReader.Claims(held.GetValueOrDefault("quarantine")) is { } claims)
        {
            text.Append($"\nWhat the report already claims, kept from every member:\n{TextBlocks.Quoted(claims)}\n");
            if (!hunch)
                text.Append("Whoever wrote that may have used a model of the same kind as these: agreeing is weaker evidence than it looks.\n");
        }

        Hypothesis[] offered = AnswerRules.Offered(state);
        text.Append(offered.Length > 0 ? "\nThe hypotheses, as their author ranked them:\n" : "\nNo hypothesis is left: a test has ruled out every one.\n");
        foreach (Hypothesis hypothesis in offered)
            text.Append($"\n{Entry(hypothesis, state.Hypotheses)}");
        Listed(text, "\nNot among them, since they could not be read", state.Unread);
        Listed(text, "\nRuled out by a test", [.. state.Hypotheses.Except(offered).Select(one => $"{one.Number}. {TextBlocks.Hanging(Plain(one.Statement, one.Member, state.Hypotheses))}")]);

        if (Sections.Find(pieces.Find("system-map") ?? "", "ASSUMPTIONS I AM SUPPLYING") is { Length: > 0 } assumed)
            text.Append($"\nWhat the map takes for granted and did not read in the code:\n{TextBlocks.Quoted(assumed)}\n");
        text.Append(held.TryGetValue("human-estimate", out string? estimate) ? $"\nYour estimate of the cost:\n{TextBlocks.Quoted(estimate)}\n" : "\nYou gave no estimate of the cost.\n");
        text.Append(pieces.Find("forecast") is { } forecast
            ? $"Forecast from this repository's history:\n{TextBlocks.Quoted(Forecast(forecast))}\n"
            : "There is no forecast from the repository's history.\n");

        bool asks = offered.Length > 0 && AnswerRules.AsksSameAs(state, hunch);
        if (asks)
            text.Append($"\nSay which to test, and which one, if any, says the same thing as {(hunch ? "what you suspect" : "what the report claims")}.\n");
        if (offered.Length > 0)
            text.Append($"\nThe member that runs the test can see a command line: --test-file{(asks ? " and --same-as-file keep" : " keeps")} your choice out of it.\n");
        string numbers = string.Join('|', offered.Select(one => one.Number.ToString(CultureInfo.InvariantCulture)).Append("none"));
        string same = asks ? $" --same-as <{(state.Hypotheses.Length == 1 ? "1" : $"1-{state.Hypotheses.Length}")}|none>" : "";
        return Commands(text, state, $"--test <{numbers}>{same}", "--stop");
    }

    private static string Untested(DiagnosisContext context, DiagnosisState state)
    {
        bool ran = state.Pause!.Kind == PauseKind.Inconclusive;
        Hypothesis chosen = DiagnosisSteps.Chosen(state);
        StringBuilder text = Opening(state, ran ? "the test ran and does not say" : "there is no result of the test");
        text.Append($"The hypothesis: {TextBlocks.Hanging(Plain(chosen.Statement, chosen.Member, state.Hypotheses))}\n");
        text.Append($"Why: {state.Why}\n");
        if (chosen.Test.Length > 0)
            text.Append($"\nThe test as written:\n{TextBlocks.Quoted(Plain(chosen.Test, chosen.Member, state.Hypotheses))}\n");
        if (chosen.Outcome.Length > 0)
            text.Append($"\nWhat its results would mean, as written:\n{TextBlocks.Quoted(Plain(chosen.Outcome, chosen.Member, state.Hypotheses))}\n");
        if (state.Seen is { } seen)
            text.Append($"\nWhat was answered:\n{Observation(context, seen)}\n");

        string? none = AnswerRules.WhyNoOtherTest(state, context.Roster);
        if (state.Doubted is { } doubted)
        {
            text.Append($"\nIf what it changed leaves the test what it was, say so with --as-written: then the hypothesis {Said(doubted.Outcome)}.\n");
            text.Append("You say it knowing the result, and the ledger notes that.\n");
        }

        text.Append("\nYou can go on with no evidence for it, ");
        text.Append(none is null ? "ask for another test (whoever writes it is not told that you chose this one), " : "");
        text.Append("go back to the list, or stop.\n");
        if (none is not null)
            text.Append($"Another test cannot be asked for: {none}.\n");
        return Commands(text, state, AnswerRules.WithoutResult(state, context.Roster));
    }

    public static string Said(TestOutcome outcome) => outcome switch
    {
        TestOutcome.Died => "is ruled out",
        TestOutcome.Stood => "stands",
        _ => "is neither ruled out nor standing",
    };

    private static string Questions(DiagnosisContext context, DiagnosisState state)
    {
        Hypothesis chosen = DiagnosisSteps.Chosen(state);
        StringBuilder text = Opening(state, "the last stop before files change");
        text.Append($"The hypothesis: {TextBlocks.Hanging(Plain(chosen.Statement, chosen.Member, state.Hypotheses))}\n");
        text.Append($"Evidence for it: {Evidence(state)}.\n");
        if (Standing(state) is { } seen)
            text.Append($"What was seen:\n{Observation(context, seen)}\n");
        text.Append(context.Folder.Pieces.Find("acceptance-criteria") is { } criteria
            ? $"\nWhat the change will be checked against, and what is left open:\n{TextBlocks.Quoted(criteria)}\n"
            : "\nThere are no acceptance criteria: no member of this run writes them.\n");
        text.Append($"\nGoing on, {context.Roster.In("build")[0].Name} is given the hypothesis and what it predicts, the map, these criteria, the\n");
        text.Append("repository's own instructions and your answers. It works in a copy: your checkout is not touched.\n");
        return Commands(text, state, "--go", "--go --answers \"<your answers>\"", "--go --answers-file <file>", "--stop");
    }

    private static string Map(DiagnosisContext context, DiagnosisState state)
    {
        bool wrong = state.Pause!.Kind == PauseKind.MapWrong;
        StringBuilder text = Opening(state, wrong ? "the builder found the map wrong" : "the builder did not say whether the map held");
        text.Append(state.Why is { Length: > 0 } why ? $"{TextBlocks.Quoted(why)}\n" : "It wrote no MAP CHECK.\n");
        text.Append($"\nNothing is committed. What the builder changed is in {context.Tree.Path}, and nowhere else.\n");
        if (wrong)
        {
            text.Append("Going on drops it, draws the map again, writes new hypotheses and asks you to choose again.\n");
            return Commands(text, state, "--go", "--stop");
        }

        text.Append("Going on keeps the change and attacks it; drawing the map again drops it and starts over from there.\n");
        return Commands(text, state, "--go", "--map-again", "--stop");
    }

    public static string Evidence(DiagnosisState state)
    {
        TestRun? last = state.Tests.LastOrDefault(test => test.Round == state.RankedRound && test.Number == state.Chosen);
        return last?.Outcome switch
        {
            TestOutcome.Stood => "a test ran and left it standing",
            TestOutcome.Died => "a test ran and ruled it out",
            TestOutcome.Inconclusive => "a test ran and did not say",
            _ => "none, no test of it ran",
        };
    }

    /// <summary>What was observed by the test that left the chosen hypothesis standing, or null when none did.</summary>
    public static string? Standing(DiagnosisState state)
    {
        TestRun? last = state.Tests.LastOrDefault(test => test.Round == state.RankedRound && test.Number == state.Chosen);
        return last?.Outcome == TestOutcome.Stood ? last.Seen : null;
    }

    public static StringBuilder Listed(StringBuilder text, string title, string[] lines)
    {
        if (lines.Length == 0)
            return text;

        text.Append($"{title}:\n");
        foreach (string line in lines)
            text.Append($"  {line}\n");
        return text;
    }

    private static string Entry(Hypothesis hypothesis, Hypothesis[] all)
    {
        StringBuilder text = new($"{hypothesis.Number}. {TextBlocks.Hanging(Plain(hypothesis.Statement, hypothesis.Member, all))}\n");
        Field("How it would happen", Plain(hypothesis.Mechanism, hypothesis.Member, all));
        Field("What else would be true", Plain(hypothesis.Predicts, hypothesis.Member, all));
        Field("The test", Plain(hypothesis.Test, hypothesis.Member, all));
        Field("What its results would mean", Plain(hypothesis.Outcome, hypothesis.Member, all));
        Field("Cost of the test", Plain(hypothesis.Cost, hypothesis.Member, all));
        Field("How likely, by its author", Plain(hypothesis.Prior, hypothesis.Member, all));
        return text.ToString();

        void Field(string name, string value)
        {
            if (value.Length > 0)
                text.Append($"   {name}:\n{TextBlocks.Quoted(value)}\n");
        }
    }

    public static string Observation(DiagnosisContext context, string observation)
    {
        return TextBlocks.Quoted(TextBlocks.Capped(Sections.Find(observation, "RAW OBSERVATION") ?? observation, LongestObservation, context.Folder.Path));
    }

    private static string Forecast(string forecast)
    {
        string[] parts = [.. forecastParts.Select(name => Sections.Find(forecast, name)).OfType<string>()];
        return parts.Length == 0 ? forecast : string.Join("\n\n", parts);
    }

    private static StringBuilder Opening(DiagnosisState state, string question)
    {
        return new($"Diagnosis {state.Run}, pause {state.Pause!.Id}: {question}.\n\n");
    }

    private static string Commands(StringBuilder text, DiagnosisState state, params string[] options)
    {
        text.Append("\nTo answer:\n");
        foreach (string option in options)
            text.Append($"  claustrum metaconcert answer {state.Run} --pause {state.Pause!.Id} {option}\n");
        return text.ToString();
    }

    private static string Side(string held)
    {
        return held switch
        {
            "hunch" => "what you said you suspect",
            "quarantine" => "what was set aside from the report",
            "human-estimate" => "your estimate",
            "model-delta" => "the builder's account of how the map differed",
            _ => held,
        };
    }

    private static string Can(MemberFile member)
    {
        return member.Edits ? "changes files in the copy"
            : member.RunsCommands ? "reads the copy and runs commands"
            : member.Tools.Contains("Grep") || member.Tools.Contains("Glob") ? "reads the copy"
            : member.Tools.Any(tool => tool.StartsWith("Web", StringComparison.Ordinal)) ? "searches the web"
            : "sees only what it is sent";
    }

    private static string From(DiagnosisMember member)
    {
        return member.FromRepository ? $"; from {member.Origin} of this repository{(member.Replaces ? ", replacing the one of that name" : "")}" : "";
    }

    private static int Order(string phase) => Array.IndexOf(phases, phase);

    // A code alone in backticks is a code; other code is left whole. Then a bare one, unless what stands around it says it is something else.
    [GeneratedRegex(@"`(?<code>H[0-9]{1,2})`|`+[^`]*`+"
        + @"|(?<!(?i:in-memory|embedded)[ \t])\b(?<code>H[0-9]{1,2})\b"
        + @"(?!(?:['’]s)?[ \t-]+(?i:database|db|console|driver|engine|server|dialect|mode|file|instance|jar|store|jdbc|heading|header|tag|element|title)s?\b)"
        + @"(?![.:/][A-Za-z0-9])(?![ \t]+v?[0-9]+\.[0-9])")]
    private static partial Regex Code();
}
