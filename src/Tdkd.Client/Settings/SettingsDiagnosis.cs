using Tdkd.Client.Profiles;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Settings;

/// <summary>Everything about the settings that count in one directory, and all that is wrong with them.</summary>
/// <remarks>It reads files and changes none.</remarks>
internal sealed class SettingsDiagnosis
{
    private readonly ClientContext _context;
    private readonly List<SettingsProblem> _problems = [];

    private SettingsDiagnosis(ClientContext context, ConnectedBroker? broker)
    {
        _context = context;
        Broker = broker;
        ConfigFile = TdkdPaths.For(context.User).ConfigFile;
        Shown = new ShownText(broker is null ? [] : NamesOf(broker.Status));
        Config = UserConfigFile.Read(ConfigFile, Shown);
    }

    public ConnectedBroker? Broker { get; }

    public string ConfigFile { get; }

    public ConfigReading Config { get; }

    public ShownText Shown { get; }

    /// <summary>The file of the project that counts here, whether it is valid or not; null when there is none.</summary>
    public string? ProjectFile { get; private set; }

    public string? ProjectFileMistake { get; private set; }

    /// <summary>Files of a project that belong to another account.</summary>
    public IReadOnlyList<string> UntrustedProjectFiles { get; private set; } = [];

    /// <summary>What names the profile here; null when nothing does.</summary>
    public ProfileSourceKind? SelectedBy { get; private set; }

    /// <summary>Null when none is selected, or when a mistake keeps <c>tdkd</c> from selecting one.</summary>
    public SelectedProfile? Selected { get; private set; }

    /// <summary>The most serious ones first.</summary>
    public IReadOnlyList<SettingsProblem> Problems { get; private set; } = [];

    public int Count(ProblemLevel level) => Problems.Count(problem => problem.Level == level);

    /// <param name="profileOption">Value of <c>--profile</c>; null when it was not given.</param>
    /// <param name="broker">Null when none can be asked.</param>
    /// <param name="isTrusted">See <see cref="ProjectProfileFile.Find(string, Func{string, bool})"/>.</param>
    public static SettingsDiagnosis Run(
        ClientContext context, string? profileOption, ConnectedBroker? broker, Func<string, bool>? isTrusted = null)
    {
        var diagnosis = new SettingsDiagnosis(context, broker);
        diagnosis._problems.AddRange(diagnosis.Config.Problems);
        diagnosis.CheckVariables();
        diagnosis.CheckProjectFiles(isTrusted ?? FileOwner.IsThisUserOrRoot);
        diagnosis.CheckSelection(profileOption);
        diagnosis.CheckDirectories();
        diagnosis.CheckEndpoints();
        diagnosis._problems.AddRange(new NameCheck(
            diagnosis.Facts,
            broker,
            context,
            new FixSuggestion(diagnosis.Facts, diagnosis.Shown, diagnosis.Config.IsForBroker),
            diagnosis.Shown).Run(diagnosis.NameOutsideOfConfig()));
        diagnosis.Problems =
        [
            .. diagnosis._problems.OrderBy(problem => problem.Level).ThenBy(problem => problem.Source)
                .ThenBy(problem => problem.Line ?? 0),
        ];
        return diagnosis;
    }

    private ConfigFacts Facts => Config.Facts;

    /// <summary>The selected profile when something else than <c>config.json</c> names it, with the place.</summary>
    private (string Name, ProblemSource Source, Spot Spot)? NameOutsideOfConfig() => (SelectedBy, Selected) switch
    {
        (ProfileSourceKind.Option, { } selected) => (selected.Name, ProblemSource.Option, new Spot("--profile", null)),
        (ProfileSourceKind.Variable, { } selected) => (selected.Name, ProblemSource.Environment, new Spot(ProfileSelector.Variable, null)),
        (ProfileSourceKind.ProjectFile, { } selected) => (selected.Name, ProblemSource.Project, new Spot("profile", null)),
        _ => null,
    };

    private static IEnumerable<string> NamesOf(BrokerStatus status) => status.Profiles.SelectMany(profile =>
        profile.Bindings.SelectMany(binding => (binding.AllowedModels ?? []).Append(binding.Name)).Append(profile.Name));

