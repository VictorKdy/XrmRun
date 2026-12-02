using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// The included files of a script (spec 4.2, ADR-0007): its <c>// @include &lt;path&gt;</c> lines at the top, each a .cs file inside
    /// the scripts folder (never inside .xrmrun, .git, bin or obj), read fresh from disk, holding helpers only. Every broken rule is
    /// an <see cref="ErrorCode"/> error: on the script's <c>@include</c> line, or on the included file's own line for a rule its
    /// content breaks.
    /// </summary>
    static class ScriptIncludes
    {
        /// <summary>The code of every include error, listed with the compile errors.</summary>
        public const string ErrorCode = "XR0004";

        static readonly Regex IncludeComment = new Regex(@"^//\s*@include(?:\s+(?<path>.*))?$");
        static readonly Regex TaggedConst = new Regex(@"^//\s*@(host|param)(\s|$)");
        static readonly string[] ScriptOnlyAttributes = { "Step", "Cleanup", "Scenario" };

        /// <summary>
        /// The files the source's <c>@include</c> lines name, in their order, read and checked; empty when it has none. A broken
        /// rule adds its error to <paramref name="errors"/>; the files are then of no use (the caller stops before compiling).
        /// </summary>
        /// <param name="scriptsRoot">The scripts folder the paths are relative to (spec 10.3), a full path; null when there is none.</param>
        /// <param name="scriptPath">The script's own file, which it can't include; null for a buffer never saved.</param>
        public static IReadOnlyList<IncludedSource> Read(string source, string scriptsRoot, string scriptPath, List<CompileDiagnostic> errors)
        {
            var lines = Lines(CSharpSyntaxTree.ParseText(source ?? string.Empty, new CSharpParseOptions(LanguageVersion.Latest)), out var misplaced);
            foreach (var line in misplaced)
                errors.Add(line.Error("An @include line goes at the top of the script, before the first using or declaration."));
            var included = new List<IncludedSource>();
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines)
            {
                var file = Resolve(line, scriptsRoot, scriptPath, out var problem);
                if (file == null)
                {
                    errors.Add(line.Error("@include " + line.Path + ": " + problem));
                    continue;
                }
                if (seen.TryGetValue(file.FullPath, out var first))
                {
                    errors.Add(line.Error("@include " + line.Path + ": already included on line " + first + "."));
                    continue;
                }
                seen.Add(file.FullPath, line.Line);
                errors.AddRange(CheckContent(file));
                included.Add(file);
            }
            return included;
        }

        // The @include comments of the tree: those in the leading trivia of its first token (the top, before any using or
        // declaration), and the misplaced ones anywhere else.
        static List<IncludeLine> Lines(SyntaxTree tree, out List<IncludeLine> misplaced)
        {
            var top = new List<IncludeLine>();
            misplaced = new List<IncludeLine>();
            var root = tree.GetRoot();
            var header = root.GetFirstToken(includeZeroWidth: true).LeadingTrivia.Span;
            foreach (var comment in root.DescendantTrivia(descendIntoTrivia: true).Where(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia)))
            {
                var match = IncludeComment.Match(comment.ToString().TrimEnd());
                if (!match.Success) continue;
                var position = comment.GetLocation().GetLineSpan().StartLinePosition;
                var line = new IncludeLine(Unquoted(match.Groups["path"].Value.Trim()), position.Line + 1, position.Character + 1);
                (header.Contains(comment.Span) ? top : misplaced).Add(line);
            }
            return top;
        }

        static string Unquoted(string path) =>
            path.Length >= 2 && path[0] == '"' && path[path.Length - 1] == '"' ? path.Substring(1, path.Length - 2).Trim() : path;

        // The file a line names, read; null and why when it can't be included.
        static IncludedSource Resolve(IncludeLine line, string scriptsRoot, string scriptPath, out string problem)
        {
            problem = null;
            var path = line.Path;
            if (path.Length == 0)
            {
                problem = "the line needs a path relative to the scripts folder, such as // @include helpers/Finders.cs.";
                return null;
            }
            if (string.IsNullOrEmpty(scriptsRoot))
            {
                problem = "XrmRun has no scripts folder yet. Pick the repo folder in Settings.";
                return null;
            }
            if (path.Split('/', '\\').Any(RepoPaths.IsDeviceName))
            {
                problem = "the path names a Windows device, not a file.";
                return null;
            }
            if (Path.IsPathRooted(path))
            {
                problem = "the path must be relative to the scripts folder.";
                return null;
            }
            string root, full;
            try
            {
                root = Path.GetFullPath(scriptsRoot).TrimEnd(Path.DirectorySeparatorChar);
                full = Path.GetFullPath(Path.Combine(root, path));
            }
            catch (Exception invalid) when (invalid is ArgumentException || invalid is NotSupportedException || invalid is PathTooLongException)
            {
                problem = "the path is not a valid file path.";
                return null;
            }
            if (!RepoPaths.IsUnder(full, root))
            {
                problem = "the file is outside the scripts folder (" + root + ").";
                return null;
            }
            if (!File.Exists(full))
            {
                problem = "no such file in the scripts folder.";
                return null;
            }
            string real, realRoot;
            try
            {
                realRoot = RepoPaths.RealPath(root);
                real = RepoPaths.RealPath(full);
            }
            catch (IOException unreadable)
            {
                problem = "XrmRun can't check where it leads: " + unreadable.Message;
                return null;
            }
            // As it really lands: a junction in the scripts folder can point anywhere.
            if (!RepoPaths.IsUnder(real, realRoot))
            {
                problem = "the file is outside the scripts folder (" + root + ").";
                return null;
            }
            var relative = real.Substring(realRoot.Length + 1);
            var folders = relative.Split(Path.DirectorySeparatorChar);
            // The folders the Explorer hides (.xrmrun, .git, bin, obj), at any depth: never a script's helpers.
            var hidden = folders.Take(folders.Length - 1).FirstOrDefault(ScriptTree.IsHidden);
            if (hidden != null)
            {
                problem = "a file inside " + hidden + " can't be included.";
                return null;
            }
            if (!string.Equals(Path.GetExtension(real), ".cs", StringComparison.OrdinalIgnoreCase))
            {
                problem = "an included file is a .cs file.";
                return null;
            }
            if (scriptPath != null && SameFile(real, scriptPath))
            {
                problem = "that is the script itself.";
                return null;
            }
            byte[] bytes;
            try { bytes = File.ReadAllBytes(real); }
            catch (Exception unreadable) when (unreadable is IOException || unreadable is UnauthorizedAccessException || unreadable is System.Security.SecurityException)
            {
                problem = "XrmRun can't read it: " + unreadable.Message;
                return null;
            }
            return new IncludedSource(relative.Replace('\\', '/'), real, bytes);
        }

        static bool SameFile(string real, string scriptPath)
        {
            try { return string.Equals(real, RepoPaths.RealPath(Path.GetFullPath(scriptPath)), StringComparison.OrdinalIgnoreCase); }
            catch (Exception unreadable) when (unreadable is IOException || unreadable is ArgumentException || unreadable is NotSupportedException) { return false; }
        }

        // Spec 4.2: an included file holds helpers only; what belongs to the script is refused on the included file's own line.
        static IEnumerable<CompileDiagnostic> CheckContent(IncludedSource file)
        {
            var tree = file.Tree;
            var root = tree.GetRoot();
            CompileDiagnostic At(SyntaxNodeOrToken where, string message)
            {
                var position = where.GetLocation().GetLineSpan().StartLinePosition;
                return new CompileDiagnostic(ErrorCode, position.Line + 1, position.Character + 1, message, file.Path);
            }
            foreach (var comment in root.DescendantTrivia(descendIntoTrivia: true).Where(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia)))
            {
                if (!IncludeComment.IsMatch(comment.ToString().TrimEnd())) continue;
                var position = comment.GetLocation().GetLineSpan().StartLinePosition;
                yield return new CompileDiagnostic(ErrorCode, position.Line + 1, position.Character + 1,
                    "An included file can't include another file: put the @include line in the script.", file.Path);
            }
            foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
                if (type.BaseList != null && type.BaseList.Types.Any(t => RightmostName(t.Type) == "IScript"))
                    yield return At(type.Identifier, "An included file holds helpers only: the IScript class goes in the script.");
            foreach (var attribute in root.DescendantNodes().OfType<AttributeSyntax>())
            {
                var name = RightmostName(attribute.Name);
                if (name.EndsWith("Attribute", StringComparison.Ordinal)) name = name.Substring(0, name.Length - "Attribute".Length);
                if (ScriptOnlyAttributes.Contains(name))
                    yield return At(attribute, "An included file holds helpers only: [" + name + "] goes in the script.");
            }
            foreach (var field in root.DescendantNodes().OfType<FieldDeclarationSyntax>())
            {
                if (!field.Modifiers.Any(SyntaxKind.ConstKeyword)) continue;
                var comment = field.SemicolonToken.TrailingTrivia.FirstOrDefault(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia));
                if (comment.IsKind(SyntaxKind.SingleLineCommentTrivia) && TaggedConst.IsMatch(comment.ToString()))
                    yield return At(field, "An included file holds helpers only: @host and @param consts go in the script.");
            }
        }

        static string RightmostName(NameSyntax name)
        {
            switch (name)
            {
                case QualifiedNameSyntax qualified: return qualified.Right.Identifier.Text;
                case AliasQualifiedNameSyntax alias: return alias.Name.Identifier.Text;
                case SimpleNameSyntax simple: return simple.Identifier.Text;
                default: return name.ToString();
            }
        }

        static string RightmostName(TypeSyntax type) => type is NameSyntax name ? RightmostName(name) : type.ToString();

        sealed class IncludeLine
        {
            public IncludeLine(string path, int line, int column)
            {
                Path = path;
                Line = line;
                Column = column;
            }

            /// <summary>The path as written, without surrounding quotes.</summary>
            public string Path { get; }
            public int Line { get; }
            public int Column { get; }

            public CompileDiagnostic Error(string message) => new CompileDiagnostic(ErrorCode, Line, Column, message);
        }
    }

    /// <summary>One included file as read for a run or a validate: its bytes, their text and hash, and its syntax tree.</summary>
    sealed class IncludedSource
    {
        public IncludedSource(string path, string fullPath, byte[] bytes)
        {
            Path = path;
            FullPath = fullPath;
            Bytes = bytes;
            var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            Text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            using (var sha = SHA256.Create()) Sha256 = string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2")));
            // The tree carries the path, so a compile error or a code guard block in it names the file.
            Tree = CSharpSyntaxTree.ParseText(Text, options: new CSharpParseOptions(LanguageVersion.Latest), path: path, encoding: Encoding.UTF8);
        }

        /// <summary>Relative to the scripts folder, with forward slashes, as it really lands (junctions followed).</summary>
        public string Path { get; }
        public string FullPath { get; }
        /// <summary>The bytes read, which the run folder copies and <see cref="Sha256"/> hashes.</summary>
        public byte[] Bytes { get; }
        public string Text { get; }
        public string Sha256 { get; }
        public SyntaxTree Tree { get; }

        public IncludedFile ToResult() => new IncludedFile(Path, Sha256);
    }
}
