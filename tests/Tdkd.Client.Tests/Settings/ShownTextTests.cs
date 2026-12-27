using Tdkd.Client.Providers;
using Tdkd.Client.Settings;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Settings;

public class ShownTextTests
{
    [Fact]
    public void A_long_text_is_shown_only_when_it_is_known()
    {
        var known = new string('k', ShownText.LongestUnknown + 1);
        var shown = new ShownText([known]);

        Assert.Equal(known, shown.Of(known));
        Assert.Equal("<25 characters, not shown>", shown.Of(new string('x', ShownText.LongestUnknown + 1)));
        Assert.Equal(new string('x', ShownText.LongestUnknown), shown.Of(new string('x', ShownText.LongestUnknown)));
    }

    [Fact]
    public void The_default_model_of_every_provider_is_known()
    {
        Assert.All(ProviderCatalog.BuiltIn, provider => Assert.True(ShownText.WithoutBroker.Shows(provider.DefaultModel)));
    }

    [Fact]
    public void A_key_is_not_shown()
    {
        var key = SentinelKey.Create();

        Assert.False(key.IsIn(ShownText.WithoutBroker.Of(key.Value)), "The key was shown");
    }

    [Fact]
    public void Text_that_could_drive_a_terminal_is_cleaned()
    {
        Assert.Equal("a b", ShownText.WithoutBroker.Of("a\u001bb"));
    }
}
