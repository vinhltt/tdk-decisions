using Tdkd.Client.Providers;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Settings;

/// <summary>
/// Decides which text of a settings file may be printed. A key that somebody typed in the place of a name ends up in such a file,
/// and what <c>tdkd</c> prints is read by agents. So a long text is shown only when it is known to be a name.
/// </summary>
/// <param name="known">Names that the broker reported, in addition to those of this program.</param>
internal sealed class ShownText(IEnumerable<string> known)
{
    /// <summary>Keys of providers are longer. A key that is not longer than this is still shown.</summary>
    public const int LongestUnknown = 24;

    private static readonly HashSet<string> OfProgram =
    [
        .. ProviderNames.All,
        .. Enum.GetValues<WireFormat>().Select(WireFormats.NameOf),
        .. ProviderCatalog.BuiltIn.Select(provider => provider.DefaultModel),
    ];

    private readonly HashSet<string> _known = [.. known];

    /// <summary>For a command that has not asked the broker.</summary>
    public static ShownText WithoutBroker { get; } = new([]);

    public bool Shows(string text) => text.Length <= LongestUnknown || OfProgram.Contains(text) || _known.Contains(text);

    public string Of(string text) => Shows(text) ? SafeText.OneLine(text) : $"<{text.Length} characters, not shown>";
}
