namespace Tdkd.Client.Settings;

/// <summary>Names of the problems that <c>tdkd doctor</c> prints. Agents compare them, so a published one keeps its meaning.</summary>
internal static class ProblemCode
{
    public const string UnreadableFile = "unreadable_file";
    public const string InvalidJson = "invalid_json";
    public const string TrailingComma = "trailing_comma";
    public const string Comment = "comment";
    public const string InvalidText = "invalid_text";
    public const string SchemaVersion = "schema_version";
    public const string WrongType = "wrong_type";
    public const string MissingField = "missing_field";
    public const string EmptyEntry = "empty_entry";
    public const string RepeatedName = "repeated_name";
    public const string UnknownField = "unknown_field";
    public const string OutOfRange = "out_of_range";
    public const string InvalidName = "invalid_name";
    public const string InvalidModel = "invalid_model";
    public const string ModelCount = "model_count";
    public const string RelativePath = "relative_path";
    public const string VariableIgnored = "variable_ignored";
    public const string MissingDirectory = "missing_directory";
    public const string RepeatedDirectory = "repeated_directory";
    public const string InvalidProjectFile = "invalid_project_file";
    public const string UntrustedProjectFile = "untrusted_project_file";
    public const string ProviderSpelling = "provider_spelling";
    public const string UnknownProvider = "unknown_provider";
    public const string UnknownProfile = "unknown_profile";
    public const string ModelSkipped = "model_skipped";
    public const string EndpointNotLocal = "endpoint_not_local";
    public const string EndpointNeverUsed = "endpoint_never_used";
    public const string EndpointFormat = "endpoint_format";
}
