using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Profiles;

/// <summary>
/// <c>.agents/.tdkd.json</c>, which a project can commit to name its profile. Whoever writes to the repository controls this
/// file, so it can choose among profiles the user unlocked and can do nothing else.
/// </summary>
internal static class ProjectProfileFile
{
    private const string ProfileField = "profile";
    private const int MaxBytes = 4096;

    /// <summary>The place in a project, for a person.</summary>
    public const string DisplayName = $"{FolderName}/{FileName}";

    private const string FolderName = ".agents";
    private const string FileName = ".tdkd.json";

    /// <summary>
    /// Looks in <paramref name="directory"/> and, inside a repository, in its parents up to the top of the repository. Outside
    /// of one, a parent can be a folder that others write to, such as <c>/tmp</c>, so only the directory itself counts.
    /// </summary>
    public static string? Find(string directory) => Find(directory, FileOwner.IsThisUserOrRoot);

    /// <param name="isTrusted">Tells whether a file or folder belongs to somebody who may choose the profile.</param>
    public static string? Find(string directory, Func<string, bool> isTrusted) => Search(directory, isTrusted).File;

    /// <returns>The file that counts, and those before it that were passed over because of their owner.</returns>
    public static (string? File, IReadOnlyList<string> Untrusted) Search(string directory, Func<string, bool> isTrusted)
    {
        var untrusted = new List<string>();
        var current = new DirectoryInfo(directory);
        var top = TopOfRepository(current) ?? current;
        for (var folder = current; folder is not null; folder = folder.Parent)
        {
            var agents = Path.Combine(folder.FullName, FolderName);
            var file = Path.Combine(agents, FileName);
            if (File.Exists(file))
            {
                if (isTrusted(agents) && isTrusted(file))
                {
                    return (file, untrusted);
                }

                untrusted.Add(file);
            }

            if (folder.FullName == top.FullName)
            {
                break;
            }
        }

        return (null, untrusted);
    }

    /// <summary>Returns the nearest folder with a <c>.git</c>, which is a file in a worktree or a submodule, or null.</summary>
    private static DirectoryInfo? TopOfRepository(DirectoryInfo directory)
    {
        for (var folder = directory; folder is not null; folder = folder.Parent)
        {
            if (Path.Exists(Path.Combine(folder.FullName, ".git")))
            {
                return folder;
            }
        }

        return null;
    }

    /// <exception cref="ClientException">The file is not exactly one <c>profile</c> field with a name in it.</exception>
    public static string ReadProfile(string path)
    {
        var (name, mistake) = Read(path);
        return name ?? throw new ClientException(ExitCodes.ProfileInvalid, $"{SafeText.OneLine(path)} is invalid: {mistake}")
        {
            Advice = Guidance.RunDoctor,
        };
    }

    /// <returns>What is wrong with the file, without its path; null when it names a profile.</returns>
    public static string? FindMistake(string path) => Read(path).Mistake;

    /// <summary>What <see cref="FindMistake"/> says about a file whose content is not known.</summary>
    public const string Unreadable = "it cannot be read";

    private static (string? Name, string? Mistake) Read(string path)
    {
        const string Shape = """it must be a JSON object with the single field "profile", such as {"profile":"sample-dev"}""";
        try
        {
            if (ReadBytes(path) is not { } content)
            {
                return (null, Shape);
            }

            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;

            // Counting the properties also finds a field that appears twice.
            var fields = root.ValueKind == JsonValueKind.Object ? root.EnumerateObject().ToList() : [];
            if (fields is not [{ Name: ProfileField, Value.ValueKind: JsonValueKind.String } field])
            {
                return (null, Shape);
            }

            var name = field.Value.GetString()!;
            return EntryName.IsValid(name) ? (name, null) : (null, $"it does not hold a valid profile name; a name has {EntryName.Rule}");
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return (null, Shape);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, Unreadable);
        }
    }

    /// <returns>Null when the file is too large to be one that names a profile.</returns>
    private static ReadOnlyMemory<byte>? ReadBytes(string path)
    {
        using var file = File.OpenRead(path);
        var buffer = new byte[MaxBytes + 1];
        var length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (length > MaxBytes)
        {
            return null;
        }

        var content = buffer.AsMemory(0, length);
        var mark = System.Text.Encoding.UTF8.Preamble;
        return content.Span.StartsWith(mark) ? content[mark.Length..] : content;
    }
}
