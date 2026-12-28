namespace SWPdm.Api.Services;

using System.Data;
using Microsoft.EntityFrameworkCore;
using SWPdm.Api.Configuration;
using SWPdm.Sample.Data;
using SWPdm.Sample.Data.Entities;
using SWPdm.Sample.Services;
using static WorkflowTickets;

public sealed class WorkflowIngestService(PdmDbContext db, PackageWorkflowService workflow, LocalStorageService storage,
    ICadPackageSessionFactory nativeFactory, ICadIngestionSessionFactory parserFactory, IEngineeringValidator engineering)
{
    public async Task<WorkflowOutcome[]> ApplyAsync(WorkflowTicket ticket, Guid reviewId, CancellationToken ct)
    {
        var review = ticket.Review;
        if (review == null || review.ReviewId != reviewId) throw Error("WORKFLOW_REVIEW_CHANGED", "請重新上傳預檢，再確認本次結果。");
        if (ticket.Result != null) return ticket.Result;
        if (ticket.CommitUncertain) throw Error("WORKFLOW_COMMIT_UNCERTAIN", "先前提交結果尚待核對，請查看版本紀錄；不要重送入庫。");
        if (!review.CanApply) throw Error("WORKFLOW_REVIEW_BLOCKED", "預檢仍有未出庫變更或缺檔，請修正後重新預檢。");
        await workflow.ValidateAsync(ticket, true, ct);
        if (review.UpdateDocumentIds.Length == 0)
            return workflow.Complete(ticket, ticket.Files.Select(f => new WorkflowOutcome(f.DocumentId, f.VersionId, f.VersionNo, "Reused")).ToArray());
        string workspace = Path.Combine(Path.GetTempPath(), "swpdm_workflow_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var createdStorage = new List<string>();
        bool committed = false;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            await workflow.ValidateAsync(ticket, true, ct);
            var files = ticket.Files.ToDictionary(f => f.DocumentId);
            var byName = ticket.Files.ToDictionary(f => f.FileName, StringComparer.OrdinalIgnoreCase);
            var docs = await db.Documents.Where(d => ticket.Selected.Contains(d.DocumentId)).ToDictionaryAsync(d => d.DocumentId, ct);
            foreach (var id in review.UpdateDocumentIds)
                if (!ticket.Selected.Contains(id) || !docs.ContainsKey(id) ||
                    !await db.DocumentVersions.AnyAsync(v => v.VersionId == files[id].VersionId && v.LifecycleState == "WIP", ct))
                    throw Error("WORKFLOW_NOT_WIP", "修改範圍或生命週期已改變，請重新確認。");
            foreach (var file in ticket.Files)
                await File.WriteAllBytesAsync(Path.Combine(workspace, file.FileName), review.Uploads[file.FileName], ct);
            var inspection = new Dictionary<long, CadPackageInspection>();
            var dependencies = new Dictionary<long, List<(CadReference Reference, WorkflowFile Target)>>();
            var engineeringBindings = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            var allowedTargets = new List<string>();
            using (var native = nativeFactory.OpenWorkflow(workspace, allowedTargets))
            {
                foreach (var file in ticket.Files)
                {
                    var read = native.Inspect(Path.Combine(workspace, file.FileName));
                    if (read.Kind.ToString() != file.DocumentType || !read.Configurations.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(file.Configurations) ||
                        read.References.Count(r => r.IsVirtual == true) != file.VirtualReferenceCount)
                        throw Error("WORKFLOW_NATIVE_MISMATCH", "圖檔類型、組態或虛擬件結構與基準不同，請重建工作預覽。");
                    inspection[file.DocumentId] = read;
                    var bindings = new List<(CadReference Reference, WorkflowFile Target)>();
                    foreach (var reference in read.References.Where(r => r.IsVirtual != true))
                    {
                        // Package names carry unique version identity; never resolve arbitrary original filenames.
                        if (!byName.TryGetValue(Path.GetFileName(reference.Path.Replace('\\', '/')), out var target))
                            throw Error("WORKFLOW_REFERENCE_UNKNOWN", "新增／改名參照不在本次可信套件，請重新預覽並取得完整依賴。");
                        if (!string.IsNullOrEmpty(reference.ChildConfiguration) && !target.Configurations.Contains(reference.ChildConfiguration, StringComparer.OrdinalIgnoreCase))
                            throw Error("WORKFLOW_CONFIGURATION_MISSING", "子文件缺少指定組態，請重新選版。");
                        bindings.Add((reference, target));
                    }
                    native.Rewrite(Path.Combine(workspace, file.FileName), bindings.GroupBy(b => b.Reference.Path, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => Path.Combine(workspace, g.First().Target.FileName), StringComparer.OrdinalIgnoreCase));
                    // Do not let full SolidWorks load an unverified external/original file before the final check.
                    var verified = native.Inspect(Path.Combine(workspace, file.FileName));
                    var expected = CanonicalBindings(verified, bindings, workspace);
                    AssertReferences(verified, read, expected,
                        target => Path.Combine(workspace, target.FileName));
                    dependencies[file.DocumentId] = expected;
                    var nativeAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var confirmedTargets = bindings.Select(b => Path.Combine(workspace, b.Item2.FileName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    void Bind(string original, string target) {
                        original = Path.GetFullPath(original); target = Path.GetFullPath(target);
                        if (nativeAliases.TryGetValue(original, out string? existing) && !existing.Equals(target, StringComparison.OrdinalIgnoreCase))
                            throw Error("WORKFLOW_NATIVE_MISMATCH", "原生參照別名對應多個版本，請重新預檢。");
                        nativeAliases[original] = target;
                    }
                    foreach (var binding in bindings) {
                        string target = Path.Combine(workspace, binding.Item2.FileName);
                        Bind(binding.Item1.Path, target); Bind(target, target);
                    }
                    foreach (var alias in verified.ReferenceAliases)
                        if (confirmedTargets.Contains(Path.GetFullPath(alias.Value))) Bind(alias.Key, alias.Value);
                    engineeringBindings[Path.Combine(workspace, file.FileName)] = nativeAliases;
                }
            }
            var ordered = Order(review.UpdateDocumentIds, dependencies);
            var previews = await engineering.ValidateAsync(workspace, ordered.Select(id => Path.Combine(workspace, files[id].FileName)).ToArray(), engineeringBindings, ct);
            if (ticket.Files.Sum(f => new FileInfo(Path.Combine(workspace, f.FileName)).Length) > MaxUploadBytes)
                throw Error("WORKFLOW_LIMIT", "重建後工作套件超過64MiB，請縮小範圍；未建立新版。");
            // Validate again after potentially long native work; do not retain stale locks or versions.
            await workflow.ValidateAsync(ticket, true, ct);
            var outcomes = ticket.Files.ToDictionary(f => f.DocumentId, f => new WorkflowOutcome(f.DocumentId, f.VersionId, f.VersionNo, "Reused"));
            var destinations = new Dictionary<long, string>();
            foreach (var file in ticket.Files)
            {
                var source = await db.DocumentVersions.AsNoTracking().SingleAsync(v => v.VersionId == file.VersionId, ct);
                destinations[file.DocumentId] = storage.GetPackageSourcePath(source.StorageFileId);
            }
            allowedTargets.AddRange(destinations.Values);
            using var nativeFinal = nativeFactory.OpenWorkflow(workspace, allowedTargets);
            using var parser = parserFactory.Open();
            long outputBytes = 0;
            foreach (long id in ordered)
            {
                var file = files[id]; string path = Path.Combine(workspace, file.FileName);
                var before = nativeFinal.Inspect(path);
                AssertReferences(before, inspection[id], dependencies[id], target => Path.Combine(workspace, target.FileName));
                nativeFinal.Rewrite(path, before.References.Where(r => r.IsVirtual != true)
                    .GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key,
                        g => destinations[byName[Path.GetFileName(g.Key.Replace('\\', '/'))].DocumentId], StringComparer.OrdinalIgnoreCase));
                var after = nativeFinal.Inspect(path);
                AssertReferences(after, inspection[id], dependencies[id], target => destinations[target.DocumentId]);
                var parsed = parser.Parse(path, [workspace]);
                var part = CadPropertyResolver.Resolve(parsed, CadPropertyResolver.PartNumberNames);
                var revision = CadPropertyResolver.Resolve(parsed, CadPropertyResolver.RevisionNames);
                if (part.Conflicts.Count > 0 || string.IsNullOrWhiteSpace(part.Value) ||
                    !part.Value.Equals(docs[id].PartNumber, StringComparison.OrdinalIgnoreCase) || parsed.DocumentType.ToString() != docs[id].DocumentType ||
                    revision.Conflicts.Count > 0 || !string.Equals(revision.Value ?? "", file.RevisionLabel ?? "", StringComparison.OrdinalIgnoreCase))
                    throw Error("WORKFLOW_IDENTITY_MISMATCH", "品號、類型或工程版次與目標不符；此流程不允許新品號／工程修訂。");
                int number = (await db.DocumentVersions.Where(v => v.DocumentId == id).MaxAsync(v => (int?)v.VersionNo, ct) ?? 0) + 1;
                outputBytes += new FileInfo(path).Length;
                if (outputBytes > MaxUploadBytes) throw Error("WORKFLOW_LIMIT", "儲存後修改集超過64MiB，整個修改集未提交。");
                byte[] content = await File.ReadAllBytesAsync(path, ct);
                string originalName = (await db.DocumentVersions.AsNoTracking().SingleAsync(v => v.VersionId == file.VersionId, ct)).OriginalFileName;
                string storageId = await storage.UploadBytesAsync(content, originalName, file.DocumentType, ct);
                createdStorage.Add(storageId);
                string? thumbnailId = null;
                if (previews.GetValueOrDefault(path) is { Length: > 0 } preview)
                {
                    thumbnailId = await storage.UploadBytesAsync(preview,
                        Path.GetFileNameWithoutExtension(originalName) + "_thumbnail.png", "Thumbnails", ct);
                    createdStorage.Add(thumbnailId);
                }
                string destination = storage.GetPackageSourcePath(storageId);
                allowedTargets.Add(destination);
                var version = new PdmDocumentVersion { DocumentId = id, VersionNo = number, RevisionLabel = file.RevisionLabel,
                    ChangeReason = $"{review.Reason} [工作:{ticket.Token[..12]};操作人:{ticket.Actor};來源VerId:{file.VersionId}]",
                    OriginalFileName = originalName, SourceFilePath = destination, StorageFileId = storageId,
                    ThumbnailStorageId = thumbnailId,
                    VaultRelativePath = storageId, ChecksumSha256 = PackageWorkflowService.Hash(content), FileSizeBytes = content.LongLength,
                    ParsedAt = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow, LifecycleState = "WIP" };
                db.DocumentVersions.Add(version); await db.SaveChangesAsync(ct);
                foreach (var pair in parsed.DocumentProperties)
                    db.CustomProperties.Add(Property(version.VersionId, "", pair.Key, pair.Value));
                foreach (var configuration in parsed.ConfigurationProperties)
                    foreach (var pair in configuration.Value) db.CustomProperties.Add(Property(version.VersionId, configuration.Key, pair.Key, pair.Value));
                int occurrence = 0;
                foreach (var reference in after.References.Where(r => r.IsBom))
                {
                    WorkflowFile? target = reference.IsVirtual == true ? null : dependencies[id].Select(b => b.Target).DistinctBy(f => f.DocumentId)
                        .SingleOrDefault(f => Path.GetFullPath(destinations[f.DocumentId]).Equals(Path.GetFullPath(reference.Path), StringComparison.OrdinalIgnoreCase));
                    if (reference.IsVirtual != true && target == null) throw Error("WORKFLOW_REFERENCE_UNKNOWN", "重開後參照無法對應明確版本，未入庫。");
                    db.BomOccurrences.Add(new() { ParentVersionId = version.VersionId, ChildVersionId = target == null ? null : outcomes[target.DocumentId].VersionId,
                        OccurrencePath = string.IsNullOrEmpty(reference.OccurrenceName) ? $"ref-{++occurrence}" : reference.OccurrenceName,
                        ParentConfigurationName = reference.ParentConfiguration, ChildConfigurationName = reference.ChildConfiguration,
                        SourceReferencePath = reference.Path, PackageRelativePath = target == null ? "" : Path.GetFileName(destinations[target.DocumentId]), ReferenceStatus = target == null ? "Virtual" : "Resolved",
                        IsVirtual = reference.IsVirtual == true, IsSuppressed = reference.IsSuppressed == true, CreatedAt = DateTimeOffset.UtcNow });
                }
                var expected = ticket.Locks[id];
                var updatedAt = DateTimeOffset.UtcNow;
                int updated = await db.Documents.Where(d => d.DocumentId == id && d.CurrentVersionId == expected.CurrentVersionId &&
                    d.CheckedOutBy == expected.Owner && d.CheckedOutAt == expected.LockTime).ExecuteUpdateAsync(s => s
                        .SetProperty(d => d.CurrentVersionId, (long?)version.VersionId).SetProperty(d => d.CheckedOutBy, (string?)null)
                        .SetProperty(d => d.CheckedOutAt, (DateTimeOffset?)null).SetProperty(d => d.UpdatedAt, updatedAt), ct);
                if (updated != 1) throw Error("WORKFLOW_LOCK_CHANGED", "入庫時版本／鎖已改變，整個修改集未提交。");
                destinations[id] = destination; outcomes[id] = new(id, version.VersionId, number, "CreatedVersion");
            }
            await db.SaveChangesAsync(ct);
            ticket.CommitUncertain = true; await tx.CommitAsync(ct); committed = true;
            var result = workflow.Complete(ticket, outcomes.Values.OrderBy(o => o.DocumentId).ToArray());
            ticket.CommitUncertain = false;
            return result;
        }
        catch
        {
            try { await tx.RollbackAsync(CancellationToken.None); } catch { /* Preserve uncertainty. */ }
            db.ChangeTracker.Clear();
            if (!committed && !ticket.CommitUncertain)
                foreach (string id in createdStorage) { try { File.Delete(storage.GetPackageSourcePath(id)); } catch { /* Only own newly created files. */ } }
            throw;
        }
        finally {
            // A timed-out COM call may still be using its copies. Its worker owns deferred cleanup, not this request.
            if (!SolidWorksEngineeringValidator.OwnsWorkspace(workspace))
                try { Directory.Delete(workspace, true); } catch { /* Private GUID workspace only. */ }
        }
    }

    private static PdmCustomProperty Property(long version, string config, string name, SolidWorksCustomProperty property) => new() {
        VersionId = version, ConfigurationName = config, PropertyName = name, PropertyValue = property.Value,
        PropertyType = property.PropertyType, IsResolved = true, CreatedAt = DateTimeOffset.UtcNow };

    private static long[] Order(long[] updates, Dictionary<long, List<(CadReference Reference, WorkflowFile Target)>> dependencies)
    {
        var done = new HashSet<long>(); var active = new HashSet<long>(); var result = new List<long>();
        void Visit(long id) {
            if (active.Contains(id)) throw Error("WORKFLOW_CYCLE", "修改集出現循環，請先確認組件關係。");
            if (!done.Add(id)) return;
            active.Add(id);
            foreach (var child in dependencies[id].Where(d => updates.Contains(d.Target.DocumentId))) Visit(child.Target.DocumentId);
            active.Remove(id); result.Add(id);
        }
        foreach (long id in updates) Visit(id); return result.ToArray();
    }

    // Before rewrite the component may point to the user's edit directory while
    // the feature API already resolves its copy in our private directory. Only
    // collapse this second observation with native proof of the same target.
    internal static List<(CadReference Reference, WorkflowFile Target)> CanonicalBindings(
        CadPackageInspection reopened, List<(CadReference Reference, WorkflowFile Target)> bindings, string workspace)
    {
        if (reopened.Kind != SolidWorksDocumentKind.Assembly) return bindings;
        var aliases = new HashSet<(long Version, string Configuration)>();
        foreach (var (reference, target) in bindings)
        {
            if (reference.Purpose != CadReferencePurpose.AssemblyComponent || reference.IsVirtual == true) continue;
            string local = Path.Combine(workspace, target.FileName);
            if (!reference.Path.Equals(local, StringComparison.OrdinalIgnoreCase) &&
                reopened.ReferenceAliases.TryGetValue(reference.Path, out var mapped) &&
                mapped.Equals(local, StringComparison.OrdinalIgnoreCase))
                aliases.Add((target.VersionId, reference.ParentConfiguration));
        }
        if (aliases.Count == 0) return bindings;
        return bindings.Where(pair =>
        {
            var (reference, target) = pair;
            return !(reference.Purpose == CadReferencePurpose.DesignDependency &&
                reference.EvidenceSource == "Package:GetExternalFeatureReferences2" &&
                reference.IsVirtual is null && reference.IsSuppressed is null &&
                reference.ChildConfiguration.Length == 0 && reference.OccurrenceName.Length == 0 &&
                reference.Path.Equals(Path.Combine(workspace, target.FileName), StringComparison.OrdinalIgnoreCase) &&
                aliases.Contains((target.VersionId, reference.ParentConfiguration)));
        }).ToList();
    }

    private static void AssertReferences(CadPackageInspection actual, CadPackageInspection baseline,
        List<(CadReference Reference, WorkflowFile Target)> expected, Func<WorkflowFile, string> path)
    {
        if (actual.Kind != baseline.Kind || !actual.Configurations.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(baseline.Configurations) ||
            actual.References.Count(r => r.IsVirtual == true) != baseline.References.Count(r => r.IsVirtual == true))
            throw Error("WORKFLOW_NATIVE_MISMATCH", "儲存後圖檔類型、組態或虛擬件證據不符，未入庫。");
        string Signature(string p, CadReference r) => string.Join("|", Path.GetFullPath(p).ToLowerInvariant(), r.ParentConfiguration, r.ChildConfiguration, r.Purpose, r.IsSuppressed);
        var wanted = expected.Select(b => Signature(path(b.Target), b.Reference)).Order().ToArray();
        var found = actual.References.Where(r => r.IsVirtual != true).Select(r => Signature(r.Path, r)).Order().ToArray();
        if (!wanted.SequenceEqual(found)) {
            var failure = Error("WORKFLOW_NATIVE_MISMATCH", "儲存後參照目標、組態或抑制證據不符，整個修改集未提交。");
            // Internal bounded diagnostics only; HTTP problems expose code/message, not exception Data.
            failure.Data["NativeReferenceEvidence"] = System.Text.Json.JsonSerializer.Serialize(new {
                expectedCount = wanted.Length, actualCount = found.Length,
                missing = wanted.Except(found).Take(25), unexpected = found.Except(wanted).Take(25)
            });
            throw failure;
        }
    }
}
