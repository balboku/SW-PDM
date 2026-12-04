using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace SWPdm.ContractTests;

public sealed partial class PackageTests
{
    [Theory]
    [InlineData("released")]
    [InlineData("other-owner")]
    [InlineData("same-owner-new-time")]
    [InlineData("version-changed")]
    public async Task TicketLifecycleRejectsStaleCheckoutAndResume(string change)
    {
        await using var h = await Fixture();
        var token = (await WorkflowPlan(h, 4)).GetProperty("token").GetString()!;
        var first = await WorkflowLock(h, token, [4]);
        var repeat = await WorkflowLock(h, token, [4]);
        Assert.Equal(first.GetProperty("batchId").GetGuid(), repeat.GetProperty("batchId").GetGuid());
        Assert.False(repeat.GetProperty("acquired").GetBoolean());
        if (change == "version-changed")
            await Add(h, 4, 5, "drawing-new.slddrw", SWPdm.Sample.Services.SolidWorksDocumentKind.Drawing, []);
        else
        {
            await UndoWorkflowBatch(h, 4, first);
            if (change != "released")
                (await h.Client.PostAsJsonAsync("/api/documents/4/checkout?forceIncludeRelations=false",
                    new { checkOutBy = change == "other-owner" ? "Beta" : "User" })).EnsureSuccessStatusCode();
        }
        string before = await Snapshot(h);
        await AssertWorkflowConflict(await h.Client.PostAsJsonAsync($"/api/workflows/{token}/checkout",
            new { actor = "User", documentIds = new[] { 4 } }), "WORKFLOW_LOCK_CHANGED");
        await AssertWorkflowConflict(await h.Client.GetAsync($"/api/workflows/{token}"), "WORKFLOW_LOCK_CHANGED");
        Assert.Equal(before, await Snapshot(h));
    }

    [Fact]
    public async Task TicketLifecycleFreesCancelledSlotsAndKeepsLiveWork()
    {
        await using var h = await Fixture();
        string live = (await WorkflowPlan(h, 2)).GetProperty("token").GetString()!;
        var held = await WorkflowLock(h, live, [2]); // pre-existing selected lock, no new batch items
        for (int i = 0; i < 12; i++)
        {
            string token = (await WorkflowPlan(h, 3)).GetProperty("token").GetString()!;
            await UndoWorkflowBatch(h, 3, await WorkflowLock(h, token, [3]));
        }
        var resume = await h.Client.GetFromJsonAsync<JsonElement>($"/api/workflows/{live}");
        Assert.Equal(held.GetProperty("batchId").GetGuid(), resume.GetProperty("batchId").GetGuid());
        Assert.NotEmpty(await WorkflowDownload(h, live));
    }

    [Fact]
    public async Task TicketLifecycleLiveWorkStillHonoursEightSlotLimit()
    {
        await using var h = await Fixture();
        var tokens = new List<string>();
        for (int i = 0; i < 8; i++)
        {
            string token = (await WorkflowPlan(h, 2)).GetProperty("token").GetString()!;
            await WorkflowLock(h, token, [2]); tokens.Add(token);
        }
        await AssertWorkflowConflict(await h.Client.PostAsJsonAsync("/api/workflows/preview", new { rootVersionId = 3 }), "WORKFLOW_CAPACITY");
        foreach (var token in tokens) (await h.Client.GetAsync($"/api/workflows/{token}")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task TicketLifecycleReceiptsSurviveNewWorkAndReplayWithoutWriting()
    {
        await using var h = await Fixture();
        var plan = await WorkflowPlan(h, 3); var first = plan.GetProperty("token").GetString()!;
        await WorkflowLock(h, first, [3]); SetWorkflowParser(h, plan);
        var review = await WorkflowCheck(h, first, await WorkflowEdit(await WorkflowDownload(h, first),
            plan.GetProperty("files")[0].GetProperty("file").GetProperty("fileName").GetString()!));
        var committed = await WorkflowApply(h, first, review);
        Assert.Equal("CreatedVersion", committed.GetProperty("files")[0].GetProperty("outcome").GetString());
        for (int i = 0; i < 12; i++)
        {
            string token = (await WorkflowPlan(h, 2)).GetProperty("token").GetString()!;
            await WorkflowLock(h, token, [2]);
            var noChange = await WorkflowCheck(h, token, await WorkflowDownload(h, token));
            var result = await WorkflowApply(h, token, noChange);
            Assert.Equal("Reused", result.GetProperty("files")[0].GetProperty("outcome").GetString());
        }
        string before = await Snapshot(h);
        Assert.Equal(committed.GetRawText(), (await WorkflowApply(h, first, review)).GetRawText());
        await AssertWorkflowConflict(await h.Client.PostAsJsonAsync($"/api/workflows/{first}/apply", new { reviewId = Guid.NewGuid() }), "WORKFLOW_REVIEW_CHANGED");
        var resumed = await h.Client.GetFromJsonAsync<JsonElement>($"/api/workflows/{first}");
        Assert.Equal(committed.GetProperty("files").GetRawText(), resumed.GetProperty("result").GetRawText());
        await h.WithDb(async db => {
            Assert.Equal(2, await db.DocumentVersions.CountAsync(v => v.DocumentId == 3));
            Assert.Equal("User", (await db.Documents.FindAsync(2L))!.CheckedOutBy);
        });
        Assert.Equal(before, await Snapshot(h));
    }

    private static async Task UndoWorkflowBatch(ContractHost h, long root, JsonElement batch)
    {
        var undo = await h.Client.PostAsJsonAsync($"/api/documents/{root}/undo-checkout",
            new { actor = "User", includeBatch = true, batchId = batch.GetProperty("batchId").GetGuid() });
        undo.EnsureSuccessStatusCode();
        Assert.Equal(1, (await undo.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("restoredCount").GetInt32());
    }

    private static async Task AssertWorkflowConflict(HttpResponseMessage response, string code)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }
}
