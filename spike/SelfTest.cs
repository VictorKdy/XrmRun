using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using XrmToolBox.Extensibility;
using XrmToolBox.Extensibility.Interfaces;

namespace XrmRun.Spike
{
    // Automated feedback loop (scripts/dev/run-xtb-selftest.ps1). Active only when XRMRUN_SELFTEST is set.
    public static class SelfTest
    {
        public static readonly string Scenario = Environment.GetEnvironmentVariable("XRMRUN_SELFTEST");
        public static bool Active => !string.IsNullOrEmpty(Scenario);

        static readonly object Gate = new object();
        static readonly List<object> Loads = new List<object>();
        static readonly List<object> Errors = new List<object>();
        static readonly List<object> Compiles = new List<object>();
        static readonly List<object> Tools = new List<object>();
        static readonly List<string> Notes = new List<string>();
        [ThreadStatic] static bool _inHandler;
        static bool _started, _ran;

        // Called from the plugin's static constructor.
        public static void Start()
        {
            if (!Active || _started) return;
            _started = true;
            AppDomain.CurrentDomain.AssemblyLoad += (s, e) =>
            {
                var n = e.LoadedAssembly.GetName();
                string loc; try { loc = e.LoadedAssembly.IsDynamic ? "(dynamic)" : e.LoadedAssembly.Location; } catch { loc = "?"; }
                lock (Gate) Loads.Add(new Dictionary<string, object> { { "name", n.Name }, { "version", n.Version.ToString() }, { "location", loc } });
            };
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
        }

        static void OnFirstChance(object sender, FirstChanceExceptionEventArgs e)
        {
            if (_inHandler) return;
            var ex = e.Exception;
            if (!(ex is FileLoadException || ex is FileNotFoundException || ex is BadImageFormatException || ex is TypeLoadException || ex is MissingMethodException)) return;
            _inHandler = true;
            try
            {
                string fusion = null;
                try { fusion = (ex as FileLoadException)?.FusionLog ?? (ex as FileNotFoundException)?.FusionLog ?? (ex as BadImageFormatException)?.FusionLog; } catch { }
                lock (Gate) Errors.Add(new Dictionary<string, object> { { "type", ex.GetType().Name }, { "message", ex.Message }, { "fusionLog", fusion } });
            }
            finally { _inHandler = false; }
        }

        public static async void Run(SpikeControl control)
        {
            if (!Active || _ran) return;
            _ran = true;
            try
            {
                StartDialogKiller();
                await Task.Delay(1500);
                if (Scenario == "bridge") await RunBridge(control);
                else if (Scenario == "editor")
                {
                    var checks = control.Pane.SelfCheck();
                    checks.AddRange(await KeyTest.Run(control));
                    Extra["editor"] = checks;
                }
                else if (Scenario == "round2") { await OpenOthers(control); CompileBoth(); }
                else { CompileBoth(); await OpenOthers(control); }
            }
            catch (Exception ex) { lock (Gate) Notes.Add("SCENARIO EXCEPTION: " + ex); }
            Finish();
        }

