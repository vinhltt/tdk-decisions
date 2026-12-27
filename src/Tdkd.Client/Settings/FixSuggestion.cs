using System.Globalization;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Settings;

/// <summary>
/// The only place that puts commands for the user together. Whoever can write to a settings file could otherwise make the user
/// paste something else, so a command holds only numbers, names that <see cref="EntryName"/> accepts and model ids without
/// characters that a shell reads. The commands change the settings of the user's own account, so they need no administrator.
/// </summary>
/// <param name="isForBroker">See <see cref="Profiles.ConfigReading"/>. Without it the commands would refuse the file.</param>
internal sealed class FixSuggestion(ConfigFacts facts, ShownText shown, bool isForBroker)
{
    private const string OtherCharactersOfModels = "._:/@~+-";

    /// <summary>For the entry of a provider in <c>providers</c> whose name has another spelling than the program knows.</summary>
    public SettingsFix ForSpelling(LimitsFact entry)
    {
        var name = Canonical(entry.Name);
        var alike = facts.Limits.Where(other => other.Profile == entry.Profile && Canonical(other.Name) == name).ToList();
        if (alike.Any(other => other.Name == name))
        {
            // The command that removes limits would remove the right entry as well.
            return SettingsFix.By(
                SettingsEdit.Remove,
                $"Remove the entry, because \"{name}\" is there already. First write a number that is only here into \"{name}\"");
        }

        if (alike.Count > 1)
        {
            return SettingsFix.By(SettingsEdit.Remove, $"Keep one of these entries and give it the name \"{name}\"");
        }

        var rename = SettingsFix.By(SettingsEdit.Rename, "Write the name like this and keep its value", $"\"{name}\": ...");
        if (!isForBroker || !entry.HasOnlyLimits || !IsForCommand(entry.Profile) || NumbersOf(entry.Limits) is not { Length: > 0 } numbers)
        {
            return rename;
        }

        var level = $"{(entry.Profile is null ? "" : $" --profile {entry.Profile}")} --provider {name}";
        return new SettingsFix
        {
            Commands = [$"tdkd-broker rate-limit rm{level}", $"tdkd-broker rate-limit set{level}{numbers}"],
        };
    }

    /// <summary>For an entry in the list of models of a profile.</summary>
    public SettingsFix ForSpelling(ModelListFact list, ModelChoice choice)
    {
        var models = list.Order.Models.Select(item => item with { Provider = Canonical(item.Provider) }).ToList();
        var canUseCommand = isForBroker
            && list.HasOnlyKnownFields
            && IsForCommand(list.Order.Profile)
            && models.All(item => IsForCommand(item.Provider) && IsModelForCommand(item.Model))
            && models.Distinct().Count() == models.Count;
        if (!canUseCommand)
        {
            return SettingsFix.By(SettingsEdit.Replace, "Write the name like this", $"\"provider\": \"{Canonical(choice.Provider)}\"");
        }

        return new SettingsFix
        {
            Commands =
            [
                $"tdkd-broker profile set-models {list.Order.Profile} "
                    + string.Join(' ', models.Select(item => item.Model is null ? item.Provider : $"{item.Provider}/{item.Model}")),
            ],
        };
    }

    /// <summary>How the user changes the limits for a batch at the level where they are set now.</summary>
    /// <param name="provider">A checked name or a placeholder.</param>
    /// <param name="profile">The same; null when the limits do not come from a profile.</param>
    public static string LimitsCommand(string provider, string? profile = null) =>
        $"tdkd-broker rate-limit set{(profile is null ? "" : $" --profile {profile}")} --provider {provider} "
        + "--max-parallel <count> --requests-per-minute <count>";

    public static string Canonical(string name) =>
        ProviderNames.All.FirstOrDefault(known => known.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;

    private static string NumbersOf(RateLimits limits) => string.Create(
        CultureInfo.InvariantCulture,
        $"{(limits.MaxParallel is { } parallel ? $" --max-parallel {parallel}" : "")}"
        + $"{(limits.RequestsPerMinute is { } perMinute ? $" --requests-per-minute {perMinute}" : "")}");

    private bool IsForCommand(string? name) => name is null || (EntryName.IsValid(name) && shown.Shows(name));

    private bool IsModelForCommand(string? model) => model is null
        || (shown.Shows(model) && model.All(c => char.IsAsciiLetterOrDigit(c) || OtherCharactersOfModels.Contains(c)));
}
