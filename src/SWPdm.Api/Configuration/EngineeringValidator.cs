namespace SWPdm.Api.Configuration;

using System.Diagnostics;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using SWPdm.Api.Services;
#if SOLIDWORKS_FULL_ENGINEERING
using SolidWorks.Interop.sldworks;
#endif

public interface IEngineeringValidator
{
    Task<IReadOnlyDictionary<string, byte[]>> ValidateAsync(string workspace, IReadOnlyList<string> orderedFiles,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> referenceBindings, CancellationToken ct);
}

/// <summary>Never attaches to the user's existing SolidWorks session. Only edits the supplied private copies.</summary>
public sealed class SolidWorksEngineeringValidator(ILogger<SolidWorksEngineeringValidator>? logger = null) : IEngineeringValidator
{
    private static readonly SemaphoreSlim NativeGate = new(1, 1);
    private static readonly ConcurrentDictionary<string, byte> Active = new(StringComparer.OrdinalIgnoreCase);
    public static bool OwnsWorkspace(string workspace) => Active.ContainsKey(Path.GetFullPath(workspace));
    // swFileLoadWarning_NeedsRegen (0x20) is work still to perform, not acceptance.
    // All configurations must subsequently rebuild, clear NeedsRebuild2, and save without warnings.
    internal static bool CanRebuildAfterOpen(bool opened, int errors, int warnings)
        => opened && errors == 0 && (warnings & ~32) == 0;
    internal static void RequireActiveConfiguration(string expected, Func<string> current, Func<bool> activate)
    {
        if (string.IsNullOrWhiteSpace(expected)) throw new InvalidOperationException("Configuration/sheet name missing.");
        if (string.Equals(current(), expected, StringComparison.Ordinal)) return;
        if (!activate() || !string.Equals(current(), expected, StringComparison.Ordinal))
            throw new InvalidOperationException("Configuration/sheet failed.");
    }
#if SOLIDWORKS_FULL_ENGINEERING
    private static void AssertLoadedCopies(ISldWorks application, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> referenceBindings)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var known = referenceBindings.Keys.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var virtualPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var models = application.GetDocuments() is Array array ? array.Cast<IModelDoc2>().ToArray()
            : throw new InvalidOperationException("No loaded document evidence.");
        bool Known(string path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && known.Contains(Path.GetFullPath(path));
        void Reject() => throw WorkflowTickets.Error("ENGINEERING_REFERENCE_UNCONFIRMED",
            "SolidWorks 實際載入的參照不屬於可信工作副本；未建立新版。請重新預覽並核對正確版本，不要修改 Vault 原檔。");
        try {
            foreach (var model in models.Where(m => Known(m.GetPathName()) && m.GetType() == 2)) {
                if (((IAssemblyDoc)model).GetComponents(false) is not Array components) continue;
                foreach (object item in components) {
                    var component = (IComponent2)item; IModelDoc2? loaded = null;
                    try {
                        loaded = (IModelDoc2?)component.GetModelDoc2();
                        if (component.IsVirtual) { if (loaded != null) virtualPaths.Add(loaded.GetPathName()); }
                        else if (!Known(component.GetPathName()) || (loaded != null && !Known(loaded.GetPathName()))) Reject();
                    }
                    finally { if (loaded != null) Marshal.ReleaseComObject(loaded); Marshal.ReleaseComObject(component); }
                }
            }
            foreach (var model in models) if (!Known(model.GetPathName()) && !virtualPaths.Contains(model.GetPathName())) Reject();
        }
        finally { foreach (var model in models) Marshal.ReleaseComObject(model); }
    }

