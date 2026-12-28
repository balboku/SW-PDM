using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SWPdm.Api.Configuration;
using SWPdm.Api.Services;
using SWPdm.Sample.Services;
using Xunit;

namespace SWPdm.ContractTests;

internal sealed class FakeEngineeringValidator : IEngineeringValidator
{
    public bool Fail;
    public int Calls;
    public byte[]? Preview;
    public Task<IReadOnlyDictionary<string, byte[]>> ValidateAsync(string workspace, IReadOnlyList<string> files,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> referenceBindings, CancellationToken ct) {
        Calls++; Assert.All(files, f => Assert.StartsWith(workspace, f));
        Assert.All(files, f => Assert.True(referenceBindings.ContainsKey(f)));
        Assert.All(referenceBindings.Values.SelectMany(b => b.Values), target => Assert.StartsWith(workspace, target));
        if (Fail) throw WorkflowTickets.Error("ENGINEERING_VALIDATION_FAILED", "合成測試故障：未通過工程重建。");
        return Task.FromResult<IReadOnlyDictionary<string, byte[]>>(Preview == null
            ? new Dictionary<string, byte[]>() : files.ToDictionary(f => f, _ => Preview));
    }
}

public sealed partial class PackageTests
{
    [Fact]
    public async Task WorkflowStoresNewDrawingPreviewWithoutChangingOldVersion()
    {
        await using var h = await Fixture();
        const string oldUrl = "/api/versions/4/thumbnail";
        Assert.Equal(HttpStatusCode.NotFound, (await h.Client.GetAsync("/api/versions/99999/thumbnail")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await h.Client.GetAsync(oldUrl)).StatusCode);
        var plan = await WorkflowPlan(h, 4);
        string token = plan.GetProperty("token").GetString()!;
        await WorkflowLock(h, token, [4]);
        SetWorkflowParser(h, plan);
        const string drawing = "v4__drawing.slddrw";
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        h.Parser.Files[drawing] = h.Parser.Files[drawing] with { ThumbnailData = [1, 2, 3] };
        h.Engineering.Preview = png;
        var review = await WorkflowCheck(h, token, await WorkflowEdit(await WorkflowDownload(h, token), drawing));
        await WorkflowApply(h, token, review);
        await h.WithDb(async db => {
            var current = await db.DocumentVersions.SingleAsync(v => v.DocumentId == 4 && v.VersionNo == 2);
            Assert.NotNull(current.ThumbnailStorageId);
            Assert.Null((await db.DocumentVersions.FindAsync(4L))!.ThumbnailStorageId);
            string url = $"/api/versions/{current.VersionId}/thumbnail";
            using var response = await h.Client.GetAsync(url);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(png, await response.Content.ReadAsByteArrayAsync());
            File.Delete(Path.Combine(h.Vault, current.ThumbnailStorageId!));
            Assert.Equal(HttpStatusCode.NoContent, (await h.Client.GetAsync(url)).StatusCode);
        });
    }

    [Fact]
    public async Task WorkflowNativeCacheConflictAtApplyPreservesSelectedVersionsAndHistory()
    {
        await using var h = await Fixture(); var plan = await WorkflowPlan(h, 4); string token = plan.GetProperty("token").GetString()!;
        await WorkflowLock(h, token, [4]); SetWorkflowParser(h, plan);
        string drawing = plan.GetProperty("files").EnumerateArray().Single(r => r.GetProperty("file").GetProperty("documentId").GetInt64() == 4)
            .GetProperty("file").GetProperty("fileName").GetString()!;
        var review = await WorkflowCheck(h, token, await WorkflowEdit(await WorkflowDownload(h, token), drawing));
        string before = await Snapshot(h); h.PackageCad.Fault = "cacheConflict";
        var response = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/apply", new { reviewId = review.GetProperty("reviewId").GetString() });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("WORKFLOW_NATIVE_CACHE_CONFLICT", problem.GetProperty("code").GetString());
        Assert.DoesNotContain("C:\\", problem.GetProperty("detail").GetString());
        Assert.Equal(before, await Snapshot(h));
    }

