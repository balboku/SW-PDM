using System.Diagnostics;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;

// Test-only real geometry mutation/measurement. Never attaches to a user's SW process.
internal static class NativeGeometryEdit
{
    public sealed record Result(double BeforeDepthMetres, double AfterDepthMetres, double BeforeVolumeCubicMetres, double AfterVolumeCubicMetres);

    public static Result DoubleExtrusion(string file) => InPrivateSession(file, model => {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        double before = Volume(model);
        IFeature? feature = (IFeature?)model.FirstFeature(); int visited = 0;
        while (feature != null && feature.GetTypeName2() is not ("Boss" or "Extrusion") && feature.GetTypeName() is not ("Boss" or "Extrusion")) {
            Console.WriteLine($"NATIVE_FEATURE type={feature.GetTypeName2()}; underlying={feature.GetTypeName()}");
            if (++visited > 100) throw new InvalidOperationException("Fixture feature limit.");
            var next = (IFeature?)feature.GetNextFeature(); Marshal.ReleaseComObject(feature); feature = next;
        }
        if (feature == null) throw new InvalidOperationException("Fixture extrusion missing.");
        try {
            var extrusion = (IExtrudeFeatureData2)feature.GetDefinition(); bool selections = false;
            try {
                if (!extrusion.AccessSelections(model, null)) throw new InvalidOperationException("Fixture selections unavailable.");
                selections = true;
                double oldDepth = extrusion.GetDepth(true);
                if (Math.Abs(oldDepth - .01) > 1e-9) throw new InvalidOperationException("Expected the controlled 10 mm cube.");
                extrusion.SetDepth(true, oldDepth * 2);
                if (!feature.ModifyDefinition(extrusion, model, null)) throw new InvalidOperationException("Geometry change failed.");
                selections = false; // ModifyDefinition releases feature selection access.
                if (!model.ForceRebuild3(false)) throw new InvalidOperationException("Geometry rebuild failed.");
                int errors = 0, warnings = 0;
                if (!model.Save3(1, ref errors, ref warnings) || errors != 0 || warnings != 0)
                    throw new InvalidOperationException("Geometry save failed.");
                double after = Volume(model);
                if (Math.Abs(after / before - 2) > 1e-6) throw new InvalidOperationException("Edited solid volume did not double.");
                return new Result(oldDepth, oldDepth * 2, before, after);
            }
            finally { if (selections) extrusion.ReleaseSelectionAccess(); Marshal.ReleaseComObject(extrusion); }
        }
        finally { Marshal.ReleaseComObject(feature); }
    });

    public static double ReadVolume(string file) => InPrivateSession(file, Volume);

    private static double Volume(IModelDoc2 model) {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        model.ClearSelection2(true);
        var extension = model.Extension;
        try {
            int status = 0;
            object? properties = extension.GetMassProperties2(2, out status, false);
            Console.WriteLine($"NATIVE_MASS_PROPERTIES status={status}; length={(properties as Array)?.Length}");
            if (properties is not double[] values || status != 0 || values.Length is not (12 or 13) || values[3] <= 0)
                throw new InvalidOperationException($"Native fixture mass properties unavailable: status={status}; type={properties?.GetType().Name}; length={(properties as Array)?.Length}.");
            return values[3]; // Official SDK: metric volume is the fourth entry.
        }
        finally { Marshal.ReleaseComObject(extension); }
    }

    private static T InPrivateSession<T>(string file, Func<IModelDoc2, T> action)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string full = Path.GetFullPath(file), temporary = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string relative = Path.GetRelativePath(temporary, full), directory = relative.Split(Path.DirectorySeparatorChar)[0];
        if (!full.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) ||
            !(directory.StartsWith("swpdm_workflow_", StringComparison.Ordinal) || directory.StartsWith("swpdm_dev017_native_", StringComparison.Ordinal)) ||
            !Guid.TryParseExact(directory[(directory.LastIndexOf('_') + 1)..], "N", out _) || !File.Exists(full))
            throw new InvalidOperationException("Owned private fixture required.");
        Exception? failure = null; T result = default!;
        var thread = new Thread(() => {
            if (!OperatingSystem.IsWindows()) { failure = new PlatformNotSupportedException(); return; }
            ISldWorks? application = null; IModelDoc2? model = null; bool owned = false;
            try {
                if (Process.GetProcessesByName("SLDWORKS").Length != 0) throw new InvalidOperationException("Existing SolidWorks session: not touched.");
                application = (ISldWorks)Activator.CreateInstance(Type.GetTypeFromProgID("SldWorks.Application")!)!;
                if (application.GetDocumentCount() != 0) throw new InvalidOperationException("Existing CAD documents: not touched.");
                owned = true;
                var startup = Stopwatch.StartNew();
                while (!application.StartupProcessCompleted) {
                    if (startup.Elapsed > TimeSpan.FromMinutes(2)) throw new TimeoutException("SW startup did not complete.");
                    Thread.Sleep(250);
                }
                application.Visible = false; application.UserControl = false;
                int errors = 0, warnings = 0;
                model = (IModelDoc2?)application.OpenDoc6(full, 1, 1, "", ref errors, ref warnings);
                if (model == null || errors != 0 || warnings != 0) throw new InvalidOperationException("Private geometry load failed.");
                result = action(model);
            }
            catch (Exception error) { failure = error; }
            finally {
                if (model != null) Marshal.ReleaseComObject(model);
                if (application != null) {
                    // The only editable fixture has already passed Save3. Discard any subsequent
                    // mass-property cache dirtiness; never let a hidden save prompt hold this test open.
                    try { if (owned) application.CloseAllDocuments(true); } catch (COMException) { }
                    try { if (owned) application.ExitApp(); } catch (COMException) { /* Closing the last background document can already exit SW. */ }
                    catch (Exception error) { failure ??= error; }
                    try { Marshal.ReleaseComObject(application); } catch (Exception error) { failure ??= error; }
                }
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        if (!thread.Join(TimeSpan.FromMinutes(3))) throw new TimeoutException("Private geometry verification timed out.");
        var shutdown = Stopwatch.StartNew();
        while (Process.GetProcessesByName("SLDWORKS").Length != 0) {
            if (shutdown.Elapsed > TimeSpan.FromSeconds(45)) throw new TimeoutException("SW has not exited; not starting another session.");
            Thread.Sleep(200);
        }
        if (failure != null) throw new InvalidOperationException("Native geometry verification failed.", failure);
        return result;
    }
}
