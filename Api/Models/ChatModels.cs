namespace BuddyChat.Api.Models;

public sealed record ChatRequest(string Message);

public sealed record ChatResponse(string Reply);

public sealed record ChatbotInfo(string Name, string ResponseMode, int MaxMessageLength, bool SpeechRecognitionEnabled);

public sealed record ChatbotApiOptions(string Name, string ResponseMode, int MaxMessageLength, bool SpeechRecognitionEnabled);

public sealed record LoginRequest(string Username, string Password);

public sealed record SessionResponse(string Username);
