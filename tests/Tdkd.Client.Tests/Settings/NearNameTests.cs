using Tdkd.Client.Settings;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Tests.Settings;

public class NearNameTests
{
    [Theory]
    [InlineData("rate_limit", "rate_limits")]
    [InlineData("Rate_Limits", "rate_limits")]
    [InlineData("max_paralel", "max_parallel")]
    [InlineData("maxParallel", "max_parallel")]
    [InlineData("requests-per-minute", "requests_per_minute")]
    [InlineData("note", null)]
    [InlineData("rate_limits", null)]
    public void Finds_the_field_that_was_probably_meant(string typed, string? meant)
    {
        Assert.Equal(meant, NearName.Find(typed, ["rate_limits", "max_parallel", "requests_per_minute"]));
    }

    [Theory]
    [InlineData("OpenRouter", "openrouter")]
    [InlineData("vercel_ai_gateway", "vercel-ai-gateway")]
    [InlineData("openroute", "openrouter")]
    [InlineData("sample-gw", null)]
    public void Finds_the_provider_that_was_probably_meant(string typed, string? meant)
    {
        Assert.Equal(meant, NearName.Find(typed, ProviderNames.All));
    }

    [Fact]
    public void Names_that_are_equally_near_are_no_answer()
    {
        Assert.Null(NearName.Find("sample-c", ["sample-a", "sample-b"]));
    }

    [Fact]
    public void A_short_name_matches_only_in_another_spelling()
    {
        Assert.Equal("dev", NearName.Find("DEV", ["dev", "prd"]));
        Assert.Null(NearName.Find("det", ["dev", "prd"]));
    }
}
