using System.Text;
using System.Text.Json;
using Tdkd.Client.Settings;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Profiles;

/// <param name="Exists">False when there is no file, and the defaults count.</param>
/// <param name="Config">Null when the file has an error.</param>
/// <param name="Problems">Errors and warnings in the order of the file.</param>
/// <param name="IsForBroker">
/// The commands of the broker that change the file would do so. They refuse one with a mistake, and also one that has any name twice.
/// </param>
internal sealed record ConfigReading(
    bool Exists, UserConfig? Config, IReadOnlyList<SettingsProblem> Problems, ConfigFacts Facts, bool IsForBroker);

/// <summary>Reads the user's <c>config.json</c>.</summary>
internal static class UserConfigFile
{
    /// <summary>Returns the defaults when the file does not exist.</summary>
    /// <exception cref="ClientException">The file cannot be read or is invalid. The message names the first mistake.</exception>
    public static UserConfig Load(string path)
    {
        var reading = Read(path, ShownText.WithoutBroker);
        return reading.Config ?? throw new ClientException(
            ExitCodes.ProfileInvalid,
            $"{SafeText.OneLine(path)} {reading.Problems.First(problem => problem.Level == ProblemLevel.Error).Summary}")
        {
            Advice = Guidance.RunDoctor,
        };
    }

    /// <summary>Reads the file and finds everything that is wrong with it.</summary>
    public static ConfigReading Read(string path, ShownText shown)
    {
        byte[] content;
        try
        {
            content = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new ConfigReading(Exists: false, new UserConfig(), [], new ConfigFacts(), IsForBroker: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ConfigReading(Exists: true, null, [Unreadable()], new ConfigFacts(), IsForBroker: false);
        }

        // Like File.ReadAllText, which honours a mark for the encoding at the start.
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        var (problems, facts) = ConfigCheck.Run(text, shown);
        if (problems.Any(problem => problem.Level == ProblemLevel.Error))
        {
            return new ConfigReading(Exists: true, null, problems, facts, IsForBroker: false);
        }

        try
        {
            var config = JsonSerializer.Deserialize(text, ContractsJsonContext.Default.UserConfig);
            return new ConfigReading(Exists: true, config, problems, facts, HasOnlyDistinctNames(content));
        }
        catch (JsonException exception)
        {
            return new ConfigReading(Exists: true, null, [.. problems, ConfigCheck.Rejected(exception)], facts, IsForBroker: false);
        }
        catch (InvalidOperationException)
        {
            return new ConfigReading(Exists: true, null, [.. problems, ConfigCheck.InvalidText()], facts, IsForBroker: false);
        }
    }

    /// <summary>Reads the file the way the broker does.</summary>
    private static bool HasOnlyDistinctNames(byte[] content)
    {
        try
        {
            using var document = JsonDocument.Parse(content, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static SettingsProblem Unreadable() => new()
    {
        Level = ProblemLevel.Error,
        Code = ProblemCode.UnreadableFile,
        Message = "the file cannot be read",
        Summary = "cannot be read",
        Fix = SettingsFix.By(SettingsEdit.Replace, "Check that it is a file and that your account may read it"),
    };
}
