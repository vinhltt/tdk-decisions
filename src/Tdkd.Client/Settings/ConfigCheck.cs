using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Settings;

/// <summary>
/// Finds every mistake in the text of <c>config.json</c> in one run, and what has no effect. The names and types of the fields
/// come from the serializer, so a new field needs a rule here only when its type does not say enough.
/// </summary>
internal sealed class ConfigCheck
{
    private const string RateLimitsField = "rate_limits";
    private const string ProvidersField = "providers";
    private const string ProfilesField = "profiles";
    private const string ModelOrderField = "model_order";

    private readonly ShownText _shown;
    private readonly JsonLines _lines;
    private readonly List<SettingsProblem> _problems = [];
    private readonly HashSet<string> _profilesWithList = new(StringComparer.Ordinal);

    private ConfigCheck(ShownText shown, JsonLines lines)
    {
        _shown = shown;
        _lines = lines;
    }

    private ConfigFacts Facts { get; } = new();

    public static (IReadOnlyList<SettingsProblem> Problems, ConfigFacts Facts) Run(string text, ShownText shown)
    {
        var json = Encoding.UTF8.GetBytes(text);
        JsonLines lines;
        JsonDocument document;
        try
        {
            lines = JsonLines.Read(json);
            document = JsonDocument.Parse(
                json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException exception)
        {
            return ([NotJson(exception)], new ConfigFacts());
        }

        using (document)
        {
            var check = new ConfigCheck(shown, lines);
            check.AddWhatJsonForbids();
            check.VisitRoot(document.RootElement);
            return (check._problems, check.Facts);
        }
    }

    /// <summary>For what the serializer refuses although no rule here found a mistake.</summary>
    public static SettingsProblem Rejected(JsonException exception) => new()
    {
        Level = ProblemLevel.Error,
        Code = ProblemCode.InvalidJson,
        Line = LineOf(exception),
        Message = "tdkd cannot read a value here",
        Summary = "is invalid: tdkd cannot read a value in it",
    };

    public static SettingsProblem InvalidText(Spot spot = default) => new()
    {
        Level = ProblemLevel.Error,
        Code = ProblemCode.InvalidText,
        Path = spot.Path ?? "",
        Line = spot.Line,
        Message = "it holds a text that is not valid Unicode",
        Summary = "is invalid: it holds a text that is not valid Unicode",
        Fix = SettingsFix.By(SettingsEdit.Replace, "Write this text again, without \\u escapes"),
    };

    private static SettingsProblem NotJson(JsonException exception)
    {
        var line = LineOf(exception);
        return new SettingsProblem
        {
            Level = ProblemLevel.Error,
            Code = ProblemCode.InvalidJson,
            Line = line,
            Message = "it is not valid JSON here, so the rest of the file was not checked",
            Summary = line is null ? "is not valid JSON" : $"is not valid JSON near line {line}",
            Fix = SettingsFix.By(
                SettingsEdit.Replace,
                "Look for a missing comma, quote or bracket on this line or the one before it, and check again"),
        };
    }

    private static int? LineOf(JsonException exception) => exception.LineNumber is { } line ? (int)line + 1 : null;

    private void AddWhatJsonForbids()
    {
        foreach (var line in _lines.TrailingCommas)
        {
            _problems.Add(new SettingsProblem
            {
                Level = ProblemLevel.Error,
                Code = ProblemCode.TrailingComma,
                Line = line,
                Message = "a comma stands before a closing bracket",
                Summary = $"is invalid: on line {line}, a comma stands before a closing bracket",
                Fix = SettingsFix.By(SettingsEdit.Remove, "Delete the comma that has only a closing bracket after it"),
            });
        }

        foreach (var line in _lines.Comments)
        {
            _problems.Add(new SettingsProblem
            {
                Level = ProblemLevel.Error,
                Code = ProblemCode.Comment,
                Line = line,
                Message = "a comment stands here, and JSON has none",
                Summary = $"is invalid: line {line} has a comment, and JSON has none",
                Fix = SettingsFix.By(SettingsEdit.Remove, "Delete the comment"),
            });
        }
    }

    private void VisitRoot(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            _problems.Add(new SettingsProblem
            {
                Level = ProblemLevel.Error,
                Code = ProblemCode.WrongType,
                Line = _lines.Find(""),
                Message = "the file needs one JSON object",
                Allowed = "an object",
                Summary = "does not hold a JSON object",
                Fix = SettingsFix.By(SettingsEdit.Replace, "Start with this", SchemaVersionOnly),
            });
            return;
        }

        VisitObject(root, typeof(UserConfig), JsonPlace.Root, default);
    }

