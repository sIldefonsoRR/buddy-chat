namespace BuddyChat.Chatbot;

public static class ChatbotConfiguration
{
    public static IServiceCollection AddChatbot(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddHttpClient<ChatbotService>((_, client) =>
        {
            var ollamaUrl = configuration["Ollama:BaseUrl"] ?? "http://localhost:11434";
            client.BaseAddress = new Uri(ollamaUrl);
            client.Timeout = TimeSpan.FromMinutes(2);
        });

        return services;
    }
}
