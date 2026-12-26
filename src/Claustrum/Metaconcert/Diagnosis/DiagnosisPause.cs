using System.Globalization;

namespace Claustrum.Metaconcert;

/// <summary>A question the run is waiting on. Its <see cref="Id"/> is what an answer names, so an answer to an earlier one is not taken for it.</summary>
internal sealed record DiagnosisPause(int Number, PauseKind Kind)
{
    public string Id => $"p{Number.ToString(CultureInfo.InvariantCulture)}";
}
