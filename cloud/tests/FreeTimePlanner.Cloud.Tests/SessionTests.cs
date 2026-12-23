using System.Net;
using System.Text;
using System.Text.Json;
using FreeTimePlanner.Client.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.JSInterop;
using Xunit;
namespace FreeTimePlanner.Cloud.Tests;

public sealed class SessionTests
{
    private readonly TestClock clock = new();
    private readonly AuthHttp backend = new();
    private readonly BrowserModule browser = new();
    private CloudStore Create() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
        ["Supabase:Url"]="https://example.supabase.co", ["Supabase:PublishableKey"]="sb_publishable_test" }).Build(),
        new HttpClient(backend) { BaseAddress = new("https://example.supabase.co/") }, new BrowserRuntime(browser), clock);
    [Fact] public async Task RefreshRestoresSavedSessionWithoutPasswordLogin()
    {
        await using var first = Create(); await first.SignInAsync("me@example.com", "not-stored");
        await using var second = Create(); await second.InitializeAsync();
        Assert.True(second.SignedIn); Assert.Equal("me@example.com",second.Email); Assert.Equal(1,backend.Logins);
    }
    [Fact] public async Task PasswordIsNotIncludedInPersistedSession()
    {
        await using var store=Create(); await store.SignInAsync("me@example.com","unique-secret-password");
        Assert.DoesNotContain("unique-secret-password",JsonSerializer.Serialize(browser.Saved)); Assert.Equal(1,browser.Starts);
    }
    [Fact] public async Task ExpiredRestoreDoesNotSignIn()
    {
        browser.ExpiredRestore=true;
        await using var store=Create(); await store.InitializeAsync();
        Assert.False(store.SignedIn); Assert.Contains("five minutes",store.SessionMessage); Assert.Equal(0,backend.Logins);
    }
    [Fact] public async Task SignOutClearsStorageAndRevokesOnlyThisSession()
    {
        await using var store=Create(); await store.SignInAsync("me@example.com","password"); await store.SignOutAsync();
        Assert.False(store.SignedIn); Assert.Null(browser.Saved); Assert.Equal("?scope=local",backend.LogoutQuery);
    }
    [Fact] public async Task BackgroundReadsDoNotRestartIdleSession()
    {
        await using var store=Create(); await store.SignInAsync("me@example.com","password");
        await store.LoadAsync<object>("activity"); await store.LoadAsync<object>("schedule");
        Assert.Equal(1,browser.Starts); Assert.Equal(0,browser.Rotations);
    }
    [Fact] public async Task ParallelRequestsRotateRefreshTokenOnlyOnce()
    {
        backend.TokenLifetime=120;
        await using var store=Create(); await store.SignInAsync("me@example.com","password"); clock.Advance(61);
        await Task.WhenAll(store.LoadAsync<object>("activity"),store.LoadAsync<object>("schedule"),store.LoadAsync<object>("decision"));
        Assert.Equal(1,backend.Refreshes); Assert.Equal(1,browser.Rotations); Assert.Equal(1,browser.Starts);
    }
    [Fact] public async Task IdleNotificationClearsSignInAndStoredCredentials()
    {
        await using var store=Create(); await store.SignInAsync("me@example.com","password");
        await store.BrowserSessionExpired(browser.Saved!.ClientSessionId);
        Assert.False(store.SignedIn); Assert.Null(browser.Saved); Assert.Contains("five minutes",store.SessionMessage);
    }
    [Fact] public async Task OldExpirationCallbackCannotSignOutNewLogin()
    {
        await using var store=Create(); await store.SignInAsync("first@example.com","password"); var old=browser.Saved!.ClientSessionId;
        await store.SignOutAsync(); await store.SignInAsync("second@example.com","password"); await store.BrowserSessionExpired(old);
        Assert.True(store.SignedIn); Assert.Equal("second@example.com",store.Email);
    }
    [Fact] public async Task ExpiredBrowserSessionBlocksDataRequests()
    {
        await using var store=Create(); await store.SignInAsync("me@example.com","password"); browser.Active=false;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>store.LoadAsync<object>("activity"));
        Assert.False(store.SignedIn); Assert.Equal(0,backend.Reads);
    }
    [Fact] public async Task InvalidRefreshTokenClearsStoredSession()
    {
        backend.TokenLifetime=120;
        await using var store=Create(); await store.SignInAsync("me@example.com","password"); clock.Advance(61); backend.RejectRefresh=true;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>store.LoadAsync<object>("activity"));
        Assert.False(store.SignedIn); Assert.Null(browser.Saved);
    }
    [Fact] public async Task StorageFailureCannotLeaveUserSignedInWithoutTimeout()
    {
        browser.RejectStorage=true;
        await using var store=Create(); await Assert.ThrowsAsync<JSException>(()=>store.SignInAsync("me@example.com","password"));
        Assert.False(store.SignedIn);
    }
    [Fact] public async Task InFlightRefreshCannotRestoreAnExpiredSession()
    {
        backend.TokenLifetime=120;
        await using var store=Create(); await store.SignInAsync("me@example.com","password"); var id=browser.Saved!.ClientSessionId;
        clock.Advance(61); backend.BlockRefresh=true; var pending=store.LoadAsync<object>("activity");
        await backend.RefreshStarted.Task; await store.BrowserSessionExpired(id); backend.ReleaseRefresh.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>pending);
        Assert.False(store.SignedIn); Assert.Null(browser.Saved);
    }
    [Fact] public async Task AnOldOperationCannotWriteIntoANewAccountsPlanner()
    {
        await using var store=Create(); await store.SignInAsync("first@example.com","password");
        var planner=new PlannerService(store,new GoalService(store));
        backend.BlockRead=true;
        var pending=planner.SaveScheduleAsync(new() { Title="Private event",Start=DateTime.Today.AddDays(1).AddHours(18),End=DateTime.Today.AddDays(1).AddHours(19) });
        await backend.ReadStarted.Task;
        await store.SignOutAsync(); await store.SignInAsync("second@example.com","password");
        backend.ReleaseRead.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(()=>pending);
        Assert.Equal(0,backend.Writes); Assert.Equal("second@example.com",store.Email);
    }
    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026,12,23,12,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>now;
        public void Advance(int seconds)=>now=now.AddSeconds(seconds);
    }
    private sealed class AuthHttp : HttpMessageHandler
    {
        public int Logins,Refreshes,Reads,Writes,TokenLifetime=3600;
        public bool RejectRefresh,BlockRefresh,BlockRead;
        public TaskCompletionSource ReadStarted=new(TaskCreationOptions.RunContinuationsAsynchronously),ReleaseRead=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? LogoutQuery;
        public TaskCompletionSource RefreshStarted=new(TaskCreationOptions.RunContinuationsAsynchronously),ReleaseRefresh=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.RequestUri!.AbsolutePath.EndsWith("/logout")) { LogoutQuery=request.RequestUri.Query; return Json("{}"); }
            if(request.RequestUri.AbsolutePath.Contains("/rest/")) {
                if(request.Method!=HttpMethod.Get){Writes++;return Json("[]");}
                Reads++;ReadStarted.TrySetResult();if(BlockRead)await ReleaseRead.Task;return Json("[]");
            }
            if(request.RequestUri.Query.Contains("refresh_token"))
            {
                Refreshes++; RefreshStarted.TrySetResult(); if(BlockRefresh) await ReleaseRefresh.Task;
                if(RejectRefresh) return Json("{\"message\":\"Invalid refresh token\"}",HttpStatusCode.BadRequest);
            }
            else Logins++;
            return Json(JsonSerializer.Serialize(new { access_token="test-access-"+(Logins+Refreshes),refresh_token="test-refresh-"+(Logins+Refreshes),expires_in=TokenLifetime }));
        }
        private static HttpResponseMessage Json(string body,HttpStatusCode status=HttpStatusCode.OK)=>new(status) { Content=new StringContent(body,Encoding.UTF8,"application/json") };
    }
    private sealed class BrowserRuntime(BrowserModule module) : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier,object?[]? args)=>ValueTask.FromResult((T)(object)module);
        public ValueTask<T> InvokeAsync<T>(string identifier,CancellationToken token,object?[]? args)=>InvokeAsync<T>(identifier,args);
    }
    private sealed class BrowserModule : IJSObjectReference
    {
        public BrowserAuthSession? Saved;
        public bool Active=true,ExpiredRestore,RejectStorage;
        public int Starts,Rotations;
        public ValueTask<T> InvokeAsync<T>(string identifier,object?[]? args)
        {
            object? result=null;
            switch(identifier)
            {
                case "initialize": result=new BrowserSessionRestore { Auth=ExpiredRestore ? null : Saved, Expired=ExpiredRestore };break;
                case "isActive":result=Active&&Saved is not null;break;
                case "start":
                    if(RejectStorage)throw new JSException("Storage blocked");
                    Saved=(BrowserAuthSession)args![0]!;Active=true;Starts++;result=true;break;
                case "replaceTokens":
                    result=Active&&Saved is not null;
                    if((bool)result){Saved=(BrowserAuthSession)args![0]!;Rotations++;}break;
                case "clear":
                    var expected=args?.FirstOrDefault() as string;
                    if(expected is null||Saved?.ClientSessionId==expected){Saved=null;Active=false;}break;
            }
            return ValueTask.FromResult(result is null ? default! : (T)result);
        }
        public ValueTask<T> InvokeAsync<T>(string identifier,CancellationToken token,object?[]? args)=>InvokeAsync<T>(identifier,args);
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }
}
