using System.Text.Json;
using Tdkd.Client.Settings;
using Tdkd.Client.Tests.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Tests.Settings;

public sealed class SettingsDiagnosisTests : IDisposable
{
    private readonly ClientHarness _client = new();

    public void Dispose() => _client.Dispose();

    [Fact]
    public void Settings_without_a_mistake_have_no_problem()
    {
        _client.WriteConfig(
            $$$"""
            {"schema_version":1,"default_profile":"sample-dev","projects":[{"path":{{{Work}}} ,"profile":"sample-dev"}],
             "local_endpoints":[{"name":"sample-local","origin":"http://127.0.0.1:1","format":"systemone"}],
             "providers":{"openrouter":{"rate_limits":{"max_parallel":4} },"sample-local":{} } }
            """);

        Assert.Empty(Run().Problems);
    }

    [Fact]
    public void A_directory_that_is_gone_is_a_warning()
    {
        _client.WriteConfig($$"""{"projects":[{"path":{{Json(_client.PathOf("gone"))}},"profile":"sample-dev"}]}""");

        Expect(ProblemLevel.Warning, ProblemCode.MissingDirectory, "projects[0]");
    }

    [Fact]
    public void A_second_entry_for_a_directory_is_a_warning_however_its_path_is_written()
    {
        _client.WriteConfig(
            $$"""{"projects":[{"path":{{Work}} ,"profile":"sample-dev"},{"path":{{Json(Path.Combine(_client.WorkingDirectory, "..", "work", ""))}} ,"profile":"sample-other"}]}""");

        Expect(ProblemLevel.Warning, ProblemCode.RepeatedDirectory, "projects[1]");
        Assert.Equal("sample-dev", Run().Selected?.Name);
    }

