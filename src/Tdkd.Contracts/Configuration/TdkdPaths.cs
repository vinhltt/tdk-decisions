namespace Tdkd.Contracts.Configuration;

/// <summary>Per-user locations shared by the client and a broker that runs as the same user.</summary>
/// <param name="ConfigFile">Plain settings without secrets; see <see cref="UserConfig"/>.</param>
/// <param name="DataDirectory">Encrypted vault files. Only the broker reads them.</param>
/// <param name="StateDirectory">Highest vault generation seen, audit log, update-check cache.</param>
/// <param name="RuntimeDirectory">Holds the broker socket; created with mode 0700.</param>
public sealed record TdkdPaths(string ConfigFile, string DataDirectory, string StateDirectory, string RuntimeDirectory)
{
    private const string AppName = "tdkd";
    private const string LocalAppData = "LOCALAPPDATA";
    private const string XdgConfig = "XDG_CONFIG_HOME";
    private const string XdgData = "XDG_DATA_HOME";
    private const string XdgState = "XDG_STATE_HOME";
    private const string XdgRuntime = "XDG_RUNTIME_DIR";

    public static TdkdPaths For(UserEnvironment user) => user.Os switch
    {
        OsFamily.Windows => InOneFolder(
            $@"{AbsoluteOrDefault(user, LocalAppData, $@"{user.Home}\AppData\Local")}\{AppName}", '\\'),
        OsFamily.MacOS => InOneFolder($"{user.Home}/Library/Application Support/{AppName}", '/'),
        _ => ForXdg(user),
    };

    /// <summary>The variable that puts <see cref="ConfigFile"/> somewhere else than usual, or null.</summary>
    public static string? VariableOfConfigFile(UserEnvironment user) =>
        For(user).ConfigFile == For(user with { Variable = _ => null }).ConfigFile
            ? null
            : user.Os == OsFamily.Windows ? LocalAppData : XdgConfig;

    /// <summary>The variables for these locations that are set and have no effect, because their path is not absolute.</summary>
    public static IReadOnlyList<string> IgnoredVariables(UserEnvironment user)
    {
        string[] names = user.Os switch
        {
            OsFamily.Windows => [LocalAppData],
            OsFamily.MacOS => [],
            _ => [XdgConfig, XdgData, XdgState, XdgRuntime],
        };
        return [.. names.Where(name => user.Variable(name) is { Length: > 0 } && AbsoluteOrDefault(user, name, null) is null)];
    }

    private static TdkdPaths InOneFolder(string root, char separator) =>
        new($"{root}{separator}config.json", root, $"{root}{separator}state", $"{root}{separator}run");

    private static TdkdPaths ForXdg(UserEnvironment user)
    {
        var config = AbsoluteOrDefault(user, XdgConfig, $"{user.Home}/.config");
        var data = AbsoluteOrDefault(user, XdgData, $"{user.Home}/.local/share");
        var state = AbsoluteOrDefault(user, XdgState, $"{user.Home}/.local/state");

        // Without the folder of a login session, a folder only this user can write beats a predictable name in /tmp.
        var runtime = AbsoluteOrDefault(user, XdgRuntime, user.SessionDirectory) is { } session
            ? $"{session}/{AppName}"
            : $"{state}/{AppName}/run";

        return new($"{config}/{AppName}/config.json", $"{data}/{AppName}", $"{state}/{AppName}", runtime);
    }

    /// <summary>The XDG specification says a relative path in one of its variables must be ignored.</summary>
    private static string? AbsoluteOrDefault(UserEnvironment user, string variable, string? fallback)
    {
        var value = user.Variable(variable);
        var isAbsolute = user.Os == OsFamily.Windows
            ? value is { Length: > 2 } && value[1] == ':'
            : value is { Length: > 0 } && value[0] == '/';
        return isAbsolute ? value!.TrimEnd('/', '\\') : fallback;
    }
}
