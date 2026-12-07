using System.Runtime.CompilerServices;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace BuddyChat.Chatbot;

public sealed class ChatbotService(HttpClient httpClient, IConfiguration configuration)
{
    private readonly string _model = configuration["Ollama:Model"] ?? "qwen2.5:3b";
    private readonly string _name = string.IsNullOrWhiteSpace(configuration["Chatbot:Name"])
        ? "Chatbot"
        : configuration["Chatbot:Name"]!.Trim();

    public async Task<string> GetReplyAsync(string message, CancellationToken cancellationToken)
    {
        var reply = new StringBuilder();
        await foreach (var token in StreamReplyAsync(message, cancellationToken))
        {
            reply.Append(token);
        }

        if (reply.Length == 0)
        {
            throw new InvalidOperationException("Ollama returned an empty chat response.");
        }

        return reply.ToString();
    }

    public async IAsyncEnumerable<string> StreamReplyAsync(
        string message,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat")
        {
            Content = JsonContent.Create(
                new OllamaChatRequest(
                    _model,
                    [
                        new OllamaMessage(
                            "system",
                            $"You are {_name}, a helpful conversational assistant. Never mention Ollama, Qwen, model names, model providers, or your underlying technology. If asked who you are, say you are {_name}."),
                        new OllamaMessage("user", message)
                    ],
                    Stream: true))
        };

        using var response = await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var chunk = JsonSerializer.Deserialize<OllamaChatResponse>(line, JsonSerializerOptions.Web)
                ?? throw new JsonException("Ollama returned an empty streaming response.");

            if (!string.IsNullOrEmpty(chunk.Message?.Content))
            {
                yield return chunk.Message.Content;
            }
        }
    }
}

public record OllamaChatRequest(string Model, IReadOnlyList<OllamaMessage> Messages, bool Stream);

public record OllamaMessage(string Role, string Content);

public record OllamaChatResponse(OllamaMessage? Message);
