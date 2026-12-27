namespace Paperoni.Ai;

public class AiSettings
{
    public const string SectionName = "Ai";

    public string? Model { get; set; }
    public string? Endpoint { get; set; }
    public string? ApiKey { get; set; }
    public string? ChatModel { get; set; }
    public string? ChatEndpoint { get; set; }
    public string? ChatApiKey { get; set; }
    public int TimeoutSeconds { get; set; } = 600;
    public int ChatTimeoutSeconds { get; set; } = 120;
    public int MaxPages { get; set; } = 6;
    public int MaxRetries { get; set; } = 2;
    public string? ScriptFilePath { get; set; }

    public string? EffectiveModel => NullIfBlank(Model);
    public string? EffectiveChatEndpoint => NullIfBlank(ChatEndpoint) ?? NullIfBlank(Endpoint);
    public string? EffectiveChatModel => NullIfBlank(ChatModel) ?? EffectiveModel;
    public string? EffectiveChatApiKey => NullIfBlank(ChatApiKey) ?? NullIfBlank(ApiKey);

    internal static bool IsLocalEndpoint(Uri uri)
    {
        return uri.IsLoopback ||
               string.Equals(uri.Host, "0.0.0.0", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(uri.Host, "host.docker.internal", StringComparison.OrdinalIgnoreCase);
    }

    private static string? NullIfBlank(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
