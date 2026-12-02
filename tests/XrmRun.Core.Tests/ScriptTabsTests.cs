using System.Collections.Generic;
using System.Linq;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 10.1, 10.4, 8.5: which script tab a file opens in, which tab a bridge run lands in, and the files a new session reopens.
    public class ScriptTabsTests
    {
        const string Dev = "dev-connection", Uat = "uat-connection";
        const string Migrate = @"C:\repos\contoso\scripts\MigrateAccounts.cs";
        const string Cleanup = @"C:\repos\contoso\scripts\CleanupContacts.cs";

        static TabEntry File(string path, string connection = Dev, bool busy = false) => new TabEntry(path, connection, busy, false);
        static TabEntry Starter(string connection = Dev) => new TabEntry(null, connection, false, true);
        static TabEntry Untitled(string connection = Dev, bool busy = false) => new TabEntry(null, connection, busy, false);

        // Spec 10.2: a tab moved to another connection, where the file may already be open in a tab of its own.
        [Fact]
        public void Retargeting_a_tab_to_a_connection_where_its_file_is_open_finds_that_tab()
        {
            var tabs = new[] { File(Migrate, Dev), File(Cleanup, Dev), File(Migrate, Uat) };

            Assert.Equal(2, ScriptTabs.OpenElsewhere(tabs, 0, Uat));
        }

        [Fact]
        public void Retargeting_a_tab_whose_file_is_not_open_on_the_connection_finds_none()
        {
            var tabs = new[] { File(Migrate, Dev), File(Migrate.Replace("Migrate", "Other"), Uat) };

            Assert.Equal(-1, ScriptTabs.OpenElsewhere(tabs, 0, Uat));
        }

        [Fact]
        public void Retargeting_a_tab_to_its_own_connection_finds_none()
        {
            var tabs = new[] { File(Migrate, Uat) };

            Assert.Equal(-1, ScriptTabs.OpenElsewhere(tabs, 0, Uat));
        }

        [Fact]
        public void An_unsaved_buffer_can_go_to_any_connection()
        {
            var tabs = new[] { Untitled(Dev), Untitled(Uat), Starter(Uat) };

            Assert.Equal(-1, ScriptTabs.OpenElsewhere(tabs, 0, Uat));
        }

        // Spec 10.4: Save As never opens a file twice on one connection.
        [Fact]
        public void Save_As_onto_a_file_open_in_another_tab_on_the_same_connection_is_refused()
        {
            var tabs = new[] { File(Cleanup, Dev), File(Migrate.ToUpperInvariant(), Dev) };

            Assert.Equal("MigrateAccounts.cs is open in another tab. Close that tab first, or pick another name.", ScriptTabs.RefuseSaveAs(tabs, 0, Migrate));
        }

        [Fact]
        public void Save_As_onto_a_file_open_only_on_another_connection_is_allowed()
        {
            var tabs = new[] { File(Cleanup, Dev), File(Migrate, Uat) };

            Assert.Null(ScriptTabs.RefuseSaveAs(tabs, 0, Migrate));
        }

        [Fact]
        public void Save_As_of_an_untitled_buffer_onto_a_free_file_is_allowed()
        {
            var tabs = new[] { Untitled(Dev), Untitled(Dev), File(Cleanup, Dev) };

            Assert.Null(ScriptTabs.RefuseSaveAs(tabs, 0, Migrate));
        }

        [Fact]
        public void Opening_a_file_already_open_focuses_its_tab()
        {
            var tabs = new[] { File(Cleanup), File(Migrate) };

            var choice = ScriptTabs.ForOpen(tabs, 0, Migrate);

            Assert.Equal(TabChoiceKind.Existing, choice.Kind);
            Assert.Equal(1, choice.Index);
            Assert.True(choice.BringToFront);
        }

        [Fact]
        public void The_same_file_is_found_whatever_its_case_or_dots()
        {
            var tabs = new[] { File(Migrate) };

            Assert.Equal(0, ScriptTabs.ForOpen(tabs, 0, @"c:\REPOS\contoso\scripts\..\scripts\migrateaccounts.cs").Index);
        }

        [Fact]
        public void A_file_not_open_gets_a_new_tab()
        {
            var choice = ScriptTabs.ForOpen(new[] { File(Cleanup), Untitled() }, 0, Migrate);

            Assert.Equal(TabChoiceKind.New, choice.Kind);
            Assert.Equal(-1, choice.Index);
            Assert.True(choice.BringToFront);
        }

        [Fact]
        public void A_file_takes_the_place_of_the_untouched_starter_tab()
        {
            var choice = ScriptTabs.ForOpen(new[] { File(Cleanup), Starter() }, 0, Migrate);

            Assert.Equal(TabChoiceKind.Starter, choice.Kind);
            Assert.Equal(1, choice.Index);
        }

        [Fact]
        public void Opening_prefers_the_tab_on_the_shown_tabs_connection()
        {
            var tabs = new[] { File(Migrate, Dev), File(Migrate, Uat), File(Cleanup, Uat) };

            Assert.Equal(1, ScriptTabs.ForOpen(tabs, 2, Migrate).Index);
            Assert.Equal(0, ScriptTabs.ForOpen(tabs, 0, Migrate).Index);
        }

        [Fact]
        public void Opening_focuses_a_tab_on_another_connection_rather_than_open_the_file_twice()
        {
            var tabs = new[] { File(Cleanup, Dev), File(Migrate, Uat) };

            var choice = ScriptTabs.ForOpen(tabs, 0, Migrate);

            Assert.Equal(TabChoiceKind.Existing, choice.Kind);
            Assert.Equal(1, choice.Index);
        }

        [Fact]
        public void A_bridge_run_lands_in_the_tab_showing_its_file_on_the_bridges_connection()
        {
            var tabs = new[] { File(Migrate, Uat), File(Cleanup, Dev), File(Migrate, Dev) };

            var choice = ScriptTabs.ForBridgeRun(tabs, 1, Migrate, Dev);

            Assert.Equal(TabChoiceKind.Existing, choice.Kind);
            Assert.Equal(2, choice.Index);
        }

        [Fact]
        public void A_bridge_run_of_a_file_open_only_on_another_connection_opens_a_new_tab()
        {
            var choice = ScriptTabs.ForBridgeRun(new[] { File(Migrate, Uat) }, 0, Migrate, Dev);

            Assert.Equal(TabChoiceKind.New, choice.Kind);
        }

        [Fact]
        public void A_bridge_run_of_a_file_not_open_takes_the_untouched_starter_tab_of_its_connection()
        {
            Assert.Equal(TabChoiceKind.Starter, ScriptTabs.ForBridgeRun(new[] { File(Cleanup), Starter() }, 0, Migrate, Dev).Kind);
            Assert.Equal(TabChoiceKind.New, ScriptTabs.ForBridgeRun(new[] { File(Cleanup), Starter(Uat) }, 0, Migrate, Dev).Kind);
        }

        [Fact]
        public void A_bridge_run_lands_in_its_files_tab_even_while_that_tab_is_busy()
        {
            // The request then waits for that tab (spec 8.2); another tab never takes it.
            var choice = ScriptTabs.ForBridgeRun(new[] { File(Migrate, Dev, busy: true), Starter() }, 1, Migrate, Dev);

            Assert.Equal(TabChoiceKind.Existing, choice.Kind);
            Assert.Equal(0, choice.Index);
        }

        [Fact]
        public void A_bridge_run_is_shown_unless_the_shown_tab_has_a_run_of_its_own()
        {
            var idle = new[] { File(Cleanup), File(Migrate) };
            var busy = new[] { File(Cleanup, busy: true), File(Migrate) };

            Assert.True(ScriptTabs.ForBridgeRun(idle, 0, Migrate, Dev).BringToFront);
            Assert.False(ScriptTabs.ForBridgeRun(busy, 0, Migrate, Dev).BringToFront);
            Assert.False(ScriptTabs.ForBridgeRun(busy, 0, @"C:\repos\contoso\scripts\New.cs", Dev).BringToFront);
        }

        [Fact]
        public void A_bridge_run_in_the_shown_tab_stays_shown()
        {
            Assert.True(ScriptTabs.ForBridgeRun(new[] { File(Migrate, busy: true) }, 0, Migrate, Dev).BringToFront);
        }

        [Fact]
        public void A_tab_is_found_by_file_on_one_connection_or_on_any()
        {
            var tabs = new[] { File(Migrate, Uat), File(Cleanup, Dev) };

            Assert.Equal(-1, ScriptTabs.IndexOf(tabs, Migrate, Dev));
            Assert.Equal(0, ScriptTabs.IndexOf(tabs, Migrate, null));
            Assert.Equal(1, ScriptTabs.IndexOf(tabs, Cleanup, Dev));
            Assert.Equal(-1, ScriptTabs.IndexOf(tabs, null, null));
        }

        [Fact]
        public void A_new_session_reopens_the_saved_files_that_still_exist_once_each_in_order()
        {
            var onDisk = new HashSet<string> { Migrate, Cleanup };
            var saved = new[] { Cleanup, @"C:\repos\contoso\scripts\Deleted.cs", Migrate, @"c:\repos\contoso\scripts\cleanupcontacts.cs", "", null, @"scripts\Relative.cs" };

            var reopened = ScriptTabs.SessionToRestore(saved, onDisk.Contains);

            Assert.Equal(new[] { Cleanup, Migrate }, reopened.ToArray());
        }

        [Fact]
        public void No_saved_session_reopens_nothing()
        {
            Assert.Empty(ScriptTabs.SessionToRestore(null, _ => true));
        }

        [Fact]
        public void Closing_with_unsaved_tabs_lists_them_by_file_name()
        {
            Assert.Equal("These tabs have unsaved edits:\n\nMigrateAccounts.cs\nCleanupContacts.cs\n\nSave them before XrmRun closes?",
                ScriptTabs.UnsavedOnClose(new[] { Migrate, Cleanup }));
        }

        [Fact]
        public void Closing_with_an_unsaved_Untitled_tab_says_Save_all_asks_for_its_file()
        {
            Assert.Equal("These tabs have unsaved edits:\n\nUntitled\nMigrateAccounts.cs\n\nSave them before XrmRun closes? Save all asks where to save Untitled.",
                ScriptTabs.UnsavedOnClose(new[] { null, Migrate }));
        }
    }
}
