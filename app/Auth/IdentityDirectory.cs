using System.Text.Json;

namespace Unbreakable.Auth;

public record DirectoryUser(string Sub, string Name);
public record DirectorySnapshot(string Issuer, List<DirectoryUser> Users);

public class IdentityDirectory(IConfiguration configuration)
{
    public async Task<List<DirectoryUser>> ReadAsync(CancellationToken cancellationToken = default)
    {
        var path = configuration["Oidc:Directory"] ?? "/run/identity/users.json";
        await using var stream = File.OpenRead(path);
        var snapshot = await JsonSerializer.DeserializeAsync<DirectorySnapshot>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }, cancellationToken);
        if (snapshot?.Issuer != configuration["Oidc:Issuer"] || snapshot.Users == null
            || snapshot.Users.Any(u => string.IsNullOrWhiteSpace(u.Sub) || string.IsNullOrWhiteSpace(u.Name))
            || snapshot.Users.Select(u => u.Sub).Distinct().Count() != snapshot.Users.Count)
            throw new InvalidDataException("Identity directory does not match the configured issuer.");
        return snapshot.Users;
    }
}