        // Scenario "bridge" (scripts/dev/run-bridge-check.ps1): turns the bridge on, writes bridge.ready.json, stays alive until
        // the runner creates bridge.done, then turns the bridge off, checks the discovery file is gone and exits.
        static async Task RunBridge(SpikeControl control)
        {
            var dir = Path.Combine(AppRoot(), "selftest");
            Directory.CreateDirectory(dir);
            var on = control.SetBridge(true);
            var b = control.Bridge;
            var info = new Dictionary<string, object>
            {
                { "on", on }, { "error", b.Error }, { "pid", System.Diagnostics.Process.GetCurrentProcess().Id }, { "pipe", @"\\.\pipe\" + Bridge.PipeName },
                { "aclSddl", b.AclSddl }, { "discoveryFile", Bridge.DiscoveryFile }, { "discoveryExists", File.Exists(Bridge.DiscoveryFile) }
            };
            Extra["bridge"] = info;
            var ready = Path.Combine(dir, "bridge.ready.json");
            File.WriteAllText(ready + ".tmp", new JavaScriptSerializer().Serialize(info));
            File.Move(ready + ".tmp", ready);
            var done = Path.Combine(dir, "bridge.done");
            var deadline = DateTime.UtcNow.AddMinutes(10);
            while (!File.Exists(done) && DateTime.UtcNow < deadline) await Task.Delay(300);
            info["requestsServed"] = b.Requests;
            control.SetBridge(false);
            info["discoveryExistsAfterStop"] = File.Exists(Bridge.DiscoveryFile);
        }

        public static readonly Dictionary<string, object> Extra = new Dictionary<string, object>();

        static void CompileBoth()
        {
            Compile("good-cold", Compiler.Sample);
            Compile("good-warm", Compiler.Sample);
            Compile("broken", Compiler.Sample.Replace("sum += i;", "sum += i").Replace("Run(Action<string> log)", "Run(Action<string> log, int x)").Replace("log(\"Sum", "logg(\"Sum"));
        }

        static void Compile(string label, string source)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var rec = new Dictionary<string, object> { { "label", label } };
            try
            {
                var lines = Compiler.CompileAndRun(source);
                rec["ok"] = !lines.Any(l => l.StartsWith("ERROR"));
                rec["lines"] = lines;
            }
            catch (Exception ex)
            {
                rec["ok"] = false; rec["exception"] = ex.ToString();
                var rtl = ex as ReflectionTypeLoadException;
                if (rtl != null) rec["loaderExceptions"] = rtl.LoaderExceptions.Select(x => x?.Message).ToList();
            }
            rec["elapsedMs"] = sw.ElapsedMilliseconds;
            lock (Gate) Compiles.Add(rec);
        }

        static IEnumerable<Control> Descend(Control c)
        {
            yield return c;
            foreach (Control ch in c.Controls) foreach (var d in Descend(ch)) yield return d;
        }

        static int CountToolControls()
        {
            var n = 0;
            foreach (Form f in Application.OpenForms.Cast<Form>().ToList())
                n += Descend(f).Count(c => c is IXrmToolBoxPluginControl);
            return n;
        }

        static List<Dictionary<string, object>> ReadManifest()
        {
            var dir = Path.GetDirectoryName(typeof(SelfTest).Assembly.Location);
            var file = Path.Combine(dir, "manifest.json");
            for (var i = 0; i < 20; i++)
            {
                try
                {
                    var json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
                    var list = ((System.Collections.IEnumerable)json["PluginMetadata"]).Cast<Dictionary<string, object>>().ToList();
                    if (list.Count > 0) return list;
                }
                catch { }
                Thread.Sleep(500);
            }
            return new List<Dictionary<string, object>>();
        }

