using System.Collections.Generic;
using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 10.3: the Explorer's tree of the scripts root, its search by file name, and which disk changes concern it.
    public class ScriptTreeTests
    {
        // The tree as lines, one per node, indented two spaces per level; folders end with a backslash.
        static IEnumerable<string> Lines(IEnumerable<ScriptTreeNode> nodes, int depth = 0) =>
            nodes.SelectMany(n => new[] { new string(' ', depth * 2) + n.Name + (n.IsFolder ? "\\" : "") }.Concat(Lines(n.Children, depth + 1)));

        static string[] Lines(ScriptTree tree) => Lines(tree.Roots).ToArray();

        [Fact]
        public void Builds_folders_first_then_files_each_sorted_by_name()
        {
            var tree = ScriptTree.Build(new[] { @"zeta.cs", @"migrations\MigrateAccounts.cs", @"alpha.cs", @"migrations\2026\Fix.cs", @"cleanup\Contacts.cs" });

            Assert.Equal(new[] { "cleanup\\", "  Contacts.cs", "migrations\\", "  2026\\", "    Fix.cs", "  MigrateAccounts.cs", "alpha.cs", "zeta.cs" }, Lines(tree));
        }

        [Fact]
        public void Each_node_knows_its_path_from_the_scripts_root()
        {
            var tree = ScriptTree.Build(new[] { "migrations/2026/Fix.cs" });

            var folder = tree.Roots.Single().Children.Single();
            Assert.Equal(@"migrations\2026", folder.Path);
            Assert.Equal(@"migrations\2026\Fix.cs", folder.Children.Single().Path);
            Assert.False(folder.Children.Single().IsFolder);
        }

        [Theory]
        [InlineData(@".git\hooks\Hook.cs")]
        [InlineData(@".xrmrun\runs\Hello\20261130-105210-a3f9\script.cs")]
        [InlineData(@"src\bin\Debug\Generated.cs")]
        [InlineData(@"src\obj\Debug\AssemblyInfo.cs")]
        [InlineData(@"BIN\Old.cs")]
        public void Leaves_out_files_inside_hidden_folders(string hidden)
        {
            var tree = ScriptTree.Build(new[] { hidden, @"src\Kept.cs" });

            Assert.Equal(new[] { "src\\", "  Kept.cs" }, Lines(tree));
        }

        [Fact]
        public void Lists_only_scripts()
        {
            var tree = ScriptTree.Build(new[] { "notes.md", "out.csv", "Hello.CS", "Hello.csx" });

            Assert.Equal(new[] { "Hello.CS" }, Lines(tree));
            Assert.Equal(1, tree.FileCount);
        }

        [Fact]
        public void A_folder_whose_name_only_contains_a_hidden_name_is_kept()
        {
            var tree = ScriptTree.Build(new[] { @"binders\A.cs", @"objects\B.cs", @"my.git\C.cs" });

            Assert.Equal(3, tree.FileCount);
        }

        [Fact]
        public void Search_keeps_files_whose_name_contains_the_text_ignoring_case_with_their_folders()
        {
            var tree = ScriptTree.Build(new[] { @"migrations\MigrateAccounts.cs", @"migrations\Contacts.cs", @"cleanup\OldAccounts.cs", "Hello.cs" });

            var found = tree.Filter("accounts");

            Assert.Equal(new[] { "cleanup\\", "  OldAccounts.cs", "migrations\\", "  MigrateAccounts.cs" }, Lines(found));
            Assert.Equal(2, found.FileCount);
        }

        [Fact]
        public void Search_looks_at_the_file_name_never_at_its_folders()
        {
            var tree = ScriptTree.Build(new[] { @"migrations\Hello.cs" });

            Assert.Empty(tree.Filter("migr").Roots);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        public void An_empty_search_keeps_the_whole_tree(string query)
        {
            var tree = ScriptTree.Build(new[] { @"migrations\Hello.cs", "Other.cs" });

            Assert.Equal(Lines(tree), Lines(tree.Filter(query)));
        }

        [Fact]
        public void Search_ignores_the_spaces_around_the_text()
        {
            var tree = ScriptTree.Build(new[] { "Hello.cs", "Other.cs" });

            Assert.Equal(new[] { "Hello.cs" }, Lines(tree.Filter(" hello ")));
        }

        [Fact]
        public void The_note_says_why_the_tree_is_empty()
        {
            var tree = ScriptTree.Build(new[] { "Hello.cs" });

            Assert.Equal("No repo folder yet. Pick one in Settings.", ScriptTree.EmptyNote(null, null, ""));
            Assert.Equal(@"Folder not found: C:\repos\contoso\scripts", ScriptTree.EmptyNote(@"C:\repos\contoso\scripts", null, ""));
            Assert.Equal("No script in this folder yet.", ScriptTree.EmptyNote(@"C:\repos\contoso", ScriptTree.Build(new string[0]), ""));
            Assert.Equal("No script matches \"zzz\".", ScriptTree.EmptyNote(@"C:\repos\contoso", tree, " zzz "));
            Assert.Null(ScriptTree.EmptyNote(@"C:\repos\contoso", tree, "hel"));
        }

        [Theory]
        [InlineData(@"migrations\New.cs", true)]
        [InlineData(@"migrations", true)]
        [InlineData(@".git\index.lock", false)]
        [InlineData(@".git", false)]
        [InlineData(@".xrmrun\runs\Hello\latest.json", false)]
        [InlineData(@"src\XrmRun.Core\obj\Debug\x.cs", false)]
        [InlineData(@"src\bin", false)]
        public void A_disk_change_concerns_the_tree_unless_it_is_inside_a_hidden_folder(string path, bool concerns)
        {
            Assert.Equal(concerns, ScriptTree.Concerns(path));
        }
    }
}