    private void CheckVariables()
    {
        var allowed = _context.User.Os == OsFamily.Windows ? "a path that starts with the letter of a drive" : "an absolute path";
        foreach (var name in TdkdPaths.IgnoredVariables(_context.User))
        {
            _problems.Add(new SettingsProblem
            {
                Level = ProblemLevel.Warning,
                Code = ProblemCode.VariableIgnored,
                Source = ProblemSource.Environment,
                Path = name,
                Message = $"the variable does not hold {allowed}, so it has no effect and the usual place counts",
                Current = Shown.Of(_context.User.Variable(name)!),
                Allowed = allowed,
                Fix = SettingsFix.By(SettingsEdit.Replace, $"Set the variable to {allowed}, or remove it"),
            });
        }
    }

    private void CheckProjectFiles(Func<string, bool> isTrusted)
    {
        (ProjectFile, UntrustedProjectFiles) = ProjectProfileFile.Search(_context.CurrentDirectory(), isTrusted);
        ProjectFileMistake = ProjectFile is null ? null : ProjectProfileFile.FindMistake(ProjectFile);
        foreach (var file in UntrustedProjectFiles)
        {
            _problems.Add(new SettingsProblem
            {
                Level = ProblemLevel.Warning,
                Code = ProblemCode.UntrustedProjectFile,
                Source = ProblemSource.Project,
                Message = $"{SafeText.OneLine(file)} belongs to another account, so it has no effect",
                Fix = SettingsFix.By(SettingsEdit.Remove, "Remove the file, or make your own account the owner of it and of its folder"),
            });
        }
    }

    /// <summary>Asks the same class as every command, so that an error here is what makes a command stop.</summary>
    private void CheckSelection(string? profileOption)
    {
        // A file with a mistake selects nothing, but what it says is checked all the same.
        var config = new UserConfig
        {
            DefaultProfile = Facts.DefaultProfile?.Name,
            Projects = [.. Facts.Mappings.Select(fact => fact.Mapping).Where(mapping => ConfigCheck.IsAbsolutePath(mapping.Path))],
        };
        var sources = new ProfileSelector(_context.User, config).Sources(profileOption, _context.CurrentDirectory()).ToList();
        var winner = sources.FirstOrDefault();
        SelectedBy = winner?.Kind;
        if (Config.Config is not null && winner is not null)
        {
            try
            {
                Selected = winner.Read();
            }
            catch (ClientException)
            {
                // Reported below, with its place.
            }
        }

        if (profileOption is not null && !EntryName.IsValid(profileOption))
        {
            AddInvalidName(profileOption, ProblemSource.Option, new Spot("--profile", null), isUsed: true);
        }

        if (_context.User.Variable(ProfileSelector.Variable) is { Length: > 0 } variable && !EntryName.IsValid(variable))
        {
            AddInvalidName(
                variable, ProblemSource.Environment, new Spot(ProfileSelector.Variable, null), winner?.Kind == ProfileSourceKind.Variable);
        }

        foreach (var fact in Facts.Mappings.Where(fact => !EntryName.IsValid(fact.Mapping.Profile)))
        {
            AddInvalidName(
                fact.Mapping.Profile, ProblemSource.Config, fact.ProfileSpot, isUsed: ReferenceEquals(winner?.Mapping, fact.Mapping));
        }

        if (ProjectFileMistake is { } mistake)
        {
            var isUsed = winner?.Kind == ProfileSourceKind.ProjectFile;
            _problems.Add(new SettingsProblem
            {
                Level = isUsed ? ProblemLevel.Error : ProblemLevel.Warning,
                Code = mistake == ProjectProfileFile.Unreadable ? ProblemCode.UnreadableFile : ProblemCode.InvalidProjectFile,
                Source = ProblemSource.Project,
                Message = isUsed ? mistake : $"{mistake}. It has no effect now, because something stronger names the profile",
                Fix = mistake == ProjectProfileFile.Unreadable
                    ? SettingsFix.By(SettingsEdit.Replace, "Check that it is a file and that your account may read it")
                    : SettingsFix.By(SettingsEdit.Replace, "Write only this into the file", """{ "profile": "<profile>" }"""),
            });
        }

        if (Facts.DefaultProfile is { } fallback && !EntryName.IsValid(fallback.Name))
        {
            AddInvalidName(fallback.Name, ProblemSource.Config, fallback.Spot, winner?.Kind == ProfileSourceKind.Default);
        }
    }