    [Fact]
    public void A_file_of_the_project_that_cannot_be_read_is_not_called_invalid()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("Needs a file that this account may not read");
            return;
        }

        _client.WriteProjectFile("""{"profile":"sample-dev"}""");
        File.SetUnixFileMode(Path.Combine(_client.WorkingDirectory, ".agents", ".tdkd.json"), UnixFileMode.None);

        Expect(ProblemLevel.Error, ProblemCode.UnreadableFile, "");
        Assert.DoesNotContain("Write only this", Assert.Single(Run().Problems).Fix?.Edit?.Instruction);
        Assert.Contains(".tdkd.json, cannot be read", _client.Run("doctor").Output);
    }

    [Fact]
    public void An_invalid_name_is_an_error_only_where_it_names_the_profile()
    {
        var other = Directory.CreateDirectory(_client.PathOf("other")).FullName;
        _client.WriteConfig($$"""{"projects":[{"path":{{Json(other)}},"profile":"sample dev"}]}""");
        Expect(ProblemLevel.Warning, ProblemCode.InvalidName, "projects[0].profile");

        _client.WorkingDirectory = other;
        Expect(ProblemLevel.Error, ProblemCode.InvalidName, "projects[0].profile");

        _client.Variables["TDKD_PROFILE"] = "sample-dev";
        Expect(ProblemLevel.Warning, ProblemCode.InvalidName, "projects[0].profile");
    }

    [Fact]
    public void An_invalid_default_counts_only_when_nothing_stronger_names_the_profile()
    {
        _client.WriteConfig("""{"default_profile":"sample dev"}""");
        Expect(ProblemLevel.Error, ProblemCode.InvalidName, "default_profile");

        _client.WriteProjectFile("""{"profile":"sample-dev"}""");
        Expect(ProblemLevel.Warning, ProblemCode.InvalidName, "default_profile");
    }

    [Fact]
    public void An_invalid_file_of_the_project_is_an_error_until_something_stronger_names_the_profile()
    {
        _client.WriteProjectFile("""{"profile":"sample-dev","model":"sample"}""");
        Expect(ProblemLevel.Error, ProblemCode.InvalidProjectFile, "");

        _client.Variables["TDKD_PROFILE"] = "sample-dev";
        Expect(ProblemLevel.Warning, ProblemCode.InvalidProjectFile, "");
    }

    [Fact]
    public void An_invalid_variable_is_an_error_until_the_option_names_the_profile()
    {
        _client.Variables["TDKD_PROFILE"] = "sample dev";

        Expect(ProblemLevel.Error, ProblemCode.InvalidName, "TDKD_PROFILE");
        Expect(ProblemLevel.Warning, ProblemCode.InvalidName, "TDKD_PROFILE", option: "sample-dev");
        Assert.Equal(
            [(ProblemLevel.Error, "--profile"), (ProblemLevel.Warning, "TDKD_PROFILE")],
            Run("also wrong").Problems.Select(problem => (problem.Level, problem.Path)));
    }

    [Fact]
    public void A_file_of_the_project_that_belongs_to_another_account_is_a_warning()
    {
        _client.WriteProjectFile("not JSON");

        var diagnosis = SettingsDiagnosis.Run(_client.CreateContext(), null, null, _ => false);

        var problem = Assert.Single(diagnosis.Problems);
        Assert.Equal((ProblemLevel.Warning, ProblemCode.UntrustedProjectFile), (problem.Level, problem.Code));
        Assert.Null(diagnosis.ProjectFile);
        Assert.Contains(Path.Combine(".agents", ".tdkd.json"), Assert.Single(diagnosis.UntrustedProjectFiles));
    }

    [Fact]
    public void A_variable_with_a_relative_path_is_a_warning()
    {
        _client.User = _client.User with { Os = OsFamily.Linux };
        _client.Variables["XDG_CONFIG_HOME"] = "relative/dir";

        Expect(ProblemLevel.Warning, ProblemCode.VariableIgnored, "XDG_CONFIG_HOME");
    }

    /// <summary>The path of a share is absolute. It has no effect all the same.</summary>
    [Fact]
    public void On_Windows_the_folder_has_to_be_on_a_drive()
    {
        _client.User = _client.User with { Os = OsFamily.Windows };
        _client.Variables["LOCALAPPDATA"] = @"\\sample\share";

        var problem = Assert.Single(Run().Problems, problem => problem.Code == ProblemCode.VariableIgnored);

        Assert.Equal("a path that starts with the letter of a drive", problem.Allowed);
    }

    [Theory]
    [InlineData("sample-a", "https://upstream.example", "\"systemone\"", ProblemCode.EndpointNotLocal)]
    [InlineData("sample-a", "sample", "\"systemone\"", ProblemCode.EndpointNotLocal)]
    [InlineData("openrouter", "http://127.0.0.1:2", "\"systemone\"", ProblemCode.EndpointNeverUsed)]
    [InlineData("sample-first", "http://127.0.0.1:2", "\"systemone\"", ProblemCode.EndpointNeverUsed)]
    [InlineData("sample-a", "http://127.0.0.1:2", "99", ProblemCode.EndpointFormat)]
    public void An_endpoint_that_cannot_be_used_is_a_warning(string name, string origin, string format, string code)
    {
        _client.WriteConfig(
            $$"""
            {"local_endpoints":[{"name":"sample-first","origin":"http://127.0.0.1:1","format":"systemone"},
            {"name":"{{name}}","origin":"{{origin}}","format":{{format}}}]}
            """);

        Expect(ProblemLevel.Warning, code, "local_endpoints[1]");
    }

    [Fact]
    public void A_mistake_leaves_the_profile_open_and_the_rest_is_checked_all_the_same()
    {
        _client.WriteConfig("""{"default_profile":"sample-dev","rate_limits":{"max_parallel":0},"providers":{"OpenRouter":{}}}""");

        var diagnosis = Run();

        Assert.Null(diagnosis.Selected);
        Assert.Equal(
            [ProblemCode.OutOfRange, ProblemCode.ProviderSpelling], diagnosis.Problems.Select(problem => problem.Code));
    }

    /// <summary>What the doctor calls an error is exactly what makes a command stop.</summary>
    [Fact]
    public void There_is_an_error_exactly_when_a_command_stops()
    {
        string?[] configs =
        [
            null, // The first one, while no file is there.
            "{}", "", "{", "null", "[]", "{,}", "\ufeff{}", """{"schema_version":2}""", """{"schema_version":1,}""", "{} // sample",
            """{"default_profile":"sample-dev"}""", """{"default_profile":"sample dev"}""", """{"default_profile":null}""",
            """{"default_profile":1}""", """{"default_profile":"sample dev","default_profile":"sample-dev"}""",
            """{"projects":null}""", """{"projects":[null]}""", """{"projects":[null],"projects":[]}""",
            """{"projects":[{"path":"sample","profile":"sample-dev"}]}""", """{"projects":[{"path":"\u0000","profile":"sample-dev"}]}""",
            """{"projects":[{"path":WORK}]}""", """{"projects":[{"path":WORK,"profile":"sample-dev"}]}""",
            """{"projects":[{"path":WORK,"profile":"sample dev"}]}""", """{"projects":[{"path":WORK,"profile":""}]}""",
            """{"projects":[{"path":GONE,"profile":"sample dev"}]}""",
            """{"projects":[{"path":GONE,"path":WORK,"profile":"sample dev"}]}""",
            """{"projects":[{"path":WORK,"profile":"sample-dev"},{"path":WORK,"profile":"sample dev"}]}""",
            """{"projects":[{"path":WORK,"profile":"sample dev"},{"path":WORK,"profile":"sample-dev"}]}""",
            """{"local_endpoints":[{"name":"","origin":"","format":"systemone"}]}""",
            """{"local_endpoints":[{"name":"sample","origin":"sample","format":"sample"}]}""",
            """{"model_order":[{"profile":"sample-dev","models":[]}]}""", """{"model_order":[{"profile":"sample-dev","models":[{"provider":"OpenRouter"}]}]}""",
            """{"rate_limits":{"max_parallel":0}}""", """{"rate_limits":{"max_paralel":0}}""", """{"rate_limits":{},"rate_limits":{}}""",
            """{"providers":{"openrouter":null}}""", """{"providers":{"sample gw":{}}}""", """{"note":{"a":1,"a":2}}""",
        ];
        string?[] projectFiles = [null, """{"profile":"sample-dev"}""", """{"profile":"sample dev"}""", "{", "[]", """{"profile":"a","profile":"b"}"""];
        string?[] names = [null, "", "sample-dev", "sample dev"];
        var stops = 0;
        var cases = 0;
        _client.WriteProjectFile("{}"); // The folder has to be there.

        foreach (var config in configs)
        {
            if (config is not null)
            {
                _client.WriteConfig(config.Replace("WORK", Work).Replace("GONE", Json(_client.PathOf("gone"))));
            }

            foreach (var projectFile in projectFiles)
            {
                File.Delete(Path.Combine(_client.WorkingDirectory, ".agents", ".tdkd.json"));
                if (projectFile is not null)
                {
                    _client.WriteProjectFile(projectFile);
                }

                foreach (var variable in names)
                {
                    _client.Variables["TDKD_PROFILE"] = variable ?? "";
                    foreach (var option in names)
                    {
                        string[] options = option is null ? [] : ["--profile", option];
                        var status = _client.Run(["status", .. options]).ExitCode;
                        var doctor = _client.Run(["doctor", .. options]).ExitCode;

                        Assert.Contains(status, new[] { ExitCodes.Success, ExitCodes.ProfileInvalid });
                        Assert.True(status == doctor, $"status {status}, doctor {doctor}: {config} | {projectFile} | {variable} | {option}");
                        stops += status == ExitCodes.Success ? 0 : 1;
                        cases++;
                    }
                }
            }
        }

        Assert.InRange(stops, 1, cases - 1);
    }

    private string Work => Json(_client.WorkingDirectory);

    private static string Json(string text) => JsonSerializer.Serialize(text);

    private SettingsDiagnosis Run(string? option = null) => SettingsDiagnosis.Run(_client.CreateContext(), option, null);

    private void Expect(ProblemLevel level, string code, string path, string? option = null)
    {
        var problem = Assert.Single(Run(option).Problems);
        Assert.Equal((level, code, path), (problem.Level, problem.Code, problem.Path));
    }
}