    private static string[] ResolvedDependencies(ISldWorks application, string file)
    {
        // A shipped ZIP has moved away from its staging directory. Use full SW's actual search rules,
        // then require every resolved target AND every loaded model/component to be a confirmed copy.
        object? evidence = application.GetDocumentDependencies2(file, false, true, false);
        if (evidence == null) return [];
        if (evidence is not Array array || array.Length > 20000 || array.Length % 2 != 0)
            throw new InvalidOperationException("Invalid full SolidWorks dependency evidence.");
        var values = array.Cast<object>().Select(v => v?.ToString() ?? "").ToArray();
        return values.Where((_, i) => i % 2 == 1).Select(p => Path.IsPathFullyQualified(p)
            ? Path.GetFullPath(p) : throw new InvalidOperationException("Non-absolute native dependency.")).ToArray();
    }

    private static string ActiveName(IModelDoc2 model, IDrawingDoc? drawing)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (drawing != null) {
            var sheet = (ISheet)drawing.GetCurrentSheet();
            try { return sheet.GetName(); } finally { Marshal.FinalReleaseComObject(sheet); }
        }
        var manager = model.ConfigurationManager; var configuration = manager.ActiveConfiguration;
        try { return configuration.Name; }
        finally { Marshal.FinalReleaseComObject(configuration); Marshal.FinalReleaseComObject(manager); }
    }
