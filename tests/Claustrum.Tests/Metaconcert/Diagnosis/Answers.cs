namespace Claustrum.Tests.Metaconcert.Diagnosis;

// What the built-in members answer, in their own output formats. The capitalised words are markers: where one turns up in a message is
// what the membrane tests read.
internal static class Answers
{
    public const string Report = "The total is wrong: `sh total.sh 3 4` prints 6, expected 7.\nSUSPICION-GUAVA is that the rounding step drops the last cent of every line.\n";

    public const string Broken = "#!/bin/sh\ntotal=-1\nfor n in \"$@\"; do\n  total=$((total + n))\ndone\necho \"$total\"\n";

    public const string Fixed = "#!/bin/sh\ntotal=0\nfor n in \"$@\"; do\n  total=$((total + n))\ndone\necho \"$total\"\n";

    public const string Brief = """
        ### OBSERVED
        - `sh total.sh 3 4` prints 6, expected 7. SYMPTOM-SLOE

        ### QUARANTINED (withheld from all downstream members)

        **A. Reporter's own instinct** - absent.

        **B. Prior third-party claims in the source** - "SUSPICION-GUAVA is that the rounding step drops the last cent of every line"

        **C. Non-causal disclosures** - QUARANTINE-KIWI was tried before.

        ### MISSING
        - nothing
        """;

    public const string Map = "### BOUNDARY\ntotal.sh MAP-ELDER\n\n### ASSUMPTIONS I AM SUPPLYING\n- ASSUMED-OLIVE: sh is dash";

    public const string Signature = "### TASK SIGNATURE\n- Files or places named: total.sh";

    // The entries are listed in another order than the ranking, which is what numbers them: 1 is H2.
    public const string Ranking = """
        ### HYPOTHESES

        - **H1: The loop stops one item early REJECTED-PLUM**
        - Mechanism: MECHANISM-FIG the loop in total.sh:4 skips the last argument.
        - Predicts: the last argument never changes the result.
        - Test: `sh total.sh 1 100`
        - Outcome map:
          - `P`: it prints 100 - `stands`
          - `Q`: it prints 0 - `kills`
        - Cost: seconds.
        - Prior: low, PRIOR-DATE the loop has no bound.

        - **H2: The sum starts from minus one instead of zero CHOSEN-LIME**
        - Mechanism: MECHANISM-QUINCE total.sh:3 sets total=-1, as H1 would not explain.
        - Predicts: PREDICTS-PEAR with no argument it prints a negative.
        - Test: `sh total.sh` TEST-CHERRY
        - Outcome map:
          - `P`: it prints -1 - `stands`
          - `Q`: it prints 0 - `kills`
        - Cost: COST-PLANTAIN seconds.
        - Prior: high.

        - **H3: The shell drops an argument before the script sees it REJECTED-PAPAYA**
        - Mechanism: MECHANISM-DURIAN quoting at the caller.
        - Predicts: counting arguments gives one fewer.
        - Test: `sh -c 'echo $#' x 3 4`
        - Outcome map:
          - `P`: it prints 1 - `stands`
          - `Q`: it prints 2 - `kills`
        - Cost: seconds.
        - Prior: low.

        ### RANKING
        1. H2, cheapest and decisive.
        2. H1
        3. H3

        ### WHAT WOULD CHANGE MY RANKING
        A trace of the loop.
        """;

    public const string Replacement = "- Test: `sh total.sh 0` REPLACED-NECTARINE\n- Outcome map:\n  - `P`: it prints -1 - `stands`\n  - `Q`: it prints 0 - `kills`";

    public const string Forecast = "### DISTRIBUTION\nmedian FORECAST-YAM 1h, n=3\n\n### CONFIDENCE\nweak\n\n### CONTRACT CONFLICTS\nnone";

    public const string Criteria = "### ACCEPTANCE CRITERIA\n1. CRITERION-KALE `sh total.sh 3 4` prints 7\n\n### OPEN QUESTIONS\nWhat prints with no argument?";

    public const string Built = """
        ### CHANGES
        | total.sh | 3 | ACCOUNT-CHARD start at zero | 1 |

        ### MAP CHECK
        HELD
        none

        ### MODEL-DELTA
        - DELTA-LEEK: the map had an edge to a config file that does not exist

        ### UNSATISFIED CRITERIA
        UNMET-SORREL argument words

        ### WHAT I WOULD ATTACK
        ATTACKME-RADISH non-numeric arguments

        ### CONTRACT CONFLICTS
        none
        """;

    public const string MapWrong = """
        ### CHANGES
        none

        ### MAP CHECK
        WRONG
        total.sh:4 has no bound, the map says it has. MAPWRONG-ENDIVE

        ### MODEL-DELTA
        - none

        ### UNSATISFIED CRITERIA
        all

        ### WHAT I WOULD ATTACK
        nothing

        ### CONTRACT CONFLICTS
        none
        """;

    public const string Findings = """
        ### FINDINGS
        | Sev | File:line | Failure scenario | Evidence |
        |---|---|---|---|
        | **minor** | total.sh:5 | FINDING-BEET a word as argument aborts | ran it |

        ### CRITERIA VERIFICATION
        ran

        ### CONTRACT CONFLICTS
        none
        """;

    public static string Observed(string branch) => $"""
        ### RAW OBSERVATION
        OBSERVED-MEDLAR branch {branch}

        ### DEVIATIONS
        none

        ### BRANCH MATCHED
        {branch}
        because of what was seen

        ### CONTRACT CONFLICTS
        none
        """;
}
