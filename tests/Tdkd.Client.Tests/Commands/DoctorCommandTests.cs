using System.Text.Json;
using System.Text.RegularExpressions;
using Tdkd.Client.Tests.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Commands;

public sealed partial class DoctorCommandTests : IDisposable
{
    private const string AllLevels =
        """
        {
          "default_profile": "sample dev",
          "providers": {
            "OpenRouter": { "rate_limits": { "max_parallel": 9 } },
            "sample-gw": {}
          }
        }
        """;

    private readonly ClientHarness _client = new();

    public void Dispose() => _client.Dispose();

    [GeneratedRegex(@"(?m)^  (?<level>error|warning|not checked): ")]
    private static partial Regex ProblemLine();

    [GeneratedRegex(@"(?m)^settings: (?<counts>.*); run 'tdkd doctor'$")]
    private static partial Regex StatusLine();

    [Fact]
    public void The_text_shows_files_then_problems_then_settings_then_the_count()
    {
        _client.WriteConfig(AllLevels);

        var result = _client.Run("doctor");

        Assert.Equal(
            (ExitCodes.ProfileInvalid, "tdkd: the settings have 1 error, listed on standard output. Only the user corrects them"),
            (result.ExitCode, result.Error.TrimEnd()));
        var output = result.Output.ReplaceLineEndings("\n");
        Assert.StartsWith(
            $"""
            tdkd {ClientVersion.Current}
            files:
              config.json: {TdkdPaths.For(_client.User).ConfigFile}, used
              .agents/.tdkd.json: none for this directory
            broker: locked or not running. Ask the user to run 'tdkd-broker unlock' in their own terminal
            problems:
              error: config.json, line 2, default_profile: it is not a valid profile name
                now: sample dev
                allowed: 1 to 64 letters, digits, dots, dashes or underscores, and starts with a letter or a digit
                to correct: Write the name of a profile: "default_profile": "<profile>"
              warning: config.json, line 4, providers.OpenRouter: the provider is written openrouter, so these limits have no effect
                now: OpenRouter
                allowed: openrouter
                to correct, the user runs: tdkd-broker rate-limit rm --provider openrouter
                to correct, the user runs: tdkd-broker rate-limit set --provider openrouter --max-parallel 9
              not checked: config.json, line 5, providers.sample-gw: sample-gw is no built-in provider, and only an unlocked profile can tell whether it is an endpoint
                now: sample-gw
                allowed: typesafe, openrouter, openai, gemini, vercel-ai-gateway, cloudflare, or an endpoint
                to check, the user runs: tdkd-broker profile list
            settings:
              profile: not known while the settings have an error

            """.ReplaceLineEndings("\n"),
            output);
        Assert.EndsWith("\nsummary: 1 error, 1 warning, 1 not checked\n", output);
    }

    [Fact]
    public void The_JSON_holds_the_same_problems_in_one_line()
    {
        _client.WriteConfig(AllLevels);

        var result = _client.Run("doctor", "--json");
        var text = _client.Run("doctor").Output;

        Assert.Equal(ExitCodes.ProfileInvalid, result.ExitCode);
        Assert.DoesNotContain("\n", result.Output.TrimEnd());
        using var document = JsonDocument.Parse(result.Output);
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schema_version").GetInt32());
        Assert.False(root.TryGetProperty("selected_profile", out _));
        Assert.Equal(
            """[{"severity":"error","code":"invalid_name","where":"config","path":"default_profile","line":2,"message":"it is not a valid profile name","current":"sample dev","allowed":"1 to 64 letters, digits, dots, dashes or underscores, and starts with a letter or a digit","fix":{"edit":{"action":"replace","instruction":"Write the name of a profile","json":"\"default_profile\": \"<profile>\""}}},"""
            + """{"severity":"warning","code":"provider_spelling","where":"config","path":"providers.OpenRouter","line":4,"message":"the provider is written openrouter, so these limits have no effect","current":"OpenRouter","allowed":"openrouter","fix":{"commands":["tdkd-broker rate-limit rm --provider openrouter","tdkd-broker rate-limit set --provider openrouter --max-parallel 9"]}},"""
            + """{"severity":"unchecked","code":"unknown_provider","where":"config","path":"providers.sample-gw","line":5,"message":"sample-gw is no built-in provider, and only an unlocked profile can tell whether it is an endpoint","current":"sample-gw","allowed":"typesafe, openrouter, openai, gemini, vercel-ai-gateway, cloudflare, or an endpoint","check_with":"tdkd-broker profile list"}]""",
            root.GetProperty("problems").GetRawText());
        Assert.Equal("""{"errors":1,"warnings":1,"unchecked":1}""", root.GetProperty("summary").GetRawText());
        Assert.Equal(root.GetProperty("problems").GetArrayLength(), ProblemLine().Count(text));
    }

