using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tdkd.Client.Profiles;
using Tdkd.Client.Transport;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Settings;

/// <summary>What <c>tdkd doctor</c> prints, as JSON or as text. Everything in it may be shown.</summary>
internal sealed record DoctorReport
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string Version { get; init; }

    public required IReadOnlyList<ReportedFile> Files { get; init; }

    public required ReportedBroker Broker { get; init; }

    /// <summary>Absent when nothing names one, or when an error keeps <c>tdkd</c> from selecting one.</summary>
    public ReportedProfile? SelectedProfile { get; init; }

    public required IReadOnlyList<ReportedProblem> Problems { get; init; }

    public required ReportedSettings Settings { get; init; }

    public required ReportSummary Summary { get; init; }

    /// <param name="brokerFailure">Why no broker could be asked; null when one answered.</param>
    public static DoctorReport From(SettingsDiagnosis diagnosis, ClientContext context, ClientException? brokerFailure) => new()
    {
        Version = ClientVersion.Current,
        Files = [ConfigFileOf(diagnosis, context), .. ProjectFilesOf(diagnosis)],
        Broker = new ReportedBroker
        {
            Level = diagnosis.Broker?.Address.Level.ToString(),
            Problem = (brokerFailure as BrokerNotRunningException)?.State ?? brokerFailure?.Message,
        },
        SelectedProfile = diagnosis.Selected is { } selected
            ? new ReportedProfile(diagnosis.Shown.Of(selected.Name), selected.Source)
            : null,
        Problems = [.. diagnosis.Problems.Select(ReportedProblem.From)],
        Settings = ReportedSettings.From(diagnosis),
        Summary = new ReportSummary(
            diagnosis.Count(ProblemLevel.Error), diagnosis.Count(ProblemLevel.Warning), diagnosis.Count(ProblemLevel.Unchecked)),
    };

    private static ReportedFile ConfigFileOf(SettingsDiagnosis diagnosis, ClientContext context) => new()
    {
        Kind = ReportedFile.Config,
        Path = SafeText.OneLine(diagnosis.ConfigFile),
        State = !diagnosis.Config.Exists ? FileState.Missing
            : diagnosis.Config.Problems.Any(problem => problem.Code == ProblemCode.UnreadableFile) ? FileState.Unreadable
            : diagnosis.Config.Config is null ? FileState.Invalid
            : FileState.Used,
        MovedBy = TdkdPaths.VariableOfConfigFile(context.User),
    };

    private static IEnumerable<ReportedFile> ProjectFilesOf(SettingsDiagnosis diagnosis)
    {
        if (diagnosis.ProjectFile is { } file)
        {
            yield return new ReportedFile
            {
                Kind = ReportedFile.Project,
                Path = SafeText.OneLine(file),
                State = diagnosis.SelectedBy != ProfileSourceKind.ProjectFile ? FileState.Overridden
                    : diagnosis.ProjectFileMistake is null ? FileState.Used
                    : diagnosis.ProjectFileMistake == ProjectProfileFile.Unreadable ? FileState.Unreadable
                    : FileState.Invalid,
            };
        }

        foreach (var untrusted in diagnosis.UntrustedProjectFiles)
        {
            yield return new ReportedFile { Kind = ReportedFile.Project, Path = SafeText.OneLine(untrusted), State = FileState.Ignored };
        }

        if (diagnosis is { ProjectFile: null, UntrustedProjectFiles.Count: 0 })
        {
            yield return new ReportedFile { Kind = ReportedFile.Project, State = FileState.Missing };
        }
    }
}

/// <summary>The values of <see cref="ReportedFile.State"/>.</summary>
internal static class FileState
{
    public const string Used = "used";
    public const string Missing = "missing";
    public const string Unreadable = "unreadable";
    public const string Invalid = "invalid";

    /// <summary>Something stronger names the profile.</summary>
    public const string Overridden = "overridden";

    /// <summary>It belongs to another account.</summary>
    public const string Ignored = "ignored";
}

