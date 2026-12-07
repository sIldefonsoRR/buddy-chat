using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace BuddyChat.Chatbot;

/// <summary>
/// Calls Ollama's <c>/api/chat</c> endpoint. Every failure surfaces as an <see cref="OllamaException"/>
/// subtype with a user-safe message; upstream error details are logged, not returned.
/// </summary>
public sealed class ChatbotService(
    HttpClient httpClient,
    IOptions<OllamaOptions> ollamaOptions,
    IOptions<ChatbotOptions> chatbotOptions,
    ILogger<ChatbotService> logger)
{
    private const string UnavailableMessage =
        "Ollama is unavailable. Check that the Ollama service is running and the model has loaded.";
    private const string TimeoutMessage = "Ollama did not respond in time. Please try again.";
    private const string InvalidResponseMessage = "Ollama returned an invalid response. Please try again.";
    private const string EmptyReplyMessage = "Ollama returned an empty reply. Please try again.";

    private readonly string _model = ollamaOptions.Value.Model;
    private readonly string _name = chatbotOptions.Value.Name.Trim();
    private readonly TimeSpan _idleTimeout = TimeSpan.FromSeconds(ollamaOptions.Value.IdleTimeoutSeconds);

    public async Task<string> GetReplyAsync(string message, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(message, stream: false);
        using var response = await SendAsync(request, cancellationToken);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var body = await ReadBodyAsync(response.Content.ReadAsStreamAsync, idle, cancellationToken);

        JsonDocument document;
        try
        {
            document = await ReadBodyAsync(
                token => JsonDocument.ParseAsync(body, cancellationToken: token),
                idle,
                cancellationToken);
        }
        catch (JsonException exception)
        {
            throw new OllamaProtocolException(InvalidResponseMessage, exception);
        }

        using (document)
        {
            var (content, done) = ReadChunk(document.RootElement);
            if (!done)
            {
                throw new OllamaProtocolException(InvalidResponseMessage);
            }

            return content.Length > 0 ? content : throw new OllamaProtocolException(EmptyReplyMessage);
        }
    }

    public async IAsyncEnumerable<string> StreamReplyAsync(
        string message,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var request = CreateRequest(message, stream: true);
        using var response = await SendAsync(request, cancellationToken);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var body = await ReadBodyAsync(response.Content.ReadAsStreamAsync, idle, cancellationToken);
        using var reader = new StreamReader(body, Encoding.UTF8);

        var receivedDone = false;
        var receivedContent = false;
        while (await ReadBodyAsync(async token => await reader.ReadLineAsync(token), idle, cancellationToken) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var (content, done) = ParseLine(line);
            if (content.Length > 0)
            {
                receivedContent = true;
                yield return content;
            }

            if (done)
            {
                receivedDone = true;
                break;
            }
        }

        if (!receivedDone)
        {
            logger.LogWarning("Ollama ended the chat stream before its completion marker.");
            throw new OllamaUnavailableException(UnavailableMessage);
        }

        if (!receivedContent)
        {
            throw new OllamaProtocolException(EmptyReplyMessage);
        }
    }

    private HttpRequestMessage CreateRequest(string message, bool stream) =>
        new(HttpMethod.Post, "api/chat")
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
                    stream))
        };

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await GuardAsync(
            () => httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken),
            cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var detail = await ReadBodyAsync(response.Content.ReadAsStringAsync, idle, cancellationToken);
            logger.LogWarning(
                "Ollama returned HTTP {StatusCode} for model {Model}: {Detail}",
                (int)response.StatusCode,
                _model,
                Truncate(detail));

            throw new OllamaProtocolException(response.StatusCode == HttpStatusCode.NotFound
                ? "Ollama could not find the configured model. Check that it has been pulled."
                : $"Ollama returned HTTP {(int)response.StatusCode}. Please try again.");
        }
    }

    private (string Content, bool Done) ParseLine(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            return ReadChunk(document.RootElement);
        }
        catch (JsonException exception)
        {
            throw new OllamaProtocolException(InvalidResponseMessage, exception);
        }
    }

    /// <summary>Reads one Ollama chat chunk: <c>{"message":{"content":"..."},"done":bool}</c> or <c>{"error":"..."}</c>.</summary>
    private (string Content, bool Done) ReadChunk(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new OllamaProtocolException(InvalidResponseMessage);
        }

        if (root.TryGetProperty("error", out var error))
        {
            logger.LogWarning("Ollama reported an error for model {Model}: {Error}", _model, Truncate(error.ToString()));
            throw new OllamaProtocolException("Ollama reported an error while generating the reply. Please try again.");
        }

        if (!root.TryGetProperty("message", out var messageElement)
            || messageElement.ValueKind != JsonValueKind.Object
            || !messageElement.TryGetProperty("content", out var contentElement)
            || contentElement.ValueKind != JsonValueKind.String
            || !root.TryGetProperty("done", out var doneElement)
            || doneElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new OllamaProtocolException(InvalidResponseMessage);
        }

        return (contentElement.GetString() ?? string.Empty, doneElement.GetBoolean());
    }

    /// <summary>
    /// Reads from Ollama's response body, giving up if no data arrives within the idle timeout.
    /// Each call restarts the timer on <paramref name="idle"/>, so a steady stream never times out.
    /// </summary>
    private async Task<T> ReadBodyAsync<T>(
        Func<CancellationToken, Task<T>> read,
        CancellationTokenSource idle,
        CancellationToken cancellationToken)
    {
        idle.CancelAfter(_idleTimeout);
        try
        {
            return await GuardAsync(() => read(idle.Token), cancellationToken);
        }
        catch (OllamaTimeoutException) when (idle.IsCancellationRequested)
        {
            logger.LogWarning(
                "Ollama sent no data for {IdleTimeoutSeconds} seconds; abandoning the reply.",
                _idleTimeout.TotalSeconds);
            throw;
        }
    }

    /// <summary>Maps transport failures to <see cref="OllamaException"/>s; caller cancellation passes through.</summary>
    private static async Task<T> GuardAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        try
        {
            return await operation();
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OllamaTimeoutException(TimeoutMessage, exception);
        }
        catch (HttpRequestException exception)
        {
            throw new OllamaUnavailableException(UnavailableMessage, exception);
        }
        catch (IOException exception)
        {
            throw new OllamaUnavailableException(UnavailableMessage, exception);
        }
    }

    private static string Truncate(string value) => value.Length <= 500 ? value : value[..500] + "…";
}

public record OllamaChatRequest(string Model, IReadOnlyList<OllamaMessage> Messages, bool Stream);

public record OllamaMessage(string Role, string Content);
