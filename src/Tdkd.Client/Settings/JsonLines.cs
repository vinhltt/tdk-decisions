using System.Globalization;
using System.Text.Json;

namespace Tdkd.Client.Settings;

/// <summary>
/// The lines of the values in a JSON text, which <see cref="JsonElement"/> does not know, and what stands in it although JSON
/// does not allow it.
/// </summary>
internal sealed class JsonLines
{
    private readonly Dictionary<string, int> _lines = new(StringComparer.Ordinal);

    private JsonLines()
    {
    }

    public List<int> TrailingCommas { get; } = [];

    public List<int> Comments { get; } = [];

    /// <param name="position">The number of each child on the way, as <see cref="JsonPlace"/> counts them.</param>
    public int? Find(string position) => _lines.TryGetValue(position, out var line) ? line : null;

    /// <exception cref="JsonException">The text has another mistake than a trailing comma or a comment.</exception>
    public static JsonLines Read(ReadOnlySpan<byte> json)
    {
        var lines = new JsonLines();
        var reader = new Utf8JsonReader(
            json, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Allow });
        var around = new Stack<(string Position, int Count)>();
        var (line, counted, end) = (1, 0, 0);
        int? comma = null;
        var ofField = "";
        while (reader.Read())
        {
            // Between two tokens stand only white space and separators.
            var start = (int)reader.TokenStartIndex;
            if (json[end..start].IndexOf((byte)',') is >= 0 and var offset)
            {
                comma = LineOf(json, end + offset);
            }

            line = LineOf(json, start);
            end = (int)reader.BytesConsumed;
            switch (reader.TokenType)
            {
                case JsonTokenType.Comment:
                    lines.Comments.Add(line);
                    continue;
                case JsonTokenType.EndObject or JsonTokenType.EndArray:
                    if (comma is { } found)
                    {
                        lines.TrailingCommas.Add(found);
                    }

                    around.Pop();
                    break;
                case JsonTokenType.PropertyName:
                    ofField = NextChild();
                    lines._lines[ofField] = line;
                    break;
                default:
                    var position = ofField.Length > 0 ? ofField : around.Count > 0 ? NextChild() : "";
                    lines._lines.TryAdd(position, line);
                    ofField = "";
                    if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                    {
                        around.Push((position, 0));
                    }

                    break;
            }

            comma = null;
        }

        return lines;

        string NextChild()
        {
            var (position, count) = around.Pop();
            around.Push((position, count + 1));
            return JsonPlace.PositionOf(position, count);
        }

        int LineOf(ReadOnlySpan<byte> text, int index)
        {
            line += text[counted..index].Count((byte)'\n');
            counted = index;
            return line;
        }
    }
}

/// <summary>A value in a JSON text.</summary>
/// <param name="Path">The names that lead to it, as they may be shown.</param>
/// <param name="Position">The same as numbers, which also tell two fields with one name apart.</param>
internal readonly record struct JsonPlace(string Path, string Position)
{
    public static JsonPlace Root { get; } = new("", "");

    public JsonPlace Field(string shownName, int index) =>
        new(Path.Length == 0 ? shownName : $"{Path}.{shownName}", PositionOf(Position, index));

    public JsonPlace Item(int index) => new($"{Path}[{index}]", PositionOf(Position, index));

    public static string PositionOf(string parent, int index) =>
        string.Create(CultureInfo.InvariantCulture, $"{parent}/{index}");
}