    private static string SchemaVersionOnly => $"{{ \"schema_version\": {UserConfig.CurrentSchemaVersion} }}";

    /// <param name="InLimits">In a part where a name that appears twice is an error, because nobody can tell which limit counts.</param>
    /// <param name="Profile">The profile around the value.</param>
    private readonly record struct Scope(bool InLimits, string? Profile);

    private void VisitObject(JsonElement value, Type type, JsonPlace place, Scope scope)
    {
        var fields = TypeOf(type).Properties;
        var names = NamesOf(value);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (index, field) in value.EnumerateObject().Index())
        {
            if (names[index] is not { } name)
            {
                AddInvalidText(place.Field("?", index));
                continue;
            }

            var here = place.Field(_shown.Of(name), index);
            var inner = type == typeof(UserConfig) && name is RateLimitsField or ProvidersField or ProfilesField
                ? scope with { InLimits = true }
                : scope;
            if (!seen.Add(name))
            {
                AddRepeated(here, isError: inner.InLimits);
            }

            if (fields.FirstOrDefault(known => known.Name == name) is not { } known)
            {
                AddUnknown(name, here, fields, names);
                if (scope.InLimits)
                {
                    SearchUnknown(field.Value, here);
                }
            }
            else if (!inner.InLimits && names.LastIndexOf(name) > index)
            {
                VisitReplaced(field.Value, type, known, here, inner);
            }
            else
            {
                VisitField(field.Value, type, known, here, inner);
            }
        }

