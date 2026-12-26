using Claustrum.Core.Model;

namespace Claustrum.Metaconcert;

// Why a member gave no answer, on one line and never the stream of a run that was cut off: it holds the text under examination, and this
// goes to a terminal, a report and a ledger.
internal static class FailureReason
{
    public static string Of(MemberAnswer answer, string otherwise)
    {
        return answer.Receipt.Status switch
        {
            RunStatus.Cancelled => "cancelled",
            RunStatus.Timeout => "timed out",
            _ => answer.Error?.Trim().Split('\n')[0].Trim() is { Length: > 0 } line && line[0] != '{' ? line[..Math.Min(line.Length, 300)] : otherwise,
        };
    }
}