internal sealed record ReportedFile
{
    public const string Config = "config";
    public const string Project = "project";

    public required string Kind { get; init; }

    /// <summary>Absent for a file of the project that is not there, because it could be in several folders.</summary>
    public string? Path { get; init; }

    public required string State { get; init; }

    /// <summary>The environment variable that put the file there.</summary>
    public string? MovedBy { get; init; }
}

internal sealed record ReportedBroker
{
    /// <summary>L1 or L2; absent when none answered.</summary>
    public string? Level { get; init; }

    /// <summary>Why none could be asked, so that names in the vault are not checked.</summary>
    public string? Problem { get; init; }
}

internal sealed record ReportedProfile(string Name, string Source);

internal sealed record ReportSummary(int Errors, int Warnings, int Unchecked);

internal sealed record ReportedProblem
{
    /// <summary><c>error</c>, <c>warning</c> or <c>unchecked</c>.</summary>
    public required string Severity { get; init; }

    public required string Code { get; init; }

    /// <summary><c>config</c>, <c>project</c>, <c>environment</c> or <c>option</c>.</summary>
    public required string Where { get; init; }

    public string? Path { get; init; }

    public int? Line { get; init; }

    public required string Message { get; init; }

    public string? Current { get; init; }

    public string? Allowed { get; init; }

    public SettingsFix? Fix { get; init; }

    public string? CheckWith { get; init; }

    public static ReportedProblem From(SettingsProblem problem) => new()
    {
        Severity = problem.Level.ToString().ToLowerInvariant(),
        Code = problem.Code,
        Where = problem.Source.ToString().ToLowerInvariant(),
        Path = problem.Path.Length == 0 ? null : problem.Path,
        Line = problem.Line,
        Message = problem.Message,
        Current = problem.Current,
        Allowed = problem.Allowed,
        Fix = problem.Fix,
        CheckWith = problem.CheckWith,
    };
}

/// <summary>What the user can change, what it means, and what counts now.</summary>
internal sealed record ReportedSettings
{
    public required ReportedLimits BatchLimits { get; init; }

    public required ReportedChoice Profile { get; init; }

    public required ReportedChoice ModelOrder { get; init; }

    public required ReportedChoice LocalEndpoints { get; init; }

    public static ReportedSettings From(SettingsDiagnosis diagnosis)
    {
        var config = diagnosis.Config.Config;
        var selected = diagnosis.Selected?.Name;
        var shown = diagnosis.Shown;
        var order = config?.ModelOrder.FirstOrDefault(order => order.Profile == selected);
        return new ReportedSettings
        {
            BatchLimits = ReportedLimits.From(diagnosis),
            Profile = new ReportedChoice
            {
                Meaning = "The keys, budgets and allowed models that a question uses. The strongest source counts: --profile, "
                    + "TDKD_PROFILE, projects in config.json, .agents/.tdkd.json, default_profile in config.json",
                ChangeWith = "tdkd-broker profile bind <directory> <profile>",
            },
            ModelOrder = new ReportedChoice
            {
                Meaning = $"The models that the selected profile asks one after the other, 1 to {Contracts.Configuration.ModelOrder.MaxModels}. "
                    + "Without a list, its default provider is asked",
                Values = order?.Models.Select(choice => choice.Model is null
                    ? shown.Of(choice.Provider)
                    : $"{shown.Of(choice.Provider)}/{shown.Of(choice.Model)}").ToList(),
                ChangeWith = $"tdkd-broker profile set-models {(selected is not null && shown.Shows(selected) ? selected : "<profile>")} "
                    + "<provider>/<model>",
            },
            LocalEndpoints = new ReportedChoice
            {
                Meaning = "Models on this machine that need no key and no broker. One is asked only when --provider names it",
                Values = config?.LocalEndpoints.Select(endpoint => shown.Of(endpoint.Name)).ToList() is { Count: > 0 } names ? names : null,
                ChangeBy = "editing local_endpoints in config.json, because there is no command for it",
            },
        };
    }
}

