namespace XrmRun.Host.Tests
{
    static class TestScripts
    {
        /// <summary>The line that lets a test script run against the test alias <c>dev</c> (spec 4.3: no TargetEnv, no run).</summary>
        public const string TargetDev = "const string TargetEnv = \"dev\"; // @host";

        /// <summary>
        /// The source with <see cref="TargetDev"/> added as the last member of its last class, unless it sets TargetEnv itself.
        /// Added at the end, so the line and column of everything before it stay as written.
        /// </summary>
        public static string TargetingDev(string source)
        {
            var end = source.LastIndexOf('}');
            if (source.Contains("TargetEnv") || end < 0) return source;
            return source.Substring(0, end) + "\n    " + TargetDev + "\n" + source.Substring(end);
        }
    }

    /// <summary>
    /// A gate a test script waits on until the test opens it: a script's finally block outlasts a Force stop by this handshake, not
    /// by holding its thread a fixed time, so the test does not depend on how fast the machine is. Scripts run in the test's
    /// AppDomain, so the gate is a value set on it, one key per gate.
    /// </summary>
    sealed class ReleaseGate
    {
        readonly string _key = "xrmrun-test-release-" + System.Guid.NewGuid().ToString("N");

        /// <summary>A C# statement for the script: sleeps until the gate opens (at most <see cref="TestTiming.Deadline"/>, so a failed test leaves no thread behind).</summary>
        public string Wait => "{ var waited = System.Diagnostics.Stopwatch.StartNew(); while (System.AppDomain.CurrentDomain.GetData(\"" + _key
            + "\") == null && waited.ElapsedMilliseconds < " + TestTiming.Deadline + ") System.Threading.Thread.Sleep(10); }";

        public void Open() => System.AppDomain.CurrentDomain.SetData(_key, true);
    }
}