    [Fact]
    public async Task The_settings_say_what_counts_and_how_to_change_it()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith(
            "sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter), FakeBroker.Binding("sample-gw")));
        _client.WriteConfig(
            """
            {"default_profile":"sample-dev","providers":{"sample-gw":{"rate_limits":{"max_parallel":3}}},
             "profiles":{"sample-dev":{"providers":{"openrouter":{"rate_limits":{"max_parallel":4}}}}},
             "local_endpoints":[{"name":"sample-local","origin":"http://127.0.0.1:1","format":"systemone"}]}
            """);

        var result = _client.Run("doctor", "--json");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        using var document = JsonDocument.Parse(result.Output);
        Assert.Equal("L1", document.RootElement.GetProperty("broker").GetProperty("level").GetString());
        var settings = document.RootElement.GetProperty("settings");
        var limits = settings.GetProperty("batch_limits");
        Assert.Equal(
            """{"meaning":"Questions of one batch that wait for an answer at the same time","smallest":1,"largest":64,"default":2}""",
            limits.GetProperty("max_parallel").GetRawText());
        var providers = limits.GetProperty("providers").EnumerateArray().ToDictionary(item => item.GetProperty("provider").GetString()!);
        Assert.Equal([.. ProviderNames.All, "sample-gw", "sample-local"], providers.Keys);
        Assert.Equal(
            """{"provider":"openrouter","max_parallel":{"value":4,"level":"profile"},"requests_per_minute":{"value":0,"level":"default"},"change_with":"tdkd-broker rate-limit set --profile sample-dev --provider openrouter --max-parallel <count> --requests-per-minute <count>"}""",
            providers["openrouter"].GetRawText());
        Assert.Equal(
            "tdkd-broker rate-limit set --provider sample-gw --max-parallel <count> --requests-per-minute <count>",
            providers["sample-gw"].GetProperty("change_with").GetString());
        Assert.Equal("""["sample-local"]""", settings.GetProperty("local_endpoints").GetProperty("values").GetRawText());
    }

    [Fact]
    public void Warnings_alone_are_no_failure()
    {
        _client.WriteConfig("""{"rate_limit":{}}""");

        var result = _client.Run("doctor");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.EndsWith("summary: 0 errors, 1 warning, 0 not checked", result.Output.TrimEnd());
    }

    [Fact]
    public async Task A_broker_that_cannot_be_asked_is_no_failure_and_is_named()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.ProtocolVersion = "0";

