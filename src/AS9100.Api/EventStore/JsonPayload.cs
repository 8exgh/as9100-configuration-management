using System.Text.Json;

namespace AS9100.Api.EventStore;

/// <summary>
/// Payload accessors used by <c>Evolve</c>. Payloads are written with camelCase names; lookups
/// fall back to a case-insensitive scan so hand-written or legacy rows still rehydrate.
/// </summary>
public static class JsonPayload
{
    public static bool TryGet(this JsonElement payload, string name, out JsonElement value)
    {
        if (payload.ValueKind == JsonValueKind.Object)
        {
            if (payload.TryGetProperty(name, out value))
                return true;

            foreach (var property in payload.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    public static string GetString(this JsonElement payload, string name) =>
        payload.GetStringOrNull(name) ?? throw new InvalidOperationException($"Payload is missing required string '{name}'.");

    public static string? GetStringOrNull(this JsonElement payload, string name) =>
        payload.TryGet(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static Guid GetGuid(this JsonElement payload, string name) =>
        payload.GetGuidOrNull(name) ?? throw new InvalidOperationException($"Payload is missing required guid '{name}'.");

    public static Guid? GetGuidOrNull(this JsonElement payload, string name) =>
        payload.TryGet(name, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var parsed)
            ? parsed
            : null;

    public static DateTimeOffset GetDateTimeOffset(this JsonElement payload, string name) =>
        payload.TryGet(name, out var value) && value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(value.GetString(), out var parsed)
            ? parsed
            : throw new InvalidOperationException($"Payload is missing required timestamp '{name}'.");
}
