using System.Globalization;
using Tdkd.Client.Profiles;

namespace Tdkd.Client.Settings;

/// <summary>Prints a <see cref="DoctorReport"/> for a person. It knows nothing that the JSON does not have.</summary>
internal static class DoctorText
{
    public static void Write(TextWriter output, DoctorReport report)
    {
        output.WriteLine($"tdkd {report.Version}");
        output.WriteLine("files:");
        foreach (var file in report.Files)
        {
            var name = file.Kind == ReportedFile.Config ? "config.json" : ProjectProfileFile.DisplayName;
            output.WriteLine($"  {name}: {(file.Path is { } path ? $"{path}, " : "")}{Describe(file)}");
        }

        if (report.Broker.Problem is { } problem)
        {
            output.WriteLine($"broker: {problem}");
        }

        WriteProblems(output, report.Problems);
        WriteSettings(output, report);
        output.WriteLine($"summary: {Summary(report.Summary)}");
    }

    /// <summary>Worded for a line that says how many there are.</summary>
    public static string Count(int count, string noun) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? "" : "s")}");

    private static string Summary(ReportSummary summary) =>
        summary is { Errors: 0, Warnings: 0, Unchecked: 0 }
            ? "no problem found"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{Count(summary.Errors, "error")}, {Count(summary.Warnings, "warning")}, {summary.Unchecked} not checked");

    private static string Describe(ReportedFile file)
    {
        var state = file.State switch
        {
            FileState.Missing when file.Kind == ReportedFile.Config => "not there, so the defaults count",
            FileState.Missing => "none for this directory",
            FileState.Unreadable => "cannot be read",
            FileState.Overridden => "no effect, because something stronger names the profile",
            FileState.Ignored => "ignored, because it belongs to another account",
            _ => file.State,
        };
        return file.MovedBy is { } variable ? $"{state}; {variable} put it there" : state;
    }

    private static void WriteProblems(TextWriter output, IReadOnlyList<ReportedProblem> problems)
    {
        if (problems.Count == 0)
        {
            return;
        }

        output.WriteLine("problems:");
        foreach (var problem in problems)
        {
            output.WriteLine($"  {(problem.Severity == "unchecked" ? "not checked" : problem.Severity)}: {PlaceOf(problem)}: {problem.Message}");
            if (problem.Current is { } current)
            {
                output.WriteLine($"    now: {current}");
            }

            if (problem.Allowed is { } allowed)
            {
                output.WriteLine($"    allowed: {allowed}");
            }

            if (problem.Fix?.Edit is { } edit)
            {
                output.WriteLine($"    to correct: {edit.Instruction}{(edit.Json is null ? "" : $": {edit.Json}")}");
            }

            foreach (var command in problem.Fix?.Commands ?? [])
            {
                output.WriteLine($"    to correct, the user runs: {command}");
            }

            if (problem.CheckWith is { } check)
            {
                output.WriteLine($"    to check, the user runs: {check}");
            }
        }
    }

    private static string PlaceOf(ReportedProblem problem)
    {
        var place = problem.Where switch
        {
            "config" => "config.json",
            "project" => ProjectProfileFile.DisplayName,
            _ => problem.Path,
        };
        var line = problem.Line is { } number ? string.Create(CultureInfo.InvariantCulture, $", line {number}") : "";
        return $"{place}{line}{(problem.Where is "config" or "project" && problem.Path is { } path ? $", {path}" : "")}";
    }

    private static void WriteSettings(TextWriter output, DoctorReport report)
    {
        var settings = report.Settings;
        output.WriteLine("settings:");
        var selected = report.SelectedProfile is { } profile ? $"{profile.Name}, from {profile.Source}"
            : report.Summary.Errors > 0 ? "not known while the settings have an error"
            : "none selected";
        output.WriteLine($"  profile: {selected}");
        WriteChoice(output, settings.Profile);
        output.WriteLine($"  models of the profile: {Values(settings.ModelOrder)}");
        WriteChoice(output, settings.ModelOrder);
        output.WriteLine($"  local endpoints: {Values(settings.LocalEndpoints)}");
        WriteChoice(output, settings.LocalEndpoints);
        output.WriteLine("  batch limits:");
        WriteRange(output, "max_parallel", settings.BatchLimits.MaxParallel);
        WriteRange(output, "requests_per_minute", settings.BatchLimits.RequestsPerMinute);
        if (settings.BatchLimits.Providers is not { } providers)
        {
            output.WriteLine("    not known while config.json has an error");
            return;
        }

        output.WriteLine($"    to change, the user runs: {settings.BatchLimits.ChangeWith}");
        foreach (var provider in providers)
        {
            var limits = new BatchLimits(
                new BatchLimit(provider.MaxParallel.Value, provider.MaxParallel.Level),
                new BatchLimit(provider.RequestsPerMinute.Value, provider.RequestsPerMinute.Level));
            output.WriteLine($"    {provider.Provider}: {limits}");
            if (provider.MaxParallel.Level == "profile" || provider.RequestsPerMinute.Level == "profile")
            {
                output.WriteLine($"      to change, the user runs: {provider.ChangeWith}");
            }
        }
    }

    private static string Values(ReportedChoice choice) => choice.Values is { } values ? string.Join(", ", values) : "none";

    private static void WriteChoice(TextWriter output, ReportedChoice choice)
    {
        output.WriteLine($"    {choice.Meaning}");
        output.WriteLine(choice.ChangeWith is { } command ? $"    to change, the user runs: {command}" : $"    to change: {choice.ChangeBy}");
    }

    private static void WriteRange(TextWriter output, string name, ReportedRange range) => output.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"    {name}: {range.Meaning}. {range.Smallest} to {range.Largest}, default {range.Default}"));
}
