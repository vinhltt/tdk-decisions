using System.CommandLine;
using System.Text.Json;
using Tdkd.Client.Settings;
using Tdkd.Contracts;

namespace Tdkd.Client.Commands;

/// <summary>
/// Shows where the settings are, everything that is wrong with them and how to correct it. It only reads: it changes no file, asks
/// no provider and does not look for a newer version, which would leave a file behind.
/// </summary>
internal static class DoctorCommand
{
    public static Command Create(ClientContext context)
    {
        var profile = ClientOptions.Profile();
        var json = new Option<bool>("--json")
        {
            Description = "Print one JSON object instead of text",
        };

        var command = new Command("doctor", "Check config.json and .agents/.tdkd.json, and show how to correct them")
        {
            profile,
            json,
        };
        command.SetAction((parsed, cancellationToken) => RunAsync(
            context, parsed.InvocationConfiguration.Output, parsed.GetValue(profile), parsed.GetValue(json), cancellationToken));
        return command;
    }

    /// <summary>
    /// Fails only for settings that make other commands stop, and after everything was printed. A broker that cannot be asked is no
    /// failure here: it leaves some names unchecked.
    /// </summary>
    private static async Task<int> RunAsync(
        ClientContext context, TextWriter output, string? profileOption, bool isJson, CancellationToken cancellationToken)
    {
        var (broker, brokerFailure) = await StatusCommand.FindBrokerAsync(context, cancellationToken);
        var report = DoctorReport.From(SettingsDiagnosis.Run(context, profileOption, broker), context, brokerFailure);
        if (isJson)
        {
            output.WriteLine(JsonSerializer.Serialize(report, DoctorJsonContext.Readable.DoctorReport));
        }
        else
        {
            DoctorText.Write(output, report);
        }

        return report.Summary.Errors == 0
            ? ExitCodes.Success
            : throw new ClientException(
                ExitCodes.ProfileInvalid,
                $"the settings have {DoctorText.Count(report.Summary.Errors, "error")}, listed on standard output")
            {
                Advice = "Only the user corrects them",
            };
    }
}
