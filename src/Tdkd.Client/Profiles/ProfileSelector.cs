using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Profiles;

internal enum ProfileSourceKind
{
    Option,
    Variable,
    Mapping,
    ProjectFile,
    Default,
}

/// <summary>Something that names a profile for a directory.</summary>
/// <param name="Mapping">The entry of <c>config.json</c>; null for another kind.</param>
/// <param name="Read">Throws a <see cref="ClientException"/> when the source holds no valid name.</param>
internal sealed record ProfileSource(ProfileSourceKind Kind, ProjectMapping? Mapping, Func<SelectedProfile> Read);

/// <summary>Finds the profile for a command. The most specific source that names one wins.</summary>
/// <remarks>The choice is a convenience, not a boundary: every unlocked profile can be reached by naming it.</remarks>
internal sealed class ProfileSelector(UserEnvironment user, UserConfig config)
{
    public const string Variable = "TDKD_PROFILE";

    /// <param name="option">Value of <c>--profile</c>; null when it was not given.</param>
    /// <returns>The profile, or null when no source names one.</returns>
    /// <exception cref="ClientException">The winning source holds no valid name. A weaker source never replaces it.</exception>
    public SelectedProfile? Select(string? option, string directory) => Sources(option, directory).FirstOrDefault()?.Read();

    /// <summary>
    /// Everything that names a profile here. The first one wins, and the others have no effect. Each is looked for only when the
    /// caller asks for it.
    /// </summary>
    public IEnumerable<ProfileSource> Sources(string? option, string directory)
    {
        if (option is not null)
        {
            yield return Named(ProfileSourceKind.Option, option, "--profile");
        }

        if (user.Variable(Variable) is { Length: > 0 } variable)
        {
            yield return Named(ProfileSourceKind.Variable, variable, Variable);
        }

        if (FindMapping(directory) is { } mapping)
        {
            yield return Named(
                ProfileSourceKind.Mapping, mapping.Profile, $"the mapping of {SafeText.OneLine(mapping.Path)} in config.json", mapping);
        }

        if (ProjectProfileFile.Find(directory) is { } file)
        {
            yield return new ProfileSource(
                ProfileSourceKind.ProjectFile, null, () => new SelectedProfile(ProjectProfileFile.ReadProfile(file), SafeText.OneLine(file)));
        }

        if (config.DefaultProfile is { } fallback)
        {
            yield return Named(ProfileSourceKind.Default, fallback, "default_profile in config.json");
        }
    }

    private static ProfileSource Named(ProfileSourceKind kind, string name, string source, ProjectMapping? mapping = null) =>
        new(kind, mapping, () => new SelectedProfile(ProfileName.Require(name, source), source));

    private ProjectMapping? FindMapping(string directory)
    {
        var current = DirectoryPaths.Resolve(directory);
        return config.Projects
            .Select(mapping => (Mapping: mapping, Path: DirectoryPaths.Resolve(mapping.Path)))
            .Where(candidate => DirectoryPaths.Contains(candidate.Path, current, user.Os))
            .OrderByDescending(candidate => candidate.Path.Length)
            .FirstOrDefault()
            .Mapping;
    }
}
