namespace SWPdm.Api.Services;

using System.Security.Cryptography;
using System.Text.Json;
using SWPdm.Sample.Data.Entities;

public sealed record WorkflowPlanRequest(long RootVersionId, bool UseLatest = false, string[]? VersionOverrides = null,
    bool IncludeDrawings = false, long[]? ParentDocumentIds = null);
public sealed record WorkflowLockRequest(string Actor, long[] DocumentIds, long[]? AutoParentDocumentIds = null);
public sealed record WorkflowDependency(long VersionId, string FileName, string Configuration, string ParentConfiguration, string Purpose, bool? Suppressed);
public sealed record WorkflowFile(long DocumentId, long VersionId, int VersionNo, string? RevisionLabel, string DocumentType,
    string FileName, string SourceSha256, string PackageSha256, WorkflowDependency[] Dependencies, string[] Configurations, int VirtualReferenceCount,
    long? CurrentVersionId, string BomSha256);
public sealed record WorkflowDocument(long DocumentId, long? CurrentVersionId, string? Owner, DateTimeOffset? LockTime);
public sealed record WorkflowFileCheck(long DocumentId, string FileName, string State, bool ContentChanged, bool ReferenceChanged, string NextStep);
public sealed record WorkflowReview(Guid ReviewId, bool CanApply, WorkflowFileCheck[] Files, long[] UpdateDocumentIds,
    IReadOnlyDictionary<string, byte[]> Uploads, string Reason);
public sealed record WorkflowOutcome(long DocumentId, long VersionId, int VersionNo, string Outcome);
public sealed class WorkflowTicket
{
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    public DateTimeOffset ExpiresAt { get; } = DateTimeOffset.UtcNow.AddHours(8);
    public required long RootDocumentId { get; init; }
    public required WorkflowFile[] Files { get; init; }
    public required WorkflowDocument[] Snapshot { get; init; }
    public required byte[] Zip { get; set; }
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public string? Actor;
    public Guid? BatchId;
    public long[] Selected = [];
    public long[] AutoParents = [];
    public Dictionary<long, WorkflowDocument> Locks = [];
    public WorkflowReview? Review;
    public WorkflowOutcome[]? Result;
    public bool CommitUncertain;
}

/// <summary>Bounded process-local baselines. Restart/expiry fails closed, never trusts client manifests.</summary>
public sealed class WorkflowTickets
{
    private readonly Dictionary<string, WorkflowTicket> tickets = new(StringComparer.Ordinal);
    public const long MaxUploadBytes = 64L * 1024 * 1024;
    public void Add(WorkflowTicket ticket)
    {
        lock (tickets)
        {
            foreach (string key in tickets.Where(p => p.Value.ExpiresAt <= DateTimeOffset.UtcNow).Select(p => p.Key).ToArray()) tickets.Remove(key);
            while (tickets.Count >= 8 || tickets.Values.Sum(t => t.Zip.LongLength + (t.Review?.Uploads.Values.Sum(b => b.LongLength) ?? 0)) + ticket.Zip.LongLength * 3 > 256L * 1024 * 1024)
            {
                var idle = tickets.Values.Where(t => t.BatchId == null && t.Gate.CurrentCount > 0).OrderBy(t => t.ExpiresAt).FirstOrDefault();
                if (idle == null) throw Error("WORKFLOW_CAPACITY", "暫存容量已滿，請稍後重建預覽；未取得任何鎖。");
                tickets.Remove(idle.Token);
            }
            tickets.Add(ticket.Token, ticket);
        }
    }
    public WorkflowTicket Get(string token)
    {
        lock (tickets)
        {
            if (token.Length != 64 || !tickets.TryGetValue(token, out var ticket) || ticket.ExpiresAt <= DateTimeOffset.UtcNow)
                throw Error("WORKFLOW_EXPIRED", "工作基準已過期或服務已重啟，請保留本機檔案並重建預覽；不會自動重新入庫。");
            return ticket;
        }
    }
    public void SetReview(WorkflowTicket ticket, WorkflowReview review)
    {
        lock (tickets)
        {
            long used = tickets.Values.Sum(t => t.Zip.LongLength + (t == ticket ? 0 : t.Review?.Uploads.Values.Sum(b => b.LongLength) ?? 0));
            if (used + review.Uploads.Values.Sum(b => b.LongLength) > 256L * 1024 * 1024)
                throw Error("WORKFLOW_CAPACITY", "預檢暫存容量不足，請稍後重試；未寫入新版。");
            ticket.Review = review;
        }
    }
    public static string BomHash(IEnumerable<PdmBomOccurrence> rows) => PackageWorkflowService.Hash(JsonSerializer.SerializeToUtf8Bytes(
        rows.OrderBy(b => b.BomOccurrenceId).Select(b => new { b.BomOccurrenceId, b.ParentVersionId, b.ChildVersionId, b.OccurrencePath,
            b.ParentConfigurationName, b.ChildConfigurationName, b.Quantity, b.FindNumber, b.SourceReferencePath, b.PackageRelativePath,
            b.ReferenceStatus, b.IsSuppressed, b.IsVirtual })));
    public static PdmWorkflowException Error(string code, string message) => new(code, message);
}
