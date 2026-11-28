namespace GuideAntsApi.DatabaseCopy;

public sealed record TableResult(string Table, long RowsCopied);

public sealed record CopyOutcome(bool Succeeded, IReadOnlyList<TableResult> Tables, ChangeCounts Changes, string? FailureMessage);
