using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class RunHeaderTests
    {
        [Fact]
        public void Formats_the_run_id_and_the_folder()
        {
            Assert.Equal(@"Run 20261130-105210-a3f9 → C:\Repo\.xrmrun\runs\Hello\20261130-105210-a3f9",
                RunHeader.Format("20261130-105210-a3f9", @"C:\Repo\.xrmrun\runs\Hello\20261130-105210-a3f9"));
        }

        [Fact]
        public void Reads_back_the_folder_including_spaces()
        {
            var header = RunHeader.Format("20261130-105210-a3f9", @"C:\Users\Contoso Admin\repo\.xrmrun\runs\Hello\20261130-105210-a3f9");

            Assert.Equal(@"C:\Users\Contoso Admin\repo\.xrmrun\runs\Hello\20261130-105210-a3f9", RunHeader.FolderOf(header));
        }

        [Fact]
        public void Names_the_scenario_before_the_folder_it_still_reads_back()
        {
            var header = RunHeader.Format("20261130-105210-a3f9", @"C:\Repo\.xrmrun\runs\Hello\20261130-105210-a3f9-Slowflow", "Slow flow");

            Assert.Equal(@"Run 20261130-105210-a3f9 · scenario Slow flow → C:\Repo\.xrmrun\runs\Hello\20261130-105210-a3f9-Slowflow", header);
            Assert.Equal(@"C:\Repo\.xrmrun\runs\Hello\20261130-105210-a3f9-Slowflow", RunHeader.FolderOf(header));
        }

        [Theory]
        [InlineData("Hello Contoso")]
        [InlineData("Run 3 done")]
        [InlineData("Run 20261130-105210-a3f9 → ")]
        [InlineData(null)]
        public void A_line_that_is_not_a_header_names_no_folder(string line)
        {
            Assert.Null(RunHeader.FolderOf(line));
        }
    }
}
