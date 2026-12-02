using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Host.Tests
{
    // Spec 10.3: the Explorer's tree read from the scripts root on disk.
    public class ScriptHostScriptTreeTests : IDisposable
    {
        readonly string _root = Path.Combine(Path.GetTempPath(), "XrmRunTests", Guid.NewGuid().ToString("N"));

        public ScriptHostScriptTreeTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch (IOException) { }
        }

        void Touch(string relative)
        {
            var path = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "// script");
        }

        static IEnumerable<string> Paths(IEnumerable<ScriptTreeNode> nodes) =>
            nodes.SelectMany(n => n.IsFolder ? Paths(n.Children) : new[] { n.Path });

        [Fact]
        public void Reads_the_scripts_under_the_folder_by_subfolder()
        {
            Touch(@"migrations\2026\Fix.cs");
            Touch(@"migrations\MigrateAccounts.cs");
            Touch("Hello.cs");
            Touch("notes.md");

            var tree = ScriptHost.ReadScriptTree(_root);

            Assert.Equal(new[] { @"migrations\2026\Fix.cs", @"migrations\MigrateAccounts.cs", "Hello.cs" }, Paths(tree.Roots));
        }

        [Fact]
        public void Leaves_out_git_xrmrun_bin_and_obj_folders()
        {
            Touch(@".git\hooks\Hook.cs");
            Touch(@".xrmrun\runs\Hello\20261130-105210-a3f9\script.cs");
            Touch(@"tools\bin\Debug\Generated.cs");
            Touch(@"tools\obj\AssemblyInfo.cs");
            Touch(@"tools\Kept.cs");

            var tree = ScriptHost.ReadScriptTree(_root);

            Assert.Equal(new[] { @"tools\Kept.cs" }, Paths(tree.Roots));
        }

        [Fact]
        public void A_folder_without_scripts_is_not_shown()
        {
            Directory.CreateDirectory(Path.Combine(_root, "empty"));
            Touch(@"out\accounts.csv");
            Touch("Hello.cs");

            var tree = ScriptHost.ReadScriptTree(_root);

            Assert.Equal(new[] { "Hello.cs" }, tree.Roots.Select(n => n.Name));
        }

        [Fact]
        public void Search_on_the_tree_read_from_disk_keeps_the_matching_scripts()
        {
            Touch(@"migrations\MigrateAccounts.cs");
            Touch(@"cleanup\Contacts.cs");

            var found = ScriptHost.ReadScriptTree(_root).Filter("ACCOUNT");

            Assert.Equal(new[] { @"migrations\MigrateAccounts.cs" }, Paths(found.Roots));
        }

        [Fact]
        public void A_folder_that_does_not_exist_gives_no_tree()
        {
            Assert.Null(ScriptHost.ReadScriptTree(Path.Combine(_root, "gone")));
            Assert.Null(ScriptHost.ReadScriptTree(null));
        }
    }
}
