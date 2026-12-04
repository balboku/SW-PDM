namespace SWPdm.Api.Endpoints;

using Microsoft.AspNetCore.Mvc;
using SWPdm.Api.Configuration;
using SWPdm.Api.Services;
using SWPdm.Sample.Services;

public static class WorkflowEndpoints
{
    public static IServiceCollection AddWorkflowServices(this IServiceCollection services)
    {
        services.AddSingleton<WorkflowTickets>();
        services.AddScoped<DocumentImpactService>();
        services.AddScoped<PackageWorkflowService>();
        services.AddScoped<WorkflowIngestService>();
        services.AddSingleton<IEngineeringValidator, SolidWorksEngineeringValidator>();
        return services;
    }
    public static void MapWorkflowEndpoints(this WebApplication app)
    {
        app.MapGet("/api/documents/{id:long}/impact", async (long id, DocumentImpactService impact, CancellationToken ct) => {
            try { return Results.Ok(await impact.AnalyzeAsync(id, ct)); } catch (Exception error) { return Problem(error); }
        });
        app.MapPost("/api/workflows/preview", async (WorkflowPlanRequest request, PackageWorkflowService workflow, CancellationToken ct) => {
            try { return Results.Ok(await workflow.PlanAsync(request, ct)); } catch (Exception error) { return Problem(error); }
        });
        app.MapGet("/api/workflows/{token}", (string token, WorkflowTickets tickets, PackageWorkflowService workflow, CancellationToken ct) =>
            WithTicket(token, tickets, async ticket => Results.Ok(await workflow.ResumeAsync(ticket, ct)), ct));
        app.MapPost("/api/workflows/{token}/download", (string token, WorkflowTickets tickets, PackageWorkflowService workflow, CancellationToken ct) =>
            WithTicket(token, tickets, async ticket => Results.File(await workflow.DownloadAsync(ticket, ct), "application/zip", "work-package.zip"), ct));
        app.MapPost("/api/workflows/{token}/checkout", (string token, WorkflowLockRequest request, WorkflowTickets tickets, PackageWorkflowService workflow, CancellationToken ct) =>
            WithTicket(token, tickets, async ticket => Results.Ok(await workflow.AcquireAsync(ticket, request, ct)), ct));
        app.MapPost("/api/workflows/{token}/precheck", (string token, HttpRequest request, WorkflowTickets tickets, PackageWorkflowService workflow, CancellationToken ct) =>
            WithTicket(token, tickets, async ticket => {
                if (!request.HasFormContentType || request.ContentLength > WorkflowTickets.MaxUploadBytes + 1024 * 1024)
                    throw new ArgumentException("請上傳64MiB以內的工作 ZIP 與變更原因。");
                var form = await request.ReadFormAsync(ct);
                if (form.Files.Count != 1) throw new ArgumentException("請上傳一份完整工作 ZIP。");
                await using var stream = form.Files[0].OpenReadStream();
                return Results.Ok(await workflow.PrecheckAsync(ticket, stream, form["reason"].ToString(), ct));
            }, ct)).WithMetadata(new RequestSizeLimitAttribute(70_000_000)).DisableAntiforgery();
        app.MapPost("/api/workflows/{token}/apply", (string token, WorkflowApplyRequest request, WorkflowTickets tickets, WorkflowIngestService ingest, CancellationToken ct) =>
            WithTicket(token, tickets, async ticket => Results.Ok(new { files = await ingest.ApplyAsync(ticket, request.ReviewId, ct),
                message = "修改集已處理；新增與沿用分開列示，未修改文件不升版、不解鎖。" }), ct));
    }
    private static async Task<IResult> WithTicket(string token, WorkflowTickets tickets, Func<WorkflowTicket, Task<IResult>> action, CancellationToken ct)
    {
        try {
            var ticket = tickets.Get(token); await ticket.Gate.WaitAsync(ct);
            // Admission can retire a preview between lookup and acquisition. Never
            // create locks or submit work for an evicted token.
            try { return await action(tickets.Get(token)); } finally { ticket.Gate.Release(); }
        } catch (Exception error) { return Problem(error); }
    }
    private static IResult Problem(Exception error) => error is NativeReferenceCacheConflictException
        ? Results.Problem(title: "原生參照快取衝突", detail: error.Message, statusCode: 409,
            extensions: new Dictionary<string, object?> { ["code"] = "WORKFLOW_NATIVE_CACHE_CONFLICT" })
        : error is PdmWorkflowException or PackageBuildException or ArgumentException or KeyNotFoundException or CancelCheckoutConflictException
        ? EndpointHelpers.ToProblem(error)
        : Results.Problem(title: "工作尚未完成", detail: "請保留本機修改檔，重新檢查後重試；若仍失敗請聯絡維護人員。", statusCode: 409,
            extensions: new Dictionary<string, object?> { ["code"] = "WORKFLOW_FAILED" });
}
public sealed record WorkflowApplyRequest(Guid ReviewId);
