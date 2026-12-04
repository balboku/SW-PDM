namespace SWPdm.Api.Services;

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SWPdm.Sample.Data;
using SWPdm.Sample.Services;
using static WorkflowTickets;

public sealed class PackageWorkflowService(PdmDbContext db, CadPackageService packages, DocumentImpactService impact,
    CheckoutBatchService checkout, LocalStorageService storage, WorkflowTickets tickets)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<object> PlanAsync(WorkflowPlanRequest request, CancellationToken ct)
    {
        var root = await db.DocumentVersions.AsNoTracking().SingleOrDefaultAsync(v => v.VersionId == request.RootVersionId, ct)
            ?? throw new KeyNotFoundException("找不到根版本。");
        long[] parents = (request.ParentDocumentIds ?? []).Distinct().ToArray();
        var analysis = await impact.AnalyzeAsync(root.DocumentId, ct);
        if (parents.Any(id => !analysis.Uses.Any(u => u.DocumentId == id && u.IsCurrentParent && u.Evidence == "StoredVersionLink")))
            throw new ArgumentException("父文件必須是影響分析中的現行已確認關聯，不接受僅檔名候選。");
        var extra = await db.Documents.AsNoTracking().Where(d => parents.Contains(d.DocumentId)).Select(d => d.CurrentVersionId).ToArrayAsync(ct);
        if (extra.Any(v => v == null)) throw Error("WORKFLOW_STALE", "父文件缺目前版本，請先確認。");
        byte[] bytes = await packages.BuildAsync(request.RootVersionId, request.UseLatest, request.VersionOverrides,
            request.IncludeDrawings, ct, extra.Select(v => v!.Value).ToArray());
        if (bytes.LongLength > MaxUploadBytes) throw Error("WORKFLOW_LIMIT", "工作套件上限為64MiB；請縮小範圍，或使用一般 Pack & Go。");
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (zip.Entries.Sum(e => e.Length) > MaxUploadBytes) throw Error("WORKFLOW_LIMIT", "解壓後工作檔案超過64MiB，請縮小修改範圍；一般 Pack & Go 上限不變。");
        using var manifest = await JsonDocument.ParseAsync(zip.GetEntry("manifest.json")!.Open(), cancellationToken: ct);
        var files = manifest.RootElement.GetProperty("files").Deserialize<WorkflowFile[]>(Json)!;
        var snapshot = files.GroupBy(f => f.DocumentId).Select(g => new WorkflowDocument(g.Key, g.First().CurrentVersionId, null, null)).ToArray();
        var ticket = new WorkflowTicket { RootDocumentId = root.DocumentId, Files = files, Snapshot = snapshot, Zip = bytes };
        await ValidateAsync(ticket, false, ct);
        using (var buffer = new MemoryStream())
        {
            await buffer.WriteAsync(bytes, ct); buffer.Position = 0;
            using (var updated = new ZipArchive(buffer, ZipArchiveMode.Update, leaveOpen: true))
            {
                await using var output = updated.CreateEntry("baseline.json").Open();
                await JsonSerializer.SerializeAsync(output, new { schemaVersion = 1, token = ticket.Token, ticket.ExpiresAt }, Json, ct);
            }
            ticket.Zip = buffer.ToArray();
        }
        await tickets.AddAsync(ticket, MatchingLockCountAsync, ct);
        return await DescribeAsync(ticket, analysis, ct);
    }

    private async Task<object> DescribeAsync(WorkflowTicket ticket, DocumentImpact analysis, CancellationToken ct)
    {
        long[] ids = ticket.Files.Select(f => f.DocumentId).Distinct().ToArray();
        var docs = await db.Documents.AsNoTracking().Where(d => ids.Contains(d.DocumentId)).ToDictionaryAsync(d => d.DocumentId, ct);
        var versions = await db.DocumentVersions.AsNoTracking().Where(v => ids.Contains(v.DocumentId))
            .Select(v => new { v.DocumentId, v.VersionId, v.VersionNo, v.RevisionLabel, v.LifecycleState }).ToArrayAsync(ct);
        return new { ticket.Token, ticket.ExpiresAt, ticket.RootDocumentId, impact = analysis, nativeReferencesChecked = true,
            engineeringChecked = false, files = ticket.Files.Select(f => new { file = f, partNumber = docs[f.DocumentId].PartNumber,
                checkedOutBy = docs[f.DocumentId].CheckedOutBy, versions = versions.Where(v => v.DocumentId == f.DocumentId),
                editable = f.VersionId == docs[f.DocumentId].CurrentVersionId && versions.Single(v => v.VersionId == f.VersionId).LifecycleState == "WIP" }) };
    }

    public async Task<object> ResumeAsync(WorkflowTicket ticket, CancellationToken ct)
    {
        if (ticket.BatchId != null && ticket.Result == null) await RequireCurrentLocksAsync(ticket, ct);
        return new {
            plan = await DescribeAsync(ticket, await impact.AnalyzeAsync(ticket.RootDocumentId, ct), ct),
            ticket.Actor, ticket.BatchId, ticket.Selected, ticket.AutoParents, ticket.Result,
            review = ticket.Review == null ? null : new { ticket.Review.ReviewId, ticket.Review.CanApply,
                ticket.Review.Files, updateCount = ticket.Review.UpdateDocumentIds.Length },
            reason = ticket.Review?.Reason
        };
    }

    private async Task<int> MatchingLockCountAsync(WorkflowTicket ticket, CancellationToken ct)
    {
        var ids = ticket.Selected;
        var current = await db.Documents.AsNoTracking().Where(d => ids.Contains(d.DocumentId))
            .Select(d => new WorkflowDocument(d.DocumentId, d.CurrentVersionId, d.CheckedOutBy, d.CheckedOutAt)).ToArrayAsync(ct);
        return current.Count(d => d.Owner != null && d.LockTime.HasValue && ticket.Locks.TryGetValue(d.DocumentId, out var expected) && expected == d);
    }

    private async Task RequireCurrentLocksAsync(WorkflowTicket ticket, CancellationToken ct)
    {
        if (ticket.Selected.Length == 0 || await MatchingLockCountAsync(ticket, ct) != ticket.Selected.Length)
            throw Error("WORKFLOW_LOCK_CHANGED", "原出庫鎖已解除，或持有人、鎖定時間、版本已變更。請保留修改檔，回圖檔中心確認鎖並重建預覽。");
    }

    internal WorkflowOutcome[] Complete(WorkflowTicket ticket, WorkflowOutcome[] outcomes) => tickets.Complete(ticket, outcomes);

    public async Task<byte[]> DownloadAsync(WorkflowTicket ticket, CancellationToken ct)
    {
        if (ticket.Result != null) throw Error("WORKFLOW_FINISHED", "此工作已完成，請查看入庫結果；若需下載，請建立新預覽。");
        await ValidateAsync(ticket, false, ct); return ticket.Zip;
    }

    public async Task<object> AcquireAsync(WorkflowTicket ticket, WorkflowLockRequest request, CancellationToken ct)
    {
        if (ticket.Result != null || ticket.CommitUncertain) throw Error("WORKFLOW_FINISHED", "此工作已送出，請查看結果，不要重新出庫。");
        string actor = CancelCheckoutService.NormalizeActor(request.Actor);
        long[] selected = request.DocumentIds.Distinct().Order().ToArray();
        long[] automatic = (request.AutoParentDocumentIds ?? []).Distinct().Order().ToArray();
        if (ticket.BatchId != null)
        {
            if (ticket.Actor == actor && ticket.Selected.SequenceEqual(selected) && ticket.AutoParents.SequenceEqual(automatic))
            {
                await RequireCurrentLocksAsync(ticket, ct);
                return new { ticket.BatchId, acquired = false, message = "沿用本次已取得的鎖，未再次出庫。" };
            }
            throw Error("WORKFLOW_LOCKED", "已取得本次鎖，請先依批次取消，再建立新的工作預覽。");
        }
        if (ticket.Files.GroupBy(f => f.DocumentId).Any(g => g.Count() > 1))
            throw Error("WORKFLOW_MULTIPLE_VERSIONS", "套件含同一文件多個版本，只能下載參照；修改前請重新選版。");
        var files = ticket.Files.ToDictionary(f => f.DocumentId);
        if (selected.Length == 0 || selected.Any(id => !files.ContainsKey(id)) || automatic.Any(id => !selected.Contains(id) || files[id].DocumentType != "Assembly"))
            throw new ArgumentException("修改範圍必須在預覽套件中；自動連動只接受已選組件。");
        await ValidateAsync(ticket, false, ct);
        var versions = selected.Select(id => files[id].VersionId).ToArray();
        if (await db.DocumentVersions.AnyAsync(v => versions.Contains(v.VersionId) && (v.LifecycleState != "WIP" || v.Document.CurrentVersionId != v.VersionId), ct))
            throw Error("WORKFLOW_NOT_WIP", "只有目前 WIP 版本可在此修改，請重新選版或改走工程修訂流程。");
        var (batchId, locks, acquiredCount) = await checkout.CheckOutSelectedAsync(ticket.RootDocumentId, actor, selected.ToDictionary(id => id, id => files[id].VersionId), ct);
        ticket.Actor = actor; ticket.Selected = selected; ticket.AutoParents = automatic; ticket.BatchId = batchId;
        ticket.Locks = locks;
        return new { batchId, selectedCount = selected.Length, referenceOnlyCount = files.Count - selected.Length,
            acquiredCount, reusedLockCount = selected.Length - acquiredCount,
            automaticParentCount = automatic.Length, message = "只取得所選文件的修改鎖；下載失敗不代表鎖已取消，可依批次安全復原。" };
    }

    public async Task<object> PrecheckAsync(WorkflowTicket ticket, Stream uploaded, string reason, CancellationToken ct)
    {
        if (ticket.BatchId == null || ticket.Actor == null) throw Error("CHECKOUT_REQUIRED", "請先選擇並出庫要修改的文件。");
        if (ticket.Result != null || ticket.CommitUncertain) throw Error("WORKFLOW_FINISHED", "此工作已送出，請查看入庫結果。");
        ticket.Review = null;
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000) throw new ArgumentException("請填寫1～1000字變更原因。");
        await ValidateAsync(ticket, true, ct);
        var uploads = await ReadUploadAsync(ticket, uploaded, ct);
        var changed = ticket.Files.Where(f => uploads.TryGetValue(f.FileName, out var bytes) && Hash(bytes) != f.PackageSha256).Select(f => f.DocumentId).ToHashSet();
        var referenceChanged = new HashSet<long>();
        foreach (var file in ticket.Files)
        {
            long[] original = await db.BomOccurrences.AsNoTracking().Where(b => b.ParentVersionId == file.VersionId && !b.IsVirtual && b.ChildVersionId != null)
                .Select(b => b.ChildVersionId!.Value).Distinct().ToArrayAsync(ct);
            long[] adopted = file.Dependencies.Where(d => d.Purpose is "AssemblyComponent" or "DrawingModel").Select(d => d.VersionId).Distinct().ToArray();
            if (!original.ToHashSet().SetEquals(adopted)) referenceChanged.Add(file.DocumentId);
        }
        var updates = changed.Union(referenceChanged.Where(ticket.Selected.Contains)).ToHashSet();
        bool grew;
        do {
            grew = false;
            foreach (var parent in ticket.Files.Where(f => ticket.AutoParents.Contains(f.DocumentId)))
                if (parent.Dependencies.Any(d => updates.Contains(ticket.Files.Single(f => f.VersionId == d.VersionId).DocumentId)) && updates.Add(parent.DocumentId)) grew = true;
        } while (grew);
        var checks = ticket.Files.Select(f => {
            bool provided = uploads.ContainsKey(f.FileName), content = changed.Contains(f.DocumentId), refs = referenceChanged.Contains(f.DocumentId);
            string state = !provided ? "NotProvided" : (content || updates.Contains(f.DocumentId)) && !ticket.Selected.Contains(f.DocumentId) ? "ChangedWithoutCheckout" :
                updates.Contains(f.DocumentId) ? "CreateVersion" : refs ? "ReferenceOnlySelection" : "Reused";
            return new WorkflowFileCheck(f.DocumentId, f.FileName, state, content, refs, state switch {
                "NotProvided" => "請補齊完整工作套件；未提供不代表未修改。",
                "ChangedWithoutCheckout" => "請恢復此參照副本，或取消本次批次後重建修改範圍。",
                "CreateVersion" => "需通過原生參照、身分及 SolidWorks 重建後才能建立新版。",
                "ReferenceOnlySelection" => "此文件僅供參照，選版不會更新庫內父文件。",
                _ => "沿用既有版本；未修改文件不升版、不解除既有鎖。" });
        }).ToArray();
        bool canApply = checks.All(f => f.State is not ("NotProvided" or "ChangedWithoutCheckout"));
        var review = new WorkflowReview(Guid.NewGuid(), canApply, checks, updates.Order().ToArray(), uploads, reason.Trim());
        tickets.SetReview(ticket, review);
        return new { review.ReviewId, canApply, files = checks, updateCount = updates.Count, engineeringValidationRequired = updates.Count > 0 };
    }

    internal async Task ValidateAsync(WorkflowTicket ticket, bool locks, CancellationToken ct)
    {
        var ids = ticket.Snapshot.Select(s => s.DocumentId).ToArray();
        var docs = await db.Documents.AsNoTracking().Where(d => ids.Contains(d.DocumentId)).ToDictionaryAsync(d => d.DocumentId, ct);
        foreach (var observed in ticket.Snapshot)
            if (!docs.TryGetValue(observed.DocumentId, out var doc) || doc.CurrentVersionId != observed.CurrentVersionId)
                throw Error("WORKFLOW_STALE", "庫內版本已變更，請保留修改檔並重新預覽／比對，未寫入新版。");
        foreach (var file in ticket.Files)
        {
            var bom = await db.BomOccurrences.AsNoTracking().Where(b => b.ParentVersionId == file.VersionId).ToArrayAsync(ct);
            if (BomHash(bom) != file.BomSha256) throw Error("WORKFLOW_STALE", "預覽後參照關係已改變，請重建預覽；未寫入新版。");
            var version = await db.DocumentVersions.AsNoTracking().SingleOrDefaultAsync(v => v.VersionId == file.VersionId, ct);
            if (version == null || !string.Equals(version.ChecksumSha256, file.SourceSha256, StringComparison.OrdinalIgnoreCase) ||
                Hash(await File.ReadAllBytesAsync(storage.GetPackageSourcePath(version.StorageFileId), ct)) != file.SourceSha256)
                throw Error("WORKFLOW_SOURCE_CHANGED", "來源完整性已變更，請停止修改並重新確認，未寫入新版。");
        }
        if (locks)
            foreach (var snapshot in ticket.Locks.Values)
                if (!docs.TryGetValue(snapshot.DocumentId, out var doc) || doc.CheckedOutBy != snapshot.Owner ||
                    doc.CheckedOutAt != snapshot.LockTime || doc.CurrentVersionId != snapshot.CurrentVersionId)
                    throw Error("WORKFLOW_LOCK_CHANGED", "修改鎖已解除或改變，請重新確認；本次未寫入新版。");
    }

    private static async Task<Dictionary<string, byte[]>> ReadUploadAsync(WorkflowTicket ticket, Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        byte[] block = new byte[81920]; int count;
        while ((count = await stream.ReadAsync(block, ct)) > 0) {
            if (buffer.Length + count > MaxUploadBytes) throw Error("WORKFLOW_LIMIT", "上傳 ZIP 超過64MiB，請縮小範圍。");
            await buffer.WriteAsync(block.AsMemory(0, count), ct);
        }
        buffer.Position = 0;
        try
        {
            using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
            var allowed = ticket.Files.Select(f => f.FileName).Append("manifest.json").Append("baseline.json").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            if (zip.Entries.Count > CadPackageService.MaxFiles + 2) throw new InvalidDataException();
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName != entry.Name || !allowed.Contains(entry.Name) || result.ContainsKey(entry.Name) || entry.Length > MaxUploadBytes - total)
                    throw new InvalidDataException();
                using var content = new MemoryStream(); await using var input = entry.Open();
                while ((count = await input.ReadAsync(block, ct)) > 0) {
                    total += count; if (total > MaxUploadBytes) throw new InvalidDataException();
                    await content.WriteAsync(block.AsMemory(0, count), ct);
                }
                result.Add(entry.Name, content.ToArray());
            }
            if (!result.TryGetValue("baseline.json", out var baseline) || JsonDocument.Parse(baseline).RootElement.GetProperty("token").GetString() != ticket.Token)
                throw new InvalidDataException();
            result.Remove("baseline.json"); result.Remove("manifest.json"); return result;
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or KeyNotFoundException)
        { throw Error("WORKFLOW_UPLOAD_INVALID", "請上傳原工作套件的完整 ZIP；不接受改名、額外檔案、重複路徑或不符的基準。"); }
    }
    internal static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
}