    [Fact]
    public async Task WorkflowAdditionalPreviewRecomputesNewDependenciesAndProvidesVersionChoices()
    {
        await using var h = await Fixture(); await SubassemblyVersions(h);
        var response = await h.Client.PostAsJsonAsync("/api/workflows/preview", new { rootVersionId = 1, versionOverrides = new[] { "2:5" } });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var preview = await response.Content.ReadFromJsonAsync<JsonElement>();
        var files = preview.GetProperty("files").EnumerateArray().ToArray();
        Assert.Equal(new long[] { 1, 5, 6 }, files.Select(r => r.GetProperty("file").GetProperty("versionId").GetInt64()).Order());
        Assert.All(files, row => Assert.NotEmpty(row.GetProperty("versions").EnumerateArray()));
    }

    [Fact]
    public async Task WorkflowAdditionalSnapshotRejectsBomChangeEvenWhenVersionUnchanged()
    {
        await using var h = await Fixture(); var preview = await WorkflowPlan(h, 1); string token = preview.GetProperty("token").GetString()!;
        await h.WithDb(async db => { (await db.BomOccurrences.FirstAsync(b => b.ParentVersionId == 1)).IsSuppressed = true; await db.SaveChangesAsync(); });
        var result = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/download", new { });
        Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        Assert.Equal("WORKFLOW_STALE", (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task WorkflowAdditionalResumeRetainsExactSelectionAndBatchWithoutAcquiringLocksAgain()
    {
        await using var h = await Fixture(); var preview = await WorkflowPlan(h, 4); string token = preview.GetProperty("token").GetString()!;
        var acquired = await WorkflowLock(h, token, [4]); string before = await Snapshot(h);
        var resumed = await h.Client.GetFromJsonAsync<JsonElement>($"/api/workflows/{token}");
        Assert.Equal(acquired.GetProperty("batchId").GetString(), resumed.GetProperty("batchId").GetString());
        Assert.Equal(new long[] { 4 }, resumed.GetProperty("selected").EnumerateArray().Select(v => v.GetInt64()));
        Assert.Equal(before, await Snapshot(h));
    }

    [Fact]
    public async Task WorkflowAdditionalUnselectedOtherOwnersDoNotBlockAndForgedSelectionCannotExpandScope()
    {
        await using var h = await Fixture();
        await h.WithDb(async db => { (await db.Documents.FindAsync(2L))!.CheckedOutBy = "Other"; await db.SaveChangesAsync(); });
        var preview = await WorkflowPlan(h, 4); string token = preview.GetProperty("token").GetString()!;
        string before = await Snapshot(h);
        var invalid = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/checkout", new { actor = "User", documentIds = new[] { 4, 999 } });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode); Assert.Equal(before, await Snapshot(h));
        var acquired = await WorkflowLock(h, token, [4]); Assert.Equal(1, acquired.GetProperty("acquiredCount").GetInt32());
        await h.WithDb(async db => Assert.Equal("Other", (await db.Documents.FindAsync(2L))!.CheckedOutBy));
    }

    [Fact]
    public async Task WorkflowAdditionalUnknownTicketAndUnconfirmedParentFailClosed()
    {
        await using var h = await Fixture(); string before = await Snapshot(h);
        Assert.Equal(HttpStatusCode.Conflict, (await h.Client.GetAsync("/api/workflows/" + new string('0', 64))).StatusCode);
        var invalid = await h.Client.PostAsJsonAsync("/api/workflows/preview", new { rootVersionId = 1, parentDocumentIds = new[] { 999 } });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode); Assert.Equal(before, await Snapshot(h));
    }

    [Fact]
    public async Task WorkflowImpactFindsCurrentParentUsingOldChildAndSeparatesHistory()
    {
        await using var h = await Fixture();
        await Add(h, 2, 5, "a/new.sldprt", SolidWorksDocumentKind.Part, []);
        var impact = await h.Client.GetFromJsonAsync<JsonElement>("/api/documents/2/impact");
        var uses = impact.GetProperty("uses").EnumerateArray().ToArray();
        Assert.Contains(uses, u => u.GetProperty("documentId").GetInt64() == 1 && u.GetProperty("isCurrentParent").GetBoolean() && u.GetProperty("referencesOlderVersion").GetBoolean());
        Assert.Contains(uses, u => u.GetProperty("documentId").GetInt64() == 4);
    }

    [Fact]
    public async Task WorkflowPreviewDownloadIdenticalAndNativeSourceChangesBlock()
    {
        await using var h = await Fixture(); string before = await Snapshot(h);
        var plan = await WorkflowPlan(h, 4); string token = plan.GetProperty("token").GetString()!;
        byte[] first = await WorkflowDownload(h, token), second = await WorkflowDownload(h, token);
        using (var zip = new ZipArchive(new MemoryStream(first), ZipArchiveMode.Read))
        {
            var entry = Assert.Single(zip.Entries, e => e.FullName == "baseline.json");
            using var baseline = await JsonDocument.ParseAsync(entry.Open());
            Assert.Equal(token, baseline.RootElement.GetProperty("token").GetString());
            Assert.Equal(plan.GetProperty("expiresAt").GetDateTimeOffset(), baseline.RootElement.GetProperty("expiresAt").GetDateTimeOffset());
            var files = (await Manifest(zip)).GetProperty("files");
            Assert.Equal(plan.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("file").GetRawText()),
                files.EnumerateArray().Select(f => f.GetRawText()));
        }
        Assert.Equal(first, second); Assert.Equal(4, plan.GetProperty("files").GetArrayLength());
        Assert.Equal(before, await Snapshot(h));
        await h.WithDb(async db => { var v = await db.DocumentVersions.FindAsync(2L); await File.AppendAllTextAsync(Path.Combine(h.Vault, v!.StorageFileId), "changed"); });
        var bad = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/download", new { });
        Assert.Equal(HttpStatusCode.Conflict, bad.StatusCode);
    }

    [Fact]
    public async Task WorkflowDrawingOnlyLocksDrawingAndDoesNotVersionModels()
    {
        await using var h = await Fixture();
        var plan = await WorkflowPlan(h, 4); string token = plan.GetProperty("token").GetString()!;
        await WorkflowLock(h, token, [4]);
        await h.WithDb(async db => { Assert.Null((await db.Documents.FindAsync(1L))!.CheckedOutBy); Assert.Equal("User", (await db.Documents.FindAsync(2L))!.CheckedOutBy); Assert.Null((await db.Documents.FindAsync(3L))!.CheckedOutBy); });
        byte[] uploaded = await WorkflowEdit(await WorkflowDownload(h, token), "v4__drawing.slddrw");
        SetWorkflowParser(h, plan);
        var review = await WorkflowCheck(h, token, uploaded);
        Assert.True(review.GetProperty("canApply").GetBoolean()); Assert.Equal(1, review.GetProperty("updateCount").GetInt32());
        var applied = await WorkflowApply(h, token, review);
        Assert.Single(applied.GetProperty("files").EnumerateArray(), f => f.GetProperty("outcome").GetString() == "CreatedVersion");
        await h.WithDb(async db => { Assert.Equal(1, (await db.Documents.FindAsync(1L))!.CurrentVersionId); Assert.Equal(3, (await db.Documents.FindAsync(3L))!.CurrentVersionId); Assert.Equal(5, await db.DocumentVersions.CountAsync()); Assert.Equal("User", (await db.Documents.FindAsync(2L))!.CheckedOutBy); });
        Assert.Equal(1, h.Engineering.Calls);
        // A newly committed drawing must still be consumable by the strict complete-package engine.
        long currentDrawing = applied.GetProperty("files").EnumerateArray().Single(f => f.GetProperty("documentId").GetInt64() == 4).GetProperty("versionId").GetInt64();
        var roundTrip = await h.Client.GetAsync($"/api/assemblies/{currentDrawing}/download-zip");
        Assert.True(roundTrip.IsSuccessStatusCode, await roundTrip.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("unauthorized")]
    [InlineData("missing")]
    [InlineData("tampered")]
    [InlineData("traversal")]
    [InlineData("duplicate")]
    public async Task WorkflowUnselectedChangesMissingOrUntrustedZipNeverWrite(string fault)
    {
        await using var h = await Fixture(); var plan = await WorkflowPlan(h, 4); string token = plan.GetProperty("token").GetString()!;
        await WorkflowLock(h, token, [4]); string before = await Snapshot(h);
        byte[] upload = await WorkflowEdit(await WorkflowDownload(h, token), "v3__same.sldprt", fault);
        var response = await WorkflowCheckResponse(h, token, upload);
        if (fault is "unauthorized" or "missing") {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); var review = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(review.GetProperty("canApply").GetBoolean());
            var applied = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/apply", new { reviewId = review.GetProperty("reviewId").GetString() });
            Assert.Equal(HttpStatusCode.Conflict, applied.StatusCode);
        } else Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(before, await Snapshot(h)); Assert.Equal(0, h.Engineering.Calls);
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("time")]
    [InlineData("version")]
    [InlineData("lifecycle")]
    [InlineData("engineering")]
    public async Task WorkflowPreviewToApplyRacesAndEngineeringFailuresKeepHistory(string fault)
    {
        await using var h = await Fixture(); var plan = await WorkflowPlan(h, 4); string token = plan.GetProperty("token").GetString()!;
        await WorkflowLock(h, token, [4]); SetWorkflowParser(h, plan);
        var review = await WorkflowCheck(h, token, await WorkflowEdit(await WorkflowDownload(h, token), "v4__drawing.slddrw"));
        await h.WithDb(async db => {
            var d = await db.Documents.FindAsync(4L);
            if (fault == "owner") d!.CheckedOutBy = "Other";
            if (fault == "time") d!.CheckedOutAt = d.CheckedOutAt!.Value.AddSeconds(1);
            if (fault == "version") d!.CurrentVersionId = null;
            if (fault == "lifecycle") (await db.DocumentVersions.FindAsync(4L))!.LifecycleState = "Released";
            await db.SaveChangesAsync();
        });
        h.Engineering.Fail = fault == "engineering"; string before = await Snapshot(h);
        var response = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/apply", new { reviewId = review.GetProperty("reviewId").GetString() });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode); Assert.Equal(before, await Snapshot(h));
    }

    [Fact]
    public async Task WorkflowThreeLevelsRollUpAtomicallyAndRetryDoesNotDuplicate()
    {
        await using var h = await WorkflowThreeLevels();
        var plan = await WorkflowPlan(h, 1); string token = plan.GetProperty("token").GetString()!;
        await WorkflowLock(h, token, [1, 2, 3], [1, 2]); SetWorkflowParser(h, plan);
        var review = await WorkflowCheck(h, token, await WorkflowEdit(await WorkflowDownload(h, token), "v3__same.sldprt"));
        Assert.Equal(3, review.GetProperty("updateCount").GetInt32());
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => WorkflowApply(h, token, review)));
        Assert.All(results, r => Assert.Equal(3, r.GetProperty("files").EnumerateArray().Count(f => f.GetProperty("outcome").GetString() == "CreatedVersion")));
        await h.WithDb(async db => {
            Assert.Equal(7, await db.DocumentVersions.CountAsync());
            var c = (await db.Documents.FindAsync(1L))!.CurrentVersionId; var b = (await db.Documents.FindAsync(2L))!.CurrentVersionId; var a = (await db.Documents.FindAsync(3L))!.CurrentVersionId;
            Assert.Equal(b, (await db.BomOccurrences.SingleAsync(r => r.ParentVersionId == c)).ChildVersionId);
            Assert.Equal(a, (await db.BomOccurrences.SingleAsync(r => r.ParentVersionId == b)).ChildVersionId);
            Assert.Equal(2, (await db.BomOccurrences.SingleAsync(r => r.ParentVersionId == 1)).ChildVersionId);
            Assert.Equal(3, (await db.BomOccurrences.SingleAsync(r => r.ParentVersionId == 2)).ChildVersionId);
            Assert.Equal(4, (await db.Documents.FindAsync(4L))!.CurrentVersionId);
        });
        Assert.Equal(1, h.Engineering.Calls);
        long currentRoot = results[0].GetProperty("files").EnumerateArray().Single(f => f.GetProperty("documentId").GetInt64() == 1).GetProperty("versionId").GetInt64();
        var roundTrip = await h.Client.GetAsync($"/api/assemblies/{currentRoot}/download-zip");
        Assert.True(roundTrip.IsSuccessStatusCode, await roundTrip.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task WorkflowLateParserFailureRollsBackEntireSetAndOnlyNewFiles()
    {
        await using var h = await WorkflowThreeLevels(); var plan = await WorkflowPlan(h, 1); string token = plan.GetProperty("token").GetString()!;
        await WorkflowLock(h, token, [1, 2, 3], [1, 2]); SetWorkflowParser(h, plan); h.Parser.Failures.Add("v1__root.sldasm");
        var review = await WorkflowCheck(h, token, await WorkflowEdit(await WorkflowDownload(h, token), "v3__same.sldprt")); string before = await Snapshot(h);
        var response = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/apply", new { reviewId = review.GetProperty("reviewId").GetString() });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode); Assert.Equal(before, await Snapshot(h));
    }

    [Fact]
    public async Task WorkflowChangedLockAfterSelectiveBatchIsNotRestored()
    {
        await using var h = await Fixture(); var plan = await WorkflowPlan(h, 4); string token = plan.GetProperty("token").GetString()!;
        var locked = await WorkflowLock(h, token, [4, 3]);
        await h.WithDb(async db => { (await db.Documents.FindAsync(3L))!.CheckedOutAt = h.LockTime.AddDays(1); await db.SaveChangesAsync(); });
        var response = await h.Client.PostAsJsonAsync("/api/documents/4/undo-checkout", new { actor = "User", includeBatch = true, batchId = locked.GetProperty("batchId").GetString() });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await h.WithDb(async db => { Assert.Null((await db.Documents.FindAsync(4L))!.CheckedOutBy); Assert.Equal("User", (await db.Documents.FindAsync(3L))!.CheckedOutBy); });
    }

    private static async Task<ContractHost> WorkflowThreeLevels()
    {
        var h = await Fixture(); string sub = Source(h, "sub.sldasm");
        await h.WithDb(async db => {
            await db.BomOccurrences.Where(b => b.ParentVersionId == 1).ExecuteDeleteAsync();
            var d = await db.Documents.FindAsync(2L); d!.DocumentType = "Assembly"; d.FileExtension = ".sldasm";
            var v = await db.DocumentVersions.FindAsync(2L); v!.OriginalFileName = "sub.sldasm"; v.SourceFilePath = sub; await db.SaveChangesAsync();
        });
        await SetCad(h, 1, SolidWorksDocumentKind.Assembly, [Ref(sub)]);
        await SetCad(h, 2, SolidWorksDocumentKind.Assembly, [Ref(Source(h, "b/same.sldprt"))]);
        await Link(h, 1, 2, sub); await Link(h, 2, 3, Source(h, "b/same.sldprt")); return h;
    }
    private static async Task<JsonElement> WorkflowPlan(ContractHost h, long root)
    {
        await h.WithDb(async db => {
            // Fixture explicitly seeds IDs; PostgreSQL identities do not automatically advance like SQLite ROWID.
            // ContractHost guards this as a new GUID database on the private 55433 cluster only.
            if (db.Database.IsNpgsql()) await db.Database.ExecuteSqlRawAsync("SELECT setval(pg_get_serial_sequence('pdm_document_versions','version_id'), COALESCE(MAX(version_id),1), MAX(version_id) IS NOT NULL) FROM pdm_document_versions");
        });
        var response = await h.Client.PostAsJsonAsync("/api/workflows/preview", new { rootVersionId = root });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync()); return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<byte[]> WorkflowDownload(ContractHost h, string token) {
        var response = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/download", new { });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync()); return await response.Content.ReadAsByteArrayAsync();
    }
    private static async Task<JsonElement> WorkflowLock(ContractHost h, string token, long[] selected, long[]? automatic = null) {
        var response = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/checkout", new { actor = "User", documentIds = selected, autoParentDocumentIds = automatic ?? [] });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync()); return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<JsonElement> WorkflowApply(ContractHost h, string token, JsonElement review) {
        var response = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/apply", new { reviewId = review.GetProperty("reviewId").GetString() });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync()); return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<JsonElement> WorkflowCheck(ContractHost h, string token, byte[] bytes) {
        var response = await WorkflowCheckResponse(h, token, bytes); Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static Task<HttpResponseMessage> WorkflowCheckResponse(ContractHost h, string token, byte[] bytes) {
        var form = new MultipartFormDataContent(); form.Add(new ByteArrayContent(bytes), "file", "work.zip"); form.Add(new StringContent("isolated workflow verification"), "reason");
        return h.Client.PostAsync($"/api/workflows/{token}/precheck", form);
    }
    private static async Task<byte[]> WorkflowEdit(byte[] bytes, string name, string fault = "") {
        using var result = new MemoryStream(); await result.WriteAsync(bytes); result.Position = 0;
        using (var zip = new ZipArchive(result, ZipArchiveMode.Update, true)) {
            if (fault == "missing") zip.GetEntry(name)!.Delete();
            else if (fault == "tampered") { zip.GetEntry("baseline.json")!.Delete(); await using var s = zip.CreateEntry("baseline.json").Open(); await JsonSerializer.SerializeAsync(s, new { token = new string('0', 64) }); }
            else if (fault == "traversal") { await using var s = zip.CreateEntry("../escape.sldprt").Open(); await s.WriteAsync(new byte[] { 1 }); }
            else if (fault == "duplicate") { await using var s = zip.CreateEntry(name).Open(); await s.WriteAsync(new byte[] { 1 }); }
            else { var entry = zip.GetEntry(name)!; string text; using (var reader = new StreamReader(entry.Open())) text = await reader.ReadToEndAsync(); entry.Delete(); await using var s = zip.CreateEntry(name).Open(); await using var writer = new StreamWriter(s); await writer.WriteAsync(text + " \n"); }
        }
        return result.ToArray();
    }
    private static void SetWorkflowParser(ContractHost h, JsonElement plan) {
        foreach (var row in plan.GetProperty("files").EnumerateArray()) {
            var file = row.GetProperty("file"); string name = file.GetProperty("fileName").GetString()!;
            h.Parser.Files[name] = new(name, Enum.Parse<SolidWorksDocumentKind>(file.GetProperty("documentType").GetString()!),
                new Dictionary<string, SolidWorksCustomProperty> { ["PartNumber"] = new("PartNumber", row.GetProperty("partNumber").GetString()!, "Text") },
                new Dictionary<string, IReadOnlyDictionary<string, SolidWorksCustomProperty>>(), [], null);
        }
    }
}
