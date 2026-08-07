using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace AS9100.Tests.Integration;

/// <summary>
/// A persona's view of the API. Mirrors what the frontend does: every command's returned
/// <c>eventSequence</c> is remembered and fed to the next query as <c>minEventSequence</c>, so the
/// tests read their own writes exactly the way the SPA does (spec §9.1).
/// </summary>
public sealed class ApiClient(HttpClient http, string userId)
{
    public string UserId { get; } = userId;

    /// <summary>Sequence of the last event this client caused; null before its first command.</summary>
    public long? LastEventSequence { get; private set; }

    public async Task<CommandResponse> PostAsync(string url, object? body = null)
    {
        var response = await http.PostAsJsonAsync(url, body ?? new { });
        return await CaptureAsync(response);
    }

    public async Task<CommandResponse> UploadAsync(string url, string fileName, string contentType, byte[] bytes)
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Add(file, "file", fileName);

        return await CaptureAsync(await http.PostAsync(url, content));
    }

    /// <summary>Multipart upload with PUT semantics (replace), as the organization logo uses.</summary>
    public async Task<CommandResponse> PutUploadAsync(string url, string fileName, string contentType, byte[] bytes)
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Add(file, "file", fileName);

        return await CaptureAsync(await http.PutAsync(url, content));
    }

    public async Task<CommandResponse> DeleteAsync(string url) => await CaptureAsync(await http.DeleteAsync(url));

    /// <summary>GET, blocking until this client's most recent write is visible to the read model.</summary>
    public async Task<T> GetAsync<T>(string url)
    {
        var response = await http.GetAsync(WithMinSequence(url));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    public Task<HttpResponseMessage> GetRawAsync(string url) => http.GetAsync(WithMinSequence(url));

    /// <summary>GET without the read-your-write barrier, for asserting on the transient state.</summary>
    public async Task<T> GetWithoutBarrierAsync<T>(string url)
    {
        var response = await http.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private string WithMinSequence(string url) =>
        LastEventSequence is not { } sequence
            ? url
            : $"{url}{(url.Contains('?') ? '&' : '?')}minEventSequence={sequence}";

    private async Task<CommandResponse> CaptureAsync(HttpResponseMessage response)
    {
        var payload = response.Content.Headers.ContentLength > 0
            ? await response.Content.ReadFromJsonAsync<JsonElement>()
            : default;

        long? sequence = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("eventSequence", out var value)
            ? value.GetInt64()
            : null;

        if (sequence is { } captured)
            LastEventSequence = Math.Max(LastEventSequence ?? 0, captured);

        return new CommandResponse(response.StatusCode, sequence, payload);
    }
}

public sealed record CommandResponse(HttpStatusCode StatusCode, long? EventSequence, JsonElement Body)
{
    public Guid Guid(string property) => Body.GetProperty(property).GetGuid();
}
