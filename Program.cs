using Microsoft.AspNetCore.Authentication.Cookies;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;

var builder = WebApplication.CreateBuilder(args);
var configuredResponseMode = builder.Configuration["Chatbot:ResponseMode"]?.Trim();
var speechRecognitionEnabled = builder.Configuration.GetValue("Chatbot:SpeechRecognitionEnabled", false);
var maxMessageLength = builder.Configuration.GetValue<int?>("Chatbot:MaxMessageLength") ?? 500;
if (maxMessageLength < 1)
{
    throw new InvalidOperationException("Chatbot:MaxMessageLength must be a positive integer.");
}

var usersFile = builder.Configuration["Authentication:UsersFile"] ?? "users.json";
var usersFilePath = Path.GetFullPath(usersFile, builder.Environment.ContentRootPath);
builder.Services.AddSingleton<IUserCredentialService>(UserCredentialService.Load(usersFilePath));
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "BuddyChat.Session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var responseMode = string.IsNullOrEmpty(configuredResponseMode) || configuredResponseMode.Equals("Stream", StringComparison.OrdinalIgnoreCase)
    ? "stream"
    : configuredResponseMode.Equals("Once", StringComparison.OrdinalIgnoreCase)
        ? "once"
        : throw new InvalidOperationException("Chatbot:ResponseMode must be set to 'Stream' or 'Once'.");
builder.Services.AddHttpClient<ChatbotService>((services, client) =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    var ollamaUrl = configuration["Ollama:BaseUrl"] ?? "http://localhost:11434";
    client.BaseAddress = new Uri(ollamaUrl);
    client.Timeout = TimeSpan.FromMinutes(2);
});

var app = builder.Build();

app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapAuthEndpoints();

app.UseDefaultFiles();
var contentTypeProvider = new FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".onnx"] = "application/octet-stream";
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = contentTypeProvider
});

app.MapGet("/chatbot-info", (IConfiguration configuration) =>
    Results.Ok(new ChatbotInfo(
        configuration["Chatbot:Name"] ?? "Chatbot",
        responseMode,
        maxMessageLength,
        speechRecognitionEnabled)))
    .RequireAuthorization();

app.MapPost("/chat", async (ChatRequest request, ChatbotService chatbot, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
    {
        return Results.BadRequest(new { error = "Please enter a message." });
    }

    if (request.Message.Length > maxMessageLength)
    {
        return Results.BadRequest(new { error = $"Messages must be {maxMessageLength} characters or fewer." });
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
    catch (System.Text.Json.JsonException)
    {
        return Results.Json(
            new { error = "Ollama returned an invalid response. Please try again." },
            statusCode: StatusCodes.Status502BadGateway);
    }
}).RequireAuthorization();

app.MapPost("/chat/stream", async (
    ChatRequest request,
    ChatbotService chatbot,
    HttpResponse response,
    CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
    {
        return Results.BadRequest(new { error = "Please enter a message." });
    }

    if (request.Message.Length > maxMessageLength)
    {
        return Results.BadRequest(new { error = $"Messages must be {maxMessageLength} characters or fewer." });
    }

    response.ContentType = "text/event-stream";
    response.Headers.CacheControl = "no-cache";
    response.Headers.Append("X-Accel-Buffering", "no");

    try
    {
        await foreach (var token in chatbot.StreamReplyAsync(request.Message, cancellationToken))
        {
            var data = System.Text.Json.JsonSerializer.Serialize(new { token });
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
    catch (System.Text.Json.JsonException)
    {
        return await WriteStreamErrorAsync(
            response,
            "Ollama returned an invalid response. Please try again.",
            StatusCodes.Status502BadGateway,
            cancellationToken);
    }
}).RequireAuthorization();

app.Run();

static async Task<IResult> WriteStreamErrorAsync(
    HttpResponse response,
    string message,
    int statusCode,
    CancellationToken cancellationToken)
{
    if (!response.HasStarted)
    {
        return Results.Json(new { error = message }, statusCode: statusCode);
    }

    var data = System.Text.Json.JsonSerializer.Serialize(new { error = message });
    await response.WriteAsync($"event: error\ndata: {data}\n\n", cancellationToken);
    await response.Body.FlushAsync(cancellationToken);
    return Results.Empty;
}

public record ChatRequest(string Message);

public record ChatResponse(string Reply);

public record ChatbotInfo(string Name, string ResponseMode, int MaxMessageLength, bool SpeechRecognitionEnabled);
