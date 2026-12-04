using System.Diagnostics;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;

// Test-only CAD authoring, not a product background operation. Never attaches to an existing SW session.
internal static class NativeFixtureGenerator
{
    public static string LastStage { get; private set; } = "NotStarted";
    private static void Stage(string name) { LastStage = name; Console.WriteLine("NATIVE_STAGE " + name); }
    public static void Create(string directory)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Exception? failure = null;
        var thread = new Thread(() => {
            if (!OperatingSystem.IsWindows()) { failure = new PlatformNotSupportedException(); return; }
            ISldWorks? application = null; bool owned = false;
            try
            {
                if (Process.GetProcessesByName("SLDWORKS").Length != 0) throw new InvalidOperationException("Existing SolidWorks session: not touched.");
                Stage("ComActivationRequested");
                application = (ISldWorks)Activator.CreateInstance(Type.GetTypeFromProgID("SldWorks.Application")!)!;
                Stage("ComActivated");
                Stage("GetDocumentCount");
                if ((int)application!.GetDocumentCount() != 0) throw new InvalidOperationException("Existing CAD documents: not touched.");
                Stage("WaitForStartup");
                var startup = Stopwatch.StartNew();
                while (!application.StartupProcessCompleted) {
                    if (startup.Elapsed > TimeSpan.FromMinutes(2)) throw new TimeoutException("SolidWorks startup did not complete.");
                    Thread.Sleep(250);
                }
                Stage("SetPrivateSession");
                owned = true; application.Visible = false; application.UserControl = false;
                string[] suppliedParts = Directory.GetFiles(directory, "*.sldprt");
                string part = suppliedParts.Length == 0 ? CreatePart(application, directory) : suppliedParts.Single();
                string template = @"C:\ProgramData\SOLIDWORKS\SOLIDWORKS 2025\templates\MBD\assembly 0250mm and smaller.asmdot";
                if (!File.Exists(part) || !File.Exists(template)) throw new InvalidOperationException("Explicit supplied part/template missing.");
                int errors = 0, warnings = 0;
                Stage("OpenPrivatePart");
                object? loaded = application.OpenDoc6(part, 1, 1, "", ref errors, ref warnings);
                if (loaded == null || errors != 0) throw new InvalidOperationException("Private part load failed.");
                Stage("PrivatePartOpened");
                Marshal.FinalReleaseComObject(loaded);
                string child = part;
                foreach (string name in new[] { "DEV017-B.sldasm", "DEV017-C.sldasm" })
                {
                    string file = Path.Combine(directory, name);
                    if (File.Exists(file)) throw new InvalidOperationException("Fixture target already exists.");
                    Stage("Create_" + Path.GetFileNameWithoutExtension(name));
                    IModelDoc2 model = (IModelDoc2)application.NewDocument(template, 0, 0.0, 0.0);
                    if (model == null) throw new InvalidOperationException("Assembly creation failed.");
                    try
                    {
                        Stage("Insert_" + Path.GetFileNameWithoutExtension(name));
                        object? component = ((IAssemblyDoc)model).AddComponent5(child, 0, "", false, "", 0.0, 0.0, 0.0);
                        if (component == null) throw new InvalidOperationException("Native component insertion failed.");
                        Marshal.FinalReleaseComObject(component);
                        Stage("Rebuild_" + Path.GetFileNameWithoutExtension(name));
                        if (!(bool)model.ForceRebuild3(false)) throw new InvalidOperationException("Fixture rebuild failed.");
                        Stage("Save_" + Path.GetFileNameWithoutExtension(name));
                        if (!(bool)model.Extension.SaveAs(file, 0, 1, null, ref errors, ref warnings) || errors != 0)
                            throw new InvalidOperationException("Fixture save failed.");
                        child = file;
                    }
                    finally { Marshal.FinalReleaseComObject(model); }
                }
            }
            catch (Exception error) { failure = error; }
            finally {
                if (application != null) {
                    string finishedStage = LastStage;
                    try { if (owned) application.ExitApp(); } catch { }
                    try { Marshal.FinalReleaseComObject(application); } catch { }
                    LastStage = finishedStage;
                }
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        if (!thread.Join(TimeSpan.FromMinutes(3))) throw new InvalidOperationException("Native fixture creation timed out; no PDM versions were written.");
        if (failure != null) throw new InvalidOperationException("Native private fixture generation failed.", failure);
    }

    private static string CreatePart(ISldWorks application, string directory)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        const string template = @"C:\ProgramData\SOLIDWORKS\SOLIDWORKS 2025\templates\MBD\part 0011mm to 0050mm.prtdot";
        string file = Path.Combine(directory, "DEV017-A.sldprt");
        if (!File.Exists(template) || File.Exists(file)) throw new InvalidOperationException("Fresh private part/template required.");
        Stage("CreatePrivatePart");
        var model = (IModelDoc2)application.NewDocument(template, 0, 0, 0);
        if (model == null) throw new InvalidOperationException("Part creation failed.");
        try {
            IFeature? plane = (IFeature?)model.FirstFeature(); int visited = 0;
            while (plane != null && plane.GetTypeName2() != "RefPlane") {
                if (++visited > 100) throw new InvalidOperationException("Template plane limit.");
                var next = (IFeature?)plane.GetNextFeature(); Marshal.FinalReleaseComObject(plane); plane = next;
            }
            if (plane == null) throw new InvalidOperationException("Template plane missing.");
            try { if (!plane.Select2(false, 0)) throw new InvalidOperationException("Plane selection failed."); }
            finally { Marshal.FinalReleaseComObject(plane); }
            Stage("ExtrudePrivatePart");
            model.SketchManager.InsertSketch(true);
            model.SketchManager.CreateCornerRectangle(0, 0, 0, 0.01, 0.01, 0);
            var feature = model.FeatureManager.FeatureExtrusion2(true, false, false, 0, 0, 0.01, 0.01,
                false, false, false, false, 0, 0, false, false, false, false, true, true, true, 0, 0, false);
            if (feature == null) throw new InvalidOperationException("Private solid extrusion failed.");
            Marshal.FinalReleaseComObject(feature);
            if (((IPartDoc)model).GetBodies2(0, false) is not Array bodies || bodies.Length != 1)
                throw new InvalidOperationException("Exactly one solid body required.");
            foreach (object body in bodies) Marshal.FinalReleaseComObject(body);
            int errors = 0, warnings = 0;
            if (!model.ForceRebuild3(false) || !model.Extension.SaveAs(file, 0, 1, null, ref errors, ref warnings) || errors != 0 || warnings != 0)
                throw new InvalidOperationException("Private solid rebuild/save failed.");
            return file;
        }
        finally { Marshal.FinalReleaseComObject(model); }
    }
}
