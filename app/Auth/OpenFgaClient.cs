using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Unbreakable.Models;

namespace Unbreakable.Auth;

internal sealed record OpenFgaSettings(string Issuer, string StoreId, string AuthorizationModelId)
{
    public static OpenFgaSettings Load(IConfiguration configuration)
    {
        var path = configuration["OpenFga:Configuration"] ?? "/run/openfga/config.json";
        var settings = JsonSerializer.Deserialize<OpenFgaSettings>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (settings == null || settings.Issuer != configuration["Oidc:Issuer"]
            || !IsId(settings.StoreId) || !IsId(settings.AuthorizationModelId))
        {
            throw new InvalidDataException("OpenFGA configuration must contain a store and model for the configured issuer.");
        }

        return settings;
    }

    private static bool IsId(string value) => value != null && Regex.IsMatch(value, @"\A[0-7][0-9A-HJKMNP-TV-Z]{25}\z");
}

internal sealed class OpenFgaClient(HttpClient http, OpenFgaSettings settings)
{
    private const int BatchSize = 50;
    private const string Consistency = "HIGHER_CONSISTENCY";

    public async Task<bool> CheckAsync(string subject, string relation, int messageId, CancellationToken cancellationToken)
    {
        using var result = await QueryAsync("check", new
        {
            tuple_key = Tuple(subject, relation, messageId),
            authorization_model_id = settings.AuthorizationModelId,
            consistency = Consistency
        }, cancellationToken);
        return Allowed(result.RootElement);
    }

    public async Task<List<int>> ReadableMessagesAsync(string subject, int[] messageIds,
        CancellationToken cancellationToken)
    {
        if (messageIds.Length == 0)
        {
            // Preserve the same outage behavior for empty and nonempty collections.
            await CheckAsync(subject, "can_read", 0, cancellationToken);
            return [];
        }

        var allowed = new List<int>();
        foreach (var batch in messageIds.Chunk(BatchSize))
        {
            var checks = batch.Select(id => new
            {
                correlation_id = IdText(id),
                tuple_key = Tuple(subject, "can_read", id)
            }).ToArray();

            using var response = await QueryAsync("batch-check", new
            {
                checks,
                authorization_model_id = settings.AuthorizationModelId,
                consistency = Consistency
            }, cancellationToken);

            if (!response.RootElement.TryGetProperty("result", out var results) || results.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("OpenFGA did not return batch authorization decisions.");

            foreach (var id in batch)
            {
                if (!results.TryGetProperty(IdText(id), out var decision))
                    throw new InvalidDataException("OpenFGA did not return every requested decision.");
                if (Allowed(decision))
                    allowed.Add(id);
            }
        }

        return allowed;
    }

    public async Task WriteRelationshipsAsync(Message message)
    {
        var tuples = new[]
        {
            Tuple(message.SenderSub, "sender", message.Id),
            Tuple(message.RecipientSub, "recipient", message.Id)
        };

        object request = message.AuthorizationState == AuthorizationState.PendingCreate
            ? new
            {
                authorization_model_id = settings.AuthorizationModelId,
                writes = new { tuple_keys = tuples, on_duplicate = "ignore" }
            }
            : new
            {
                authorization_model_id = settings.AuthorizationModelId,
                deletes = new { tuple_keys = tuples, on_missing = "ignore" }
            };

        using var response = await http.PostAsJsonAsync(StorePath("write"), request);
        response.EnsureSuccessStatusCode();
    }

    private async Task<JsonDocument> QueryAsync(string endpoint, object request, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync(StorePath(endpoint), request, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(content, cancellationToken: cancellationToken);
    }

    private string StorePath(string endpoint) => $"/stores/{settings.StoreId}/{endpoint}";

    private static bool Allowed(JsonElement decision)
    {
        if (decision.ValueKind != JsonValueKind.Object
            || (decision.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            || !decision.TryGetProperty("allowed", out var allowed)
            || allowed.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new InvalidDataException("OpenFGA did not return a valid authorization decision.");
        }

        return allowed.GetBoolean();
    }

    private static FgaTuple Tuple(string subject, string relation, int messageId) =>
        new("user:" + subject, relation, "message:" + IdText(messageId));

    private static string IdText(int messageId) => messageId.ToString(CultureInfo.InvariantCulture);

    private sealed record FgaTuple(string User, string Relation, string Object);
}
