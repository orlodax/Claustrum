using System.Text.Json;
using Claustrum.Core.Model;

namespace Claustrum.Core.Backends;

// ReportedEdits is a hint only; WorktreeSnapshot's git diff is truth (docs/PLAN.md A2).
// #126: ErrorKind/ErrorDetail are the backend's own account of a provider refusal (null when it gave none or the run succeeded), and
// ToolCallsCompleted the tool calls that ran to completion (null when the backend cannot count: then the run is never "before any work",
// ProviderErrors.BeforeAnyWork), Steps the model requests it made (null when the backend reports none; bounded by that same predicate).
// AuthSource is which credential the harness said it used (claude's init `apiKeySource`; null when it said none or the backend has no such line),
// and Warnings what the backend itself found worth putting on the receipt after the run (both: #159).
public sealed record ParsedOutput(
    string FinalMessage,
    string? SessionId,
    decimal? CostUsd,
    Usage? Usage,
    ChangedFile[] ReportedEdits,
    JsonElement? Raw,
    bool IsError,
    ErrorKind? ErrorKind = null,
    string? ErrorDetail = null,
    int? ToolCallsCompleted = null,
    int? Steps = null,
    string? AuthSource = null,
    string[]? Warnings = null);
