using System.Text.Json;
using System.Text.RegularExpressions;
using Tdkd.Client.Settings;
using Tdkd.Client.Tests.Transport;
using Tdkd.Client.Transport;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Settings;

public sealed partial class FixSuggestionTests : IDisposable
{
    private readonly ClientHarness _client = new();

    public void Dispose() => _client.Dispose();

    [GeneratedRegex("«(?<part>.*?)»", RegexOptions.Singleline)]
    private static partial Regex Marked();

    [Fact]
    public async Task Limits_under_another_spelling_move_with_two_commands()
    {
        Assert.Equal(
            [
                "tdkd-broker rate-limit rm --provider openrouter",
                "tdkd-broker rate-limit set --provider openrouter --max-parallel 9 --requests-per-minute 0",
            ],
            await CommandsFor("""{"providers":{"OpenRouter":{"rate_limits":{"max_parallel":9,"requests_per_minute":0}}}}"""));
        Assert.Equal(
            [
                "tdkd-broker rate-limit rm --profile sample-dev --provider gemini",
                "tdkd-broker rate-limit set --profile sample-dev --provider gemini --requests-per-minute 20",
            ],
            await CommandsFor(
                """{"profiles":{"sample-dev":{"providers":{"Gemini":{"rate_limits":{"requests_per_minute":20}}}}}}"""));
    }

    [Fact]
    public async Task A_misspelled_provider_in_a_list_of_models_is_corrected_with_the_whole_list()
    {
        Assert.Equal(
            ["tdkd-broker profile set-models sample-dev openrouter/sample/model-1:free typesafe"],
            await CommandsFor(
                """{"model_order":[{"profile":"sample-dev","models":[{"provider":"OpenRouter","model":"sample/model-1:free"},{"provider":"typesafe"}]}]}"""));
    }

    /// <summary>
    /// The command that removes limits takes every spelling away, also the right entry. And the broker refuses a file that the
    /// serializer of the client still reads.
    /// </summary>
    [Theory]
    [InlineData("""{"providers":{"OpenRouter":{"rate_limits":{"max_parallel":9}},"openrouter":{"rate_limits":{"max_parallel":4}}}}""")]
    [InlineData("""{"providers":{"OpenRouter":{"rate_limits":{"max_parallel":9}},"OPENROUTER":{"rate_limits":{"max_parallel":4}}}}""")]
    [InlineData("""{"providers":{"OpenRouter":{"rate_limits":{"max_parallel":9},"note":1}}}""")]
    [InlineData("""{"providers":{"OpenRouter":{"rate_limits":{"max_parallel":9,"note":1}}}}""")]
    [InlineData("""{"providers":{"OpenRouter":{"rate_limits":{}}}}""")]
    [InlineData("""{"providers":{"OpenRouter":{}}}""")]
    [InlineData("""{"providers":{"OpenRouter":{"rate_limits":{"max_parallel":9}}},"default_profile":"a","default_profile":"b"}""")]
    [InlineData("""{"providers":{"OpenRouter":{"rate_limits":{"max_parallel":9}}},"rate_limits":{"max_parallel":0}}""")]
    [InlineData("\ufeff{\"providers\":{\"OpenRouter\":{\"rate_limits\":{\"max_parallel\":9}}}}")]
    [InlineData("""{"model_order":[{"profile":"sample-dev","models":[{"provider":"OpenRouter"},{"provider":"openrouter"}]}]}""")]
    [InlineData("""{"model_order":[{"profile":"sample-dev","models":[{"provider":"OpenRouter","modle":"sample/x-1"}]}]}""")]
    [InlineData("""{"model_order":[{"profile":"sample-dev","models":[{"provider":"OpenRouter"},{"provider":"gemini","note":1}]}]}""")]
    public async Task Where_a_command_would_fail_or_lose_something_there_is_none(string config)
    {
        Assert.Empty(await CommandsFor(config));
        Assert.Contains(
            (await RunAsync()).Problems, problem => problem.Code == ProblemCode.ProviderSpelling && problem.Fix?.Edit is not null);
    }

    [Fact]
    public async Task Limits_that_are_only_under_the_other_spelling_are_not_thrown_away()
    {
        _client.WriteConfig("""{"providers":{"openrouter":{},"OpenRouter":{"rate_limits":{"max_parallel":5}}}}""");

        var problem = Assert.Single((await RunAsync()).Problems);

        Assert.Contains("First write a number that is only here into \"openrouter\"", problem.Fix?.Edit?.Instruction);
    }

