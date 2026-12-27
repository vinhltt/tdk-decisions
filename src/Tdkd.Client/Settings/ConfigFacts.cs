using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Settings;

/// <summary>A place in <c>config.json</c>, as it may be shown.</summary>
internal readonly record struct Spot(string Path, int? Line);

/// <summary>
/// What <c>config.json</c> says about things outside of it, with the place of each. Collected also from a file with mistakes, so
/// that one run finds all of them.
/// </summary>
internal sealed class ConfigFacts
{
    public DefaultProfileFact? DefaultProfile { get; set; }

    public List<MappingFact> Mappings { get; } = [];

    /// <summary>Limits by the name of a provider or an endpoint.</summary>
    public List<LimitsFact> Limits { get; } = [];

    /// <summary>The names in <c>profiles</c>.</summary>
    public List<ProfileFact> Profiles { get; } = [];

    public List<ModelListFact> ModelLists { get; } = [];

    public List<EndpointFact> Endpoints { get; } = [];
}

internal sealed record DefaultProfileFact(string Name, Spot Spot);

/// <param name="Spot">The whole entry.</param>
/// <param name="ProfileSpot">Where the profile stands.</param>
internal sealed record MappingFact(ProjectMapping Mapping, Spot Spot, Spot ProfileSpot);

internal sealed record ProfileFact(string Name, Spot Spot);

/// <param name="Profile">Null for the limits that count in every profile.</param>
/// <param name="HasOnlyLimits">
/// Nothing else stands in the entry, so that the commands that change limits can replace all of it.
/// </param>
internal sealed record LimitsFact(string Name, string? Profile, RateLimits Limits, bool HasOnlyLimits, Spot Spot);

/// <param name="HasOnlyKnownFields">
/// No entry has a field that nobody knows, so that the command that writes the list again loses nothing, such as a misspelled
/// <c>model</c>.
/// </param>
internal sealed record ModelListFact(
    ModelOrder Order, bool HasOnlyKnownFields, Spot ProfileSpot, IReadOnlyList<Spot> ModelSpots);

internal sealed record EndpointFact(LocalEndpoint Endpoint, Spot Spot);
