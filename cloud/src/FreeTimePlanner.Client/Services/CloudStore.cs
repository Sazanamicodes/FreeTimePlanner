using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.JSInterop;
namespace FreeTimePlanner.Client.Services;

public sealed class CloudStore(IConfiguration config, HttpClient http, IJSRuntime js, TimeProvider clock) : ICloudRecords, IAsyncDisposable
{
    private const string ExpiredMessage = "Your session expired after five minutes of inactivity. Please sign in again.";
    private readonly SemaphoreSlim authGate = new(1, 1);
    private BrowserAuthSession? auth;
    private IJSObjectReference? module;
    private DotNetObjectReference<CloudStore>? receiver;
    private bool initialized;
    private int epoch;
    private readonly AsyncLocal<string?> operationSession = new();
    public IDisposable BeginOperation()
    {
        var previous = operationSession.Value;
        operationSession.Value = auth?.ClientSessionId ?? "signed-out";
        return new OperationScope(this, previous);
    }
    private sealed class OperationScope(CloudStore owner, string? previous) : IDisposable
    {
        public void Dispose() => owner.operationSession.Value = previous;
    }
    private void CheckOperationSession()
    {
        if (operationSession.Value is { } expected && auth?.ClientSessionId != expected)
            throw new InvalidOperationException("Your sign-in changed. Please try again.");
    }
    public bool SignedIn => auth is not null;
    public string? Email => auth?.Email;
    public string? SessionMessage { get; private set; }
    public event Action? SessionChanged;

    public async Task InitializeAsync()
    {
        if (initialized) return;
        await authGate.WaitAsync();
        try
        {
            if (initialized) return;
            module = await js.InvokeAsync<IJSObjectReference>("import", "./session.js?v=1");
            receiver = DotNetObjectReference.Create(this);
            var restored = await module.InvokeAsync<BrowserSessionRestore>("initialize", receiver, config["Supabase:Url"]!);
            initialized = true;
            auth = restored.Auth;
            SessionMessage = restored.Expired ? ExpiredMessage : null;
            if (auth is not null && clock.GetUtcNow().ToUnixTimeMilliseconds() >= auth.RefreshAtUnixMs)
            {
                try { await RefreshTokenCoreAsync(); }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or JSException)
                { await ClearCoreAsync("Your sign-in could not be restored. Please sign in again."); }
            }
            SessionChanged?.Invoke();
        }
        finally { authGate.Release(); }
    }
    public async Task<string> SignUpAsync(string email, string password)
    {
        await InitializeAsync();
        await authGate.WaitAsync();
        try
        {
            var expected = ++epoch;
            using var response = await SendAsync(HttpMethod.Post, "auth/v1/signup", new { email, password }, false);
            var json = await ReadAsync(response);
            if (json.TryGetProperty("access_token", out var token) && token.ValueKind == JsonValueKind.String)
            {
                await SetSessionAsync(json, email, false, expected);
                return "Account created and signed in.";
            }
            return "Check your email to confirm your account, then sign in here.";
        }
        finally { authGate.Release(); }
    }
    public async Task SignInAsync(string email, string password)
    {
        await InitializeAsync();
        await authGate.WaitAsync();
        try
        {
            var expected = ++epoch;
            using var response = await SendAsync(HttpMethod.Post, "auth/v1/token?grant_type=password", new { email, password }, false);
            await SetSessionAsync(await ReadAsync(response), email, false, expected);
        }
        finally { authGate.Release(); }
    }
    public async Task SignOutAsync()
    {
        await InitializeAsync();
        var token = auth?.AccessToken;
        await ClearCoreAsync(null);
        if (token is not null) await RevokeAsync(token);
    }
    [JSInvokable]
    public async Task BrowserSessionExpired(string clientSessionId)
    {
        if (auth?.ClientSessionId != clientSessionId) return;
        var token = auth.AccessToken;
        await ClearCoreAsync(ExpiredMessage);
        await RevokeAsync(token);
    }
    private async Task ClearCoreAsync(string? message)
    {
        var id = auth?.ClientSessionId;
        epoch++;
        auth = null;
        SessionMessage = message;
        SessionChanged?.Invoke();
        if (module is not null) await module.InvokeVoidAsync("clear", id);
    }
    private async Task RevokeAsync(string token)
    {
        // Revoke this Supabase session only; don't sign out the user's other devices.
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "auth/v1/logout?scope=local");
            request.Headers.Add("apikey", config["Supabase:PublishableKey"]);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var response = await http.SendAsync(request, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { }
    }
    private async Task SetSessionAsync(JsonElement json, string email, bool preserveActivity, int expectedEpoch)
    {
        if (epoch != expectedEpoch) throw new InvalidOperationException(ExpiredMessage);
        var updated = new BrowserAuthSession
        {
            AccessToken = json.GetProperty("access_token").GetString()!, RefreshToken = json.GetProperty("refresh_token").GetString()!,
            Email = email, ClientSessionId = preserveActivity ? auth!.ClientSessionId : Guid.NewGuid().ToString("N"),
            RefreshAtUnixMs = clock.GetUtcNow().AddSeconds(Math.Max(0, json.GetProperty("expires_in").GetInt32() - 60)).ToUnixTimeMilliseconds()
        };
        var saved = await module!.InvokeAsync<bool>(preserveActivity ? "replaceTokens" : "start", updated);
        if (!saved || epoch != expectedEpoch)
        {
            await module!.InvokeVoidAsync("clear", updated.ClientSessionId);
            throw new InvalidOperationException(ExpiredMessage);
        }
        auth = updated; SessionMessage = null; SessionChanged?.Invoke();
    }
    private async Task RefreshTokenCoreAsync()
    {
        var current = auth ?? throw new InvalidOperationException("Sign in first.");
        var expected = epoch;
        using var response = await SendAsync(HttpMethod.Post, "auth/v1/token?grant_type=refresh_token", new { refresh_token = current.RefreshToken }, false);
        await SetSessionAsync(await ReadAsync(response), current.Email, true, expected);
    }
    private async Task RefreshAsync()
    {
        await InitializeAsync();
        await authGate.WaitAsync();
        try
        {
            CheckOperationSession();
            if (auth is null) throw new InvalidOperationException("Sign in first.");
            if (!await module!.InvokeAsync<bool>("isActive"))
            { await ClearCoreAsync(ExpiredMessage); throw new InvalidOperationException(ExpiredMessage); }
            var current = auth ?? throw new InvalidOperationException(ExpiredMessage);
            if (clock.GetUtcNow().ToUnixTimeMilliseconds() < current.RefreshAtUnixMs) return;
            try { await RefreshTokenCoreAsync(); }
            catch (Exception ex) when (ex is InvalidOperationException or JSException) { await ClearCoreAsync("Your session ended. Please sign in again."); throw; }
        }
        finally { authGate.Release(); }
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
        if (authenticated)
        {
            CheckOperationSession();
            var current = auth ?? throw new InvalidOperationException("Sign in first.");
            if (!await module!.InvokeAsync<bool>("isActive"))
            { await ClearCoreAsync(ExpiredMessage); throw new InvalidOperationException(ExpiredMessage); }
            CheckOperationSession();
            if (auth?.ClientSessionId != current.ClientSessionId) throw new InvalidOperationException(ExpiredMessage);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        }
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
    public async ValueTask DisposeAsync()
    {
        if (module is not null)
        {
            try { await module.InvokeVoidAsync("dispose"); await module.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
        receiver?.Dispose();
    }
}
