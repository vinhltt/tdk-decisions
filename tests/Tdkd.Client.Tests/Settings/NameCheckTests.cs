using Tdkd.Client.Settings;
using Tdkd.Client.Tests.Transport;
using Tdkd.Client.Transport;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Tests.Settings;

public sealed class NameCheckTests : IDisposable
{
    private const string InProviders = """{"providers":{"NAME":{"rate_limits":{"max_parallel":3}}}}""";
    private const string InProfile = """{"profiles":{"sample-dev":{"providers":{"NAME":{"rate_limits":{"max_parallel":3}}}}}}""";
    private const string AsProfile = """{"profiles":{"NAME":{}}}""";
    private const string AsDefault = """{"default_profile":"NAME"}""";
    private const string InModels = """{"model_order":[{"profile":"sample-dev","models":[{"provider":"NAME"}]}]}""";

    private readonly ClientHarness _client = new();

    public void Dispose() => _client.Dispose();

    /// <summary>
    /// The broker of the user has only the profile sample-dev unlocked, with openrouter and sample-gw. The service has the same
    /// one, and nothing else in its vault.
    /// </summary>
    /// <param name="expected">Of no broker, the broker of the user and the service. A dash stands for no problem.</param>
    [Theory]
    [InlineData(InProviders, "gemini", "- - -")]
    [InlineData(InProviders, "OpenRouter", "Warning Warning Warning")]
    [InlineData(InProviders, "sample-gw", "Unchecked - -")]
    [InlineData(InProviders, "sample-nobody", "Unchecked Unchecked Warning")]
    [InlineData(InProfile, "OpenRouter", "Unchecked+Warning Warning Warning")]
    [InlineData(InProfile, "sample-gw", "Unchecked+Unchecked - -")]
    [InlineData(InProfile, "sample-nobody", "Unchecked+Unchecked Warning Warning")]
    [InlineData(AsProfile, "sample-dev", "Unchecked - -")]
    [InlineData(AsProfile, "sample-other", "Unchecked Unchecked Warning")]
    [InlineData(AsDefault, "sample-dev", "- - -")]
    [InlineData(AsDefault, "sample-other", "- - Warning")]
    [InlineData(InModels, "openrouter", "Unchecked - -")]
    [InlineData(InModels, "OpenRouter", "Unchecked+Warning Warning Warning")]
    [InlineData(InModels, "gemini", "Unchecked Warning Warning")]
    [InlineData(InModels, "sample-nobody", "Unchecked+Unchecked Warning Warning")]
    public async Task What_is_known_depends_on_the_broker(string config, string name, string expected)
    {
        _client.WriteConfig(config.Replace("NAME", name));
        _client.UseService();
        var results = new List<string> { await Levels() };
        await using (var ofUser = await FakeBroker.StartAsync(_client.UserSocket))
        {
            Fill(ofUser);
            results.Add(await Levels());
        }

        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        Fill(service);
        results.Add(await Levels());

        Assert.Equal(expected, string.Join(' ', results));

        static void Fill(FakeBroker broker) => broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith(
            "sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter), FakeBroker.Binding("sample-gw")));
    }

    /// <summary>A broker of the user could call itself the service, and then every locked profile would look like a mistake.</summary>
    [Fact]
    public async Task The_level_comes_from_where_the_broker_listens()
    {
        _client.WriteConfig(AsProfile.Replace("NAME", "sample-other"));
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith() with { Protection = Contracts.Protocol.ProtectionLevel.L2 };

        Assert.Equal("Unchecked", await Levels());
    }

    [Theory]
    [InlineData("--profile")]
    [InlineData("TDKD_PROFILE")]
    [InlineData("profile")]
    public async Task The_service_does_not_have_the_profile_that_something_outside_of_the_file_names(string place)
    {
        const string Name = "sample-nobody";
        if (place == "TDKD_PROFILE")
        {
            _client.Variables[place] = Name;
        }
        else if (place == "profile")
        {
            _client.WriteProjectFile($$"""{"profile":"{{Name}}"}""");
        }

        var option = place == "--profile" ? Name : null;
        _client.UseService();
        await using var broker = await FakeBroker.StartAsync(_client.ServiceSocket);

        var problem = Assert.Single((await RunAsync(option)).Problems);

        Assert.Equal((ProblemLevel.Warning, ProblemCode.UnknownProfile, place), (problem.Level, problem.Code, problem.Path));
        Assert.NotEqual(ProblemSource.Config, problem.Source);
        Assert.NotNull(problem.Fix);
    }

    /// <summary>The vault of the user is another one, so its list would only mislead.</summary>
    [Fact]
    public async Task While_the_service_is_down_its_own_vault_is_the_one_to_look_into()
    {
        _client.WriteConfig("""{"providers":{"sample-gw":{}},"profiles":{"sample-other":{}}}""");
        _client.UseService();

        var problems = (await RunAsync()).Problems;

        Assert.Equal(2, problems.Count);
        Assert.All(problems, problem =>
        {
            Assert.Equal(ProblemLevel.Unchecked, problem.Level);
            Assert.EndsWith("profile list --service", problem.CheckWith);
            Assert.Contains("the broker service", problem.Message);
            Assert.DoesNotContain("unlocked", problem.Message);
        });
    }

    [Fact]
    public async Task A_local_endpoint_is_known_for_limits_and_not_for_a_list_of_models()
    {
        _client.WriteConfig(
            """
            {"local_endpoints":[{"name":"sample-local","origin":"http://127.0.0.1:1","format":"systemone"}],
             "providers":{"sample-local":{}},"model_order":[{"profile":"sample-dev","models":[{"provider":"sample-local"}]}]}
            """);
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);

        var problem = Assert.Single((await RunAsync()).Problems);

        Assert.Equal((ProblemCode.ModelSkipped, "model_order[0].models[0]"), (problem.Code, problem.Path));
    }

    [Fact]
    public async Task A_long_name_is_shown_when_the_broker_knows_it()
    {
        var name = "sample-" + new string('x', ShownText.LongestUnknown);
        _client.WriteConfig($$"""{"model_order":[{"profile":"{{name}}","models":[{"provider":"gemini"}]}]}""");
        Assert.DoesNotContain(name, Assert.Single((await RunAsync()).Problems).Message);

        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith(name, FakeBroker.Binding(ProviderNames.OpenRouter)));
        var diagnosis = await RunAsync();

        Assert.True(diagnosis.Shown.Shows(name));
        Assert.Equal(ProblemCode.ModelSkipped, Assert.Single(diagnosis.Problems).Code);
    }

    private async Task<string> Levels()
    {
        var levels = (await RunAsync()).Problems.Select(problem => problem.Level.ToString()).Order(StringComparer.Ordinal).ToList();
        return levels.Count == 0 ? "-" : string.Join('+', levels);
    }

    private async Task<SettingsDiagnosis> RunAsync(string? option = null)
    {
        var context = _client.CreateContext();
        using var client = new BrokerClient(context);
        ConnectedBroker? broker = null;
        try
        {
            broker = await client.GetStatusAsync(TestContext.Current.CancellationToken);
        }
        catch (ClientException)
        {
            // No broker runs.
        }

        return SettingsDiagnosis.Run(context, option, broker);
    }
}
