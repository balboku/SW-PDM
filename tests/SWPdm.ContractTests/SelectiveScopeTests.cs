using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace SWPdm.ContractTests;

public sealed partial class PackageTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditingOneOfTwoSameNamedPartsPreservesSiblingLockAndUnselectedDrawing(bool rollUp)
    {
        await using var h = await Fixture();
        await h.WithDb(async db => {
            (await db.Documents.FindAsync(2L))!.CheckedOutBy = "Other";
            await db.SaveChangesAsync();
        });
        var plan = await WorkflowPlan(h, 4);
        string token = plan.GetProperty("token").GetString()!;
        await WorkflowLock(h, token, rollUp ? [1, 3] : [3], rollUp ? [1] : []);
        SetWorkflowParser(h, plan);
        await h.WithDb(async db => {
            var locked = await db.Documents.Where(d => d.CheckedOutBy == "User")
                .OrderBy(d => d.DocumentId).Select(d => d.DocumentId).ToArrayAsync();
            Assert.Equal(rollUp ? new long[] { 1, 3 } : new long[] { 3 }, locked);
        });

        var zip = await WorkflowEdit(await WorkflowDownload(h, token), "v3__same.sldprt");
        var review = await WorkflowCheck(h, token, zip);
        Assert.True(review.GetProperty("canApply").GetBoolean());
        Assert.Equal(rollUp ? 2 : 1, review.GetProperty("updateCount").GetInt32());
        await WorkflowApply(h, token, review);

        await h.WithDb(async db => {
            var docs = await db.Documents.ToDictionaryAsync(d => d.DocumentId);
            Assert.Equal(rollUp ? 6 : 5, await db.DocumentVersions.CountAsync());
            Assert.Equal(2L, docs[2].CurrentVersionId);
            Assert.Equal("Other", docs[2].CheckedOutBy);
            Assert.Equal(h.LockTime, docs[2].CheckedOutAt);
            Assert.Equal(4L, docs[4].CurrentVersionId);
            Assert.Null(docs[4].CheckedOutBy);
            Assert.Null(docs[1].CheckedOutBy);
            Assert.Null(docs[3].CheckedOutBy);
            var part = await db.DocumentVersions.SingleAsync(v => v.DocumentId == 3 && v.VersionNo == 2);
            Assert.Equal(part.VersionId, docs[3].CurrentVersionId);
            Assert.Equal(1L, (await db.BomOccurrences.SingleAsync(b => b.ParentVersionId == 4)).ChildVersionId);
            var original = await db.BomOccurrences.Where(b => b.ParentVersionId == 1)
                .OrderBy(b => b.ChildVersionId).Select(b => b.ChildVersionId).ToArrayAsync();
            Assert.Equal(new long?[] { 2, 3 }, original);
            if (!rollUp) Assert.Equal(1L, docs[1].CurrentVersionId);
            else
            {
                var assembly = await db.DocumentVersions.SingleAsync(v => v.DocumentId == 1 && v.VersionNo == 2);
                Assert.Equal(assembly.VersionId, docs[1].CurrentVersionId);
                var current = await db.BomOccurrences.Where(b => b.ParentVersionId == assembly.VersionId)
                    .OrderBy(b => b.ChildVersionId).Select(b => b.ChildVersionId).ToArrayAsync();
                Assert.Equal(new long?[] { 2, part.VersionId }, current);
            }
        });
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    public async Task InvalidReplacementZipRevokesEarlierApprovalWithoutWriting(string fault)
    {
        await using var h = await Fixture();
        var plan = await WorkflowPlan(h, 1);
        string token = plan.GetProperty("token").GetString()!;
        await WorkflowLock(h, token, [3]);
        SetWorkflowParser(h, plan);
        var zip = await WorkflowEdit(await WorkflowDownload(h, token), "v3__same.sldprt");
        var first = await WorkflowCheck(h, token, zip);
        Assert.True(first.GetProperty("canApply").GetBoolean());
        string before = await Snapshot(h);

        var invalid = await WorkflowEdit(zip, "v2__same.sldprt", fault);
        using var rejected = await WorkflowCheckResponse(h, token, invalid);
        if (fault == "missing")
        {
            Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
            Assert.False((await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("canApply").GetBoolean());
        }
        else Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);

        using var stale = await h.Client.PostAsJsonAsync($"/api/workflows/{token}/apply",
            new { reviewId = first.GetProperty("reviewId").GetGuid() });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("WORKFLOW_REVIEW_CHANGED", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(0, h.Engineering.Calls);
        Assert.Equal(before, await Snapshot(h));

        var fresh = await WorkflowCheck(h, token, zip);
        Assert.NotEqual(first.GetProperty("reviewId").GetGuid(), fresh.GetProperty("reviewId").GetGuid());
        await WorkflowApply(h, token, fresh);
        Assert.Equal(1, h.Engineering.Calls);
    }
}
