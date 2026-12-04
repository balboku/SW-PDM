namespace SWPdm.Api.Services;

using Microsoft.EntityFrameworkCore;
using SWPdm.Sample.Data;

public sealed record ImpactUse(long DocumentId, long VersionId, int VersionNo, string FileName, string DocumentType,
    string? PartNumber, bool IsCurrentParent, long ReferencedDocumentId, long ReferencedVersionId,
    bool ReferencesOlderVersion, int Depth, string ParentConfiguration, string ChildConfiguration,
    bool IsSuppressed, string Occurrence, string Evidence);
public sealed record ImpactCandidate(long DocumentId, long VersionId, string FileName, bool IsCurrentParent,
    string Status, string Evidence);
public sealed record DocumentImpact(long RootDocumentId, IReadOnlyList<ImpactUse> Uses,
    IReadOnlyList<ImpactCandidate> Candidates, bool CycleDetected, bool Truncated,
    bool NativeFileChecked = false);

/// <summary>Read-only cross-version document identity analysis. A candidate is not modification authority.</summary>
public sealed class DocumentImpactService(PdmDbContext db)
{
    public async Task<DocumentImpact> AnalyzeAsync(long documentId, CancellationToken ct)
    {
        var root = await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.DocumentId == documentId, ct)
            ?? throw new KeyNotFoundException("找不到影響分析的圖檔。");
        var frontier = new HashSet<long> { documentId };
        var expanded = new HashSet<long>();
        var seenEdges = new HashSet<long>();
        var ancestors = new Dictionary<long, HashSet<long>> { [documentId] = [documentId] };
        var uses = new List<ImpactUse>();
        bool cycle = false, truncated = false;
        for (int depth = 1; frontier.Count > 0; depth++)
        {
            if (depth > 64 || uses.Count >= 5000) { truncated = true; break; }
            var rows = await db.BomOccurrences.AsNoTracking().Include(b => b.ChildVersion).ThenInclude(v => v!.Document)
                .Include(b => b.ParentVersion).ThenInclude(v => v.Document)
                .Where(b => b.ChildVersionId != null && frontier.Contains(b.ChildVersion!.DocumentId) && !b.IsVirtual)
                .OrderBy(b => b.BomOccurrenceId).Take(5001).ToListAsync(ct);
            if (rows.Count > 5000) { truncated = true; rows = rows.Take(5000).ToList(); }
            expanded.UnionWith(frontier);
            var next = new HashSet<long>();
            foreach (var row in rows)
            {
                if (!seenEdges.Add(row.BomOccurrenceId)) continue;
                var parent = row.ParentVersion;
                var child = row.ChildVersion!;
                uses.Add(new(parent.DocumentId, parent.VersionId, parent.VersionNo, parent.OriginalFileName,
                    parent.Document.DocumentType, parent.Document.PartNumber, parent.Document.CurrentVersionId == parent.VersionId,
                    child.DocumentId, child.VersionId, child.Document.CurrentVersionId != child.VersionId, depth,
                    row.ParentConfigurationName, row.ChildConfigurationName, row.IsSuppressed, row.OccurrencePath,
                    row.ReferenceStatus == "Resolved" ? "StoredVersionLink" : "UncertainStoredLink"));
                if (ancestors.GetValueOrDefault(child.DocumentId)?.Contains(parent.DocumentId) == true) cycle = true;
                if (!ancestors.TryGetValue(parent.DocumentId, out var chain)) ancestors[parent.DocumentId] = chain = [];
                chain.UnionWith(ancestors.GetValueOrDefault(child.DocumentId) ?? []); chain.Add(parent.DocumentId);
                if (!expanded.Contains(parent.DocumentId)) next.Add(parent.DocumentId);
            }
            frontier = next;
        }
        // Filename evidence is explicitly unconfirmed; it never drives traversal or automatic parent selection.
        var names = await db.DocumentVersions.AsNoTracking().Where(v => v.DocumentId == documentId)
            .Select(v => v.OriginalFileName).Distinct().ToArrayAsync(ct);
        var unresolved = await db.BomOccurrences.AsNoTracking().Include(b => b.ParentVersion).ThenInclude(v => v.Document)
            .Where(b => b.ChildVersionId == null && !b.IsVirtual).OrderBy(b => b.BomOccurrenceId).Take(5001).ToListAsync(ct);
        truncated |= unresolved.Count > 5000;
        var candidates = unresolved.Take(5000).Where(b => names.Contains(Path.GetFileName(b.SourceReferencePath.Replace('\\', '/')), StringComparer.OrdinalIgnoreCase))
            .Select(b => new ImpactCandidate(b.ParentVersion.DocumentId, b.ParentVersionId, b.ParentVersion.OriginalFileName,
                b.ParentVersion.Document.CurrentVersionId == b.ParentVersionId, b.ReferenceStatus, "FilenameCandidateOnly"))
            .Distinct().ToArray();
        return new(root.DocumentId, uses, candidates, cycle, truncated);
    }
}
