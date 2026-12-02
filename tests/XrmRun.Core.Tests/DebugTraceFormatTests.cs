using System;
using System.Linq;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class DebugTraceFormatTests
    {
        [Fact]
        public void Writes_time_kind_name_and_milliseconds()
        {
            var line = DebugTraceFormat.Line(new DateTime(2026, 12, 2, 14, 3, 21, 507), DebugTraceFormat.Handler, "toolbar Run", 42);

            Assert.Equal("14:03:21.507 · handler · toolbar Run · 42 ms", line);
        }

        [Fact]
        public void Names_a_stall_after_the_handler_that_ran_or_outside_XrmRun()
        {
            Assert.Equal("in side pane tab switch", DebugTraceFormat.StallName("side pane tab switch"));
            Assert.Equal("outside XrmRun", DebugTraceFormat.StallName(null));
        }

        [Fact]
        public void Header_names_the_versions_the_build_the_screen_and_the_tabs()
        {
            var header = DebugTraceFormat.Header(new TraceHeader
            {
                Started = new DateTime(2026, 12, 2, 14, 3, 21), XrmRunVersion = "1.2026.12.1", Build = "Release", XrmToolBoxVersion = "1.2026.9.78",
                Windows = "10.0.26100.2033 (24H2)", ScalingPercent = 150, DpiAwareness = "Unaware", Animations = "dropdown lists slide open, menus fade", OpenTabs = 6
            });

            Assert.Equal("XrmRun debug traces · started 2026-12-02 14:03:21", header[0]);
            Assert.Contains("XrmRun 1.2026.12.1 · Release build", header);
            Assert.Contains("XrmToolBox 1.2026.9.78", header);
            Assert.Contains("Windows 10.0.26100.2033 (24H2)", header);
            Assert.Contains("Screen scaling 150 % · DPI awareness Unaware", header);
            Assert.Contains("Windows animations dropdown lists slide open, menus fade", header);
            Assert.Contains("Script tabs open 6", header);
        }

        [Fact]
        public void Header_says_unknown_for_what_could_not_be_read()
        {
            var header = DebugTraceFormat.Header(new TraceHeader { Started = DateTime.Now });

            Assert.Contains("XrmToolBox unknown", header);
            Assert.Contains("Screen scaling unknown · DPI awareness unknown", header);
        }

        [Fact]
        public void Writes_the_user_folder_as_USERPROFILE_whatever_its_case()
        {
            var text = @"Opened C:\Users\Contoso Admin\repo\a.cs and c:\users\contoso admin\b.cs";

            Assert.Equal(@"Opened %USERPROFILE%\repo\a.cs and %USERPROFILE%\b.cs", DebugTraceFormat.WithoutUserFolder(text, @"C:\Users\Contoso Admin\"));
        }

        [Fact]
        public void Leaves_the_text_alone_without_a_usable_user_folder()
        {
            Assert.Equal(@"C:\x", DebugTraceFormat.WithoutUserFolder(@"C:\x", ""));
            Assert.Equal(@"C:\x", DebugTraceFormat.WithoutUserFolder(@"C:\x", @"C:\"));
        }

        [Fact]
        public void File_names_sort_by_start_time()
        {
            Assert.Equal("trace-20261202-140321-4120.txt", DebugTraceFormat.FileName(new DateTime(2026, 12, 2, 14, 3, 21), 4120));
        }

        [Fact]
        public void Keeps_the_newest_traces_with_room_for_the_new_one_and_ignores_other_files()
        {
            var names = Enumerable.Range(1, 12).Select(i => DebugTraceFormat.FileName(new DateTime(2026, 12, i, 9, 0, 0), 100)).Concat(new[] { "notes.txt" }).ToList();

            var deleted = DebugTraceFormat.ToDelete(names);

            Assert.Equal(new[] { "trace-20261203-090000-100.txt", "trace-20261202-090000-100.txt", "trace-20261201-090000-100.txt" }, deleted);
        }

        [Fact]
        public void Deletes_nothing_under_the_limit()
        {
            Assert.Empty(DebugTraceFormat.ToDelete(new[] { "trace-20261201-090000-1.txt", "trace-20261202-090000-1.txt" }));
        }
    }
}
