using Tdkd.Client.Fallback;
using Tdkd.Client.Transport;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Settings;

/// <summary>
/// Compares the names in <c>config.json</c> with those that exist. A broker of the user reports only unlocked profiles, so a
/// profile that is not unlocked looks like one that does not exist. The broker service reports all of its vault.
/// </summary>
/// <param name="broker">Null when none can be asked.</param>
internal sealed class NameCheck(
    ConfigFacts facts, ConnectedBroker? broker, ClientContext context, FixSuggestion fixes, ShownText shown)
{
    private readonly bool _knowsAllProfiles = broker?.Address.Level == ProtectionLevel.L2;

    /// <summary>The service is installed and does not answer. Its vault counts, and not the one of the user.</summary>
    private readonly bool _isServiceDown = broker is null && context.HasService;

    private readonly BrokerGuidance _guidance = new(broker?.Address.Level ?? ProtectionLevel.L1, context.User.Os);
    private readonly IReadOnlyList<UnlockedProfile> _profiles = broker?.Status.Profiles ?? [];

    private readonly HashSet<string> _localEndpoints =
        [.. facts.Endpoints.Select(fact => fact.Endpoint.Name).Where(name => !ProviderNames.IsBuiltIn(name))];

    /// <summary>Lists every profile in the vault with its providers and endpoints.</summary>
    private string ListProfiles => _isServiceDown
        ? ServicePaths.AdministratorCommandFor(context.User.Os, "profile list --service")
        : "tdkd-broker profile list";

    /// <param name="outside">The selected profile when something else than <c>config.json</c> names it.</param>
    public IEnumerable<SettingsProblem> Run((string Name, ProblemSource Source, Spot Spot)? outside) =>
    [
        .. facts.Limits.Select(CheckLimits).OfType<SettingsProblem>(),
        .. facts.Profiles.Select(fact => CheckProfile(fact.Name, fact.Spot, "its limits have no effect")).OfType<SettingsProblem>(),
        .. facts.ModelLists.SelectMany(CheckModels),
        .. _knowsAllProfiles ? CheckSelections(outside) : [],
    ];

    private SettingsProblem? CheckLimits(LimitsFact entry)
    {
        if (ProviderNames.All.Contains(entry.Name) || _localEndpoints.Contains(entry.Name))
        {
            return null;
        }

        if (ProviderNames.IsBuiltIn(entry.Name))
        {
            return Spelling(entry.Name, entry.Spot, "these limits have no effect", fixes.ForSpelling(entry));
        }

        if (entry.Profile is null)
        {
            return _profiles.Any(profile => Has(profile, entry.Name)) ? null : UnknownProvider(entry.Name, entry.Spot, _knowsAllProfiles);
        }

        // A profile that does not exist is a problem of its own, and then nobody misses its providers.
        var around = Find(entry.Profile);
        return (around is not null && Has(around, entry.Name)) || (around is null && _knowsAllProfiles)
            ? null
            : UnknownProvider(entry.Name, entry.Spot, isKnown: around is not null);
    }

    private IEnumerable<SettingsProblem> CheckModels(ModelListFact list)
    {
        if (CheckProfile(list.Order.Profile, list.ProfileSpot, "its list of models has no effect") is { } unknown)
        {
            yield return unknown;
        }

        var profile = Find(list.Order.Profile);
        var entries = profile is null ? null : ModelOrderEntry.ResolveAll(list.Order.Models, profile, _guidance);
        foreach (var (index, choice) in list.Order.Models.Index())
        {
            var spot = list.ModelSpots[index];
            if (ProviderNames.IsBuiltIn(choice.Provider) && !ProviderNames.All.Contains(choice.Provider))
            {
                yield return Spelling(choice.Provider, spot, "tdkd skips this model", fixes.ForSpelling(list, choice));
            }
            else if (entries?[index].ProblemReason is { } reason)
            {
                yield return new SettingsProblem
                {
                    Level = ProblemLevel.Warning,
                    Code = ProblemCode.ModelSkipped,
                    Path = spot.Path,
                    Line = spot.Line,
                    Message = $"tdkd skips this model: {reason}",
                    Current = shown.Of(ModelOrderEntry.NameOf(choice.Provider, choice.Model)),
                    Fix = SettingsFix.By(
                        SettingsEdit.Remove, "Remove the entry, or change the vault so that the profile has the provider and allows the model"),
                };
            }
            else if (entries is null && !_knowsAllProfiles && !ProviderNames.All.Contains(choice.Provider))
            {
                yield return UnknownProvider(choice.Provider, spot, isKnown: false);
            }
        }
    }

    /// <summary>
    /// Which directories use a profile that does not exist. Without the service this would name every profile that is not unlocked
    /// now, which is the usual state of most of them.
    /// </summary>
    private IEnumerable<SettingsProblem> CheckSelections((string Name, ProblemSource Source, Spot Spot)? outside)
    {
        var selections = facts.Mappings.Select(fact => (Name: fact.Mapping.Profile, Source: ProblemSource.Config, Spot: fact.ProfileSpot));
        if (facts.DefaultProfile is { } fallback)
        {
            selections = selections.Append((fallback.Name, ProblemSource.Config, fallback.Spot));
        }

        if (outside is { } named)
        {
            selections = selections.Append(named);
        }

        return selections
            .Where(selection => EntryName.IsValid(selection.Name))
            .Select(selection => CheckProfile(selection.Name, selection.Spot, "tdkd cannot ask anything with it", selection.Source))
            .OfType<SettingsProblem>();
    }

    private SettingsProblem? CheckProfile(string name, Spot spot, string effect, ProblemSource source = ProblemSource.Config)
    {
        if (Find(name) is not null)
        {
            return null;
        }

        var near = FindNear(name, _profiles.Select(profile => profile.Name));
        return new SettingsProblem
        {
            Level = _knowsAllProfiles ? ProblemLevel.Warning : ProblemLevel.Unchecked,
            Code = ProblemCode.UnknownProfile,
            Source = source,
            Path = spot.Path,
            Line = spot.Line,
            Message = DescribeUnknownProfile(name, effect) + Meant(near),
            Current = shown.Of(name),
            Fix = _knowsAllProfiles ? FixForUnknownProfile(spot, source, near ?? "<profile>") : null,
            CheckWith = _knowsAllProfiles ? null : ListProfiles,
        };
    }

    private string DescribeUnknownProfile(string name, string effect)
    {
        if (_knowsAllProfiles)
        {
            return $"the vault of the broker service has no profile {shown.Of(name)}, so {effect}";
        }

        return _isServiceDown
            ? $"the broker service does not answer, so tdkd cannot tell whether the profile {shown.Of(name)} exists"
            : $"the profile {shown.Of(name)} is not unlocked, so tdkd cannot tell whether it exists";
    }

    private static SettingsFix FixForUnknownProfile(Spot spot, ProblemSource source, string replacement)
    {
        const string Instruction = "Write the name of a profile that exists, or remove the entry";
        if (source is ProblemSource.Option or ProblemSource.Environment)
        {
            return SettingsFix.By(SettingsEdit.Replace, "Name a profile that exists");
        }

        return spot.Path.StartsWith("profiles.", StringComparison.Ordinal)
            ? SettingsFix.By(SettingsEdit.Rename, Instruction, $"\"{replacement}\": ...")
            : SettingsFix.By(SettingsEdit.Replace, Instruction, $"\"{spot.Path.Split('.')[^1]}\": \"{replacement}\"");
    }

    private SettingsProblem UnknownProvider(string name, Spot spot, bool isKnown)
    {
        var known = ProviderNames.All.Concat(_localEndpoints)
            .Concat(_profiles.SelectMany(profile => profile.Bindings).Select(binding => binding.Name));
        var near = FindNear(name, known);
        return new SettingsProblem
        {
            Level = isKnown ? ProblemLevel.Warning : ProblemLevel.Unchecked,
            Code = ProblemCode.UnknownProvider,
            Path = spot.Path,
            Line = spot.Line,
            Message = (isKnown
                ? $"there is no provider or endpoint {shown.Of(name)} here, so the entry has no effect"
                : $"{shown.Of(name)} is no built-in provider, and only {(_isServiceDown ? "the broker service" : "an unlocked profile")} can tell whether it is an endpoint")
                + Meant(near),
            Current = shown.Of(name),
            Allowed = string.Join(", ", ProviderNames.All) + ", or an endpoint",
            Fix = isKnown
                ? SettingsFix.By(
                    SettingsEdit.Rename, "Write the name of a provider or endpoint that exists, or remove the entry",
                    $"\"{near ?? "<provider>"}\": ...")
                : null,
            CheckWith = isKnown ? null : ListProfiles,
        };
    }

    private static SettingsProblem Spelling(string name, Spot spot, string effect, SettingsFix fix) => new()
    {
        Level = ProblemLevel.Warning,
        Code = ProblemCode.ProviderSpelling,
        Path = spot.Path,
        Line = spot.Line,
        Message = $"the provider is written {FixSuggestion.Canonical(name)}, so {effect}",
        Current = name, // One of the built-in names, apart from the case.
        Allowed = FixSuggestion.Canonical(name),
        Fix = fix,
    };

    private UnlockedProfile? Find(string name) => _profiles.FirstOrDefault(profile => profile.Name == name);

    private static bool Has(UnlockedProfile profile, string name) => profile.Bindings.Any(binding => binding.Name == name);

    /// <summary>Only a name that may be shown is suggested.</summary>
    private string? FindNear(string name, IEnumerable<string> known) =>
        NearName.Find(name, known) is { } found && shown.Shows(found) ? found : null;

    private static string Meant(string? near) => near is null ? "" : $"; \"{near}\" is probably meant";
}
