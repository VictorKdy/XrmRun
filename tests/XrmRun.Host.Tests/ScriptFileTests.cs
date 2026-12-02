using System;
using System.IO;
using System.Text;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 4.1, 10.4: the editor's file helpers: BOM kept on save, the smallest buffer edit, what an outside change does.
    public class ScriptFileTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptFileTests() => Directory.CreateDirectory(_dir);

        public void Dispose() => Directory.Delete(_dir, true);

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_script_reads_without_its_BOM_and_saves_with_the_BOM_it_had(bool bom)
        {
            var path = Path.Combine(_dir, "Outbox.cs");
            File.WriteAllText(path, "using XrmRun;\r\n// é\r\n", new UTF8Encoding(bom));

            var text = ScriptFile.Read(path, out var hadBom);
            ScriptFile.Write(path, text.Replace("é", "è"), hadBom);

            Assert.Equal("using XrmRun;\r\n// é\r\n", text);
            Assert.Equal(bom, hadBom);
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(bom, bytes.Length > 2 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            Assert.Equal("using XrmRun;\r\n// è\r\n", ScriptFile.Read(path, out _));
        }

        [Theory]
        [InlineData("const int A = 120; // @param", "const int A = 300; // @param", 14, 2, "30")]
        [InlineData("a = 1;\r\nb = 2;\r\n", "a = 1;\r\nb = 2;\r\nc = 3;\r\n", 16, 0, "c = 3;\r\n")]
        [InlineData("x \"SharePoint\" y", "x \"Outlook\" y", 3, 10, "Outlook")]
        [InlineData("aaa", "aa", 2, 1, "")]
        public void The_buffer_edit_covers_only_what_differs(string before, string after, int start, int length, string insert)
        {
            var edit = TextEdit.Between(before, after);

            Assert.Equal((start, length, insert), (edit.Start, edit.Length, edit.Insert));
            Assert.Equal(after, before.Substring(0, edit.Start) + edit.Insert + before.Substring(edit.Start + edit.Length));
        }

        [Fact]
        public void No_buffer_edit_for_the_same_text() => Assert.Null(TextEdit.Between("same", "same"));

        [Theory]
        [InlineData("v1", true, "v1", true, "v2", false, DiskChange.None)]      // the file is what this pane last wrote or read
        [InlineData("v1", false, "v1", true, "v1", false, DiskChange.SameAsBuffer)] // only the BOM changed
        [InlineData("v2", true, "v1", true, "v2", true, DiskChange.SameAsBuffer)]
        [InlineData("v2", true, "v1", true, "v1", false, DiskChange.Reload)]
        [InlineData("v2", true, "v1", true, "v1 edited", true, DiskChange.Ask)]
        public void An_outside_change_reloads_a_clean_buffer_and_asks_for_a_dirty_one(string disk, bool diskBom, string lastDisk, bool lastBom, string buffer, bool dirty, DiskChange expected)
        {
            Assert.Equal(expected, ScriptFile.Compare(disk, diskBom, lastDisk, lastBom, buffer, dirty));
        }
    }
}
