using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Settings;

/// <summary>What `tdkd doctor` says about the settings, and that the broker takes the commands that it suggests.</summary>
public class DoctorTests
{
    /// <summary>
    /// The fields and their types come from the metadata of the serializer, which the compiler of the published program could
    /// have left out.
    /// </summary>
    [Fact]
    public async Task Every_mistake_in_the_file_is_found_in_one_run()
    {
        await using var user = new BrokerSandbox();
        var key = SentinelKey.Create();
        WriteConfig(
            user,
            $$"""
            {
              "rate_limit": {},
              "rate_limits": { "max_parallel": "two", "{{key.Value}}": "{{key.Value}}" },
              "projects": [ { "path": "sample" } ],
              "local_endpoints": [ { "name": "sample-local", "origin": "http://127.0.0.1:1", "format": "sample" } ],
            }
            """);

        var doctor = await user.RunClientAsync("doctor", "--json");
        var text = await user.RunClientAsync("doctor");
        var status = await user.RunClientAsync("status");

        Assert.True(doctor.ExitCode == ExitCodes.ProfileInvalid, doctor.StandardError);
        Assert.Equal(
            [
                ("error", "missing_field", 4), ("error", "relative_path", 4), ("error", "trailing_comma", 5), ("error", "wrong_type", 3),
                ("error", "wrong_type", 5), ("warning", "unknown_field", 2), ("warning", "unknown_field", 3),
            ],
            ProblemsIn(doctor).Select(problem => (
                TextOf(problem, "severity"), TextOf(problem, "code"), problem.GetProperty("line").GetInt32())).Order());
        Assert.Equal(ExitCodes.ProfileInvalid, text.ExitCode);
        Assert.Contains("summary: 5 errors, 2 warnings, 0 not checked", text.StandardOutput);
        Assert.Equal(ExitCodes.ProfileInvalid, status.ExitCode);
        Assert.Contains("settings: 5 errors, 2 warnings; run 'tdkd doctor'", status.StandardOutput);
        Assert.All([doctor, text, status], result => Assert.False(
            key.IsIn(result.StandardOutput) || key.IsIn(result.StandardError), "The key was shown"));
    }

    [Fact]
    public async Task A_name_that_only_the_vault_knows_is_a_mistake_once_the_profile_is_unlocked()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        WriteConfig(
            user,
            $$"""
            {"profiles":{"{{BrokerSandbox.Profile}}":{"providers":{
              "{{BrokerSandbox.Endpoint}}":{"rate_limits":{"max_parallel":3} },"sample-gone":{"rate_limits":{"max_parallel":3} } } } } }
            """);

        var locked = await user.RunClientAsync("doctor", "--json");
        await user.UnlockAsync();
        var unlocked = await user.RunClientAsync("doctor", "--json");

        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (locked.ExitCode, unlocked.ExitCode));
        Assert.All(ProblemsIn(locked), problem => Assert.Equal("unchecked", TextOf(problem, "severity")));
        Assert.Contains(ProblemsIn(locked), problem => TextOf(problem, "current") == BrokerSandbox.Endpoint);
        var problem = Assert.Single(ProblemsIn(unlocked));
        Assert.Equal(
            ("warning", "unknown_provider", "sample-gone"),
            (TextOf(problem, "severity"), TextOf(problem, "code"), TextOf(problem, "current")));
        Assert.Empty(upstream.Requests);
        user.AssertNothingLeaked(key);
    }

    [Fact]
    public async Task The_broker_takes_the_suggested_commands_and_then_nothing_is_left_to_correct()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        WriteConfig(
            user,
            $$"""
            {"schema_version":1,
             "providers":{"OpenRouter":{"rate_limits":{"max_parallel":9,"requests_per_minute":20} } },
             "profiles":{"{{BrokerSandbox.Profile}}":{"providers":{"Gemini":{"rate_limits":{"max_parallel":4} } } } },
             "model_order":[{"profile":"{{BrokerSandbox.Profile}}","models":[{"provider":"TypeSafe","model":"sample/model-1:free"}]}] }
            """);

        var before = await user.RunClientAsync("doctor", "--json");
        var commands = ProblemsIn(before).Where(problem => TextOf(problem, "code") == "provider_spelling")
            .SelectMany(problem => problem.GetProperty("fix").GetProperty("commands").EnumerateArray())
            .Select(command => command.GetString()!)
            .ToList();
        foreach (var command in commands)
        {
            var words = command.Split(' ');
            Assert.Equal("tdkd-broker", words[0]);
            BrokerSandbox.AssertSuccess(await user.RunBrokerAsync(words[1..], []), command);
        }

        var after = await user.RunClientAsync("doctor", "--json");

        Assert.Equal(5, commands.Count);
        Assert.DoesNotContain(ProblemsIn(after), problem => TextOf(problem, "severity") != "unchecked");
        var limits = JsonDocument.Parse(after.StandardOutput).RootElement.GetProperty("settings").GetProperty("batch_limits")
            .GetProperty("providers").EnumerateArray().Single(provider => TextOf(provider, "provider") == "openrouter");
        Assert.Equal(
            (9, 20),
            (limits.GetProperty("max_parallel").GetProperty("value").GetInt32(),
                limits.GetProperty("requests_per_minute").GetProperty("value").GetInt32()));
    }

    private static void WriteConfig(BrokerSandbox user, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(user.ConfigFile)!);
        File.WriteAllText(user.ConfigFile, json);
    }

    private static List<JsonElement> ProblemsIn(ProcessResult result) =>
        [.. JsonDocument.Parse(result.StandardOutput).RootElement.GetProperty("problems").EnumerateArray()];

    private static string? TextOf(JsonElement value, string name) =>
        value.TryGetProperty(name, out var found) ? found.GetString() : null;
}
