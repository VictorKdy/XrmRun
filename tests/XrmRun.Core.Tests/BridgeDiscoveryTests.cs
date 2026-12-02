using System;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    public class BridgeDiscoveryTests
    {
        static readonly DateTime Started = new DateTime(2026, 11, 30, 10, 52, 10, DateTimeKind.Utc);

        static BridgeDiscovery Sample() => new BridgeDiscovery("dev", "Contoso Dev", "https://dev.crm4.dynamics.com.example/", EnvironmentTag.Dev, 4242, Started);

        [Fact]
        public void Holds_the_seven_fields_of_the_spec_and_nothing_else()
        {
            Assert.Equal("{\"alias\":\"dev\",\"pipe\":\"\\\\\\\\.\\\\pipe\\\\xrmrun-dev\",\"connectionName\":\"Contoso Dev\",\"url\":\"https://dev.crm4.dynamics.com.example/\","
                + "\"tag\":\"Dev\",\"pid\":4242,\"startedUtc\":\"2026-11-30T10:52:10.0000000Z\"}", Sample().ToJson());
        }

        [Fact]
        public void Survives_a_round_trip()
        {
            var got = BridgeDiscovery.Parse(Sample().ToJson());

            Assert.Equal("dev", got.Alias);
            Assert.Equal(@"\\.\pipe\xrmrun-dev", got.Pipe);
            Assert.Equal("Contoso Dev", got.ConnectionName);
            Assert.Equal("https://dev.crm4.dynamics.com.example/", got.Url);
            Assert.Equal("Dev", got.Tag);
            Assert.Equal(4242, got.Pid);
            Assert.Equal(Started, got.StartedUtc);
        }

        [Fact]
        public void A_connection_without_name_or_url_writes_nulls()
        {
            var json = new BridgeDiscovery("dev", null, null, EnvironmentTag.Other, 1, Started).ToJson();

            Assert.Contains("\"connectionName\":null,\"url\":null,\"tag\":\"Other\"", json);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("{\"pid\":\"x\"}")]
        [InlineData("{\"alias\":\"dev\"")]
        public void An_unreadable_file_parses_as_null(string json)
        {
            Assert.Null(BridgeDiscovery.Parse(json));
        }

        [Fact]
        public void The_file_is_named_after_the_alias()
        {
            Assert.Equal("dev.json", BridgeDiscovery.FileName("dev"));
        }
    }
}
