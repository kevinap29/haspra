namespace Haspra.Core.Data.Entities;

public sealed class AuditEntryEntity
{
    public string Id { get; set; } = string.Empty;
    public string TimestampUtc { get; set; } = string.Empty;
    public string RequestId { get; set; } = string.Empty;
    public string Tool { get; set; } = string.Empty;
    public string Workspace { get; set; } = string.Empty;
    public string Decision { get; set; } = "ALLOWED";
    public int Gate { get; set; } = 5;
    public string? ErrorCode { get; set; }
    public long DurationMs { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string DetailsJson { get; set; } = "{}";
    public long RawBytes { get; set; }
    public long ReturnedBytes { get; set; }
}
