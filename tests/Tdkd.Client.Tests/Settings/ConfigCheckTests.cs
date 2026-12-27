using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Tdkd.Client.Profiles;
using Tdkd.Client.Settings;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Settings;

public sealed class ConfigCheckTests : IDisposable
{
    private readonly TemporaryDirectory _folder = new();

    public void Dispose() => _folder.Dispose();

    /// <summary>A new field may need a rule in the check, an example value and a line in the settings that the doctor lists.</summary>
    [Fact]
    public void The_fields_are_those_that_the_check_was_written_for()
    {
        var fields = new List<string>();
        Collect(typeof(UserConfig), []);

        Assert.Equal(
            [
                "LocalEndpoint.format", "LocalEndpoint.model", "LocalEndpoint.name", "LocalEndpoint.origin",
                "ModelChoice.model", "ModelChoice.provider", "ModelOrder.models", "ModelOrder.profile",
                "ProfileSettings.providers", "ProjectMapping.path", "ProjectMapping.profile", "ProviderSettings.rate_limits",
                "RateLimits.max_parallel", "RateLimits.requests_per_minute",
                "UserConfig.default_profile", "UserConfig.local_endpoints", "UserConfig.model_order", "UserConfig.profiles",
                "UserConfig.projects", "UserConfig.providers", "UserConfig.rate_limits", "UserConfig.schema_version",
            ],
            fields.Order(StringComparer.Ordinal));

        void Collect(Type type, HashSet<Type> seen)
        {
            if (!seen.Add(type) || ContractsJsonContext.Default.GetTypeInfo(type) is not { } info)
            {
                return;
            }

            if (info.ElementType is { } element)
            {
                Collect(element, seen);
            }

            foreach (var field in info.Kind == JsonTypeInfoKind.Object ? info.Properties : [])
            {
                fields.Add($"{type.Name}.{field.Name}");
                Collect(field.PropertyType, seen);
            }
        }
    }

    [Theory]
    [InlineData("""{"rate_limit":{"max_parallel":9}}""", "rate_limit", "\"rate_limits\": ...")]
    [InlineData("""{"Rate_Limits":{"max_parallel":9}}""", "Rate_Limits", "\"rate_limits\": ...")]
    [InlineData("""{"rate_limits":{"max_paralel":9}}""", "rate_limits.max_paralel", "\"max_parallel\": ...")]
    [InlineData("""{"projects":[{"path":ROOT,"profile":"sample-dev","modell":1}]}""", "projects[0].modell", null)]
    [InlineData("""{"rate_limits":{},"rate_limit":{}}""", "rate_limit", null)]
    public void A_field_that_nobody_knows_is_a_warning_with_the_name_that_was_meant(string json, string path, string? better)
    {
        var reading = Read(json.Replace("ROOT", JsonSerializer.Serialize(_folder.Root)));

        var problem = Assert.Single(reading.Problems);
        Assert.NotNull(reading.Config);
        Assert.Equal((ProblemLevel.Warning, ProblemCode.UnknownField, path), (problem.Level, problem.Code, problem.Path));
        Assert.Equal(better, problem.Fix!.Edit!.Json);
        Assert.Equal(better is null ? SettingsEdit.Remove : SettingsEdit.Rename, problem.Fix.Edit.Action);
    }

    [Fact]
    public void All_mistakes_are_found_in_one_run_with_their_lines()
    {
        var reading = Read(
            """
            {
              // A note
              "rate_limit": {},
              "rate_limits": {
                "max_parallel": 0,
                "requests_per_minute": "many",
              },
              "projects": [
                { "path": "work", "profile": "sample-dev" },
                { "path": ROOT }
              ],
              "model_order": [
                { "profile": "sample-dev", "models": [] }
              ]
            }
            """.Replace("ROOT", JsonSerializer.Serialize(_folder.Root)));

        Assert.Null(reading.Config);
        Assert.Equal(
            [
                (2, ProblemCode.Comment, ""),
                (3, ProblemCode.UnknownField, "rate_limit"),
                (5, ProblemCode.OutOfRange, "rate_limits.max_parallel"),
                (6, ProblemCode.WrongType, "rate_limits.requests_per_minute"),
                (6, ProblemCode.TrailingComma, ""),
                (9, ProblemCode.RelativePath, "projects[0].path"),
                (10, ProblemCode.MissingField, "projects[1]"),
                (13, ProblemCode.ModelCount, "model_order[0].models"),
            ],
            reading.Problems.OrderBy(problem => problem.Line).ThenBy(problem => problem.Path.Length == 0)
                .Select(problem => (problem.Line ?? 0, problem.Code, problem.Path)));
    }