        static async Task OpenOthers(SpikeControl control)
        {
            var wanted = new[] { "Greg.Xrm.RoleEditor", "MsCrmTools.MetadataBrowser", "MarkMpn.Sql4Cds", "DLaB.EarlyBoundGenerator", "DLaB.EarlyBoundGeneratorV2", "Rappen.XTB.FXB" };
            var manifest = ReadManifest();
            foreach (var key in wanted)
            {
                var rec = new Dictionary<string, object> { { "assembly", key } };
                try
                {
                    // Exact file name first (V1 "DLaB.EarlyBoundGenerator" is a prefix of V2's), then a substring match.
                    var withFile = manifest.Where(m => m.ContainsKey("AssemblyFilename")).ToList();
                    var meta = withFile.FirstOrDefault(m => string.Equals(Path.GetFileNameWithoutExtension(Convert.ToString(m["AssemblyFilename"])), key, StringComparison.OrdinalIgnoreCase))
                        ?? withFile.Where(m => Convert.ToString(m["AssemblyFilename"]).IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                            .OrderBy(m => Convert.ToString(m["Name"]).Length).FirstOrDefault();
                    if (meta == null) { rec["status"] = "not in manifest"; lock (Gate) Tools.Add(rec); continue; }
                    var name = Convert.ToString(meta["Name"]);
                    rec["name"] = name;
                    var before = CountToolControls();
                    try { control.Send(name); }
                    catch (Exception ex) { rec["sendException"] = ex.ToString(); } // the tool's own OnIncomingMessage may throw
                    var ok = false;
                    for (var i = 0; i < 60 && !ok; i++) { await Task.Delay(500); ok = CountToolControls() > before; }
                    await Task.Delay(2000);
                    rec["status"] = ok ? "opened" : "no new tool control after 30 s";
                }
                catch (Exception ex) { rec["status"] = "exception"; rec["exception"] = ex.ToString(); }
                lock (Gate) Tools.Add(rec);
            }
        }

        static void Finish()
        {
            string sciLoc = "?", sciVer = "?";
            try { var a = typeof(System.Collections.Immutable.ImmutableArray<>).Assembly; sciVer = a.GetName().Version.ToString(); sciLoc = a.Location; } catch { }
            Dictionary<string, object> result;
            lock (Gate)
                result = new Dictionary<string, object>
                {
                    { "scenario", Scenario }, { "resolverOn", SpikePlugin.OwnResolverOn }, { "notes", Notes },
                    { "sci", new Dictionary<string, object> { { "version", sciVer }, { "location", sciLoc } } },
                    { "compiles", Compiles }, { "tools", Tools }, { "loadErrors", Errors }, { "assemblyLoads", Loads }, { "extra", Extra }
                };
            var dir = Path.Combine(AppRoot(), "selftest");
            Directory.CreateDirectory(dir);
            var tmp = Path.Combine(dir, Scenario + ".json.tmp");
            File.WriteAllText(tmp, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(result));
            File.Move(tmp, Path.Combine(dir, Scenario + ".json"));
            // Unattended exit: the JSON is flushed, so skip XrmToolBox's "close N tabs?" confirmation.
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }

        // Auto-dismisses message boxes ("Do you want to connect to an organization first?") from inside the process:
        // posts WM_COMMAND IDNO, then IDCANCEL, then IDOK to the dialog. No mouse or keyboard input is simulated.
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);

        static void StartDialogKiller()
        {
            var attempts = new Dictionary<IntPtr, int>();
            new Thread(() =>
            {
                var pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                while (true)
                {
                    Thread.Sleep(300);
                    EnumWindows((h, l) =>
                    {
                        uint p; GetWindowThreadProcessId(h, out p);
                        if (p != pid || !IsWindowVisible(h)) return true;
                        var cls = new StringBuilder(64); GetClassName(h, cls, 64);
                        if (cls.ToString() != "#32770")
                        {
                            // Tool-owned modal forms such as FetchXML Builder's first-run "Release Notes": WM_CLOSE.
                            var wt = new StringBuilder(256); GetWindowText(h, wt, 256);
                            if (wt.ToString().EndsWith("Release Notes")) { lock (Gate) Notes.Add("window closed: [" + wt + "]"); PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero); }
                            return true;
                        }
                        int n; attempts.TryGetValue(h, out n);
                        if (n == 0)
                        {
                            var title = new StringBuilder(256); GetWindowText(h, title, 256);
                            var texts = new List<string>();
                            EnumChildWindows(h, (c, l2) => { var t = new StringBuilder(512); GetWindowText(c, t, 512); if (t.Length > 0) texts.Add(t.ToString()); return true; }, IntPtr.Zero);
                            lock (Gate) Notes.Add("dialog auto-dismissed: [" + title + "] " + string.Join(" | ", texts));
                        }
                        attempts[h] = n + 1;
                        PostMessage(h, 0x111, (IntPtr)(new[] { 7, 2, 1 }[n % 3]), IntPtr.Zero);
                        return true;
                    }, IntPtr.Zero);
                }
            }) { IsBackground = true }.Start();
        }

        // <repo>\.xtb\root\Plugins -> <repo>\.xtb
        public static string AppRoot() => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(SelfTest).Assembly.Location), "..", ".."));
    }
}
