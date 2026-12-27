namespace Tdkd.Client.Settings;

internal enum ProblemLevel
{
    /// <summary><c>tdkd</c> stops because of it, in this directory and with this profile.</summary>
    Error,

    /// <summary><c>tdkd</c> works, but the entry has no effect, or it is an error somewhere else.</summary>
    Warning,

    /// <summary>Only the broker knows, and it did not say.</summary>
    Unchecked,
}

/// <summary>Where a problem is.</summary>
internal enum ProblemSource
{
    /// <summary><c>config.json</c></summary>
    Config,

    /// <summary><c>.agents/.tdkd.json</c></summary>
    Project,

    /// <summary>An environment variable.</summary>
    Environment,

    /// <summary>An option of the command.</summary>
    Option,
}

/// <summary>One thing that is wrong with the settings, worded for the person who corrects it.</summary>
/// <remarks>Agents read all of it, so text that comes from a file goes through <see cref="ShownText"/> first.</remarks>
internal sealed record SettingsProblem
{
    public required ProblemLevel Level { get; init; }

    /// <summary>One of <see cref="ProblemCode"/>.</summary>
    public required string Code { get; init; }

    public ProblemSource Source { get; init; } = ProblemSource.Config;

    /// <summary>The names that lead to the place, such as <c>projects[0].path</c>; empty for the whole file.</summary>
    public string Path { get; init; } = "";

    /// <summary>Counted from 1; null when it is not known.</summary>
    public int? Line { get; init; }

    /// <summary>What is wrong, without a full stop.</summary>
    public required string Message { get; init; }

    /// <summary>What stands there now, when it can be shown.</summary>
    public string? Current { get; init; }

    /// <summary>What may stand there.</summary>
    public string? Allowed { get; init; }

    public SettingsFix? Fix { get; init; }

    /// <summary>How the user finds out what could not be checked.</summary>
    public string? CheckWith { get; init; }

    /// <summary>
    /// Worded to follow the path of the file, for a command that stops at the first error. Only an error in <c>config.json</c>
    /// has it.
    /// </summary>
    public string? Summary { get; init; }
}

/// <summary>What the user can do about a problem: run commands, or change the file by hand.</summary>
internal sealed record SettingsFix
{
    /// <summary>To run in this order. They hold only numbers and checked names.</summary>
    public IReadOnlyList<string>? Commands { get; init; }

    public SettingsEdit? Edit { get; init; }

    public static SettingsFix By(string action, string instruction, string? json = null) =>
        new() { Edit = new SettingsEdit(action, instruction, json) };
}

/// <param name="Action">One of the constants of this type.</param>
/// <param name="Instruction">What to do at the place of the problem, without a full stop.</param>
/// <param name="Json">
/// The corrected part. Three dots stand for a value that stays, and a name in angle brackets for one that the user has to know.
/// </param>
internal sealed record SettingsEdit(string Action, string Instruction, string? Json)
{
    public const string Rename = "rename";
    public const string Replace = "replace";
    public const string Add = "add";
    public const string Remove = "remove";
}
