using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 8.3: the download mark (Zone.Identifier) taken off the files of the tool's cli folder, and nothing else.
    public class ScriptHostDownloadMarkTests : IDisposable
    {
        readonly string _root = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostDownloadMarkTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch (IOException) { }
        }

        string File(string relative, bool marked)
        {
            var path = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            System.IO.File.WriteAllText(path, "content");
            if (marked) Mark(path);
            return path;
        }

        // Writes the stream Windows adds to a downloaded file (.NET Framework refuses a path with a stream name, so through Win32).
        static void Mark(string path)
        {
            using (var handle = CreateFile(path + ":Zone.Identifier", 0x40000000 /* GENERIC_WRITE */, 0, IntPtr.Zero, 2 /* CREATE_ALWAYS */, 0x80, IntPtr.Zero))
            {
                Assert.False(handle.IsInvalid, "could not write the mark: error " + Marshal.GetLastWin32Error());
                using (var stream = new FileStream(handle, FileAccess.Write)) { var bytes = System.Text.Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n"); stream.Write(bytes, 0, bytes.Length); }
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [Fact]
        public void Removes_the_mark_from_every_file_of_the_cli_folder_and_keeps_the_files()
        {
            var cli = Path.Combine(_root, "Plugins", "XrmRun", "cli");
            var script = File(@"Plugins\XrmRun\cli\xrmrun.ps1", marked: true);
            var skill = File(@"Plugins\XrmRun\cli\skills\xrmrun\SKILL.md", marked: true);
            var clean = File(@"Plugins\XrmRun\cli\AGENT.md", marked: false);
            Assert.True(ScriptHost.HasDownloadMark(script));

            var result = ScriptHost.RemoveDownloadMarks(cli);

            Assert.Equal(new[] { script, skill }.OrderBy(f => f), result.Removed.OrderBy(f => f));
            Assert.Empty(result.Failed);
            Assert.False(ScriptHost.HasDownloadMark(script));
            Assert.False(ScriptHost.HasDownloadMark(skill));
            Assert.All(new[] { script, skill, clean }, f => Assert.Equal("content", System.IO.File.ReadAllText(f)));
        }

        [Fact]
        public void Leaves_files_outside_the_folder_marked()
        {
            File(@"Plugins\XrmRun\cli\xrmrun.ps1", marked: true);
            var dll = File(@"Plugins\XrmRun\Microsoft.CodeAnalysis.dll", marked: true);
            var other = File(@"Plugins\OtherTool\run.ps1", marked: true);

            ScriptHost.RemoveDownloadMarks(Path.Combine(_root, "Plugins", "XrmRun", "cli"));

            Assert.True(ScriptHost.HasDownloadMark(dll));
            Assert.True(ScriptHost.HasDownloadMark(other));
        }

        [Fact]
        public void A_missing_folder_changes_nothing()
        {
            var result = ScriptHost.RemoveDownloadMarks(Path.Combine(_root, "nothing here"));
            Assert.Empty(result.Removed);
            Assert.Empty(result.Failed);
        }
    }
}
