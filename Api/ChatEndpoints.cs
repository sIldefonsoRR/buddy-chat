using System.Text.Json;
using BuddyChat.Api.Models;
using BuddyChat.Chatbot;

namespace BuddyChat.Api;

public static class ChatEndpoints
{
    public static WebApplication MapChatEndpoints(this WebApplication app)
    {
        app.MapGet("/chatbot-info", (ChatbotApiOptions options) =>
                Results.Ok(new ChatbotInfo(
                    options.Name,
                    options.ResponseMode,
                    options.MaxMessageLength,
                    options.SpeechRecognitionEnabled)))
            .RequireAuthorization();

        app.MapPost("/chat", async (
            ChatRequest request,
            ChatbotService chatbot,
            ChatbotApiOptions options,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Message))
            {
                return Results.BadRequest(new { error = "Please enter a message." });
            }

            if (request.Message.Length > options.MaxMessageLength)
            {
                return Results.BadRequest(new { error = $"Messages must be {options.MaxMessageLength} characters or fewer." });
            }

            try
            {
                var reply = await chatbot.GetReplyAsync(request.Message, cancellationToken);
                return Results.Ok(new ChatResponse(reply));
            }
            catch (HttpRequestException)
            {
                return Results.Json(
                    new { error = "Ollama is unavailable. Check that the Ollama service is running and the model has loaded." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.Json(
                    new { error = "Ollama did not respond in time. Please try again." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (JsonException)
            {
                return Results.Json(
                    new { error = "Ollama returned an invalid response. Please try again." },
                    statusCode: StatusCodes.Status502BadGateway);
            }
        }).RequireAuthorization();

        app.MapPost("/chat/stream", async (
            ChatRequest request,
            ChatbotService chatbot,
            ChatbotApiOptions options,
            HttpResponse response,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Message))
            {
                return Results.BadRequest(new { error = "Please enter a message." });
            }

            if (request.Message.Length > options.MaxMessageLength)
            {
                return Results.BadRequest(new { error = $"Messages must be {options.MaxMessageLength} characters or fewer." });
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

                return Results.Empty;
            }
            catch (HttpRequestException)
            {
                return await WriteStreamErrorAsync(
                    response,
                    "Ollama is unavailable. Check that the Ollama service is running and the model has loaded.",
                    StatusCodes.Status503ServiceUnavailable,
                    cancellationToken);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return await WriteStreamErrorAsync(
                    response,
                    "Ollama did not respond in time. Please try again.",
                    StatusCodes.Status503ServiceUnavailable,
                    cancellationToken);
            }
            catch (JsonException)
            {
                return await WriteStreamErrorAsync(
                    response,
                    "Ollama returned an invalid response. Please try again.",
                    StatusCodes.Status502BadGateway,
                    cancellationToken);
            }
        }).RequireAuthorization();

        return app;
    }

    private static async Task<IResult> WriteStreamErrorAsync(
        HttpResponse response,
        string message,
        int statusCode,
        CancellationToken cancellationToken)
    {
        if (!response.HasStarted)
        {
            return Results.Json(new { error = message }, statusCode: statusCode);
        }

        var data = JsonSerializer.Serialize(new { error = message });
        await response.WriteAsync($"event: error\ndata: {data}\n\n", cancellationToken);
        await response.Body.FlushAsync(cancellationToken);
        return Results.Empty;
    }
}
