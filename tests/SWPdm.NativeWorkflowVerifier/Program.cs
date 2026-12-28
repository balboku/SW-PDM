using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;
using SWPdm.Api.Configuration;
using SWPdm.Api.Services;
using SWPdm.Sample.Data;
using SWPdm.Sample.Data.Entities;
using SWPdm.Sample.Data.Repositories;
using SWPdm.Sample.Services;

if (args.Length != 2) throw new ArgumentException("Supply a private swpdm_dev017_native_<GUID> directory and root CAD filename.");
string root = Path.GetFullPath(args[0]);
const string prefix = "swpdm_dev017_native_";
if (Path.GetDirectoryName(root) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
    !Path.GetFileName(root).StartsWith(prefix) || !Guid.TryParseExact(Path.GetFileName(root)[prefix.Length..], "N", out _)) throw new ArgumentException("Private test directory required.");
string key = Environment.GetEnvironmentVariable("SWPDM_DEV017_DM_KEY") ?? throw new InvalidOperationException("Explicit DM key required.");
string workspace = Path.Combine(Path.GetTempPath(), "swpdm_workflow_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(workspace);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
bool? isolatedFailureRestored = null;
try
{
    string requestedName = args[1];
    if (requestedName == "--drawing-rewrite")
    {
        // Supply one fresh, single-model drawing and its 3D file in the private cad directory.
        string cad = Path.Combine(root, "cad");
        string drawing = Path.Combine(workspace, "copy.slddrw");
        File.Copy(Directory.GetFiles(cad, "*.slddrw").Single(), drawing);
        using var session = new SolidWorksPackageSession(key, workspace, Array.Empty<string>());
        var model = session.Inspect(drawing).References.Single(r => r.Purpose == CadReferencePurpose.DrawingModel);
        string source = Path.Combine(cad, Path.GetFileName(model.Path));
        string stored = Path.Combine(workspace, "stored" + Path.GetExtension(source));
        string packed = Path.Combine(workspace, "packed" + Path.GetExtension(source));
        File.Copy(source, stored);
        File.Copy(source, packed);
        session.Rewrite(drawing, new Dictionary<string, string> { [model.Path] = stored });
        session.Rewrite(drawing, new Dictionary<string, string> { [stored] = packed });
        var reopened = session.Inspect(drawing);
        // The legacy two-hop cache also reports packed as the final path.
        // Its intermediate stored path remains visible as an alias, however.
        if (!reopened.References.Single().Path.Equals(packed, StringComparison.OrdinalIgnoreCase) ||
            reopened.ReferenceAliases.ContainsKey(stored))
            throw new InvalidOperationException("Drawing retained the intermediate storage reference.");
        Console.WriteLine("NATIVE_DRAWING_REWRITE_PASS");
        return;
    }
    bool geometry = requestedName == "--geometry";
    if (geometry) requestedName = "DEV017-C.sldasm";
    if (requestedName == "--reference-probe") { NativeReferenceProbe.Run(root, key); return; }
    if (requestedName == "--relocation-probe") { NativeReferenceProbe.Run(root, key, true); return; }
    if (requestedName == "--flat-reference-probe") { NativeReferenceProbe.Run(root, key, true, true); return; }
    if (requestedName == "--stored-reference-probe") { NativeReferenceProbe.Run(root, key, true, false, true); return; }
    if (requestedName == "--verify-shipped") { await NativeShippedPackageVerifier.Run(root, key); return; }
    if (requestedName == "--verify-cache-block") { NativeReferenceProbe.VerifyConflict(root, key); return; }
    if (requestedName == "--generate") {
        NativeFixtureGenerator.Create(Path.Combine(root, "cad")); requestedName = "DEV017-C.sldasm";
        Console.WriteLine("NATIVE_THREE_LEVEL_FIXTURE_CREATED");
    }
    string[] supplied = Directory.GetFiles(Path.Combine(root, "cad"), "*", SearchOption.AllDirectories);
    var sources = supplied.ToDictionary(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
    var hashes = supplied.ToDictionary(f => f, Hash);
    var options = Options.Create(new SolidWorksDocumentManagerOptions { LicenseKey = key });
    var factory = new CadPackageSessionFactory(options);
    var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var queue = new Queue<string>(); queue.Enqueue(Path.GetFileName(requestedName));
    using (var session = factory.OpenWorkflow(workspace, Array.Empty<string>()))
    {
        while (queue.TryDequeue(out string? name))
        {
            if (paths.ContainsKey(name)) continue;
            if (!sources.TryGetValue(name, out string? source)) throw new InvalidOperationException("Supplied fixture dependency missing: " + name);
            // A fixture staging copy must have a distinct native name. Same-name relocation can make
            // DM record contradictory identity/redirect rows before the product is even exercised.
            string copy = Path.Combine(workspace, "source__" + name); File.Copy(source, copy); paths[name] = copy;
            foreach (var reference in session.Inspect(copy).References.Where(r => r.IsVirtual != true))
                queue.Enqueue(Path.GetFileName(reference.Path));
        }
        foreach (string copy in paths.Values)
        {
            var inspection = session.Inspect(copy);
            session.Rewrite(copy, inspection.References.Where(r => r.IsVirtual != true).Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                .ToDictionary(p => p, p => paths[Path.GetFileName(p)], StringComparer.OrdinalIgnoreCase));
        }
    }
    using var nativeParser = new SolidWorksDocumentManagerService(key);
    int identity = 0;
    // Assign consistent aliases on private copies only, not the supplied CAD evidence.
    foreach (string path in paths.Values) {
        identity++;
        foreach (string alias in CadPropertyResolver.PartNumberNames) nativeParser.WriteCustomProperty(path, alias, "DEV017-" + identity);
    }
    await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
    await using var db = new PdmDbContext(new DbContextOptionsBuilder<PdmDbContext>().UseSqlite(connection).Options);
    await db.Database.EnsureCreatedAsync(); // New memory database only. No migration/configured DB connection.
    var storage = new LocalStorageService(Path.Combine(root, "vault"));
    var ids = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    var inspections = new Dictionary<string, CadPackageInspection>(StringComparer.OrdinalIgnoreCase);
    using (var session = factory.OpenWorkflow(workspace, Array.Empty<string>()))
        foreach (string path in paths.Values) inspections[path] = session.Inspect(path);
    foreach (string path in paths.Values)
    {
        var parsed = nativeParser.Parse(path, [workspace]); string number = CadPropertyResolver.Resolve(parsed, CadPropertyResolver.PartNumberNames).Value!;
        string? revision = CadPropertyResolver.Resolve(parsed, CadPropertyResolver.RevisionNames).Value;
        var doc = new PdmDocument { DocumentType = parsed.DocumentType.ToString(), FileName = Path.GetFileNameWithoutExtension(path),
            FileExtension = Path.GetExtension(path).ToLowerInvariant(), PartNumber = number, RevisionLabel = revision, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
        db.Add(doc); await db.SaveChangesAsync();
        var v = new PdmDocumentVersion { DocumentId = doc.DocumentId, VersionNo = 1, RevisionLabel = revision, OriginalFileName = Path.GetFileName(path),
            SourceFilePath = path, StorageFileId = await storage.UploadFileAsync(path, doc.DocumentType), ChecksumSha256 = Hash(path), FileSizeBytes = new FileInfo(path).Length, CreatedAt = DateTimeOffset.UtcNow };
        db.Add(v); await db.SaveChangesAsync(); doc.CurrentVersionId = v.VersionId; await db.SaveChangesAsync(); ids[path] = v.VersionId;
    }
    foreach (var item in inspections)
        foreach (var r in item.Value.References.Where(r => r.IsBom))
            db.BomOccurrences.Add(new() { ParentVersionId = ids[item.Key], ChildVersionId = r.IsVirtual == true ? null : ids[Path.GetFullPath(r.Path)],
                SourceReferencePath = r.Path, ParentConfigurationName = r.ParentConfiguration, ChildConfigurationName = r.ChildConfiguration,
                OccurrencePath = r.OccurrenceName, IsSuppressed = r.IsSuppressed == true, IsVirtual = r.IsVirtual == true,
                ReferenceStatus = r.IsVirtual == true ? "Virtual" : "Resolved" });
    await db.SaveChangesAsync(); db.ChangeTracker.Clear();
    Console.WriteLine($"NATIVE_FIXTURE_READY files={paths.Count}");
    var originalHashes = await db.DocumentVersions.AsNoTracking().ToDictionaryAsync(v => v.VersionId, v => v.ChecksumSha256);
    var originalBomRows = await db.BomOccurrences.AsNoTracking().ToArrayAsync();
    string oldBom = WorkflowTickets.BomHash(originalBomRows);
    var tickets = new WorkflowTickets(); var impacts = new DocumentImpactService(db);
    var workflow = new PackageWorkflowService(db, new CadPackageService(db, storage, factory), impacts, new CheckoutBatchService(db, new PdmRepository(db)), storage, tickets);
    var response = JsonSerializer.SerializeToElement(await workflow.PlanAsync(new(ids[paths[Path.GetFileName(requestedName)]]), CancellationToken.None), json);
    var ticket = tickets.Get(response.GetProperty("token").GetString()!);
    Console.WriteLine($"NATIVE_PREVIEW_PASS files={ticket.Files.Length}");
    var leaf = ticket.Files.First(f => f.DocumentType == "Part");
    var analysis = await impacts.AnalyzeAsync(leaf.DocumentId, CancellationToken.None);
    long[] parents = analysis.Uses.Where(u => u.IsCurrentParent && u.DocumentType == "Assembly").Select(u => u.DocumentId).Distinct().ToArray();
    if (parents.Length < 2) throw new InvalidOperationException("Fixture must include at least two assembly ancestor levels.");
    await workflow.AcquireAsync(ticket, new("NativeQC", parents.Append(leaf.DocumentId).ToArray(), parents), CancellationToken.None);
    string extracted = Path.Combine(workspace, "edit"); Directory.CreateDirectory(extracted);
    using (var zip = new ZipArchive(new MemoryStream(await workflow.DownloadAsync(ticket, CancellationToken.None)))) zip.ExtractToDirectory(extracted);
    NativeGeometryEdit.Result? geometryEdit = null;
    if (geometry) geometryEdit = NativeGeometryEdit.DoubleExtrusion(Path.Combine(extracted, leaf.FileName));
    else nativeParser.WriteCustomProperty(Path.Combine(extracted, leaf.FileName), "DEV017QC", "Native isolated metadata edit");
    using var upload = new MemoryStream();
    using (var zip = new ZipArchive(upload, ZipArchiveMode.Create, true)) foreach (string file in Directory.GetFiles(extracted)) zip.CreateEntryFromFile(file, Path.GetFileName(file));
    upload.Position = 0;
    var preview = JsonSerializer.SerializeToElement(await workflow.PrecheckAsync(ticket, upload, "原生隔離三層連動驗證", CancellationToken.None), json);
    if (!preview.GetProperty("canApply").GetBoolean()) throw new InvalidOperationException("Precheck blocked.");
    using var engineeringLogs = LoggerFactory.Create(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Warning));
    var ingest = new WorkflowIngestService(db, workflow, storage, factory, new SolidWorksDocumentManagerServiceFactory(options),
        new SolidWorksEngineeringValidator(engineeringLogs.CreateLogger<SolidWorksEngineeringValidator>()));
    WorkflowOutcome[] outcomes;
    try { outcomes = await ingest.ApplyAsync(ticket, preview.GetProperty("reviewId").GetGuid(), CancellationToken.None); }
    catch (Exception failed) {
        db.ChangeTracker.Clear();
        var retained = await db.DocumentVersions.AsNoTracking().ToArrayAsync();
        isolatedFailureRestored = retained.Length == originalHashes.Count &&
            retained.All(v => originalHashes.TryGetValue(v.VersionId, out string? expected) && v.ChecksumSha256 == expected &&
                Hash(storage.GetPackageSourcePath(v.StorageFileId)) == expected) &&
            WorkflowTickets.BomHash(await db.BomOccurrences.AsNoTracking().ToArrayAsync()) == oldBom &&
            Directory.GetFiles(Path.Combine(root, "vault"), "*", SearchOption.AllDirectories).Length == originalHashes.Count;
        if (isolatedFailureRestored != true) throw new InvalidOperationException("Isolated failure did not preserve versions, BOM or stored source files.", failed);
        throw;
    }
    db.ChangeTracker.Clear();
    long[] selectedIds = parents.Append(leaf.DocumentId).ToArray();
    if (!outcomes.Where(o => o.Outcome == "CreatedVersion").Select(o => o.DocumentId).ToHashSet().SetEquals(selectedIds) ||
        outcomes.Any(o => o.VersionNo != 2)) throw new InvalidOperationException("Every selected native level must create exactly Ver.2.");
    var currentDocuments = await db.Documents.AsNoTracking().ToArrayAsync();
    foreach (var outcome in outcomes)
        if (currentDocuments.Single(d => d.DocumentId == outcome.DocumentId) is var current &&
            (current.CurrentVersionId != outcome.VersionId || current.CheckedOutBy != null))
            throw new InvalidOperationException("Current version/lock does not match the committed result.");
    var newBom = await db.BomOccurrences.AsNoTracking().Where(b => !originalHashes.Keys.Contains(b.ParentVersionId)).ToArrayAsync();
    if (newBom.Length != originalBomRows.Length) throw new InvalidOperationException("Native roll-up BOM cardinality changed.");
    foreach (var row in originalBomRows) {
        long parentDocumentId = ticket.Files.Single(f => f.VersionId == row.ParentVersionId).DocumentId;
        long childDocumentId = ticket.Files.Single(f => f.VersionId == row.ChildVersionId).DocumentId;
        long expectedParent = outcomes.Single(o => o.DocumentId == parentDocumentId).VersionId;
        long expectedChild = outcomes.Single(o => o.DocumentId == childDocumentId).VersionId;
        if (!newBom.Any(b => b.ParentVersionId == expectedParent && b.ChildVersionId == expectedChild &&
            b.ParentConfigurationName == row.ParentConfigurationName && b.ChildConfigurationName == row.ChildConfigurationName))
            throw new InvalidOperationException("New native parent does not link to the new child version.");
    }
    var repeated = await ingest.ApplyAsync(ticket, preview.GetProperty("reviewId").GetGuid(), CancellationToken.None);
    if (!outcomes.SequenceEqual(repeated) || await db.DocumentVersions.CountAsync() != originalHashes.Count * 2)
        throw new InvalidOperationException("Retry created additional versions.");
    long rootCurrent = outcomes.Single(o => o.DocumentId == ticket.RootDocumentId).VersionId;
    byte[] roundTrip = await new CadPackageService(db, storage, factory).BuildAsync(rootCurrent);
    await File.WriteAllBytesAsync(Path.Combine(root, "native-roundtrip.zip"), roundTrip);
    double? persistedVolumeCubicMetres = null;
    if (geometryEdit != null) {
        string measured = Path.Combine(workspace, "roundtrip-geometry");
        using (var zip = new ZipArchive(new MemoryStream(roundTrip))) zip.ExtractToDirectory(measured);
        var shutdown = System.Diagnostics.Stopwatch.StartNew();
        while (System.Diagnostics.Process.GetProcessesByName("SLDWORKS").Length != 0) {
            if (shutdown.Elapsed > TimeSpan.FromSeconds(15)) throw new InvalidOperationException("SW has not exited; no geometry re-open started.");
            await Task.Delay(200);
        }
        persistedVolumeCubicMetres = NativeGeometryEdit.ReadVolume(Directory.GetFiles(measured, "*.sldprt").Single());
        if (Math.Abs(persistedVolumeCubicMetres.Value / geometryEdit.AfterVolumeCubicMetres - 1) > 1e-6)
            throw new InvalidOperationException("Round-trip delivered part lost its edited geometry.");
    }
    using (var zip = new ZipArchive(new MemoryStream(roundTrip)))
        if (zip.Entries.Count(e => e.Name.EndsWith(".sldasm", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase)) != paths.Count)
            throw new InvalidOperationException("Committed native package round-trip is incomplete.");
    var originals = await db.DocumentVersions.AsNoTracking().Where(v => originalHashes.Keys.Contains(v.VersionId)).ToArrayAsync();
    if (originals.Any(v => v.ChecksumSha256 != originalHashes[v.VersionId] || Hash(storage.GetPackageSourcePath(v.StorageFileId)) != v.ChecksumSha256)) throw new InvalidOperationException("Original changed.");
    if (WorkflowTickets.BomHash(await db.BomOccurrences.AsNoTracking().Where(b => originalHashes.Keys.Contains(b.ParentVersionId)).ToArrayAsync()) != oldBom) throw new InvalidOperationException("History changed.");
    foreach (var pair in hashes) if (Hash(pair.Key) != pair.Value) throw new InvalidOperationException("Supplied source changed.");
    await File.WriteAllTextAsync(Path.Combine(root, "native-workflow-result.json"), JsonSerializer.Serialize(new {
        passed = true, nativeCad = true, fullSolidWorksRebuild = true, ancestorCount = parents.Length, fileCount = paths.Count,
        createdVersions = outcomes.Count(o => o.Outcome == "CreatedVersion"), historyUnchanged = true, originalFilesUnchanged = true,
        newVersionLinksVerified = true, currentPointersAndLocksVerified = true, retryIdempotent = true, roundTripPackageVerified = true,
        geometryEdit, persistedVolumeCubicMetres,
        versionChain = currentDocuments.Select(d => new { fileName = d.FileName + d.FileExtension, versionId = d.CurrentVersionId, versionNo = 2 }),
        separatePhysicalWorkstation = false
    }, json));
    Console.WriteLine("NATIVE_WORKFLOW_PASS");
}
catch (Exception error)
{
    string code = error is PdmWorkflowException workflow ? workflow.Code : error is PackageBuildException package ? package.Code : error.GetType().Name;
    await File.WriteAllTextAsync(Path.Combine(root, "native-workflow-result.json"), JsonSerializer.Serialize(new { passed = false, code,
        detail = error is PdmWorkflowException or PackageBuildException ? error.Message : "原生隔離驗證未通過，需檢查受控樣本與驗證器。",
        fixtureStage = NativeFixtureGenerator.LastStage, isolatedFailureRestored, nativeReferenceEvidence = error.Data["NativeReferenceEvidence"],
        diagnostic = error.ToString().Replace(key, "[REDACTED_KEY]", StringComparison.Ordinal), nativeCad = true }, json));
    Console.WriteLine("NATIVE_WORKFLOW_BLOCKED " + code); Environment.ExitCode = 1;
    if (error is PackageBuildException failed) Console.WriteLine(JsonSerializer.Serialize(failed.Issues));
}
finally {
    // A timed-out native worker may still own these files. Never remove its live workspace.
    if (System.Diagnostics.Process.GetProcessesByName("SLDWORKS").Length == 0) Directory.Delete(workspace, true);
    else Console.WriteLine("NATIVE_PRIVATE_WORKSPACE_RETAINED");
} // Exact newly created GUID workspace only.
static string Hash(string path) { using var input = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant(); }
