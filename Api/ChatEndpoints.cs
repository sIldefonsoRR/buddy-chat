using System.Text.Json;
using BuddyChat.Api.Models;
using BuddyChat.Chatbot;
using Microsoft.Extensions.Options;

namespace BuddyChat.Api;

public static class ChatEndpoints
{
    public static WebApplication MapChatEndpoints(this WebApplication app)
    {
        app.MapGet("/chatbot-info", (IOptions<ChatbotOptions> configured) =>
            {
                var options = configured.Value;
                return Results.Ok(new ChatbotInfo(
                    options.Name.Trim(),
                    options.IsStreaming ? "stream" : "once",
                    options.MaxMessageLength,
                    options.SpeechRecognitionEnabled));
            })
            .RequireAuthorization();

        app.MapPost("/chat", async (
            ChatRequest request,
            ChatbotService chatbot,
            IOptions<ChatbotOptions> options,
            CancellationToken cancellationToken) =>
        {
            if (ValidateMessage(request.Message, options.Value.MaxMessageLength) is { } validationError)
            {
                return Results.BadRequest(new { error = validationError });
            }

            try
            {
                var reply = await chatbot.GetReplyAsync(request.Message, cancellationToken);
                return Results.Ok(new ChatResponse(reply));
            }
            catch (OllamaException exception)
            {
                return Results.Json(new { error = exception.Message }, statusCode: GetStatusCode(exception));
            }
        }).RequireAuthorization();

        app.MapPost("/chat/stream", async (
            ChatRequest request,
            ChatbotService chatbot,
            IOptions<ChatbotOptions> options,
            HttpResponse response,
            CancellationToken cancellationToken) =>
        {
            if (ValidateMessage(request.Message, options.Value.MaxMessageLength) is { } validationError)
            {
                return Results.BadRequest(new { error = validationError });
            }

            response.ContentType = "text/event-stream";
            response.Headers.CacheControl = "no-cache";
            response.Headers.Append("X-Accel-Buffering", "no");

            try
            {
                await foreach (var token in chatbot.StreamReplyAsync(request.Message, cancellationToken))
                {
                    var data = JsonSerializer.Serialize(new { token });
                    await response.WriteAsync($"data: {data}\n\n", cancellationToken);
                    await response.Body.FlushAsync(cancellationToken);
                }

                await response.WriteAsync("event: done\ndata: {}\n\n", cancellationToken);
                await response.Body.FlushAsync(cancellationToken);
                return Results.Empty;
            }
            catch (OllamaException exception)
            {
                if (!response.HasStarted)
                {
                    return Results.Json(new { error = exception.Message }, statusCode: GetStatusCode(exception));
                }

                var data = JsonSerializer.Serialize(new { error = exception.Message });
                await response.WriteAsync($"event: error\ndata: {data}\n\n", cancellationToken);
                await response.Body.FlushAsync(cancellationToken);
                return Results.Empty;
            }
        }).RequireAuthorization();

        return app;
    }

    private static string? ValidateMessage(string? message, int maxMessageLength)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "Please enter a message.";
        }

        return message.Length > maxMessageLength
            ? $"Messages must be {maxMessageLength} characters or fewer."
            : null;
    }

    private static int GetStatusCode(OllamaException exception) => exception switch
    {
        OllamaTimeoutException => StatusCodes.Status504GatewayTimeout,
        OllamaUnavailableException => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status502BadGateway
    };
}
