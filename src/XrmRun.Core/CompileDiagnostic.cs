namespace XrmRun.Core
{
    /// <summary>One compile error. Line and column start at 1.</summary>
    public sealed class CompileDiagnostic
    {
        public CompileDiagnostic(string code, int line, int column, string message)
        {
            Code = code;
            Line = line;
            Column = column;
            Message = message;
        }

        public string Code { get; }
        public int Line { get; }
        public int Column { get; }
        public string Message { get; }

        public override string ToString() => Code + " (" + Line + "," + Column + "): " + Message;
    }
}
