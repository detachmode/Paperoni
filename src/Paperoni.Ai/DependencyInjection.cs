using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenAI;
using Paperoni.Contract.Validation;

namespace Paperoni.Ai;

public static class DependencyInjection
{
    public static async Task ValidatePipelineScript(this IServiceProvider services)
    {
        var processingSettings = services.GetRequiredService<AiSettings>();
        await services.GetRequiredService<IScriptLoader>()
            .LoadAsync(processingSettings.ScriptFilePath!, new ScriptGlobals([], DateTime.Now));
    }

    public static IServiceCollection AddAiSettings(this IServiceCollection collection, IConfiguration configuration)
    {
        collection.AddOptions<AiSettings>()
            .Bind(configuration.GetSection(AiSettings.SectionName));
        collection.TryAddSingleton(sp => sp.GetRequiredService<IOptions<AiSettings>>().Value);
        return collection;
    }

    public static IServiceCollection AddDocumentChat(this IServiceCollection collection, IConfiguration configuration)
    {
        collection.AddAiSettings(configuration);
        collection.TryAddSingleton<IDocumentChatService>(sp =>
            new DocumentChatService(ResolveDocumentChatClient(sp)));
        return collection;
    }

    public static IServiceCollection AddAiService(this IServiceCollection collection, IConfiguration configuration)
    {
        collection.AddOptions<AiSettings>()
            .Bind(configuration.GetSection(AiSettings.SectionName))
            .ValidateWithFluentValidation<AiSettings, AiSettingsValidator>()
            .ValidateOnStart();

        collection.AddSingleton<AiSettings>(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<AiSettings>>().Value;
            Console.WriteLine("Ai:");
            Console.WriteLine($"├─ Endpoint: {settings.Endpoint}");
            Console.WriteLine($"├─ Model: {settings.Model}");
            Console.WriteLine($"├─ ApiKey: {(!string.IsNullOrEmpty(settings.ApiKey) ? "***" : "not set")}");
            Console.WriteLine($"├─ Timeout: {settings.TimeoutSeconds} seconds");
            Console.WriteLine($"├─ ScriptFilePath: {settings.ScriptFilePath}");
            Console.WriteLine($"├─ MaxPages: {settings.MaxPages}");
            Console.WriteLine($"└─ MaxRetries: {settings.MaxRetries}");

            return settings;
        });
        collection.AddChatClient(sp =>
            {
                var aiSettings = sp.GetRequiredService<AiSettings>();
                return CreateOpenAiChatClient(
                    new Uri(aiSettings.Endpoint!),
                    aiSettings.Model!,
                    aiSettings.ApiKey,
                    aiSettings.TimeoutSeconds);
            });

        collection.AddSingleton<IPipelineService, PipelineService>();
        return collection;
    }

    private static IChatClient? ResolveDocumentChatClient(IServiceProvider sp)
    {
        if (sp.GetService<IChatClient>() is { } registered)
        {
            return registered;
        }

        var settings = sp.GetRequiredService<AiSettings>();
        var endpoint = settings.EffectiveChatEndpoint;
        var model = settings.EffectiveChatModel;
        var apiKey = settings.EffectiveChatApiKey;
        if (endpoint is null || model is null || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
        {
            return null;
        }

        if (!AiSettings.IsLocalEndpoint(uri) && apiKey is null)
        {
            return null;
        }

        var timeout = Math.Clamp(settings.ChatTimeoutSeconds, 15, 300);
        return CreateOpenAiChatClient(uri, model, apiKey, timeout);
    }

    private static IChatClient CreateOpenAiChatClient(
        Uri endpoint,
        string model,
        string? apiKey,
        int timeoutSeconds)
    {
        var credentialKey = string.IsNullOrWhiteSpace(apiKey) && AiSettings.IsLocalEndpoint(endpoint)
            ? "api-key"
            : apiKey!;

        return new OpenAIClient(
                new ApiKeyCredential(credentialKey),
                new OpenAIClientOptions
                {
                    Endpoint = endpoint,
                    NetworkTimeout = TimeSpan.FromSeconds(timeoutSeconds)
                })
            .GetChatClient(model)
            .AsIChatClient();
    }
}
