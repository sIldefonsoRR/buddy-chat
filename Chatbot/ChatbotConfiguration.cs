using Microsoft.Extensions.Options;

namespace BuddyChat.Chatbot;

public static class ChatbotConfiguration
{
    public static IServiceCollection AddChatbot(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services
            .AddOptions<ChatbotOptions>()
            .Bind(configuration.GetSection(ChatbotOptions.SectionName))
            .Validate(options => !string.IsNullOrWhiteSpace(options.Name), "Chatbot:Name must not be empty.")
            .Validate(options => options.HasValidResponseMode, "Chatbot:ResponseMode must be set to 'Stream' or 'Once'.")
            .Validate(options => options.MaxMessageLength > 0, "Chatbot:MaxMessageLength must be a positive integer.")
            .ValidateOnStart();

        services
            .AddOptions<OllamaOptions>()
            .Bind(configuration.GetSection(OllamaOptions.SectionName))
            .Validate(options => options.HasValidBaseUrl, "Ollama:BaseUrl must be an absolute HTTP or HTTPS URL.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Model), "Ollama:Model must not be empty.")
            .Validate(options => options.IdleTimeoutSeconds is > 0 and <= 86_400, "Ollama:IdleTimeoutSeconds must be between 1 and 86400.")
            .ValidateOnStart();

        services.AddHttpClient<ChatbotService>((serviceProvider, client) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<OllamaOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
            client.Timeout = TimeSpan.FromMinutes(2);
        });

        return services;
    }
}