    /// <summary>Whoever writes the file could otherwise make the user paste a command of their own.</summary>
    [Theory]
    [InlineData("$(sample)")]
    [InlineData("`sample`")]
    [InlineData("a;sample")]
    [InlineData("a|sample")]
    [InlineData("a&sample")]
    [InlineData("a'sample")]
    [InlineData("a>sample")]
    [InlineData("a*")]
    [InlineData("a!b")]
    public async Task A_model_with_characters_for_a_shell_is_never_part_of_a_command(string model)
    {
        Assert.Empty(await CommandsFor(
            $$"""{"model_order":[{"profile":"sample-dev","models":[{"provider":"OpenRouter","model":{{JsonSerializer.Serialize(model)}}}]}]}"""));
    }

    [Fact]
    public async Task A_key_is_never_part_of_a_command()
    {
        var key = SentinelKey.Create();
        foreach (var template in new[]
        {
            """{"profiles":{"KEY":{"providers":{"OpenRouter":{"rate_limits":{"max_parallel":9}}}}}}""",
            """{"model_order":[{"profile":"KEY","models":[{"provider":"OpenRouter"}]}]}""",
            """{"model_order":[{"profile":"sample-dev","models":[{"provider":"OpenRouter","model":"KEY"}]}]}""",
            """{"model_order":[{"profile":"sample-dev","models":[{"provider":"OpenRouter"},{"provider":"KEY"}]}]}""",
        })
        {
            Assert.Empty(await CommandsFor(template.Replace("KEY", key.Value, StringComparison.Ordinal)));
        }
    }

