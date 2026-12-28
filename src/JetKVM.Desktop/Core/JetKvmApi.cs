using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JetKVM.Desktop.Core;

public sealed record DeviceStatus(bool IsSetup, string? Sku);

public sealed record LoginResult(bool Success, string? Error, IReadOnlyList<Cookie> Cookies)
{
    public static LoginResult Fail(string error) => new(false, error, []);
}

/// <summary>Talks to the JetKVM's local HTTP API (status + local password login).</summary>
public static class JetKvmApi
{
    private static HttpClient CreateClient(CookieContainer? cookies = null, int timeoutSeconds = 8)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = cookies ?? new CookieContainer(),
            UseCookies = true,
            AllowAutoRedirect = false,
            // JetKVMs on the LAN use self-signed certificates when TLS is enabled.
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
    }

    public static async Task<DeviceStatus?> GetStatusAsync(Uri baseUri, CancellationToken ct = default)
    {
        try
        {
            using var http = CreateClient(timeoutSeconds: 4);
            using var resp = await http.GetAsync(new Uri(baseUri, "/device/status"), ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var dto = await resp.Content.ReadFromJsonAsync<StatusDto>(cancellationToken: ct).ConfigureAwait(false);
            return dto == null ? null : new DeviceStatus(dto.IsSetup, dto.Sku);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Reads the signed-in device record. The password is never logged.</summary>
    public static async Task<string?> GetAuthModeAsync(Uri baseUri, CookieContainer cookies, CancellationToken ct = default)
    {
        try
        {
            using var http = CreateClient(cookies);
            using var resp = await http.GetAsync(new Uri(baseUri, "/device"), ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            return doc.RootElement.TryGetProperty("authMode", out var mode) && mode.ValueKind == JsonValueKind.String
                ? mode.GetString()
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Changes the local device password. Neither password is logged.</summary>
    public static Task<string?> UpdatePasswordAsync(Uri baseUri, CookieContainer cookies, string oldPassword, string newPassword, CancellationToken ct = default) =>
        SendPasswordAsync(baseUri, cookies, HttpMethod.Put, "/auth/password-local", new { oldPassword, newPassword }, ct);

    /// <summary>Sets the local device password on a device that has none. The password is never logged.</summary>
    public static Task<string?> CreatePasswordAsync(Uri baseUri, CookieContainer cookies, string password, CancellationToken ct = default) =>
        SendPasswordAsync(baseUri, cookies, HttpMethod.Post, "/auth/password-local", new { password }, ct);

    /// <summary>Removes the local device password. The password is never logged.</summary>
    public static Task<string?> DeletePasswordAsync(Uri baseUri, CookieContainer cookies, string password, CancellationToken ct = default) =>
        SendPasswordAsync(baseUri, cookies, HttpMethod.Delete, "/auth/local-password", new { password }, ct);

    public static async Task<LoginResult> LoginAsync(Uri baseUri, string? password, CancellationToken ct = default)
    {
        var cookies = new CookieContainer();
        try
        {
            using var http = CreateClient(cookies);
            using var resp = await http.PostAsJsonAsync(new Uri(baseUri, "/auth/login-local"), new { password = password ?? "" }, ct)
                .ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
                return new LoginResult(true, null, cookies.GetCookies(baseUri).Cast<Cookie>().ToList());

            var message = await ReadErrorAsync(resp, ct).ConfigureAwait(false);
            return resp.StatusCode switch
            {
                HttpStatusCode.Unauthorized => LoginResult.Fail("The password was rejected by the device."),
                HttpStatusCode.TooManyRequests => LoginResult.Fail(message ?? "Too many login attempts. Wait a moment and try again."),
                HttpStatusCode.NotFound => LoginResult.Fail("This device doesn't look like a JetKVM (no login endpoint)."),
                _ => LoginResult.Fail(message ?? $"The device returned HTTP {(int)resp.StatusCode}."),
            };
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return LoginResult.Fail($"Timed out connecting to {baseUri.Authority}.");
        }
        catch (HttpRequestException ex)
        {
            return LoginResult.Fail($"Couldn't reach {baseUri.Authority}: {ex.InnerException?.Message ?? ex.Message}");
        }
    }

    private static async Task<string?> SendPasswordAsync(
        Uri baseUri, CookieContainer cookies, HttpMethod method, string path, object body, CancellationToken ct)
    {
        try
        {
            using var http = CreateClient(cookies);
            using var req = new HttpRequestMessage(method, new Uri(baseUri, path)) { Content = JsonContent.Create(body) };
            using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode) return null;
            return await ReadErrorAsync(resp, ct).ConfigureAwait(false)
                ?? $"The device returned HTTP {(int)resp.StatusCode}.";
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return $"Timed out connecting to {baseUri.Authority}.";
        }
        catch (HttpRequestException ex)
        {
            return $"Couldn't reach {baseUri.Authority}: {ex.InnerException?.Message ?? ex.Message}";
        }
    }

    private static async Task<string?> ReadErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            foreach (var name in new[] { "error", "message" })
                if (doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
                    return v.GetString();
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException)
        {
        }
        return null;
    }

    private sealed class StatusDto
    {
        [JsonPropertyName("isSetup")] public bool IsSetup { get; set; }
        [JsonPropertyName("sku")] public string? Sku { get; set; }
    }
}
