using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
namespace FreeTimePlanner.Client.Services;

public sealed class CloudStore(IConfiguration config) : ICloudRecords, IDisposable
{
    private readonly HttpClient http = new() { BaseAddress = new Uri(config["Supabase:Url"]!.TrimEnd('/') + "/") };
    private string? accessToken, refreshToken;
    private DateTime refreshAt;
    public bool SignedIn => accessToken is not null;
    public string? Email { get; private set; }
    public async Task<string> SignUpAsync(string email, string password)
    {
        using var response = await SendAsync(HttpMethod.Post, "auth/v1/signup", new { email, password }, false);
        var json = await ReadAsync(response);
        if (json.TryGetProperty("access_token", out _)) { SetSession(json); Email = email; return "Account created and signed in."; }
        return "Check your email to confirm your account, then sign in here.";
    }
    public async Task SignInAsync(string email, string password)
    {
        using var response = await SendAsync(HttpMethod.Post, "auth/v1/token?grant_type=password", new { email, password }, false);
        SetSession(await ReadAsync(response)); Email = email;
    }
    public async Task SignOutAsync()
    {
        try { if (SignedIn) { using var response = await SendAsync(HttpMethod.Post, "auth/v1/logout", null); } }
        finally { accessToken = refreshToken = Email = null; }
    }
    private void SetSession(JsonElement json)
    {
        accessToken = json.GetProperty("access_token").GetString();
        refreshToken = json.GetProperty("refresh_token").GetString();
        refreshAt = DateTime.UtcNow.AddSeconds(json.GetProperty("expires_in").GetInt32() - 60);
    }
    private async Task RefreshAsync()
    {
        if (refreshToken is null) throw new InvalidOperationException("Sign in first.");
        if (DateTime.UtcNow < refreshAt) return;
        using var response = await SendAsync(HttpMethod.Post, "auth/v1/token?grant_type=refresh_token", new { refresh_token = refreshToken }, false);
        SetSession(await ReadAsync(response));
    }
    public async Task<IReadOnlyList<T>> LoadAsync<T>(string kind)
    {
        await RefreshAsync();
        var items = new List<T>();
        const int pageSize = 500;
        for (var offset = 0; ; offset += pageSize)
        {
            using var response = await SendAsync(HttpMethod.Get, "rest/v1/planner_records?select=payload&order=id.asc&kind=eq." + Uri.EscapeDataString(kind) + $"&offset={offset}&limit={pageSize}", null);
            var json = await ReadAsync(response);
            var rows = json.EnumerateArray().ToList();
            items.AddRange(rows.Select(row => row.GetProperty("payload").Deserialize<T>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!));
            if (rows.Count < pageSize) return items;
        }
    }
    public async Task SaveBatchAsync(IEnumerable<CloudRecord> records)
    {
        await RefreshAsync();
        var rows = records.Select(r => new { kind = r.Kind, id = r.Id, payload = r.Payload, updated_at = DateTime.UtcNow }).ToArray();
        if (rows.Length == 0) return;
        // PostgREST applies the entire batch in one database transaction.
        using var response = await SendAsync(HttpMethod.Post, "rest/v1/planner_records?on_conflict=user_id,kind,id", rows, prefer: "resolution=merge-duplicates,return=minimal");
        await CheckAsync(response);
    }
    public async Task SaveAsync<T>(string kind, string id, T value)
    {
        await RefreshAsync();
        using var response = await SendAsync(HttpMethod.Post, "rest/v1/planner_records?on_conflict=user_id,kind,id", new { kind, id, payload = value, updated_at = DateTime.UtcNow }, prefer: "resolution=merge-duplicates,return=minimal");
        await CheckAsync(response);
    }
    public async Task DeleteAsync(string kind, string id)
    {
        await RefreshAsync();
        using var response = await SendAsync(HttpMethod.Delete, "rest/v1/planner_records?kind=eq." + Uri.EscapeDataString(kind) + "&id=eq." + Uri.EscapeDataString(id), null);
        await CheckAsync(response);
    }
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, bool authenticated = true, string? prefer = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("apikey", config["Supabase:PublishableKey"]);
        if (authenticated && accessToken is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (prefer is not null) request.Headers.Add("Prefer", prefer);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await http.SendAsync(request);
    }
    private static async Task CheckAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var message = "The cloud request failed. Check your connection and Supabase setup.";
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var json = document.RootElement;
            foreach (var key in new[] { "msg", "message", "error_description" }) if (json.TryGetProperty(key, out var value)) { message = value.GetString() ?? message; break; }
        }
        catch (JsonException) { }
        throw new InvalidOperationException(message);
    }
    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        await CheckAsync(response);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }
    public void Dispose() => http.Dispose();
}
