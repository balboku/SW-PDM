using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SWPdm.Sample.Services;
using Xunit;

namespace SWPdm.ContractTests;

public sealed partial class PackageTests
{
    private sealed class ReadCounter : DbCommandInterceptor
    {
        public int Count;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Count);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task MoreSiblingsDoNotAddPerFileQueriesToPackagingOrRevalidation()
    {
        var counter = new ReadCounter();
        await using var h = await Fixture(counter);
        async Task<(int Pack, int Revalidate)> Measure(int expectedFiles)
        {
            counter.Count = 0;
            using var package = await Zip(await DownloadOk(h));
            Assert.Equal(expectedFiles, (await Manifest(package)).GetProperty("files").GetArrayLength());
            int pack = counter.Count;
            var plan = await WorkflowPlan(h, 1);
            Assert.Equal(expectedFiles, plan.GetProperty("files").GetArrayLength());
            counter.Count = 0;
            Assert.NotEmpty(await WorkflowDownload(h, plan.GetProperty("token").GetString()!));
            return (pack, counter.Count);
        }

        var small = await Measure(3);
        Assert.True(small.Pack > 0 && small.Revalidate > 0);
        var children = new List<string> { "a/same.sldprt", "b/same.sldprt" };
        for (int i = 10; i < 42; i++)
        {
            string file = $"parts/child-{i}.sldprt";
            await Add(h, i, i, file, SolidWorksDocumentKind.Part, []);
            await Link(h, 1, i, Source(h, file));
            children.Add(file);
        }
        await SetCad(h, 1, SolidWorksDocumentKind.Assembly, children.Select(name => Ref(Source(h, name))).ToArray());
        Assert.Equal(small, await Measure(35));
    }
}