        foreach (var missing in fields.Where(field => field.IsRequired && !seen.Contains(field.Name)))
        {
            Add(
                ProblemCode.MissingField,
                place,
                $"the field \"{missing.Name}\" is missing",
                allowed: Expected(missing.PropertyType),
                fix: SettingsFix.By(
                    SettingsEdit.Add, "Add this field", $"\"{missing.Name}\": {SampleOf(type, missing.Name)}"));
        }
    }

    /// <summary>
    /// Visits a value that a later field with the same name replaces. It has no effect, but the serializer still reads it and
    /// refuses a wrong type.
    /// </summary>
    private void VisitReplaced(JsonElement value, Type owner, JsonPropertyInfo field, JsonPlace place, Scope scope)
    {
        var aside = new ConfigCheck(_shown, _lines);
        aside.VisitField(value, owner, field, place, scope);
        _problems.AddRange(aside._problems.Where(
            problem => problem.Code is ProblemCode.WrongType or ProblemCode.MissingField or ProblemCode.InvalidText));
    }

    private void VisitField(JsonElement value, Type owner, JsonPropertyInfo field, JsonPlace place, Scope scope)
    {
        if (value.ValueKind == JsonValueKind.Null && !field.IsSetNullable)
        {
            AddWrongType(value, owner, field, place);
            return;
        }

        switch (TypeOf(field.PropertyType).Kind)
        {
            case JsonTypeInfoKind.Object when value.ValueKind == JsonValueKind.Object:
                VisitObject(value, field.PropertyType, place, scope);
                break;
            case JsonTypeInfoKind.Enumerable when value.ValueKind == JsonValueKind.Array:
                VisitList(value, TypeOf(field.PropertyType).ElementType!, place, scope);
                break;
            case JsonTypeInfoKind.Dictionary when value.ValueKind == JsonValueKind.Object:
                VisitNamed(value, TypeOf(field.PropertyType).ElementType!, place, scope);
                break;
            case JsonTypeInfoKind.None:
                VisitValue(value, owner, field, place, scope);
                break;
            default:
                AddWrongType(value, owner, field, place);
                break;
        }
    }

    private void VisitValue(JsonElement value, Type owner, JsonPropertyInfo field, JsonPlace place, Scope scope)
    {
        object? read;
        try
        {
            read = value.Deserialize(TypeOf(field.PropertyType));
        }
        catch (JsonException)
        {
            AddWrongType(value, owner, field, place);
            return;
        }
        catch (InvalidOperationException)
        {
            // Half a surrogate pair is valid JSON, and this is noticed only when the text is read.
            AddInvalidText(place);
            return;
        }

        switch (read)
        {
            case int number when owner == typeof(UserConfig):
                CheckSchemaVersion(number, place);
                break;
            case int number when owner == typeof(RateLimits):
                CheckLimit(number, field.Name, place);
                break;
            case string text when owner == typeof(UserConfig):
                Facts.DefaultProfile = new DefaultProfileFact(text, SpotOf(place));
                break;
            case string text when owner == typeof(ProjectMapping) && field.Name == "path" && !IsAbsolutePath(text):
                Add(
                    ProblemCode.RelativePath,
                    place,
                    text.Contains('\0') ? "it holds a character that no path has" : "it is not an absolute path",
                    current: _shown.Of(text),
                    allowed: "a path from the root of the file system on",
                    fix: ReplaceBySample(owner, field.Name));
                break;
            case string text when owner == typeof(ModelOrder) && !EntryName.IsValid(text):
                AddInvalidName(text, ProfileNoun, place, "", SettingsEdit.Replace, SampleField(owner, field.Name), ModelOrderField);
                break;
            case string text when owner == typeof(ModelChoice) && field.Name == "provider" && !EntryName.IsValid(text):
                AddInvalidName(
                    text, ProviderNoun, place, InListOf(scope.Profile), SettingsEdit.Replace, SampleField(owner, field.Name),
                    ModelOrderField);
                break;
            case string text when owner == typeof(ModelChoice) && field.Name == "model" && !ModelId.IsValid(text):
                Add(
                    ProblemCode.InvalidModel,
                    place,
                    $"{InListOf(scope.Profile)}\"{_shown.Of(text)}\" is not a model id; {ModelIdRule}",
                    where: ModelOrderField,
                    current: _shown.Of(text),
                    allowed: ModelIdRule,
                    fix: ReplaceBySample(owner, field.Name));
                break;
        }
    }

    private void VisitList(JsonElement list, Type item, JsonPlace place, Scope scope)
    {
        foreach (var (index, value) in list.EnumerateArray().Index())
        {
            var here = place.Item(index);
            var inItem = item == typeof(ModelOrder) ? scope with { Profile = LastText(value, "profile") } : scope;
            if (value.ValueKind == JsonValueKind.Null)
            {
                Add(
                    ProblemCode.EmptyEntry,
                    here,
                    $"{(item == typeof(ModelChoice) ? InListOf(scope.Profile) : "")}an entry is empty",
                    where: place.Path.Split('[')[0],
                    current: "null",
                    fix: SettingsFix.By(SettingsEdit.Remove, "Remove the empty entry"));
            }
            else if (value.ValueKind != JsonValueKind.Object)
            {
                Add(
                    ProblemCode.WrongType,
                    here,
                    "it needs an object",
                    where: $"$.{here.Path}",
                    current: Shown(value),
                    allowed: "an object",
                    fix: SettingsFix.By(SettingsEdit.Replace, "Write an entry like this", SampleOfItem(item)));
            }
            else
            {
                VisitObject(value, item, here, inItem);
                AfterItem(value, item, here);
            }
        }
    }

    private void AfterItem(JsonElement value, Type item, JsonPlace place)
    {
        if (item == typeof(ModelOrder))
        {
            AfterModelOrder(value, place);
        }
        else if (item == typeof(ProjectMapping)
            && TryRead(value, ContractsJsonContext.Default.ProjectMapping) is { } mapping)
        {
            Facts.Mappings.Add(new MappingFact(mapping, SpotOf(place), SpotOf(value, place, "profile")));
        }
        else if (item == typeof(LocalEndpoint) && TryRead(value, ContractsJsonContext.Default.LocalEndpoint) is { } endpoint)
        {
            Facts.Endpoints.Add(new EndpointFact(endpoint, SpotOf(place)));
        }
    }

    private void AfterModelOrder(JsonElement value, JsonPlace place)
    {
        var profile = LastText(value, "profile");
        if (profile is not null && EntryName.IsValid(profile) && !_profilesWithList.Add(profile))
        {
            Add(
                ProblemCode.RepeatedName,
                place,
                $"the profile {_shown.Of(profile)} has two lists",
                where: ModelOrderField,
                fix: SettingsFix.By(SettingsEdit.Remove, "Keep one list for each profile, and remove this one or the one before it"));
        }

        if (LastField(value, "models") is not var (index, models) || models.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var ofModels = place.Field("models", index);
        if (models.GetArrayLength() is var count and (< 1 or > ModelOrder.MaxModels))
        {
            Add(
                ProblemCode.ModelCount,
                ofModels,
                $"the list of the profile {_shown.Of(profile ?? "?")} has {count} models, but it needs 1 to {ModelOrder.MaxModels}",
                where: ModelOrderField,
                current: $"{count} models",
                allowed: $"1 to {ModelOrder.MaxModels} models",
                fix: count == 0
                    ? SettingsFix.By(SettingsEdit.Replace, "Name a model, or remove the whole list", SampleField(typeof(ModelOrder), "models"))
                    : SettingsFix.By(SettingsEdit.Remove, $"Remove models until {ModelOrder.MaxModels} are left"));
        }

        if (TryRead(value, ContractsJsonContext.Default.ModelOrder) is { } order
            && EntryName.IsValid(order.Profile) && order.Models.All(choice => choice is not null))
        {
            Facts.ModelLists.Add(new ModelListFact(
                order,
                models.EnumerateArray().All(choice => HasOnlyFieldsOf(typeof(ModelChoice), choice)),
                SpotOf(value, place, "profile"),
                [.. order.Models.Select((_, item) => SpotOf(ofModels.Item(item)))]));
        }
    }

    /// <summary>Visits <c>providers</c> or <c>profiles</c>, where people choose the names.</summary>
    private void VisitNamed(JsonElement value, Type entry, JsonPlace place, Scope scope)
    {
        var isProvider = entry == typeof(ProviderSettings);
        var names = NamesOf(value);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (index, field) in value.EnumerateObject().Index())
        {
            if (names[index] is not { } name)
            {
                AddInvalidText(place.Field("?", index));
                continue;
            }

            var here = place.Field(_shown.Of(name), index);
            if (!seen.Add(name))
            {
                AddRepeated(here, isError: true);
            }

            if (!EntryName.IsValid(name))
            {
                var better = isProvider ? NearName.Find(name, ProviderNames.All) : null;
                AddInvalidName(
                    name, isProvider ? ProviderNoun : ProfileNoun, here, "", SettingsEdit.Rename,
                    $"\"{better ?? (isProvider ? "<provider>" : "<profile>")}\": ...", place.Path);
            }

            if (field.Value.ValueKind == JsonValueKind.Null)
            {
                Add(
                    ProblemCode.EmptyEntry,
                    here,
                    $"the entry {_shown.Of(name)} is empty",
                    where: place.Path,
                    current: "null",
                    fix: SettingsFix.By(SettingsEdit.Remove, "Remove the empty entry"));
            }
            else if (field.Value.ValueKind != JsonValueKind.Object)
            {
                Add(
                    ProblemCode.WrongType,
                    here,
                    "it needs an object",
                    where: $"$.{here.Path}",
                    current: Shown(field.Value),
                    allowed: "an object",
                    fix: SettingsFix.By(SettingsEdit.Replace, "Write the entry like this", $"\"{_shown.Of(name)}\": {SampleOfItem(entry)}"));
                SearchUnknown(field.Value, here);
            }
            else
            {
                VisitObject(field.Value, entry, here, scope with { Profile = isProvider ? scope.Profile : name });
                AfterNamed(name, field.Value, isProvider, scope.Profile, SpotOf(here));
            }
        }
    }

    private void AfterNamed(string name, JsonElement value, bool isProvider, string? profile, Spot spot)
    {
        if (!EntryName.IsValid(name))
        {
            return;
        }

        if (!isProvider)
        {
            Facts.Profiles.Add(new ProfileFact(name, spot));
        }
        else if (TryRead(value, ContractsJsonContext.Default.ProviderSettings) is { } settings)
        {
            var hasOnlyLimits = NamesOf(value) is [RateLimitsField]
                && HasOnlyFieldsOf(typeof(RateLimits), value.GetProperty(RateLimitsField));
            Facts.Limits.Add(new LimitsFact(name, profile, settings.RateLimits, hasOnlyLimits, spot));
        }
    }

    /// <summary>
    /// Looks for a name that appears twice below a field that nobody knows. The program refuses such a file, because the name can
    /// be a limit for a newer version.
    /// </summary>
    private void SearchUnknown(JsonElement value, JsonPlace place)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var names = NamesOf(value);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (index, field) in value.EnumerateObject().Index())
        {
            var name = names[index];
            var here = place.Field(name is null ? "?" : _shown.Of(name), index);
            if (name is null)
            {
                AddInvalidText(here);
            }
            else if (!seen.Add(name))
            {
                AddRepeated(here, isError: true);
            }

            SearchUnknown(field.Value, here);
        }
    }

    private void CheckSchemaVersion(int version, JsonPlace place)
    {
        if (version != UserConfig.CurrentSchemaVersion)
        {
            Add(
                ProblemCode.SchemaVersion,
                place,
                "this version of tdkd cannot read the file",
                current: $"{version}",
                allowed: $"{UserConfig.CurrentSchemaVersion}",
                summary: $"does not have schema_version {UserConfig.CurrentSchemaVersion}",
                fix: ReplaceBySample(typeof(UserConfig), "schema_version"));
        }
    }

    private void CheckLimit(int number, string name, JsonPlace place)
    {
        var (smallest, largest, note) = name == "max_parallel"
            ? (1, RateLimits.LargestMaxParallel, "")
            : (0, RateLimits.LargestRequestsPerMinute, ", where 0 stands for no limit");
        if (number < smallest || number > largest)
        {
            Add(
                ProblemCode.OutOfRange,
                place,
                $"{name} is {number}, but it needs {smallest} to {largest}{note}",
                where: place.Path[..^(name.Length + 1)],
                current: $"{number}",
                allowed: $"{smallest} to {largest}{note}",
                fix: SettingsFix.By(
                    SettingsEdit.Replace, "Write a number in the range, such as this one",
                    $"\"{name}\": {Math.Clamp(number, smallest, largest)}"));
        }
    }

    /// <summary>No path has this character, and the runtime fails on it when a command looks for the directory.</summary>
    public static bool IsAbsolutePath(string path) => Path.IsPathFullyQualified(path) && !path.Contains('\0');

    private const string ProfileNoun = "a profile name";
    private const string ProviderNoun = "the name of a provider or endpoint";

    private static string ModelIdRule => $"an id has 1 to {ModelId.MaxLength} ASCII characters without spaces";

    private string InListOf(string? profile) => $"in the list of the profile {_shown.Of(profile ?? "?")}, ";

    private void AddInvalidName(
        string name, string noun, JsonPlace place, string prefix, string action, string json, string where) => Add(
        ProblemCode.InvalidName,
        place,
        $"{prefix}\"{_shown.Of(name)}\" is not {noun}; a name has {EntryName.Rule}",
        where: where,
        current: _shown.Of(name),
        allowed: EntryName.Rule,
        fix: SettingsFix.By(action, "Write a valid name", json));

    private void AddInvalidText(JsonPlace place) => _problems.Add(InvalidText(SpotOf(place)));

    private void AddRepeated(JsonPlace place, bool isError) => Add(
        ProblemCode.RepeatedName,
        place,
        isError
            ? "the name appears twice, so nobody can tell which one counts"
            : "the name appears twice; the last one counts, and tdkd-broker refuses to change this file",
        level: isError ? ProblemLevel.Error : ProblemLevel.Warning,
        fix: SettingsFix.By(SettingsEdit.Remove, "Keep one of the two"));

    private void AddUnknown(string name, JsonPlace place, IList<JsonPropertyInfo> fields, IReadOnlyList<string?> present)
    {
        var known = fields.Select(field => field.Name).ToList();
        var near = NearName.Find(name, known);
        var fix = near is null
            ? SettingsFix.By(SettingsEdit.Remove, "Remove the field, or write one of the allowed names")
            : present.Contains(near)
            ? SettingsFix.By(SettingsEdit.Remove, $"Remove the field, because \"{near}\" is there already")
            : SettingsFix.By(SettingsEdit.Rename, "Write the name like this and keep its value", $"\"{near}\": ...");
        Add(
            ProblemCode.UnknownField,
            place,
            "this version of tdkd does not know the field, so it has no effect"
                + (near is null ? "" : $"; \"{near}\" is probably meant"),
            level: ProblemLevel.Warning,
            current: _shown.Of(name),
            allowed: string.Join(", ", known),
            fix: fix);
    }

    private void AddWrongType(JsonElement value, Type owner, JsonPropertyInfo field, JsonPlace place) => Add(
        ProblemCode.WrongType,
        place,
        $"it needs {Expected(field.PropertyType)}",
        where: $"$.{place.Path}",
        current: Shown(value),
        allowed: Expected(field.PropertyType),
        fix: ReplaceBySample(owner, field.Name));

    /// <param name="where">The place as the message of a command names it; null for that of the problem itself.</param>
    private void Add(
        string code,
        JsonPlace place,
        string message,
        string? where = null,
        ProblemLevel level = ProblemLevel.Error,
        string? current = null,
        string? allowed = null,
        SettingsFix? fix = null,
        string? summary = null) => _problems.Add(new SettingsProblem
        {
            Level = level,
            Code = code,
            Path = place.Path,
            Line = _lines.Find(place.Position),
            Message = message,
            Current = current,
            Allowed = allowed,
            Fix = fix,
            Summary = summary ?? $"has a mistake in \"{where ?? place.Path}\": {message}",
        });

    private Spot SpotOf(JsonPlace place) => new(place.Path, _lines.Find(place.Position));

    private Spot SpotOf(JsonElement value, JsonPlace place, string field) =>
        SpotOf(LastField(value, field) is var (index, _) ? place.Field(field, index) : place);

    /// <summary>Text only when it may be shown, and never what an object or a list holds.</summary>
    private string Shown(JsonElement value)
    {
        try
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => $"\"{_shown.Of(value.GetString()!)}\"",
                JsonValueKind.Object => "an object",
                JsonValueKind.Array => "a list",
                _ => _shown.Of(value.GetRawText()),
            };
        }
        catch (InvalidOperationException)
        {
            return "a text that is not valid Unicode";
        }
    }

    private static SettingsFix ReplaceBySample(Type owner, string field) =>
        SettingsFix.By(SettingsEdit.Replace, "Write a value like this", SampleField(owner, field));

    private static string SampleField(Type owner, string field) => $"\"{field}\": {SampleOf(owner, field)}";

    private static string SampleOf(Type owner, string field) => field switch
    {
        "schema_version" => $"{UserConfig.CurrentSchemaVersion}",
        "max_parallel" => $"{RateLimits.DefaultMaxParallel}",
        "requests_per_minute" => $"{RateLimits.DefaultRequestsPerMinute}",
        "path" => "\"<directory>\"",
        "default_profile" or "profile" => "\"<profile>\"",
        "provider" => "\"<provider>\"",
        "model" => "\"<model>\"",
        "name" => "\"<name>\"",
        "origin" => "\"http://127.0.0.1:<port>\"",
        "format" => $"\"{WireFormats.NameOf(WireFormat.SystemOne)}\"",
        "models" => $"[{SampleOfItem(typeof(ModelChoice))}]",
        _ => TypeOf(TypeOf(owner).Properties.First(known => known.Name == field).PropertyType).Kind == JsonTypeInfoKind.Enumerable
            ? "[]"
            : "{}",
    };

    private static string SampleOfItem(Type item)
    {
        var fields = TypeOf(item).Properties.Where(field => field.IsRequired).ToList();
        return fields.Count == 0
            ? "{}"
            : $"{{ {string.Join(", ", fields.Select(field => SampleField(item, field.Name)))} }}";
    }

    private static string Expected(Type type) => TypeOf(type).Kind switch
    {
        JsonTypeInfoKind.Object or JsonTypeInfoKind.Dictionary => "an object",
        JsonTypeInfoKind.Enumerable => "a list",
        _ when type == typeof(WireFormat) => $"one of {string.Join(", ", Enum.GetValues<WireFormat>().Select(WireFormats.NameOf))}",
        _ when type == typeof(string) => "a text",
        _ => "a whole number",
    };

    private static JsonTypeInfo TypeOf(Type type) => ContractsJsonContext.Default.GetTypeInfo(type)
        ?? throw new InvalidOperationException($"The serializer does not know {type.Name}");

    private static T? TryRead<T>(JsonElement value, JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            return value.Deserialize(type);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null; // The mistake is in the list already.
        }
    }

    private static bool HasOnlyFieldsOf(Type type, JsonElement value) =>
        NamesOf(value).All(name => TypeOf(type).Properties.Any(known => known.Name == name));

    /// <summary>The names in their order; null for one that is not valid Unicode.</summary>
    private static List<string?> NamesOf(JsonElement value) => [.. value.EnumerateObject().Select(NameOf)];

    private static string? NameOf(JsonProperty field)
    {
        try
        {
            return field.Name;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Of two fields with one name, the serializer takes the last one.</summary>
    private static (int Index, JsonElement Value)? LastField(JsonElement value, string name)
    {
        (int, JsonElement)? last = null;
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var (index, field) in value.EnumerateObject().Index())
            {
                if (NameOf(field) == name)
                {
                    last = (index, field.Value);
                }
            }
        }

        return last;
    }

    private static string? LastText(JsonElement value, string name)
    {
        try
        {
            return LastField(value, name) is var (_, found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