#endif
    public async Task<IReadOnlyDictionary<string, byte[]>> ValidateAsync(string workspace, IReadOnlyList<string> orderedFiles,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> referenceBindings, CancellationToken ct)
    {
#if SOLIDWORKS_FULL_ENGINEERING
        if (!OperatingSystem.IsWindows()) throw WorkflowTickets.Error("ENGINEERING_UNAVAILABLE", "完整 SolidWorks 重建僅支援 Windows；未建立新版。");
        if (!await NativeGate.WaitAsync(TimeSpan.FromSeconds(10), ct))
            throw WorkflowTickets.Error("ENGINEERING_BUSY", "上一個工程驗證仍未結束，請確認 SolidWorks 狀態後重試；未建立新版。");
        string privateRoot = Path.GetFullPath(workspace);
        string name = Path.GetFileName(privateRoot);
        if (!string.Equals(Path.GetDirectoryName(privateRoot), Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
            !name.StartsWith("swpdm_workflow_") || !Guid.TryParseExact(name["swpdm_workflow_".Length..], "N", out _)) {
            NativeGate.Release(); throw new ArgumentException("Engineering validation requires a private GUID workspace.");
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var workerToken = cancellation.Token;
        int abandoned = 0;
        var previews = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        Active.TryAdd(privateRoot, 0);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() => {
                ISldWorks? application = null;
                bool owned = false;
                Exception? failure = null;
                string stage = "啟動";
                try
                {
                    if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1)) throw new PlatformNotSupportedException();
                    if (Process.GetProcessesByName("SLDWORKS").Length != 0)
                        throw WorkflowTickets.Error("ENGINEERING_BUSY", "請先儲存並關閉目前 SolidWorks，再重新預檢入庫；系統不會操作既有工作階段。");
                    var type = Type.GetTypeFromProgID("SldWorks.Application")
                        ?? throw WorkflowTickets.Error("ENGINEERING_UNAVAILABLE", "找不到完整 SolidWorks，請安裝／確認授權後再試；DM 檢查不能代替重建。");
                    application = (ISldWorks)Activator.CreateInstance(type)!;
                    if ((int)application.GetDocumentCount() != 0)
                        throw WorkflowTickets.Error("ENGINEERING_BUSY", "偵測到既有文件，未操作此 SolidWorks 工作階段。");
                    owned = true; application.Visible = false; application.UserControl = false;
                    stage = "等待完整啟動";
                    var startup = Stopwatch.StartNew();
                    while (!application.StartupProcessCompleted) {
                        workerToken.ThrowIfCancellationRequested();
                        if (startup.Elapsed > TimeSpan.FromMinutes(2)) throw new TimeoutException("SolidWorks startup did not complete.");
                        Thread.Sleep(250);
                    }
                    stage = "設定私有工作目錄";
                    if (!application.SetCurrentWorkingDirectory(privateRoot))
                        throw new InvalidOperationException("Could not select the private native working directory.");
                    string GuardPrivate(string file) {
                        string full = Path.GetFullPath(file);
                        if (!full.StartsWith(privateRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full) ||
                            (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                            throw new InvalidOperationException("Only existing private native copies are allowed.");
                        return full;
                    }
                    stage = "確認原生參照映射";
                    foreach (string file in orderedFiles) if (!referenceBindings.ContainsKey(GuardPrivate(file)))
                        throw new InvalidOperationException("Native reference bindings missing.");
                    // Check every dependency, including unselected context, with the full SDK before
                    // opening any model. DM must align both document and component replacement caches.
                    foreach (var entry in referenceBindings) {
                        workerToken.ThrowIfCancellationRequested();
                        string file = GuardPrivate(entry.Key);
                        var bindings = entry.Value;
                        var targets = bindings.Values.Select(GuardPrivate).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        if (ResolvedDependencies(application, file).Any(p => !targets.Contains(p)))
                            throw new InvalidOperationException("Full SolidWorks still references a file outside the confirmed private set.");
                    }
                    foreach (string file in orderedFiles)
                    {
                        workerToken.ThrowIfCancellationRequested();
                        string full = Path.GetFullPath(file);
                        if (!full.StartsWith(Path.GetFullPath(workspace) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            throw new ArgumentException("Engineering validation only accepts private copies.");
                        int kind = Path.GetExtension(file).ToLowerInvariant() switch { ".sldprt" => 1, ".sldasm" => 2, ".slddrw" => 3, _ => 0 };
                        int errors = 0, warnings = 0;
                        stage = "開啟圖檔";
                        var opened = application.GetOpenDocumentByName(full) ?? application.OpenDoc6(full, kind, 1, "", ref errors, ref warnings);
                        if (opened == null || !CanRebuildAfterOpen(true, errors, warnings))
                            throw new InvalidOperationException($"Open warnings/errors: {Path.GetFileName(full)}; errors={errors}; warnings={warnings}; opened={opened != null}.");
                        IModelDoc2 model = (IModelDoc2)opened;
                        IDrawingDoc? drawing = kind == 3 ? (IDrawingDoc)opened : null;
                        try
                        {
                            stage = "核對實際載入參照";
                            AssertLoadedCopies(application, referenceBindings);
                            stage = "讀取組態／圖紙";
                            string originalConfiguration = ActiveName(model, drawing);
                            string[] configurations = ((Array)(kind == 3 ? drawing!.GetSheetNames() : model.GetConfigurationNames())).Cast<object>().Select(v => v.ToString()!).ToArray();
                            foreach (string configuration in configurations)
                            {
                                workerToken.ThrowIfCancellationRequested();
                                stage = "切換組態／圖紙";
                                RequireActiveConfiguration(configuration, () => ActiveName(model, drawing),
                                    () => kind == 3 ? drawing!.ActivateSheet(configuration) : model.ShowConfiguration2(configuration));
                                stage = "核對組態實際載入參照";
                                AssertLoadedCopies(application, referenceBindings);
                                stage = "完整重建";
                                if (!(bool)model.ForceRebuild3(false)) throw new InvalidOperationException("Rebuild failed.");
                                if (model.Extension.NeedsRebuild2 != 0) throw new InvalidOperationException("Rebuild requirement remains after full rebuild.");
                                stage = "檢查模型錯誤";
                                if ((int)model.Extension.GetWhatsWrongCount() != 0) throw new InvalidOperationException("Model feature/mate warning or error.");
                                stage = "檢查特徵／配合";
                                IFeature? feature = (IFeature?)model.FirstFeature(); int inspected = 0;
                                while (feature != null)
                                {
                                    if (++inspected > 10000) throw new InvalidOperationException("Feature limit.");
                                    bool warning = false;
                                    if ((int)feature.GetErrorCode2(out warning) != 0) throw new InvalidOperationException("Feature/mate warning or error.");
                                    IFeature? next = (IFeature?)feature.GetNextFeature(); Marshal.FinalReleaseComObject(feature); feature = next;
                                }
                            }
                            stage = "還原原組態／圖紙";
                            RequireActiveConfiguration(originalConfiguration, () => ActiveName(model, drawing),
                                () => kind == 3 ? drawing!.ActivateSheet(originalConfiguration) : model.ShowConfiguration2(originalConfiguration));
                            stage = "儲存圖檔";
                            errors = 0; warnings = 0;
                            if (!(bool)model.Save3(1, ref errors, ref warnings) || errors != 0 || warnings != 0)
                                throw new InvalidOperationException("Save warning/error.");
                            if (model.Extension.NeedsRebuild2 != 0) throw new InvalidOperationException("Saved document still requires rebuild.");
                            // Save3 can retain the original embedded preview even after a geometry change.
                            // Fit only after saving, so we do not persist a camera change to the CAD file.
                            stage = "產生重建後縮圖";
                            model.ViewZoomtofit2();
                            if (kind == 2 && model.ActiveView is IModelView view)
                            {
                                // The export is 4:3 even when the native window used for fit is wider.
                                try { view.ZoomByFactor(0.8); }
                                finally { Marshal.ReleaseComObject(view); }
                            }
                            model.GraphicsRedraw2();
                            string bitmap = Path.Combine(privateRoot, Guid.NewGuid().ToString("N") + ".bmp");
                            if (!model.SaveBMP(bitmap, 640, 480))
                                throw new InvalidOperationException("Rebuilt preview export failed.");
                            using (var image = new System.Drawing.Bitmap(bitmap))
                            using (var png = new MemoryStream())
                            {
                                image.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                                previews.Add(full, png.ToArray());
                            }
                            File.Delete(bitmap);
                            // Closing the last document terminates a UserControl=false background session.
                            // Keep this private session alive through all files; ExitApp below closes it once.
                        }
                        finally { if (model != null) Marshal.FinalReleaseComObject(model); }
                    }
                }
                catch (Exception error)
                {
                    try { logger?.LogWarning(error, "SolidWorks 隔離工程驗證未通過，階段：{Stage}", stage); } catch { /* Diagnostics cannot bypass the validation failure. */ }
                    failure = error is PdmWorkflowException ? error : WorkflowTickets.Error("ENGINEERING_VALIDATION_FAILED",
                        $"SolidWorks「{stage}」未通過；請在本機確認圖檔後重新預檢，未建立新版。");
                }
                finally
                {
                    if (application != null) {
                        try { if (owned) application.ExitApp(); } catch { /* Do not touch unrelated processes. */ }
                        try { Marshal.FinalReleaseComObject(application); } catch { /* Never crash the API from cleanup. */ }
                    }
                    Active.TryRemove(privateRoot, out _); NativeGate.Release();
                    if (Volatile.Read(ref abandoned) == 1) { try { Directory.Delete(privateRoot, true); } catch { } }
                }
                if (failure == null) completion.TrySetResult(); else completion.TrySetException(failure);
            }) { IsBackground = true, Name = "SWPDM isolated engineering validation" };
            try { thread.SetApartmentState(ApartmentState.STA); thread.Start(); }
            catch { Active.TryRemove(privateRoot, out _); NativeGate.Release(); throw; }
            try { await completion.Task.WaitAsync(TimeSpan.FromMinutes(3), ct); return previews; }
            catch (TimeoutException) {
                Interlocked.Exchange(ref abandoned, 1); cancellation.Cancel();
                throw WorkflowTickets.Error("ENGINEERING_TIMEOUT", "SolidWorks 工程驗證逾時，未建立新版。請檢查啟動／授權狀態；背景原生作業結束前不再啟動另一份驗證。");
            }
            catch (OperationCanceledException) { Interlocked.Exchange(ref abandoned, 1); cancellation.Cancel(); throw; }
#else
        _ = logger;
        _ = referenceBindings;
        await Task.CompletedTask;
        throw WorkflowTickets.Error("ENGINEERING_UNAVAILABLE", "此成品未包含完整 SolidWorks API，不能自動建立新版；請由具備工程驗證能力的成品重新預檢。");
#endif
    }
}
