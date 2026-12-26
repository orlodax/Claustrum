namespace Claustrum.Metaconcert;

// The pieces that go to the person and the ledger and to no member, whatever a member's own file asks for (metaconcert's SKILL.md,
// "Artifact vocabulary"). A constant and not a setting: a membrane a file could open is not one.
internal static class HeldPieces
{
    private static readonly string[] names = ["quarantine", "human-estimate", "model-delta"];

    public static bool Contains(string name) => names.Contains(name, StringComparer.Ordinal);
}
