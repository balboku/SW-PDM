using System.Text.Json;
using System.Security.Cryptography;
using SWPdm.Api.Configuration;
using SWPdm.Api.Services;
using SWPdm.Sample.Data;
using SWPdm.Sample.Data.Entities;
using SWPdm.Sample.Services;

public sealed record UiWorkflowFile(SolidWorksDocumentKind Kind, string PartNumber, string[] Configurations, CadReference[] References);
// Synthetic adapters live in the fixture executable only. Product uses real DM and SolidWorks validation.
public sealed class UiWorkflowCad : ICadPackageSessionFactory, ICadPackageSession
{
    public ICadPackageSession Open(string workspace) => this;
    public CadPackageInspection Inspect(string path) {
        var file = JsonSerializer.Deserialize<UiWorkflowFile>(File.ReadAllText(path))!;
        return new(file.Kind, file.Configurations, file.References.Select(r => {
            string local = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileName(r.Path));
            return r with { Path = File.Exists(r.Path) ? r.Path : File.Exists(local) ? local : r.Path };
        }).ToArray());
    }
    public void Rewrite(string path, IReadOnlyDictionary<string, string> replacements) {
        var file = JsonSerializer.Deserialize<UiWorkflowFile>(File.ReadAllText(path))!;
        file = file with { References = file.References.Select(r => {
            string local = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileName(r.Path));
            string actual = File.Exists(r.Path) ? r.Path : File.Exists(local) ? local : r.Path;
            return replacements.TryGetValue(actual, out var target) ? r with { Path = target } : r;
        }).ToArray() };
        File.WriteAllText(path, JsonSerializer.Serialize(file));
    }
    public void Dispose() { }
}
public sealed class UiWorkflowEngineering : IEngineeringValidator
{
    public Task<IReadOnlyDictionary<string, byte[]>> ValidateAsync(string workspace, IReadOnlyList<string> files,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> referenceBindings, CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<string, byte[]>>(new Dictionary<string, byte[]>());
}
public static class WorkflowFixture
{
    public static void Seed(PdmDbContext db, string vault)
    {
        var types = new[] { SolidWorksDocumentKind.Assembly, SolidWorksDocumentKind.Assembly, SolidWorksDocumentKind.Part, SolidWorksDocumentKind.Part, SolidWorksDocumentKind.Drawing };
        var names = new[] { "WORK-C_父組件", "WORK-B_子組件", "WORK-A_修改零件", "WORK-REF_不修改零件", "WORK-D_工程圖" };
        var versions = new List<PdmDocumentVersion>();
        for (int i = 0; i < names.Length; i++) {
            string ext = types[i] == SolidWorksDocumentKind.Assembly ? ".sldasm" : types[i] == SolidWorksDocumentKind.Drawing ? ".slddrw" : ".sldprt";
            var document = new PdmDocument { DocumentType = types[i].ToString(), FileName = names[i], FileExtension = ext,
                PartNumber = names[i].Split('_')[0], CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            db.Add(document); db.SaveChanges();
            var version = new PdmDocumentVersion { DocumentId = document.DocumentId, OriginalFileName = names[i] + ext, VersionNo = 1,
                StorageFileId = "workflow/" + names[i] + ext, SourceFilePath = Path.Combine(vault, "workflow", names[i] + ext), CreatedAt = DateTimeOffset.UtcNow };
            db.Add(version); db.SaveChanges(); document.CurrentVersionId = version.VersionId;
            db.CustomProperties.Add(new() { VersionId = version.VersionId, PropertyName = "圖號", PropertyValue = $"WORK-DWG-{i+1}" });
            db.SaveChanges(); versions.Add(version);
        }
        Directory.CreateDirectory(Path.Combine(vault, "workflow"));
        for (int i = 0; i < names.Length; i++) {
            int[] children = i switch { 0 => [1, 3], 1 => [2], 4 => [0], _ => [] };
            var references = children.Select(child => new CadReference(versions[child].SourceFilePath,
                i == 4 ? CadReferencePurpose.DrawingModel : CadReferencePurpose.AssemblyComponent, false, false, "Default", "Default")).ToArray();
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new UiWorkflowFile(types[i], names[i].Split('_')[0], ["Default"], references));
            File.WriteAllBytes(versions[i].SourceFilePath, bytes);
            versions[i].ChecksumSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(); versions[i].FileSizeBytes = bytes.LongLength;
            foreach (int child in children) db.BomOccurrences.Add(new() { ParentVersionId = versions[i].VersionId, ChildVersionId = versions[child].VersionId,
                SourceReferencePath = versions[child].SourceFilePath, ParentConfigurationName = "Default", ChildConfigurationName = "Default", OccurrencePath = "component-" + child });
        }
        db.SaveChanges(); db.ChangeTracker.Clear();
    }
}
