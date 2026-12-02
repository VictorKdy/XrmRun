using XrmRun;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class BridgeStatusTests
    {
        static LayerAPolicy Confirmed(EnvironmentTag tag, bool bridgeOn)
        {
            var policy = LayerAPolicy.Defaults(tag).ConfirmedAs(tag);
            policy.BridgeOn = bridgeOn;
            return policy;
        }

        [Fact]
        public void A_confirmed_connection_with_its_switch_on_and_an_alias_serves()
        {
            var policy = Confirmed(EnvironmentTag.Dev, true);

            Assert.True(BridgeStatus.SwitchedOn(true, policy));
            Assert.Null(BridgeStatus.Problem("dev", policy));
        }

        [Fact]
        public void A_switch_that_is_off_serves_nothing_and_is_no_problem()
        {
            Assert.False(BridgeStatus.SwitchedOn(true, Confirmed(EnvironmentTag.Dev, false)));
        }

        [Fact]
        public void Without_a_connection_nothing_is_served()
        {
            Assert.False(BridgeStatus.SwitchedOn(false, Confirmed(EnvironmentTag.Dev, true)));
            Assert.False(BridgeStatus.SwitchedOn(true, null));
        }

        [Fact]
        public void A_guessed_tag_keeps_the_bridge_off_until_it_is_confirmed()
        {
            // A Dev guess starts with the switch on, but runs follow Other until the tag is confirmed.
            var guess = LayerAPolicy.Defaults(EnvironmentTag.Dev);

            Assert.True(BridgeStatus.SwitchedOn(true, guess));
            Assert.Equal("Confirm the connection's tag in the Policy tab first.", BridgeStatus.Problem("dev", guess));
        }

        [Fact]
        public void A_switch_on_without_alias_says_to_set_one()
        {
            Assert.Equal("Set this connection's alias in the Policy tab first.", BridgeStatus.Problem("", Confirmed(EnvironmentTag.Dev, true)));
        }

        [Fact]
        public void An_alias_that_cannot_name_a_pipe_says_so()
        {
            Assert.Equal(BridgeAlias.Check("my env"), BridgeStatus.Problem("my env", Confirmed(EnvironmentTag.Dev, true)));
        }

        [Fact]
        public void The_toolbar_shows_the_pipe_when_on_and_the_problem_when_off()
        {
            Assert.Equal("Bridge on · \\\\.\\pipe\\xrmrun-dev", BridgeStatus.ToolbarText(@"\\.\pipe\xrmrun-dev", null));
            Assert.Equal("Bridge off", BridgeStatus.ToolbarText(null, null));
            Assert.Equal("Bridge off · Set this connection's alias in the Policy tab first.", BridgeStatus.ToolbarText(null, "Set this connection's alias in the Policy tab first."));
        }

        const string Pipe = @"\\.\pipe\xrmrun-dev";

        [Fact]
        public void An_open_pipe_without_bridge_runs_is_listening()
        {
            Assert.Equal(BridgeIndicator.Listening, BridgeStatus.Indicator(Pipe, 0));
            Assert.Equal("Bridge on · " + Pipe, BridgeStatus.ToolbarText(Pipe, null, new string[0]));
        }

        [Fact]
        public void One_bridge_run_names_its_file()
        {
            Assert.Equal(BridgeIndicator.AgentRunning, BridgeStatus.Indicator(Pipe, 1));
            Assert.Equal("Agent running · SyncSharePoint.cs", BridgeStatus.ToolbarText(Pipe, null, new[] { @"C:\repo\scripts\SyncSharePoint.cs" }));
        }

        [Fact]
        public void Several_bridge_runs_are_counted()
        {
            Assert.Equal("2 agent runs", BridgeStatus.ToolbarText(Pipe, null, new[] { @"C:\repo\scripts\One.cs", @"C:\repo\scripts\Two.cs" }));
        }

        [Fact]
        public void A_bridge_turned_off_during_a_bridge_run_shows_the_run_until_it_ends()
        {
            // Turning the switch off cancels nothing (spec 8.1): the run goes on, and the toolbar shows it with the bridge off.
            var one = new[] { @"C:\repo\scripts\SyncSharePoint.cs" };

            Assert.Equal(BridgeIndicator.AgentRunning, BridgeStatus.Indicator(null, 1));
            Assert.Equal("Agent running · SyncSharePoint.cs · bridge off", BridgeStatus.ToolbarText(null, null, one));
            Assert.Equal("Bridge turned off. This run goes on to its end; no new agent request is accepted.", BridgeStatus.ToolbarTip(null, null, one));
            Assert.Equal("2 agent runs · bridge off", BridgeStatus.ToolbarText(null, null, new[] { @"C:\repo\scripts\One.cs", @"C:\repo\scripts\Two.cs" }));
            Assert.Equal("Bridge off", BridgeStatus.ToolbarText(null, null, new string[0]));
        }

        [Theory]
        [InlineData(RunStatus.Cancelled, true)]
        [InlineData(RunStatus.TimedOut, true)]
        [InlineData(RunStatus.Success, false)]
        [InlineData(RunStatus.Failed, false)]
        [InlineData(RunStatus.Blocked, false)]
        [InlineData(RunStatus.CompileError, false)]
        public void Only_a_cancelled_or_timed_out_run_stopped_midway(RunStatus status, bool stopped)
        {
            Assert.Equal(stopped, BridgeStatus.StoppedMidway(status));
        }

        [Fact]
        public void A_stopped_agent_run_shows_until_cleared_with_the_newest_file()
        {
            var stopped = new[] { @"C:\repo\scripts\Older.cs", @"C:\repo\scripts\SyncSharePoint.cs" };

            Assert.Equal(BridgeIndicator.AgentRunStopped, BridgeStatus.Indicator(Pipe, 0, 1));
            Assert.Equal(BridgeIndicator.AgentRunStopped, BridgeStatus.Indicator(null, 0, 1));
            Assert.Equal("Agent run stopped · SyncSharePoint.cs", BridgeStatus.ToolbarText(Pipe, null, new string[0], stopped));
            Assert.Equal("Agent run stopped · Older.cs", BridgeStatus.ToolbarText(null, null, null, new[] { stopped[0] }));
            Assert.StartsWith("2 agent runs stopped before their end.", BridgeStatus.ToolbarTip(Pipe, null, new string[0], stopped));
        }

        [Fact]
        public void An_agent_run_in_progress_comes_before_a_stopped_one()
        {
            Assert.Equal(BridgeIndicator.AgentRunning, BridgeStatus.Indicator(Pipe, 1, 1));
            Assert.Equal("Agent running · One.cs", BridgeStatus.ToolbarText(Pipe, null, new[] { @"C:\repo\scripts\One.cs" }, new[] { @"C:\repo\scripts\Two.cs" }));
        }

        [Fact]
        public void The_tip_names_the_problem_of_a_bridge_that_is_off()
        {
            Assert.Equal(BridgeStatus.Tip, BridgeStatus.ToolbarTip(Pipe, null));
            Assert.Equal("Set this connection's alias in the Policy tab first. " + BridgeStatus.Tip, BridgeStatus.ToolbarTip(null, "Set this connection's alias in the Policy tab first."));
        }
    }
}
