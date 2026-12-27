using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace SWPdm.ContractTests;

public sealed partial class PackageTests
{
    // Document 2 already belongs to User; document 3 starts without a lock.
    [Theory]
    [InlineData(1, false, false)] // root only supplies context
    [InlineData(1, true, false)]  // root lock belongs to an earlier batch
    [InlineData(2, false, true)]  // all locks reused: explicit no-op
    public async Task SelectiveRestoreUsesOnlyNewLocks(long root, bool carryRoot, bool onlyReused)
    {
        await using var h = await Fixture();
        Guid? earlier = null;
        if (carryRoot)
        {
            var first = await WorkflowLock(h, (await WorkflowPlan(h, root)).GetProperty("token").GetString()!, [root]);
            earlier = first.GetProperty("batchId").GetGuid();
        }
        var plan = await WorkflowPlan(h, root);
        var acquired = await WorkflowLock(h, plan.GetProperty("token").GetString()!,
            onlyReused ? [root] : carryRoot ? [root, 3] : [2, 3]);
        var batch = acquired.GetProperty("batchId").GetGuid();
        string path = $"/api/documents/{root}/undo-checkout";
        var body = new { actor = "User", includeBatch = true, batchId = batch };
        string before = await Snapshot(h);
        Assert.Equal(HttpStatusCode.NotFound, (await h.Client.PostAsJsonAsync("/api/documents/4/undo-checkout", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.PostAsJsonAsync(path, new { actor = "Other", includeBatch = true, batchId = batch })).StatusCode);
        Assert.Equal(before, await Snapshot(h));
        var preview = await h.Client.GetFromJsonAsync<JsonElement>($"{path}-preview?actor=User&includeBatch=true&batchId={batch}");
        Assert.False(preview.GetProperty("rootLockAcquired").GetBoolean());
        var batches = await h.Client.GetFromJsonAsync<JsonElement[]>($"/api/documents/{root}/checkout-batches?actor=User");
        var listed = Assert.Single(batches!, b => b.GetProperty("batchId").GetGuid() == batch);
        Assert.False(listed.GetProperty("rootLockAcquired").GetBoolean());
        Assert.Equal(onlyReused ? 0 : 1, listed.GetProperty("acquiredCount").GetInt32());
        if (earlier.HasValue)
            Assert.True(Assert.Single(batches!, b => b.GetProperty("batchId").GetGuid() == earlier).GetProperty("rootLockAcquired").GetBoolean());
        long[] expected = onlyReused ? [] : [3L];
        Assert.Equal(expected, preview.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("documentId").GetInt64()));
        Assert.Equal(!onlyReused, preview.GetProperty("canRestore").GetBoolean());
        Assert.Equal(before, await Snapshot(h));
        var response = await h.Client.PostAsJsonAsync(path, body);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expected, result.GetProperty("restoredDocumentIds").EnumerateArray().Select(i => i.GetInt64()));
        await h.WithDb(async db => {
            Assert.Equal(h.LockTime, (await db.Documents.FindAsync(2L))!.CheckedOutAt);
            Assert.Null((await db.Documents.FindAsync(3L))!.CheckedOutAt);
            Assert.Equal(carryRoot ? "User" : null, (await db.Documents.FindAsync(1L))!.CheckedOutBy);
        });
        response = await h.Client.PostAsJsonAsync(path, body);
        response.EnsureSuccessStatusCode();
        Assert.Equal(0, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("restoredCount").GetInt32());
        if (earlier.HasValue)
        {
            response = await h.Client.PostAsJsonAsync(path, new { actor = "User", includeBatch = true, batchId = earlier });
            response.EnsureSuccessStatusCode();
            Assert.Equal(1, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("restoredCount").GetInt32());
        }
    }

    [Fact]
    public async Task SelectiveRestoreRejectsUnexpectedRootItemInChildOnlyBatch()
    {
        await using var h = await Fixture();
        var rootBatch = (await WorkflowLock(h, (await WorkflowPlan(h, 1)).GetProperty("token").GetString()!, [1])).GetProperty("batchId").GetGuid();
        var childBatch = (await WorkflowLock(h, (await WorkflowPlan(h, 1)).GetProperty("token").GetString()!, [3])).GetProperty("batchId").GetGuid();
        await h.WithDb(async db => {
            var root = await db.CheckoutBatchItems.AsNoTracking().SingleAsync(i => i.BatchId == rootBatch && i.DocumentId == 1);
            db.CheckoutBatchItems.Add(new() { BatchId = childBatch, DocumentId = root.DocumentId, VersionId = root.VersionId, LockTime = root.LockTime });
            await db.SaveChangesAsync();
        });
        string before = await Snapshot(h);
        Assert.Equal(HttpStatusCode.Conflict, (await h.Client.GetAsync($"/api/documents/1/undo-checkout-preview?actor=User&includeBatch=true&batchId={childBatch}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await h.Client.PostAsJsonAsync("/api/documents/1/undo-checkout", new { actor = "User", includeBatch = true, batchId = childBatch })).StatusCode);
        Assert.Equal(before, await Snapshot(h));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SelectiveRestoreStillRejectsMissingRequiredRoot(bool workflow)
    {
        await using var h = await Fixture();
        var batch = workflow
            ? (await WorkflowLock(h, (await WorkflowPlan(h, 1)).GetProperty("token").GetString()!, [1, 3])).GetProperty("batchId").GetGuid()
            : (await (await h.Client.PostAsJsonAsync("/api/documents/1/checkout?forceIncludeRelations=true", new { checkOutBy = "User" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("batchId").GetGuid();
        await h.WithDb(async db => { Assert.Equal(1, await db.CheckoutBatchItems.Where(i => i.BatchId == batch && i.DocumentId == 1).ExecuteDeleteAsync()); });
        string before = await Snapshot(h);
        Assert.Equal(HttpStatusCode.Conflict, (await h.Client.GetAsync($"/api/documents/1/undo-checkout-preview?actor=User&includeBatch=true&batchId={batch}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await h.Client.PostAsJsonAsync("/api/documents/1/undo-checkout", new { actor = "User", includeBatch = true, batchId = batch })).StatusCode);
        Assert.Equal(before, await Snapshot(h));
    }
}
