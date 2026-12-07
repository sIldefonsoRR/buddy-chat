namespace BuddyChat.Chatbot;

public sealed class ChatbotOptions
{
    public const string SectionName = "Chatbot";

    public string Name { get; set; } = "Chatbot";
    public string ResponseMode { get; set; } = "Stream";
    public int MaxMessageLength { get; set; } = 500;
    public bool SpeechRecognitionEnabled { get; set; }

    public bool IsStreaming => ResponseMode.Trim().Equals("Stream", StringComparison.OrdinalIgnoreCase);

    internal bool HasValidResponseMode =>
        IsStreaming || ResponseMode.Trim().Equals("Once", StringComparison.OrdinalIgnoreCase);
}

public sealed class OllamaOptions
{
    public const string SectionName = "Ollama";

    public string BaseUrl { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "qwen2.5:3b";

    /// <summary>
    /// Longest wait for more data once Ollama has started responding. Resets on every streamed line,
    /// so it ends replies that stall mid-stream without limiting how long a reply may take overall.
    /// </summary>
    public int IdleTimeoutSeconds { get; set; } = 60;

    internal bool HasValidBaseUrl =>
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
