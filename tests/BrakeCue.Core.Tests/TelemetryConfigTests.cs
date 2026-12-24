using BrakeCue.Core;
using Xunit;

namespace BrakeCue.Core.Tests
{
    public class TelemetryConfigTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public void No_endpoint_means_telemetry_is_unavailable(string overrideUrl)
        {
            Assert.Equal("", TelemetryConfig.ResolveEndpoint(overrideUrl, ""));
        }

        [Fact]
        public void Override_wins_over_the_default_and_loses_its_trailing_slash()
        {
            Assert.Equal("http://localhost:8787", TelemetryConfig.ResolveEndpoint("http://localhost:8787/", "https://example.com"));
            Assert.Equal("https://example.com", TelemetryConfig.ResolveEndpoint(null, "https://example.com/"));
        }
    }
}