        var result = _client.Run("doctor");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Matches("(?m)^broker: .*version", result.Output);
        Assert.EndsWith("summary: no problem found", result.Output.TrimEnd());
    }

    [Fact]
    public void Files_that_do_not_count_are_named()
    {
        _client.WriteProjectFile("""{"profile":"sample-dev"}""");
        _client.Variables["TDKD_PROFILE"] = "sample-other";

        var output = _client.Run("doctor").Output;

        Assert.Contains("config.json, not there, so the defaults count", output);
        Assert.Contains(".tdkd.json, no effect, because something stronger names the profile", output);
        Assert.Contains("  profile: sample-other, from TDKD_PROFILE", output);
    }

    [Fact]
    public async Task It_changes_no_file_and_asks_only_for_the_status()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        _client.NewerVersion = "9.9.9";
        _client.WriteConfig(AllLevels);
        _client.WriteProjectFile("""{"profile":"sample-dev"}""");
        var before = Snapshot();

        _client.Run("doctor");
        _client.Run("doctor", "--json");

        Assert.Equal(before, Snapshot());
        Assert.Equal(0, _client.UpdateChecks);
        Assert.Empty(broker.Forwarded);

        List<string> Snapshot() =>
        [
            .. Directory.EnumerateFiles(_client.PathOf(), "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(file => $"{file} {File.GetLastWriteTimeUtc(file):O} {File.ReadAllText(file)}"),
            .. Directory.EnumerateFileSystemEntries(_client.PathOf(), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal),
        ];
    }

    [Theory]
    [InlineData("""{"KEY":"KEY","default_profile":"KEY"}""")]
    [InlineData("""{"providers":{"KEY":{"rate_limits":{"max_parallel":3}}},"profiles":{"KEY":{"providers":{"KEY":{}}}}}""")]
    [InlineData("""{"projects":[{"path":"KEY","profile":"KEY"}]}""")]
    [InlineData("""{"local_endpoints":[{"name":"KEY","origin":"http://KEY.example","format":"systemone"},{"name":"KEY","origin":"KEY","format":"systemone"}]}""")]
    [InlineData("""{"model_order":[{"profile":"KEY","models":[{"provider":"KEY","model":"KEY"},{"provider":"OpenRouter","model":"KEY"}]}]}""")]
    [InlineData("""{"default_profile":"sample-dev","model_order":[{"profile":"sample-dev","models":[{"provider":"KEY","model":"KEY"}]}]}""")]
    [InlineData("KEY")]
    public async Task A_key_in_the_wrong_place_is_never_shown(string template)
    {
        var key = SentinelKey.Create();
        _client.WriteConfig(template.Replace("KEY", key.Value, StringComparison.Ordinal));
        CheckAll();
        _client.WriteProjectFile($$"""{"profile":"{{key.Value}}"}""");
        CheckAll();
        _client.Variables["TDKD_PROFILE"] = key.Value;
        CheckAll();
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        CheckAll();

        void CheckAll()
        {
            foreach (var arguments in new string[][] { ["doctor"], ["doctor", "--json"], ["doctor", "--profile", key.Value] })
            {
                var result = _client.Run(arguments);
                Assert.False(key.IsIn(result.Output) || key.IsIn(result.Error), $"The key was shown by {arguments.Length} arguments");
            }
        }
    }

    [Theory]
    [InlineData("""{"providers":{"openrouter":{}}}""", null)]
    [InlineData("""{"providers":{"sample-gw":{}}}""", null)]
    [InlineData("""{"rate_limit":{}}""", "1 warning")]
    [InlineData("""{"rate_limit":{},"providers":{"OpenRouter":{}}}""", "2 warnings")]
    [InlineData("""{"rate_limits":{"max_parallel":0}}""", "1 error")]
    [InlineData(AllLevels, "1 error, 1 warning")]
    public void The_status_counts_the_same_errors_and_warnings(string config, string? counts)
    {
        _client.WriteConfig(config);

        var status = _client.Run("status").Output.ReplaceLineEndings("\n");
        using var doctor = JsonDocument.Parse(_client.Run("doctor", "--json").Output);

        Assert.Contains($"\nconfig file: {TdkdPaths.For(_client.User).ConfigFile}\n", status);
        var line = StatusLine().Match(status);
        Assert.Equal(counts, line.Success ? line.Groups["counts"].Value : null);
        var summary = doctor.RootElement.GetProperty("summary");
        Assert.Equal(
            summary.GetProperty("errors").GetInt32() + summary.GetProperty("warnings").GetInt32(),
            Regex.Matches(line.Groups["counts"].Value, @"\d+").Sum(match => int.Parse(match.Value)));
    }

    [Fact]
    public void The_status_says_that_there_is_no_file()
    {
        Assert.Contains("config.json; not there, so the defaults count", _client.Run("status").Output);
    }
}
