using System;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class RunResultTests
    {
        static RunResult Result(RunStatus status, string message = "", params CompileDiagnostic[] errors) => Result(status, message, new WriteRecord[0], errors);

        static RunResult Result(RunStatus status, string message, WriteRecord[] writes, params CompileDiagnostic[] errors) =>
            new RunResult(status, "dev", message, new string[0], new RunError[0], errors, 0, "20261130-105210-a3f9", @"C:\Repo\.xrmrun\runs\Hello\20261130-105210-a3f9", true, writes, null, new StepResult[0]);

        static WriteRecord Write(bool simulated) => new WriteRecord("Create", Category.DataWrite, "account", Guid.NewGuid(), simulated);

        [Fact]
        public void Summary_adds_the_real_and_simulated_write_counts_when_the_run_wrote()
        {
            var writes = new[] { Write(true), Write(true), Write(false) };

            Assert.Equal("Success (writes: 1 real, 2 simulated)", Result(RunStatus.Success, "", writes).Summary());
            Assert.Equal("Failed: Contoso account not found (writes: 1 real, 2 simulated)", Result(RunStatus.Failed, "Contoso account not found", writes).Summary());
        }

        [Fact]
        public void The_run_json_is_set_once()
        {
            var result = Result(RunStatus.Success);
            Assert.Null(result.RunJson);

            result.SetRunJson("{\"v\":1}");

            Assert.Equal("{\"v\":1}", result.RunJson);
            Assert.Throws<InvalidOperationException>(() => result.SetRunJson("{\"v\":2}"));
        }

        [Fact]
        public void Summary_warns_about_real_external_sends()
        {
            var writes = new[]
            {
                new WriteRecord("SendEmail", Category.DataWrite, "email", Guid.NewGuid(), false, externalSend: ExternalSendKind.Email),
                new WriteRecord("SendEmail", Category.DataWrite, "email", Guid.NewGuid(), false, externalSend: ExternalSendKind.Email),
                new WriteRecord("Predict", Category.DataWrite, "msdyn_aimodel", Guid.NewGuid(), false, externalSend: ExternalSendKind.AiCall)
            };

            Assert.Equal("Success (writes: 3 real, 0 simulated) ⚠ sent 2 emails, made 1 AI call", Result(RunStatus.Success, "", writes).Summary());
        }

        [Fact]
        public void Summary_leaves_simulated_external_sends_to_the_log()
        {
            var writes = new[] { new WriteRecord("SendEmail", Category.DataWrite, "email", Guid.NewGuid(), true, externalSend: ExternalSendKind.Email) };

            Assert.Equal("Success (writes: 0 real, 1 simulated)", Result(RunStatus.Success, "", writes).Summary());
        }

        [Fact]
        public void Lists_the_external_sends_among_the_writes()
        {
            var send = new WriteRecord("SendEmail", Category.DataWrite, "email", Guid.NewGuid(), true, externalSend: ExternalSendKind.Email);

            Assert.Same(send, Assert.Single(Result(RunStatus.Success, "", new[] { Write(true), send, Write(false) }).ExternalSends));
        }

        [Fact]
        public void Counts_real_and_simulated_writes()
        {
            var result = Result(RunStatus.Success, "", new[] { Write(true), Write(false), Write(true) });

            Assert.Equal(1, result.RealWrites);
            Assert.Equal(2, result.SimulatedWrites);
        }

        [Fact]
        public void Summary_of_success_is_the_status()
        {
            Assert.Equal("Success", Result(RunStatus.Success).Summary());
        }

        [Fact]
        public void Summary_of_failed_adds_the_message()
        {
            Assert.Equal("Failed: No child outbox after 120s", Result(RunStatus.Failed, "No child outbox after 120s").Summary());
        }

        [Fact]
        public void Summary_of_blocked_adds_the_rule_that_blocked_the_run()
        {
            var rule = "TargetEnv is missing. Add const string TargetEnv = \"dev\"; // @host to run against dev.";
            var result = new RunResult(RunStatus.Blocked, "dev", rule, new string[0], new RunError[0], new CompileDiagnostic[0], 0, "20261130-105210-a3f9",
                @"C:\Repo\.xrmrun\runs\Hello\20261130-105210-a3f9", true, new WriteRecord[0], new BlockReason(BlockLayer.TargetEnv, rule), new StepResult[0]);

            Assert.Equal("Blocked: " + rule, result.Summary());
            Assert.Equal(BlockLayer.TargetEnv, result.Blocked.Layer);
        }

        [Fact]
        public void Summary_of_cancelled_is_the_status_and_adds_the_Force_stop_warning_when_there_is_one()
        {
            Assert.Equal("Cancelled", Result(RunStatus.Cancelled).Summary());
            Assert.Equal("Cancelled: Force stopped. Check the records.", Result(RunStatus.Cancelled, "Force stopped. Check the records.").Summary());
        }

        [Fact]
        public void Summary_of_compile_error_counts_the_errors()
        {
            var one = new CompileDiagnostic("CS1002", 7, 20, "; expected");
            Assert.Equal("CompileError: 1 error", Result(RunStatus.CompileError, "", one).Summary());
            Assert.Equal("CompileError: 2 errors", Result(RunStatus.CompileError, "", one, one).Summary());
        }
    }
}
