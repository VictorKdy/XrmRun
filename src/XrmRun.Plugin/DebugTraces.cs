using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using XrmRun.Core;

namespace XrmRun.Plugin
{
    /// <summary>
    /// The debug traces (spec 10.10), off by default: Settings › General's Debug traces, or XRMRUN_UI_TIMING=1 for a session. When on,
    /// each XrmRun UI handler wrapped at its event wiring (<see cref="Wrap(string, EventHandler)"/>) that takes
    /// <see cref="DebugTraceFormat.SlowHandlerMs"/> or more writes a line, time spent in a modal dialog left out; a watchdog thread pings
    /// the UI thread and writes each stall of <see cref="DebugTraceFormat.StallMs"/> or more, naming the XrmRun handler that ran during
    /// it, else "outside XrmRun"; the first use of each heavy part (AvalonEdit and WPF, Roslyn, the first compile) is written with its
    /// load time. One file per session under %LOCALAPPDATA%\XrmRun\traces (the self-test's under .xtb\selftest\traces), the newest
    /// <see cref="DebugTraceFormat.KeepFiles"/> kept. Process-wide: every XrmRun tab of the XrmToolBox shares it.
    /// Off, a wrapped event costs one boolean read; on, nothing is allocated for an event under the threshold.
    /// </summary>
    static class DebugTraces
    {
        /// <summary>XRMRUN_UI_TIMING=1 turns the traces on for the session, whatever the setting.</summary>
        public static readonly bool ForcedOn = Environment.GetEnvironmentVariable("XRMRUN_UI_TIMING") == "1";

        static volatile bool _on;

        /// <summary>True while the traces are recorded.</summary>
        public static bool On => _on;

        static readonly object Gate = new object();
        static readonly List<string> Header = new List<string>();
        static readonly List<string> Lines = new List<string>();
        const int MaxLines = 20000;
        static readonly List<(DateTime At, string Part, long Ms)> FirstUses = new List<(DateTime, string, long)>();
        static StreamWriter _writer;
        static SynchronizationContext _ui;
        static int _generation;
        static bool _modalHooked;

        /// <summary>This session's trace file; null when the traces never started in this session.</summary>
        public static string FilePath { get; private set; }

        /// <summary>The folder of the trace files.</summary>
        public static string Folder => SelfTest.Active
            ? Path.Combine(SelfTest.AppRoot(), "selftest", "traces")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XrmRun", "traces");

        /// <summary>
        /// Follows the setting (or the environment variable): starts the traces when they should run and don't, stops them in the
        /// other case. On the UI thread.
        /// </summary>
        public static void Apply(bool setting, int openTabs)
        {
            var on = setting || ForcedOn;
            if (on && !_on) Start(openTabs);
            else if (!on && _on) Stop();
        }