    /// <summary>
    /// The marked part of the file is what the user replaces. A name in angle brackets is what the user fills in, and three dots
    /// are what stays.
    /// </summary>
    [Theory]
    [InlineData("trailing_comma", """{"rate_limits":{}«,»}""")]
    [InlineData("comment", """{«/* sample */»}""")]
    [InlineData("schema_version", """{«"schema_version":2»}""")]
    [InlineData("wrong_type", """«[]»""")]
    [InlineData("wrong_type", """{"rate_limits":{«"max_parallel":"2"»}}""")]
    [InlineData("wrong_type", """{«"projects":{}»}""")]
    [InlineData("wrong_type", """{«"providers":null»}""")]
    [InlineData("wrong_type", """{"projects":[«1»]}""")]
    [InlineData("wrong_type", """{"model_order":[«"sample"»]}""")]
    [InlineData("wrong_type", """{"model_order":[{"profile":"sample-dev",«"models":1»}]}""")]
    [InlineData("wrong_type", """{"local_endpoints":[«1»]}""")]
    [InlineData("wrong_type", """{"local_endpoints":[{"name":"sample-local","origin":"http://127.0.0.1:1",«"format":"sample"»}]}""")]
    [InlineData("wrong_type", """{"providers":{«"openrouter":1»}}""")]
    [InlineData("missing_field", """{"projects":[{"path":WORK«»}]}""")]
    [InlineData("missing_field", """{"model_order":[{"profile":"sample-dev"«»}]}""")]
    [InlineData("missing_field", """{"local_endpoints":[{"name":"sample-local","origin":"http://127.0.0.1:1"«»}]}""")]
    [InlineData("empty_entry", """{"projects":[«null»]}""")]
    [InlineData("empty_entry", """{"providers":{«"openrouter":null»}}""")]
    [InlineData("repeated_name", """{"rate_limits":{}«,"rate_limits":{}»}""")]
    [InlineData("repeated_name", """{"model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter"}]}«,{"profile":"sample-dev","models":[{"provider":"openrouter"}]}»]}""")]
    [InlineData("unknown_field", """{«"rate_limit":»{}}""")]
    [InlineData("unknown_field", """{«"note":1»}""")]
    [InlineData("out_of_range", """{"rate_limits":{«"max_parallel":0»}}""")]
    [InlineData("out_of_range", """{"rate_limits":{«"requests_per_minute":100001»}}""")]
    [InlineData("invalid_name", """{"providers":{«"open router":»{}}}""")]
    [InlineData("invalid_name", """{"profiles":{«"sample dev":»{}}}""")]
    [InlineData("invalid_name", """{«"default_profile":"sample dev"»}""")]
    [InlineData("invalid_name", """{"projects":[{"path":WORK,«"profile":"sample dev"»}]}""")]
    [InlineData("invalid_name", """{"model_order":[{«"profile":"sample dev"»,"models":[{"provider":"openrouter"}]}]}""")]
    [InlineData("invalid_name", """{"model_order":[{"profile":"sample-dev","models":[{«"provider":"open router"»}]}]}""")]
    [InlineData("invalid_model", """{"model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter",«"model":"sample model"»}]}]}""")]
    [InlineData("model_count", """{"model_order":[{"profile":"sample-dev",«"models":[]»}]}""")]
    [InlineData("relative_path", """{"projects":[{«"path":"sample"»,"profile":"sample-dev"}]}""")]
    [InlineData("repeated_directory", """{"projects":[{"path":WORK,"profile":"sample-dev"}«,{"path":WORK,"profile":"sample-dev"}»]}""")]
    [InlineData("missing_directory", """{"projects":[«{"path":GONE,"profile":"sample-dev"}»]}""")]
    [InlineData("provider_spelling", """{"providers":{«"OpenRouter":»{}}}""")]
    [InlineData("provider_spelling", """{"model_order":[{"profile":"sample-dev","models":[{«"provider":"OpenRouter"»,"model":"$sample"}]}]}""")]
    [InlineData("unknown_provider", """{"providers":{«"sample-nobody":»{}}}""")]
    [InlineData("unknown_provider", """{"profiles":{"sample-dev":{"providers":{«"openroute":»{}}}}}""")]
    [InlineData("unknown_profile", """{"profiles":{«"sample-nobody":»{}}}""")]
    [InlineData("unknown_profile", """{«"default_profile":"sample-nobody"»}""")]
    [InlineData("unknown_profile", """{"projects":[{"path":WORK,«"profile":"sample-nobody"»}]}""")]
    [InlineData("unknown_profile", """{"model_order":[{«"profile":"sample-nobody"»,"models":[{"provider":"openrouter"}]}]}""")]
    [InlineData("model_skipped", """{"model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter"}«,{"provider":"gemini"}»]}]}""")]
    [InlineData("endpoint_not_local", """{"local_endpoints":[{"name":"sample-local",«"origin":"https://upstream.example"»,"format":"systemone"}]}""")]
    [InlineData("endpoint_never_used", """{"local_endpoints":[{«"name":"openrouter"»,"origin":"http://127.0.0.1:1","format":"systemone"}]}""")]
    [InlineData("endpoint_format", """{"local_endpoints":[{"name":"sample-local","origin":"http://127.0.0.1:1",«"format":99»}]}""")]
    public async Task The_suggested_correction_settles_the_problem(string code, string marked)
    {
        await using var broker = await StartServiceAsync();
        var config = marked
            .Replace("WORK", JsonSerializer.Serialize(_client.WorkingDirectory))
            .Replace("GONE", JsonSerializer.Serialize(_client.PathOf("gone")));
        _client.WriteConfig(Marked().Replace(config, match => match.Groups["part"].Value));
        var problem = Assert.Single((await RunAsync()).Problems, problem => problem.Code == code);
        var edit = Assert.IsType<SettingsEdit>(problem.Fix?.Edit);

        _client.WriteConfig(Marked().Replace(config, _ => edit.Action switch
        {
            SettingsEdit.Remove => "",
            SettingsEdit.Add => ", " + Filled(edit.Json!),
            _ => Filled(edit.Json!),
        }));

        Assert.Empty((await RunAsync()).Problems);

        string Filled(string json) => json
            .Replace(" ...", "")
            .Replace("\"<directory>\"", JsonSerializer.Serialize(_client.WorkingDirectory))
            .Replace("<profile>", "sample-dev")
            .Replace("<provider>", "openrouter")
            .Replace("<model>", "typesafe/jev-1.16")
            .Replace("<name>", "sample-local")
            .Replace("<port>", "1");
    }

    private async Task<List<string>> CommandsFor(string config)
    {
        _client.WriteConfig(config);
        return [.. (await RunAsync()).Problems.SelectMany(problem => problem.Fix?.Commands ?? [])];
    }

    private async Task<FakeBroker> StartServiceAsync()
    {
        _client.UseService();
        var broker = await FakeBroker.StartAsync(_client.ServiceSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith("sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter)));
        return broker;
    }

    private async Task<SettingsDiagnosis> RunAsync()
    {
        var context = _client.CreateContext();
        using var client = new BrokerClient(context);
        try
        {
            return SettingsDiagnosis.Run(context, null, await client.GetStatusAsync(TestContext.Current.CancellationToken));
        }
        catch (BrokerNotRunningException)
        {
            return SettingsDiagnosis.Run(context, null, null);
        }
    }
}
