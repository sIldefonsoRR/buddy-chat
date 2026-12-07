using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BuddyChat.Authentication;

public interface IUserCredentialService
{
    bool Validate(string username, string password);
}

public sealed class UserCredentialService : IUserCredentialService
{
    private readonly Dictionary<string, byte[]> _passwordHashes;
    private readonly byte[] _dummyHash = SHA256.HashData([]);

    private UserCredentialService(Dictionary<string, byte[]> passwordHashes)
    {
        _passwordHashes = passwordHashes;
    }

    public static UserCredentialService Load(string usersFilePath)
    {
        if (!File.Exists(usersFilePath))
        {
            throw new FileNotFoundException(
                $"User credentials were not found at '{usersFilePath}'. Copy users.example.json to users.json and configure its users.",
                usersFilePath);
        }

        List<UserCredential?>? users;
        try
        {
            users = JsonSerializer.Deserialize<List<UserCredential?>>(
                File.ReadAllText(usersFilePath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"'{usersFilePath}' must contain a JSON array of users.", exception);
        }

        if (users is not { Count: > 0 })
        {
            throw new InvalidDataException($"'{usersFilePath}' must contain a non-empty JSON array of users.");
        }

        var passwordHashes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var user in users)
        {
            if (user is null || string.IsNullOrWhiteSpace(user.Username) || string.IsNullOrEmpty(user.Password))
            {
                throw new InvalidDataException($"Every user in '{usersFilePath}' must have a username and password.");
            }

            if (!passwordHashes.TryAdd(user.Username, HashPassword(user.Password)))
            {
                throw new InvalidDataException($"'{usersFilePath}' contains duplicate username '{user.Username}'.");
            }
        }

        return new UserCredentialService(passwordHashes);
    }

    public bool Validate(string username, string password)
    {
        var suppliedHash = HashPassword(password);
        if (!_passwordHashes.TryGetValue(username, out var expectedHash))
        {
            CryptographicOperations.FixedTimeEquals(suppliedHash, _dummyHash);
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash);
    }

    private static byte[] HashPassword(string password) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(password));

    private sealed record UserCredential(string? Username, string? Password);
}
