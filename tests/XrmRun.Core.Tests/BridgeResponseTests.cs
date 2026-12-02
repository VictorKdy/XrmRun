using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class BridgeResponseTests
    {
        [Theory]
        [InlineData("Run 20261130-115210-a3f9 → C:\\repos\\contoso\\.xrmrun\\runs\\Hello\\20261130-115210-a3f9")]
        [InlineData("[bridge] said \"hi\"\tthen left")]
        [InlineData("⚠ would send 3 emails")]
        public void A_log_line_survives_a_round_trip(string text)
        {
            var got = BridgeResponse.Parse(BridgeResponse.LogLine(text));

            Assert.Equal("log", got.Type);
            Assert.Equal(text, got.Line);
        }

        [Fact]
        public void A_log_line_holding_a_line_break_stays_on_one_line()
        {
            var line = BridgeResponse.LogLine("first\nsecond\r\nthird" + (char)0x2028);

            Assert.DoesNotContain("\n", line);
            Assert.DoesNotContain("\r", line);
            Assert.DoesNotContain(((char)0x2028).ToString(), line);
            Assert.Equal("first\nsecond\r\nthird" + (char)0x2028, BridgeResponse.Parse(line).Line);
        }

        [Fact]
        public void A_log_line_is_the_protocol_object()
        {
            Assert.Equal("{\"type\":\"log\",\"line\":\"Step 1 done\"}", BridgeResponse.LogLine("Step 1 done"));
        }

        [Theory]
        [InlineData(BridgeWait.Approval, "{\"type\":\"waiting\",\"reason\":\"approval\"}")]
        [InlineData(BridgeWait.PublishLock, "{\"type\":\"waiting\",\"reason\":\"publishLock\"}")]
        public void A_waiting_line_names_its_reason(BridgeWait reason, string expected)
        {
            Assert.Equal(expected, BridgeResponse.WaitingLine(reason));
            var got = BridgeResponse.Parse(expected);
            Assert.Equal("waiting", got.Type);
            Assert.Equal(expected.Contains("approval") ? "approval" : "publishLock", got.Reason);
        }

        [Fact]
        public void A_result_line_carries_run_json_as_it_is()
        {
            var runJson = "{\"v\":1,\"runId\":\"20261130-115210-a3f9\",\"status\":\"Success\",\"steps\":[{\"n\":1,\"title\":\"Load\",\"status\":\"Success\"}],\"errors\":[]}";

            var line = BridgeResponse.ResultLine(runJson);

            Assert.Equal("{\"type\":\"result\",\"result\":" + runJson + "}", line);
            var got = BridgeResponse.Parse(line);
            Assert.Equal("result", got.Type);
            Assert.Equal("Success", got.Status);
            Assert.Null(got.Error);
        }

        [Fact]
        public void A_run_json_written_on_several_lines_goes_out_on_one()
        {
            var line = BridgeResponse.ResultLine("{\r\n  \"v\": 1,\r\n  \"status\": \"Failed\",\r\n  \"errors\": [{\"message\": \"Boom\"}]\r\n}");

            Assert.DoesNotContain("\n", line);
            Assert.Equal("Boom", BridgeResponse.Parse(line).Error);
        }

        [Fact]
        public void A_refused_request_gets_a_Failed_result_with_the_reason_and_no_run_folder()
        {
            var line = BridgeResponse.RefusedLine("dev", @"C:\repos\other\a.cs", "The path is outside the repo folder.");

            Assert.Equal("{\"type\":\"result\",\"result\":{\"v\":1,\"status\":\"Failed\",\"reason\":null,\"env\":\"dev\",\"mode\":\"Bridge\",\"file\":\"C:\\\\repos\\\\other\\\\a.cs\","
                + "\"steps\":[],\"blocked\":null,\"errors\":[{\"message\":\"The path is outside the repo folder.\",\"step\":null,\"type\":\"Fail\",\"exception\":null}],"
                + "\"compileErrors\":[],\"runFolder\":null}}", line);
            var got = BridgeResponse.Parse(line);
            Assert.Equal("Failed", got.Status);
            Assert.Equal("The path is outside the repo folder.", got.Error);
            Assert.Equal(line, BridgeResponse.ResultLine(BridgeResponse.RefusedResult("dev", @"C:\repos\other\a.cs", "The path is outside the repo folder.")));
        }

        [Fact]
        public void A_refused_request_without_a_path_says_file_null()
        {
            Assert.Contains("\"file\":null", BridgeResponse.RefusedLine("dev", null, "The request is empty."));
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("{\"line\":\"no type\"}")]
        [InlineData("")]
        public void A_line_that_is_no_response_parses_as_null(string line)
        {
            Assert.Null(BridgeResponse.Parse(line));
        }
    }
}