        static void Start(int openTabs)
        {
            lock (Gate)
            {
                try
                {
                    var folder = Folder;
                    Directory.CreateDirectory(folder);
                    var started = DateTime.Now;
                    if (FilePath == null)
                    {
                        foreach (var old in DebugTraceFormat.ToDelete(Directory.GetFiles(folder).Select(Path.GetFileName)))
                        {
                            try { File.Delete(Path.Combine(folder, old)); }
                            catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException) { } // open elsewhere: next time
                        }
                        FilePath = Path.Combine(folder, DebugTraceFormat.FileName(started, Process.GetCurrentProcess().Id));
                    }
                    _writer = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };
                    if (Header.Count == 0)
                    {
                        Header.AddRange(DebugTraceFormat.Header(ReadHeader(started, openTabs)));
                        foreach (var line in Header) _writer.WriteLine(line);
                        foreach (var use in FirstUses) Write(DebugTraceFormat.Line(use.At, DebugTraceFormat.FirstUse, use.Part, use.Ms));
                        foreach (var note in Notes) Write(note);
                    }
                    // A second start in the same session (off, then on again) goes on in the same file, under the same header.
                    else Write(started.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) + " · traces on again");
                }
                catch (Exception failed) when (failed is IOException || failed is UnauthorizedAccessException)
                {
                    _writer?.Dispose();
                    _writer = null; // the lines are still kept for Copy traces
                }
            }
            if (!_modalHooked)
            {
                _modalHooked = true;
                Application.EnterThreadModal += (s, e) => { if (_modalDepth++ == 0) _modalSince = Stopwatch.GetTimestamp(); };
                Application.LeaveThreadModal += (s, e) => { if (_modalDepth > 0 && --_modalDepth == 0) _modalTicks += Stopwatch.GetTimestamp() - _modalSince; };
            }
            _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            _on = true;
            var generation = Interlocked.Increment(ref _generation);
            new Thread(() => Watch(generation)) { IsBackground = true, Name = "XrmRun debug traces watchdog" }.Start();
        }

        static void Stop()
        {
            _on = false;
            Interlocked.Increment(ref _generation);
            lock (Gate)
            {
                _writer?.Dispose();
                _writer = null;
            }
        }

        // Writes one line to the file and keeps it for Copy traces; under the lock.
        static void Write(string line)
        {
            line = DebugTraceFormat.WithoutUserFolder(line, UserFolder);
            if (Lines.Count < MaxLines) Lines.Add(line);
            try { _writer?.WriteLine(line); }
            catch (Exception failed) when (failed is IOException || failed is ObjectDisposedException) { }
        }

        static void Write(string kind, string name, long ms)
        {
            lock (Gate) if (_on) Write(DebugTraceFormat.Line(DateTime.Now, kind, name, ms));
        }

        static readonly string UserFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// <summary>
        /// This session's trace as a chat or a bug report takes it: the header, every line so far, and the script tabs open now; null
        /// when the traces never started in this session.
        /// </summary>
        public static string SessionText(int openTabs)
        {
            lock (Gate)
            {
                if (Header.Count == 0) return null;
                var text = string.Join("\r\n", Header.Concat(Lines).Concat(new[] { DebugTraceFormat.TabsNow(openTabs) })) + "\r\n";
                return DebugTraceFormat.WithoutUserFolder(text, UserFolder);
            }
        }

        /// <summary>
        /// The first use of a heavy part and how long it took, recorded once per part whether the traces are on or not: a start later
        /// in the session writes it too.
        /// </summary>
        public static void FirstUse(string part, long ms)
        {
            lock (Gate)
            {
                if (FirstUses.Any(u => u.Part == part)) return;
                var at = DateTime.Now;
                FirstUses.Add((at, part, ms));
                if (_on) Write(DebugTraceFormat.Line(at, DebugTraceFormat.FirstUse, part, ms));
            }
        }

        static readonly List<string> Notes = new List<string>();

        /// <summary>
        /// A line about something that went wrong quietly (the download mark left on a cli file), kept whether the traces are on or
        /// not, like a first use. <paramref name="what"/> names files or reasons, never script text or data.
        /// </summary>
        public static void Note(string what)
        {
            lock (Gate)
            {
                var line = DateTime.Now.ToString("HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) + " · note · " + what;
                if (Notes.Count < 100) Notes.Add(line);
                if (_on) Write(line);
            }
        }

        /// <summary>True when this part's first use is recorded (callers time only the first).</summary>
        public static bool Used(string part)
        {
            lock (Gate) return FirstUses.Any(u => u.Part == part);
        }

        // The handler running on the UI thread now (null when none), and the last one that ended, for the watchdog.
        static volatile string _running, _lastName;
        static long _lastEnd;
        // Time spent in modal dialogs (MessageBox, Settings, file pickers), left out of the handler that opened them.
        static int _modalDepth;
        static long _modalSince, _modalTicks;

        static long Ms(long ticks) => ticks * 1000 / Stopwatch.Frequency;

        struct Timing
        {
            public string Outer;
            public long Started, Modal;
        }

        static Timing Enter(string name)
        {
            var timing = new Timing { Outer = _running, Started = Stopwatch.GetTimestamp(), Modal = _modalTicks };
            _running = name;
            return timing;
        }

        static void Leave(string name, Timing timing)
        {
            var now = Stopwatch.GetTimestamp();
            _running = timing.Outer;
            _lastName = name;
            Interlocked.Exchange(ref _lastEnd, now);
            var modal = _modalTicks - timing.Modal + (_modalDepth > 0 ? now - Math.Max(_modalSince, timing.Started) : 0);
            var ms = Ms(now - timing.Started - modal);
            if (ms >= DebugTraceFormat.SlowHandlerMs) Write(DebugTraceFormat.Handler, modal > 0 ? name + " (dialog time left out)" : name, ms);
        }

        /// <summary>The handler, timed while the traces are on. <paramref name="name"/> names the action, never what the user typed.</summary>
        public static EventHandler Wrap(string name, EventHandler handler) => (s, e) =>
        {
            if (!_on) { handler(s, e); return; }
            var timing = Enter(name);
            try { handler(s, e); }
            finally { Leave(name, timing); }
        };

        public static MouseEventHandler WrapMouse(string name, MouseEventHandler handler) => (s, e) =>
        {
            if (!_on) { handler(s, e); return; }
            var timing = Enter(name);
            try { handler(s, e); }
            finally { Leave(name, timing); }
        };

        public static Action<T1, T2> Wrap<T1, T2>(string name, Action<T1, T2> handler) => (first, second) =>
        {
            if (!_on) { handler(first, second); return; }
            var timing = Enter(name);
            try { handler(first, second); }
            finally { Leave(name, timing); }
        };

        public static Action Wrap(string name, Action handler) => () =>
        {
            if (!_on) { handler(); return; }
            var timing = Enter(name);
            try { handler(); }
            finally { Leave(name, timing); }
        };

        public static Action<T> Wrap<T>(string name, Action<T> handler) => value =>
        {
            if (!_on) { handler(value); return; }
            var timing = Enter(name);
            try { handler(value); }
            finally { Leave(name, timing); }
        };

        /// <summary>Times a piece of UI work that is no event handler (the side pane shown once its read came back).</summary>
        public static void Time(string name, Action work)
        {
            if (!_on) { work(); return; }
            var timing = Enter(name);
            try { work(); }
            finally { Leave(name, timing); }
        }

        /// <summary>Writes a handler line for UI work measured by its caller (a window from the click to its first paint), when slow.</summary>
        public static void Took(string name, long ms)
        {
            if (_on && ms >= DebugTraceFormat.SlowHandlerMs) Write(DebugTraceFormat.Handler, name, ms);
        }

        // The watchdog: one ping posted to the UI thread at a time. While it waits 100 ms or more, the handler running is noted; once it
        // is answered, a wait of 100 ms or more is a stall, in the handler noted (or one that ended during it), else outside XrmRun.
        static long _pingSent;
        static volatile bool _pingPending;
        static volatile string _seenHandler;
        static readonly SendOrPostCallback Ping = _ =>
        {
            var sent = Interlocked.Read(ref _pingSent);
            var ms = Ms(Stopwatch.GetTimestamp() - sent);
            if (ms >= DebugTraceFormat.StallMs)
            {
                var who = _running ?? _seenHandler ?? (Interlocked.Read(ref _lastEnd) > sent ? _lastName : null);
                Write(DebugTraceFormat.Stall, DebugTraceFormat.StallName(who), ms);
            }
            _pingPending = false;
        };

        static void Watch(int generation)
        {
            while (_on && generation == Volatile.Read(ref _generation))
            {
                var now = Stopwatch.GetTimestamp();
                if (!_pingPending)
                {
                    _seenHandler = null;
                    Interlocked.Exchange(ref _pingSent, now);
                    _pingPending = true;
                    try { _ui.Post(Ping, null); }
                    catch (Exception) { _pingPending = false; } // the UI thread is gone (XrmToolBox closing): try again, or stop with the traces
                }
                else if (Ms(now - Interlocked.Read(ref _pingSent)) >= DebugTraceFormat.StallMs)
                {
                    var running = _running;
                    if (running != null) _seenHandler = running;
                }
                Thread.Sleep(20);
            }
        }

        // The header: versions, build, Windows, screen scaling and DPI awareness, tabs. Anything that can't be read is left unknown.
        static TraceHeader ReadHeader(DateTime started, int openTabs)
        {
            var header = new TraceHeader { Started = started, OpenTabs = openTabs };
            header.XrmRunVersion = typeof(DebugTraces).Assembly.GetName().Version?.ToString();
#if DEBUG
            header.Build = "Debug";
#else
            header.Build = "Release";
#endif
            try { header.XrmToolBoxVersion = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(); } catch (Exception) { }
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    var build = key?.GetValue("CurrentBuild") as string;
                    var ubr = key?.GetValue("UBR");
                    var display = key?.GetValue("DisplayVersion") as string;
                    if (build != null) header.Windows = "10.0." + build + (ubr == null ? "" : "." + ubr) + (string.IsNullOrEmpty(display) ? "" : " (" + display + ")");
                }
            }
            catch (Exception) { }
            try
            {
                var screen = GetDC(IntPtr.Zero);
                try
                {
                    // A DPI-unaware process sees a scaled-down desktop: the physical height over the height it sees, times its DPI.
                    var logical = GetDeviceCaps(screen, VertRes);
                    var physical = GetDeviceCaps(screen, DesktopVertRes);
                    var dpi = GetDeviceCaps(screen, LogPixelsY);
                    if (logical > 0 && dpi > 0) header.ScalingPercent = (int)Math.Round(100.0 * physical / logical * dpi / 96);
                }
                finally { ReleaseDC(IntPtr.Zero, screen); }
            }
            catch (Exception) { }
            try
            {
                if (GetProcessDpiAwareness(IntPtr.Zero, out var awareness) == 0)
                    header.DpiAwareness = awareness == 0 ? "Unaware" : awareness == 1 ? "System aware" : "Per-monitor aware";
            }
            catch (Exception) { } // before Windows 8.1
            var animations = new List<string>();
            if (SystemInformation.IsComboBoxAnimationEnabled) animations.Add("dropdown lists slide open");
            if (SystemInformation.IsMenuAnimationEnabled) animations.Add(SystemInformation.IsMenuFadeEnabled ? "menus fade" : "menus slide");
            header.Animations = animations.Count == 0 ? "off" : string.Join(", ", animations);
            return header;
        }

        const int VertRes = 10, LogPixelsY = 90, DesktopVertRes = 117;
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);
        [DllImport("shcore.dll")] static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);
    }
}
