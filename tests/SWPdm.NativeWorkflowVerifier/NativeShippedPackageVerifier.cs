using System.Security.Cryptography;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SWPdm.Api.Configuration;
using SWPdm.Sample.Services;

internal static class NativeShippedPackageVerifier
{
    public static async Task Run(string root, string key)
    {
        // The caller extracts the server-generated ZIP into this new private cad directory.
        string input = Path.Combine(root, "cad");
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(input, "manifest.json")));
        var rows = manifest.RootElement.GetProperty("files").EnumerateArray().ToArray();
        var names = rows.Select(r => r.GetProperty("fileName").GetString()!).ToArray();
        if (names.Any(n => n != Path.GetFileName(n)) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new InvalidOperationException("Flat unique fixture manifest required.");
        var original = names.ToDictionary(n => n, n => Hash(Path.Combine(input, n)), StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows) if (!original[row.GetProperty("fileName").GetString()!].Equals(row.GetProperty("packageSha256").GetString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Shipped package hash mismatch.");
        string workspace = Path.Combine(Path.GetTempPath(), "swpdm_workflow_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        foreach (string name in names) File.Copy(Path.Combine(input, name), Path.Combine(workspace, name));
        var bindings = rows.ToDictionary(r => Path.Combine(workspace, r.GetProperty("fileName").GetString()!), r =>
            (IReadOnlyDictionary<string, string>)r.GetProperty("dependencies").EnumerateArray().Select(d => Path.Combine(workspace, d.GetProperty("fileName").GetString()!))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(p => p, p => p, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        string selected = Path.Combine(workspace, manifest.RootElement.GetProperty("rootFile").GetString()!);
        using (var adapter = new SolidWorksPackageSession(key, workspace, Array.Empty<string>())) Validate(adapter);
        // Root first tests normal CAD opening, not a download silently repaired by a rewrite operation.
        using var logs = LoggerFactory.Create(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Warning));
        await new SolidWorksEngineeringValidator(logs.CreateLogger<SolidWorksEngineeringValidator>()).ValidateAsync(workspace, [selected], bindings, CancellationToken.None);
        using (var adapter = new SolidWorksPackageSession(key, workspace, Array.Empty<string>())) Validate(adapter);
        var shutdown = Stopwatch.StartNew();
        while (Process.GetProcessesByName("SLDWORKS").Length != 0) {
            if (shutdown.Elapsed > TimeSpan.FromSeconds(15)) throw new InvalidOperationException("SW has not exited; no second session started.");
            await Task.Delay(200);
        }
        // A second fresh full SW process reads the persisted private package, not in-memory model state.
        await new SolidWorksEngineeringValidator(logs.CreateLogger<SolidWorksEngineeringValidator>()).ValidateAsync(workspace, [selected], bindings, CancellationToken.None);
        using (var adapter = new SolidWorksPackageSession(key, workspace, Array.Empty<string>())) Validate(adapter);
        foreach (var file in original) if (Hash(Path.Combine(input, file.Key)) != file.Value) throw new InvalidOperationException("Input package changed.");
        await File.WriteAllTextAsync(Path.Combine(root, "native-shipped-result.json"), JsonSerializer.Serialize(new {
            passed = true, nativeCad = true, unmodifiedDownloadedFilesCopiedToNewDirectory = true,
            rootOpenedFirst = true, actualLoadedPathsVerified = true, fullRebuildAndSave = true,
            persistedReferencesVerified = true, closedAndReopenedInFreshSolidWorks = true, sourcePackageUnchanged = true, fileCount = names.Length,
            workspace, separatePhysicalWorkstation = false
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        Console.WriteLine("NATIVE_SHIPPED_PACKAGE_PASS");

        void Validate(SolidWorksPackageSession adapter) {
            foreach (var row in rows) {
                string name = row.GetProperty("fileName").GetString()!;
                var read = adapter.Inspect(Path.Combine(workspace, name));
                string Signature(string file, string parent, string child, string purpose, bool? suppressed)
                    => string.Join('|', file.ToLowerInvariant(), parent, child, purpose, suppressed);
                var expected = row.GetProperty("dependencies").EnumerateArray().Select(d => Signature(d.GetProperty("fileName").GetString()!,
                    d.GetProperty("parentConfiguration").GetString()!, d.GetProperty("configuration").GetString()!,
                    d.GetProperty("purpose").GetString()!, d.GetProperty("suppressed").ValueKind == JsonValueKind.Null ? null : d.GetProperty("suppressed").GetBoolean())).Order().ToArray();
                var actual = read.References.Where(r => r.IsVirtual != true).Select(r => {
                    if (!Path.GetFullPath(r.Path).StartsWith(workspace + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Shipped reference escaped the private package.");
                    return Signature(Path.GetFileName(r.Path), r.ParentConfiguration, r.ChildConfiguration, r.Purpose.ToString(), r.IsSuppressed);
                }).Distinct().Order().ToArray();
                if (!actual.SequenceEqual(expected)) throw new InvalidOperationException("Shipped native references/configurations differ from the selected manifest.");
            }
        }
    }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
