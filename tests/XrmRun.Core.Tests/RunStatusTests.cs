using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class RunStatusTests
    {
        [Theory]
        [InlineData(RunStatus.Success, 0)]
        [InlineData(RunStatus.Failed, 1)]
        [InlineData(RunStatus.CompileError, 2)]
        [InlineData(RunStatus.Blocked, 3)]
        [InlineData(RunStatus.Cancelled, 4)]
        [InlineData(RunStatus.TimedOut, 5)]
        public void Maps_status_to_cli_exit_code(RunStatus status, int expected)
        {
            Assert.Equal(expected, status.ExitCode());
        }
    }
}
