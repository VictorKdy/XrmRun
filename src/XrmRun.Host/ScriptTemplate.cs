using System;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using XrmRun.Host.Consts;

namespace XrmRun.Host
{
    /// <summary>
    /// Spec 10.4: the script New writes (the standard @host block, one [Step], an empty [Cleanup]; ScriptName = file name), where
    /// New and Save As may put a script, and the ScriptName that follows its file through Save As.
    /// </summary>
    static class ScriptTemplate
    {
        const string ClassMark = "__Class__";

        const string Text =
            "using Microsoft.Xrm.Sdk;\r\n" +
            "using XrmRun;\r\n" +
            "\r\n" +
            "public class " + ClassMark + " : IScript\r\n" +
            "{\r\n" +
            "    const string ScriptName = \"\";       // @host\r\n" +
            "    const string TargetEnv = \"\";        // @host type=env\r\n" +
            "    const bool DryRun = true;           // @host\r\n" +
            "    const bool BypassPlugins = false;   // @host\r\n" +
            "    const bool BypassFlows = false;     // @host\r\n" +
            "    const string RunAs = \"\";            // @host type=user\r\n" +
            "    const string Cleanup = \"Always\";    // @host options=Always|OnSuccess|Never\r\n" +
            "\r\n" +
            "    [Step(1, \"First step\")]\r\n" +
            "    public void FirstStep(Ctx ctx)\r\n" +
            "    {\r\n" +
            "        ctx.Log(\"Connected to \" + ctx.Run.Env);\r\n" +
            "    }\r\n" +
            "\r\n" +
            "    [Cleanup]\r\n" +
            "    public void Clean(Ctx ctx)\r\n" +
            "    {\r\n" +
            "    }\r\n" +
            "}\r\n";

        /// <summary>The template for the file <paramref name="path"/>, aimed at <paramref name="targetEnv"/> (left empty when the const grammar refuses it).</summary>
        public static string For(string path, string targetEnv)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var source = Text.Replace(ClassMark, ClassName(name));
            source = Set(source, HostConsts.ScriptName, name);
            return Set(source, HostConsts.TargetEnv, targetEnv?.Trim() ?? string.Empty);
        }

        static string Set(string source, string name, string value)
        {
            var rewrite = ConstRewrite.Of(source, name, value);
            return rewrite.Error == null ? rewrite.Source : source;
        }

        // The file name as a C# class name: its letters, digits and underscores; a leading digit gets an underscore, a keyword an @.
        static string ClassName(string fileName)
        {
            var name = new string(fileName.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            if (name.Length == 0) return "NewScript";
            if (char.IsDigit(name[0])) name = "_" + name;
            return SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
        }

        const string Api = "Script file";

        /// <summary>
        /// Why <paramref name="path"/> can't hold a script made by New or Save As, or null when it can: a .cs file inside the repo folder,
        /// outside the folders XrmRun keeps (as it really lands, junctions followed).
        /// </summary>
        public static string Check(string repoRoot, string path, bool mustBeNew = false)
        {
            if (string.IsNullOrEmpty(repoRoot)) return "Pick the repo folder first.";
            if (!string.Equals(Path.GetExtension(path ?? string.Empty), ".cs", StringComparison.OrdinalIgnoreCase)) return "A script file ends with .cs.";
            try
            {
                RepoPaths.Resolve(repoRoot, Api, path, out _);
                return mustBeNew && File.Exists(path) ? Path.GetFileName(path) + " already exists. Open it, or pick another name." : null;
            }
            catch (ArgumentException refused)
            {
                // RepoPaths prefixes its reason with the API name and speaks of the repo root, which the UI calls the repo folder.
                var prefix = Api + ": ";
                var reason = refused.Message.StartsWith(prefix, StringComparison.Ordinal) ? refused.Message.Substring(prefix.Length) : refused.Message;
                return reason.Replace("repo root", "repo folder");
            }
        }

        const string NewName = "NewScript";

        /// <summary>
        /// The file New suggests: in the folder of <paramref name="shownFile"/> when it is a script path inside the repo folder, else in
        /// <paramref name="scriptsFolder"/> (the repo folder when null); NewScript.cs, else the first of NewScript2.cs, NewScript3.cs...
        /// not taken there yet.
        /// </summary>
        public static string SuggestNew(string repoRoot, string scriptsFolder, string shownFile)
        {
            var folder = shownFile != null && Check(repoRoot, shownFile) == null ? Path.GetDirectoryName(shownFile) : scriptsFolder ?? repoRoot;
            var path = Path.Combine(folder, NewName + ".cs");
            for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, NewName + n + ".cs");
            return path;
        }

        /// <summary>
        /// The file Save As suggests: the tab's own <paramref name="file"/> when it is a script path inside the repo folder, else what
        /// New would suggest beside <paramref name="shownFile"/>.
        /// </summary>
        public static string SuggestSaveAs(string repoRoot, string scriptsFolder, string file, string shownFile) =>
            file != null && Check(repoRoot, file) == null ? file : SuggestNew(repoRoot, scriptsFolder, shownFile);

        /// <summary>
        /// The source after a Save As from <paramref name="oldPath"/> to <paramref name="newPath"/>: a ScriptName const that held the old file
        /// name now holds the new one, so the copy gets run folders and a state of its own. Any other source comes back as it was.
        /// </summary>
        public static string FollowScriptName(string source, string oldPath, string newPath)
        {
            if (oldPath == null) return source;
            var (consts, _) = ConstParser.Parse(source ?? string.Empty);
            var scriptName = consts.FirstOrDefault(c => c.Name == HostConsts.ScriptName && c.Tag == ConstTag.Host);
            if (scriptName == null || !Equals(scriptName.Value, Path.GetFileNameWithoutExtension(oldPath))) return source;
            return Set(source, HostConsts.ScriptName, Path.GetFileNameWithoutExtension(newPath));
        }
    }
}
