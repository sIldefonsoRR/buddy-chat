namespace BuddyChat.Chatbot;

/// <summary>Base type for failures talking to Ollama. Messages are safe to show to users.</summary>
public abstract class OllamaException(string message, Exception? innerException)
    : Exception(message, innerException);

/// <summary>Ollama could not be reached, or the connection dropped mid-response.</summary>
public sealed class OllamaUnavailableException(string message, Exception? innerException = null)
    : OllamaException(message, innerException);

/// <summary>Ollama did not respond within the configured HTTP timeout.</summary>
public sealed class OllamaTimeoutException(string message, Exception? innerException = null)
    : OllamaException(message, innerException);

/// <summary>Ollama answered, but with an error, a non-success status, or malformed data.</summary>
public sealed class OllamaProtocolException(string message, Exception? innerException = null)
    : OllamaException(message, innerException);
