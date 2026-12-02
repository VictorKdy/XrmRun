using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace XrmRun.Host
{
    /// <summary>
    /// A JSON array file written item by item as a run goes (writes.json, tracked.json; spec 9). The file is a valid JSON array after
    /// each item, so a crash or a Force stop leaves an accurate list. Others may read it while the run writes it, opening it with
    /// read-write sharing (as Get-Content does); the run keeps it open, so a reader can never make an append fail.
    /// </summary>
    sealed class LiveJsonArray : IDisposable
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        readonly FileStream _file;
        // Where the next item goes: just before the closing "\n]" (or "]" while the array is empty).
        long _end = 1;

        /// <summary>Creates the file with an empty array; fails if it exists.</summary>
        public LiveJsonArray(string path)
        {
            _file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
            try { Write("[]"); }
            catch
            {
                _file.Dispose();
                throw;
            }
        }

        /// <summary>Adds one item, serialized with Newtonsoft. Not thread-safe: callers serialize their appends.</summary>
        public void Append(object item)
        {
            var json = JsonConvert.SerializeObject(item, Formatting.Indented).Replace("\n", "\n  ");
            _file.Position = _end;
            Write((_end == 1 ? "\n  " : ",\n  ") + json);
            _end = _file.Position;
            Write("\n]");
        }

        void Write(string text)
        {
            var bytes = Utf8.GetBytes(text);
            _file.Write(bytes, 0, bytes.Length);
            _file.Flush();
        }

        public void Dispose() => _file.Dispose();
    }
}