    /// <param name="isUsed">It names the profile here. Otherwise it has no effect in this directory and is an error elsewhere.</param>
    private void AddInvalidName(string name, ProblemSource source, Spot spot, bool isUsed) => _problems.Add(new SettingsProblem
    {
        Level = isUsed ? ProblemLevel.Error : ProblemLevel.Warning,
        Code = ProblemCode.InvalidName,
        Source = source,
        Path = spot.Path,
        Line = spot.Line,
        Message = isUsed
            ? "it is not a valid profile name"
            : "it is not a valid profile name. It has no effect here, but tdkd stops where it names the profile",
        Current = Shown.Of(name),
        Allowed = EntryName.Rule,
        Fix = SettingsFix.By(
            SettingsEdit.Replace,
            "Write the name of a profile",
            source == ProblemSource.Config ? $"\"{spot.Path.Split('.')[^1]}\": \"<profile>\"" : null),
    });

    private void CheckDirectories()
    {
        var seen = new HashSet<string>(DirectoryPaths.ComparerFor(_context.User.Os));
        foreach (var fact in Facts.Mappings.Where(fact => ConfigCheck.IsAbsolutePath(fact.Mapping.Path)))
        {
            if (!seen.Add(DirectoryPaths.Resolve(fact.Mapping.Path)))
            {
                _problems.Add(new SettingsProblem
                {
                    Level = ProblemLevel.Warning,
                    Code = ProblemCode.RepeatedDirectory,
                    Path = fact.Spot.Path,
                    Line = fact.Spot.Line,
                    Message = "an entry before it is for the same directory, so this one has no effect",
                    Current = SafeText.OneLine(fact.Mapping.Path),
                    Fix = SettingsFix.By(SettingsEdit.Remove, "Keep the entry with the right profile, and remove the other one"),
                });
                continue;
            }

            if (Directory.Exists(fact.Mapping.Path))
            {
                continue;
            }

            _problems.Add(new SettingsProblem
            {
                Level = ProblemLevel.Warning,
                Code = ProblemCode.MissingDirectory,
                Path = fact.Spot.Path,
                Line = fact.Spot.Line,
                Message = "the directory is not there now, so the entry has no effect",
                Current = SafeText.OneLine(fact.Mapping.Path),
                Fix = SettingsFix.By(SettingsEdit.Remove, "Remove the entry, unless the directory comes back, such as one on another disk"),
            });
        }
    }

    private void CheckEndpoints()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (endpoint, spot) in Facts.Endpoints)
        {
            if (ProviderNames.IsBuiltIn(endpoint.Name))
            {
                Add(
                    ProblemCode.EndpointNeverUsed, "the name belongs to a provider, so tdkd never uses this endpoint",
                    endpoint.Name, "a name that no provider has", "Give the endpoint another name", "\"name\": \"<name>\"");
            }
            else if (!seen.Add(endpoint.Name))
            {
                Add(
                    ProblemCode.EndpointNeverUsed, "an endpoint before it has the same name, so tdkd never uses this one",
                    Shown.Of(endpoint.Name), "a name that no other endpoint has", "Give the endpoint another name",
                    "\"name\": \"<name>\"");
            }

            var isOrigin = UpstreamOrigin.TryParse(endpoint.Origin, out var origin, out _);
            if (!isOrigin || !origin!.IsLoopback)
            {
                Add(
                    ProblemCode.EndpointNotLocal, "the origin is not an address on this machine, so tdkd refuses to ask this endpoint",
                    isOrigin ? SafeText.OneLine(origin!.ToString()) : Shown.Of(endpoint.Origin),
                    "http:// or https:// with 127.0.0.1, [::1] or localhost, and a port",
                    "Write an address on this machine. For another machine, ask 'tdkd-broker endpoint add --help'",
                    "\"origin\": \"http://127.0.0.1:<port>\"");
            }

            // The serializer also takes a number, and then any.
            if (!Enum.IsDefined(endpoint.Format))
            {
                Add(
                    ProblemCode.EndpointFormat, "there is no such format, so tdkd fails when it lists or asks this endpoint", null,
                    string.Join(", ", Enum.GetValues<WireFormat>().Select(WireFormats.NameOf)),
                    "Write one of the formats", $"\"format\": \"{WireFormats.NameOf(WireFormat.SystemOne)}\"");
            }

            void Add(string code, string message, string? current, string allowed, string instruction, string json) =>
                _problems.Add(new SettingsProblem
                {
                    Level = ProblemLevel.Warning,
                    Code = code,
                    Path = spot.Path,
                    Line = spot.Line,
                    Message = message,
                    Current = current,
                    Allowed = allowed,
                    Fix = SettingsFix.By(SettingsEdit.Replace, instruction, json),
                });
        }
    }
}
