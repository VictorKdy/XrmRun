using System.IO;
using System.Text;

namespace XrmRun.Host
{
    /// <summary>What an outside change to the opened script means for the editor (spec 10.4).</summary>
    public enum DiskChange
    {
        /// <summary>The file is what the editor last wrote or read (its own save): nothing to do.</summary>
        None,
        /// <summary>The file now holds the buffer's text: the buffer is clean again.</summary>
        SameAsBuffer,
        /// <summary>The buffer is clean: load the file.</summary>
        Reload,
        /// <summary>The buffer has unsaved edits: ask before loading the file.</summary>
        Ask
    }

    /// <summary>The editor's script file (spec 4.1, 10.4): UTF-8 with or without BOM, kept as it was.</summary>
    public static class ScriptFile
    {
        /// <summary>The file's text without its BOM; <paramref name="bom"/> says whether it had one.</summary>
        public static string Read(string path, out bool bom)
        {
            var bytes = File.ReadAllBytes(path);
            bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            return new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        }

        /// <summary>Writes the text as UTF-8, with a BOM when <paramref name="bom"/> is true.</summary>
        public static void Write(string path, string text, bool bom) => File.WriteAllText(path, text, new UTF8Encoding(bom));

        /// <summary>What the file read after an outside change means, given what the editor last wrote or read and its buffer.</summary>
        public static DiskChange Compare(string disk, bool diskBom, string lastDisk, bool lastBom, string buffer, bool dirty)
        {
            if (disk == lastDisk && diskBom == lastBom) return DiskChange.None;
            if (disk == buffer) return DiskChange.SameAsBuffer;
            return dirty ? DiskChange.Ask : DiskChange.Reload;
        }
    }

    /// <summary>One replacement that turns a text into another, over only the part that differs.</summary>
    public sealed class TextEdit
    {
        TextEdit(int start, int length, string insert)
        {
            Start = start;
            Length = length;
            Insert = insert;
        }

        public int Start { get; }
        /// <summary>How many characters of the old text are replaced.</summary>
        public int Length { get; }
        public string Insert { get; }

        /// <summary>The edit from <paramref name="before"/> to <paramref name="after"/>, past their common start and end; null when they are equal.</summary>
        public static TextEdit Between(string before, string after)
        {
            if (before == after) return null;
            var start = 0;
            while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
            var end = 0;
            while (end < before.Length - start && end < after.Length - start && before[before.Length - 1 - end] == after[after.Length - 1 - end]) end++;
            return new TextEdit(start, before.Length - start - end, after.Substring(start, after.Length - start - end));
        }
    }
}
