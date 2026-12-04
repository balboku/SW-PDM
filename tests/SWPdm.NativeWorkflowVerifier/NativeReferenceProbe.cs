using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swdocumentmgr;
using SWPdm.Sample.Services;

// Diagnostic only: private known three-file fixture, no database/configuration/Vault access.
internal static class NativeReferenceProbe
{
    public static void VerifyConflict(string root, string key)
    {
        string original = Path.Combine(root, "cad", "v__DEV017-B.SLDASM");
        string before = Hash(original);
        string workspace = Path.Combine(Path.GetTempPath(), "swpdm_workflow_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        string copy = Path.Combine(workspace, Path.GetFileName(original)); File.Copy(original, copy);
        object raw = Raw(key, copy);
        using var adapter = new SolidWorksPackageSession(key, workspace, Array.Empty<string>());
        try { adapter.Inspect(copy); }
        catch (NativeReferenceCacheConflictException) {
            if (Hash(original) != before || Hash(copy) != before) throw new InvalidOperationException("Read-only conflict probe changed a file.");
            File.WriteAllText(Path.Combine(root, "native-cache-block-result.json"), JsonSerializer.Serialize(new {
                passed = true, nativeDocumentManager = true, conflictRejected = true,
                noFullSolidWorksStartedByTest = true, sourceAndCopyUnchanged = true, raw
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            Console.WriteLine("NATIVE_CONFLICT_REJECTED_WITHOUT_FULL_SW"); return;
        }
        throw new InvalidOperationException("Contradictory native cache was accepted.");
    }

    public static void Run(string root, string key, bool relocated = false, bool flatten = false, bool storedPaths = false)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (Process.GetProcessesByName("SLDWORKS").Length != 0) throw new InvalidOperationException("Existing SW session not touched.");
        string workspace = Path.Combine(Path.GetTempPath(), "swpdm_workflow_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var observations = new List<object>();
        var inputs = Directory.GetFiles(Path.Combine(root, "cad")).ToDictionary(p => Path.GetFileName(p)!, StringComparer.OrdinalIgnoreCase);
        if (inputs.Count != 3 || !inputs.ContainsKey("DEV017-A.sldprt") || !inputs.ContainsKey("DEV017-B.sldasm") || !inputs.ContainsKey("DEV017-C.sldasm"))
            throw new InvalidOperationException("Explicit generated DEV017 A/B/C fixture required.");
        var hashes = inputs.Values.ToDictionary(p => p, Hash);
        using (var adapter = new SolidWorksPackageSession(key, workspace, Array.Empty<string>())) {
            for (int generation = 1; generation <= (relocated ? 3 : 2); generation++) {
                string directory = Path.Combine(workspace, "r" + generation); Directory.CreateDirectory(directory);
                var copies = inputs.ToDictionary(p => p.Key, p => Path.Combine(directory,
                    relocated ? (generation == 2 ? "v__" : "") + p.Key : "r" + generation + "__" + p.Key), StringComparer.OrdinalIgnoreCase);
                foreach (var input in inputs) File.Copy(input.Value, copies[input.Key]);
                if (relocated && generation == 3) {
                    string old = Path.GetDirectoryName(inputs.Values.First())!;
                    if (!Path.GetFullPath(old).StartsWith(workspace + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Private probe directory required.");
                    Directory.Move(old, old + "-detached"); // Recoverable move of this probe's exact r2 directory only.
                }
                var next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var copy in copies) {
                    var read = adapter.Inspect(copy.Value);
                    var replacements = read.References.Where(r => r.IsVirtual != true).Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(p => p, p => copies[copies.Keys.Single(name => name.Equals(Path.GetFileName(p), StringComparison.OrdinalIgnoreCase) ||
                            name.EndsWith("__" + Path.GetFileName(p), StringComparison.OrdinalIgnoreCase))], StringComparer.OrdinalIgnoreCase);
                    if (storedPaths && Path.GetExtension(copy.Value).Equals(".sldasm", StringComparison.OrdinalIgnoreCase))
                        RewriteStored(key, copy.Value, read.ReferenceAliases, replacements);
                    else adapter.Rewrite(copy.Value, replacements);
                    if (flatten && Path.GetExtension(copy.Value).Equals(".sldasm", StringComparison.OrdinalIgnoreCase))
                        Flatten(key, copy.Value, adapter.Inspect(copy.Value).ReferenceAliases);
                    next[Path.GetFileName(copy.Value)] = copy.Value;
                }
                string parent = copies.Single(p => Path.GetExtension(p.Key).Equals(".sldasm", StringComparison.OrdinalIgnoreCase) && p.Key.Contains("DEV017-B")).Value;
                observations.Add(new { stage = "DM-generation-" + generation, file = parent, raw = Raw(key, parent), effective = adapter.Inspect(parent) });
                File.WriteAllText(Path.Combine(root, "native-reference-probe.json"), JsonSerializer.Serialize(new {
                    diagnosticOnly = true, completed = false, relocated, flatten, storedPaths, workspace, observations
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
                inputs = next;
            }
        }
        string selected = inputs.Values.Single(p => p.Contains("DEV017-B", StringComparison.OrdinalIgnoreCase));
        Exception? failure = null;
        var thread = new Thread(() => {
            if (!OperatingSystem.IsWindows()) { failure = new PlatformNotSupportedException(); return; }
            ISldWorks? app = null; bool owned = false;
            try {
                Console.WriteLine("PROBE_COM_REQUESTED");
                app = (ISldWorks)Activator.CreateInstance(Type.GetTypeFromProgID("SldWorks.Application")!)!;
                if (app.GetDocumentCount() != 0) throw new InvalidOperationException("Existing documents not touched.");
                owned = true;
                var timer = Stopwatch.StartNew();
                while (!app.StartupProcessCompleted) { if (timer.Elapsed > TimeSpan.FromMinutes(2)) throw new TimeoutException(); Thread.Sleep(250); }
                app.Visible = false; app.UserControl = false;
                if (!app.SetCurrentWorkingDirectory(Path.GetDirectoryName(selected)!)) throw new InvalidOperationException("Private directory failed.");
                int errors = 0, warnings = 0;
                var model = (IModelDoc2?)app.OpenDoc6(selected, 2, 1, "", ref errors, ref warnings);
                if (model == null) throw new InvalidOperationException($"Probe load failed: {errors}/{warnings}.");
                try {
                    observations.Add(new { stage = "SW-before-save", errors, warnings, components = Components((IAssemblyDoc)model) });
                    Console.WriteLine("PROBE_NATIVE_LOADED");
                    bool rebuilt = model.ForceRebuild3(false);
                    errors = warnings = 0;
                    bool saved = model.Save3(1, ref errors, ref warnings); // Private parent only, not SaveReferenced.
                    observations.Add(new { stage = "SW-after-save", rebuilt, saved, errors, warnings, components = Components((IAssemblyDoc)model) });
                }
                finally { Release(model); }
            }
            catch (Exception error) { failure = error; }
            finally { if (app != null) { try { if (owned) app.ExitApp(); } catch { } Release(app); } }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        if (!thread.Join(TimeSpan.FromMinutes(3))) throw new TimeoutException("Native reference probe timed out; private copies retained.");
        if (failure != null) throw new InvalidOperationException("Native reference probe failed.", failure);
        using (var adapter = new SolidWorksPackageSession(key, workspace, Array.Empty<string>()))
            observations.Add(new { stage = "DM-after-native-save", file = selected, raw = Raw(key, selected), effective = adapter.Inspect(selected) });
        if (hashes.Any(p => Hash(p.Key) != p.Value)) throw new InvalidOperationException("Supplied fixture changed.");
        File.WriteAllText(Path.Combine(root, "native-reference-probe.json"), JsonSerializer.Serialize(new {
            diagnosticOnly = true, completed = true, relocated, flatten, storedPaths, workspace, suppliedSourcesUnchanged = true, observations
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        Console.WriteLine("PROBE_COMPLETED_NOT_WORKFLOW_ACCEPTANCE");
    }

    private static void Flatten(string key, string path, IReadOnlyDictionary<string, string> aliases)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var factory = new SwDMClassFactory(); SwDMApplication4? app = null; SwDMDocument18? doc = null; SwDMSearchOption? search = null;
        try {
            app = (SwDMApplication4)factory.GetApplication(key);
            doc = (SwDMDocument18)app.GetDocument(path, SwDmDocumentType.swDmDocumentAssembly, false, out var error);
            if (doc == null || error != 0) throw new InvalidOperationException("Probe DM write failed.");
            search = app.GetSearchOptionObject(); search.AddSearchPath(Path.GetDirectoryName(path)!);
            _ = doc.GetAllExternalReferences4(search, out _, out _, out _);
            foreach (var pair in aliases.Where(p => !p.Key.Equals(p.Value, StringComparison.OrdinalIgnoreCase)))
                doc.ReplaceReference(pair.Key, pair.Value);
            if (doc.Save() != 0) throw new InvalidOperationException("Probe flatten save failed.");
        }
        finally { doc?.CloseDoc(); Release(search); Release(doc); Release(app); Release(factory); }
    }

    private static void RewriteStored(string key, string path, IReadOnlyDictionary<string, string> aliases, IReadOnlyDictionary<string, string> replacements)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var factory = new SwDMClassFactory(); SwDMApplication4? app = null; SwDMDocument18? doc = null; SwDMSearchOption? search = null;
        try {
            app = (SwDMApplication4)factory.GetApplication(key);
            doc = (SwDMDocument18)app.GetDocument(path, SwDmDocumentType.swDmDocumentAssembly, false, out var error);
            if (doc == null || error != 0) throw new InvalidOperationException("Probe DM write failed.");
            search = app.GetSearchOptionObject();
            search.SearchFilters = (int)(SwDmSearchFilters.SwDmSearchExternalReference | SwDmSearchFilters.SwDmSearchForPart | SwDmSearchFilters.SwDmSearchForAssembly | SwDmSearchFilters.SwDmSearchInContextReference);
            string[] originals = Strings(doc.GetAllExternalReferences4(search, out _, out _, out _));
            Console.WriteLine("PROBE_STORED_REFERENCES " + originals.Length);
            if (originals.Length == 0 && replacements.Count > 0) throw new InvalidOperationException("No stored native references returned.");
            foreach (string original in originals) {
                string effective = aliases.GetValueOrDefault(original) ?? original;
                if (!replacements.TryGetValue(effective, out string? target)) throw new InvalidOperationException("Stored native reference has no exact confirmed alias.");
                doc.ReplaceReference(original, target);
            }
            if (doc.Save() != 0) throw new InvalidOperationException("Probe stored-reference save failed.");
        }
        finally { doc?.CloseDoc(); Release(search); Release(doc); Release(app); Release(factory); }
    }

    private static object[] Components(IAssemblyDoc assembly)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var result = new List<object>();
        if (assembly.GetComponents(false) is Array components) foreach (object item in components) {
            var component = (IComponent2)item; IModelDoc2? loaded = null;
            try {
                loaded = (IModelDoc2?)component.GetModelDoc2();
                result.Add(new { name = component.Name2, path = component.GetPathName(), loadedPath = loaded?.GetPathName(), configuration = component.ReferencedConfiguration });
            }
            finally { Release(loaded); Release(component); }
        }
        return result.ToArray();
    }

    private static object Raw(string key, string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var factory = new SwDMClassFactory(); SwDMApplication4? app = null; SwDMDocument18? doc = null; SwDMSearchOption? search = null; SwDMConfigurationMgr? manager = null;
        try {
            app = (SwDMApplication4)factory.GetApplication(key);
            doc = (SwDMDocument18)app.GetDocument(path, SwDmDocumentType.swDmDocumentAssembly, true, out var error);
            if (doc == null || error != 0) throw new InvalidOperationException("Probe DM read failed.");
            doc.GetChangedReferences(out object old, out object updated);
            search = app.GetSearchOptionObject(); search.AddSearchPath(Path.GetDirectoryName(path)!);
            search.SearchFilters = (int)(SwDmSearchFilters.SwDmSearchExternalReference | SwDmSearchFilters.SwDmSearchForPart | SwDmSearchFilters.SwDmSearchForAssembly);
            string[] external = Strings(doc.GetAllExternalReferences4(search, out _, out _, out _));
            manager = doc.ConfigurationManager; var configs = new List<object>();
            foreach (string name in Strings(manager.GetConfigurationNames())) {
                var config = manager.GetConfigurationByName(name);
                try {
                    ((ISwDMConfiguration11)config).GetReplacedComponents(out object names, out object configurations, out object files, out _);
                    var rows = new List<object>();
                    if (((ISwDMConfiguration2)config).GetComponents() is Array items) foreach (object item in items) {
                        try { var component = (ISwDMComponent6)item; rows.Add(new { path = component.PathName, name = ((ISwDMComponent11)component).SelectName2, configuration = component.ConfigurationName }); }
                        finally { Release(item); }
                    }
                    configs.Add(new { name, replacedNames = Strings(names), replacedConfigurations = Strings(configurations), replacedPaths = Strings(files), components = rows });
                }
                finally { Release(config); }
            }
            return new { old = Strings(old), updated = Strings(updated), external, configurations = configs };
        }
        finally { doc?.CloseDoc(); Release(manager); Release(search); Release(doc); Release(app); Release(factory); }
    }
    private static string[] Strings(object? value) => value is Array array ? array.Cast<object>().Select(v => v.ToString()!).ToArray() : [];
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static void Release(object? value) { if (OperatingSystem.IsWindows() && value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
}
