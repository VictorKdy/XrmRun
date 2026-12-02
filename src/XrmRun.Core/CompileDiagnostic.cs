namespace XrmRun.Core
{
    /// <summary>One compile error. Line and column start at 1.</summary>
    public sealed class CompileDiagnostic
    {
        /// <param name="file">The included file the error is in, as its <c>@include</c> line names it (spec 4.2); null for the script itself.</param>
        public CompileDiagnostic(string code, int line, int column, string message, string file = null)
        {
            Code = code;
            Line = line;
            Column = column;
            Message = message;
            File = string.IsNullOrEmpty(file) ? null : file;
        }

        public string Code { get; }
        public int Line { get; }
        public int Column { get; }
        public string Message { get; }
        /// <summary>The included file the line is in (<c>helpers/Finders.cs</c>); null when it is in the script.</summary>
        public string File { get; }

        /// <summary><c>CS0103 (4,9): message</c>, or <c>CS0103 helpers/Finders.cs (4,9): message</c> in an included file.</summary>
        public override string ToString() => Code + (File == null ? "" : " " + File) + " (" + Line + "," + Column + "): " + Message;
    }
}