    [Fact]
    public void Every_trailing_comma_is_found_also_before_a_comment()
    {
        var reading = Read("{\"projects\":[\n{\"path\":\"/\",\"profile\":\"a,b\",},\n/* , */\n],\n}");

        Assert.Equal(
            [2, 2, 4],
            reading.Problems.Where(problem => problem.Code == ProblemCode.TrailingComma).Select(problem => problem.Line ?? 0).Order());
        Assert.Equal(3, Assert.Single(reading.Problems, problem => problem.Code == ProblemCode.Comment).Line);
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("{\n\"rate_limits\": {}\n\"projects\": []\n}", 3)]
    public void Text_that_is_not_JSON_has_one_problem_that_says_the_rest_was_not_checked(string json, int line)
    {
        var problem = Assert.Single(Read(json).Problems);

        Assert.Equal((ProblemLevel.Error, ProblemCode.InvalidJson, line), (problem.Level, problem.Code, problem.Line ?? 0));
        Assert.Contains("the rest of the file was not checked", problem.Message);
    }

    [Fact]
    public void Messages_name_no_type_and_no_option_of_a_library()
    {
        string[] files =
        [
            """{"rate_limits":{"max_parallel":2,}}""", """{"rate_limits":{"max_parallel":"two"}}""",
            """{"projects":[{"path":"/tmp"}]}""", """{"local_endpoints":[{"name":"a","origin":"b","format":"c"}]}""", "{",
        ];

        Assert.All(files.SelectMany(json => Read(json).Problems), problem =>
        {
            Assert.DoesNotContain("Tdkd.", problem.Summary + problem.Message);
            Assert.DoesNotContain("reader options", problem.Summary + problem.Message);
        });
    }

    /// <summary>The serializer takes the last of two fields, so a mistake in the first one has no effect.</summary>
    [Fact]
    public void A_name_that_appears_twice_outside_of_the_limits_is_a_warning()
    {
        var reading = Read("""{"default_profile":"first","default_profile":"second","projects":[null],"projects":[]}""");

        Assert.Equal("second", reading.Config?.DefaultProfile);
        Assert.Equal(["default_profile", "projects"], reading.Problems.Select(problem => problem.Path));
        Assert.All(reading.Problems, problem => Assert.Equal(ProblemLevel.Warning, problem.Level));
        Assert.False(reading.IsForBroker);
    }

    [Fact]
    public void The_broker_changes_a_file_without_mistakes_and_repeated_names()
    {
        Assert.True(Read("""{"rate_limit":1}""").IsForBroker);
        Assert.False(Read("""{"note":{"a":1,"a":2}}""").IsForBroker);
        Assert.False(Read("""{"rate_limits":{"max_parallel":0}}""").IsForBroker);
        Assert.False(Read("\ufeff{}").IsForBroker);
    }

    [Theory]
    [InlineData("""{"providers":{"KEY":{"rate_limits":{"max_parallel":0}}}}""")]
    [InlineData("""{"providers":{"KEY":null}}""")]
    [InlineData("""{"providers":{"KEY":1}}""")]
    [InlineData("""{"providers":{"KEY KEY":{}}}""")]
    [InlineData("""{"profiles":{"KEY":{"note":1,"providers":{"KEY":{"note":1}}}}}""")]
    [InlineData("""{"default_profile":["KEY"]}""")]
    [InlineData("""{"rate_limits":{"max_parallel":"KEY"}}""")]
    [InlineData("""{"projects":[{"path":"KEY","profile":"KEY"}]}""")]
    [InlineData("""{"projects":["KEY"]}""")]
    [InlineData("""{"local_endpoints":[{"name":"KEY","origin":"KEY","format":"KEY"}]}""")]
    [InlineData("""{"model_order":[{"profile":"KEY","models":[{"provider":"KEY KEY","model":"KEY KEY"},null,{},{},{}]},{"profile":"KEY","models":[]}]}""")]
    [InlineData("""{"KEY":"KEY","note":{"KEY":1,"KEY":2}}""")]
    [InlineData("""{"KEY":1,"KEY":{"KEY":"KEY"}}""")]
    [InlineData("""{"rate_limits":{"KEY":{"KEY":1,"KEY":1}}}""")]
    public void A_key_in_the_wrong_place_is_never_repeated(string template)
    {
        var key = SentinelKey.Create();
        var path = Write(template.Replace("KEY", key.Value, StringComparison.Ordinal));

        var problems = UserConfigFile.Read(path, ShownText.WithoutBroker).Problems;

        Assert.NotEmpty(problems);
        Assert.All(problems, problem => Assert.False(key.IsIn($"{problem} {problem.Fix?.Edit}"), "The key was shown"));
        if (Record.Exception(() => UserConfigFile.Load(path)) is { } failure)
        {
            Assert.False(key.IsIn(failure.Message), "The key was shown");
        }
    }

    private ConfigReading Read(string json) => UserConfigFile.Read(Write(json), ShownText.WithoutBroker);

    private string Write(string json)
    {
        var path = _folder.PathOf("config.json");
        File.WriteAllText(path, json);
        return path;
    }
}