internal sealed record ReportedChoice
{
    public required string Meaning { get; init; }

    /// <summary>Absent when nothing is set, or when an error keeps <c>tdkd</c> from reading it.</summary>
    public IReadOnlyList<string>? Values { get; init; }

    /// <summary>The command for the user; absent when there is none.</summary>
    public string? ChangeWith { get; init; }

    /// <summary>What the user does where there is no command.</summary>
    public string? ChangeBy { get; init; }
}

internal sealed record ReportedLimits
{
    public required ReportedRange MaxParallel { get; init; }

    public required ReportedRange RequestsPerMinute { get; init; }

    /// <summary>The command for the user. Without <c>--provider</c>, the numbers count for every provider that has none of its own.</summary>
    public required string ChangeWith { get; init; }

    /// <summary>Absent while an error in <c>config.json</c> keeps every limit from counting.</summary>
    public IReadOnlyList<ProviderLimits>? Providers { get; init; }

    public static ReportedLimits From(SettingsDiagnosis diagnosis)
    {
        var config = diagnosis.Config.Config;
        var selected = diagnosis.Selected?.Name;
        var ofProfile = diagnosis.Broker?.Status.Profiles.FirstOrDefault(profile => profile.Name == selected)?.Bindings ?? [];
        var names = ProviderNames.All
            .Concat(ofProfile.Select(binding => binding.Name))
            .Concat(config?.LocalEndpoints.Select(endpoint => endpoint.Name).Where(name => !ProviderNames.IsBuiltIn(name)) ?? [])
            .Distinct(StringComparer.Ordinal);
        return new ReportedLimits
        {
            MaxParallel = new ReportedRange(
                "Questions of one batch that wait for an answer at the same time",
                1, RateLimits.LargestMaxParallel, RateLimits.DefaultMaxParallel),
            RequestsPerMinute = new ReportedRange(
                "Requests of one batch that start in any 60 seconds; 0 stands for no limit",
                0, RateLimits.LargestRequestsPerMinute, RateLimits.DefaultRequestsPerMinute),
            ChangeWith = FixSuggestion.LimitsCommand("<provider>"),
            Providers = config is null ? null : [.. names.Select(name => Describe(name, BatchLimits.In(config, name, selected)))],
        };

        ProviderLimits Describe(string name, BatchLimits limits) => new(
            diagnosis.Shown.Of(name),
            new ReportedLimit(limits.MaxParallel.Value, limits.MaxParallel.Level),
            new ReportedLimit(limits.RequestsPerMinute.Value, limits.RequestsPerMinute.Level),
            FixSuggestion.LimitsCommand(
                NameForCommand(name, "<provider>"),
                // A number of a profile wins, so a new one for the provider in general would change nothing.
                limits is { MaxParallel.Level: "profile" } or { RequestsPerMinute.Level: "profile" }
                    ? NameForCommand(selected!, "<profile>")
                    : null));

        string NameForCommand(string name, string otherwise) =>
            EntryName.IsValid(name) && diagnosis.Shown.Shows(name) ? name : otherwise;
    }
}

internal sealed record ReportedRange(string Meaning, int Smallest, int Largest, int Default);

/// <param name="Level"><c>profile</c>, <c>provider</c>, <c>root</c> or <c>default</c>, as in <c>tdkd status</c>.</param>
internal sealed record ReportedLimit(int Value, string Level);

internal sealed record ProviderLimits(
    string Provider, ReportedLimit MaxParallel, ReportedLimit RequestsPerMinute, string ChangeWith);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DoctorReport))]
internal sealed partial class DoctorJsonContext : JsonSerializerContext
{
    /// <summary>
    /// Keeps the quotes and angle brackets of the suggested corrections readable. The output is never part of a web page, which is
    /// what the stricter default is for.
    /// </summary>
    public static DoctorJsonContext Readable { get; } = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
