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
internal sealed class WorkflowBaseline
{
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    public DateTimeOffset ExpiresAt { get; } = DateTimeOffset.UtcNow.AddHours(8);
}

public sealed class WorkflowTicket
{
    public WorkflowTicket() : this(new WorkflowBaseline()) { }
    internal WorkflowTicket(WorkflowBaseline baseline) { Token = baseline.Token; ExpiresAt = baseline.ExpiresAt; }
    public string Token { get; }
    public DateTimeOffset ExpiresAt { get; }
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
    // Finished tickets hold metadata for resume/replay, never CAD bytes or an active slot.
    private readonly Dictionary<string, WorkflowTicket> receipts = new(StringComparer.Ordinal);
    private const int MaxActive = 8, MaxReceipts = 128;
    private const long MaxCacheBytes = 256L * 1024 * 1024;
    public const long MaxUploadBytes = 64L * 1024 * 1024;
    public async Task AddAsync(WorkflowTicket ticket, Func<WorkflowTicket, CancellationToken, Task<int>> matchingLocks, CancellationToken ct)
    {
        WorkflowTicket[] candidates;
        lock (tickets)
        {
            foreach (string key in tickets.Where(p => p.Value.ExpiresAt <= DateTimeOffset.UtcNow).Select(p => p.Key).ToArray()) tickets.Remove(key);
            if (TryAdd(ticket)) return;
            candidates = tickets.Values.OrderBy(t => t.ExpiresAt).ToArray();
        }
        // Cancellation is also possible from Vault/legacy routes. Inspect the actual lock
        // generation, not just batch items (which exclude pre-existing locks).
        foreach (var old in candidates)
        {
            if (!old.Gate.Wait(0)) continue;
            try
            {
                if (old.CommitUncertain || old.Result != null) continue;
                if (old.BatchId != null && await matchingLocks(old, ct) != 0) continue;
                lock (tickets)
                {
                    if (TryAdd(ticket)) return; // a concurrent completion already made room
                    tickets.Remove(old.Token);
                    if (TryAdd(ticket)) return;
                }
            }
            finally { old.Gate.Release(); }
        }
        lock (tickets) { if (TryAdd(ticket)) return; }
        throw Error("WORKFLOW_CAPACITY", "暫存容量已滿，請稍後重建預覽；未取得任何鎖。");
    }
    // Caller holds the dictionary lock; slot and byte reservations are atomic.
    private bool TryAdd(WorkflowTicket ticket)
    {
        if (tickets.Count >= MaxActive || tickets.Values.Sum(t => t.Zip.LongLength + (t.Review?.Uploads.Values.Sum(b => b.LongLength) ?? 0))
            + ticket.Zip.LongLength * 3 > MaxCacheBytes) return false;
        tickets.Add(ticket.Token, ticket);
        return true;
    }
    internal WorkflowOutcome[] Complete(WorkflowTicket ticket, WorkflowOutcome[] outcomes)
    {
        lock (tickets)
        {
            ticket.Result = outcomes;
            ticket.Zip = [];
            ticket.Review = ticket.Review! with { Uploads = new Dictionary<string, byte[]>() };
            if (tickets.Remove(ticket.Token))
            {
                if (receipts.Count >= MaxReceipts) receipts.Remove(receipts.Values.MinBy(t => t.ExpiresAt)!.Token);
                receipts.Add(ticket.Token, ticket);
            }
            return outcomes;
        }
    }
    public WorkflowTicket Get(string token)
    {
        lock (tickets)
        {
            if (token.Length != 64 || (!tickets.TryGetValue(token, out var ticket) && !receipts.TryGetValue(token, out ticket)) || ticket.ExpiresAt <= DateTimeOffset.UtcNow)
                throw Error("WORKFLOW_EXPIRED", "工作基準已過期或服務已重啟，請保留本機檔案並重建預覽；不會自動重新入庫。");
            return ticket;
        }
    }
    public void SetReview(WorkflowTicket ticket, WorkflowReview review)
    {
        lock (tickets)
        {
            long used = tickets.Values.Sum(t => t.Zip.LongLength + (t == ticket ? 0 : t.Review?.Uploads.Values.Sum(b => b.LongLength) ?? 0));
            if (used + review.Uploads.Values.Sum(b => b.LongLength) > MaxCacheBytes)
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
