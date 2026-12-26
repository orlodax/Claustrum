using System.Text.Json.Serialization;

namespace Claustrum.Metaconcert;

// AGENTS.md "All JSON goes through a source-generated context". Compact: a receipt is one line of receipts.jsonl.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(MemberReceipt))]
internal sealed partial class MetaconcertJsonContext : JsonSerializerContext;
