using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Outside;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JustGitNet.Tests;

public partial class WebhookTests(OutsideFixture app) : IClassFixture<OutsideFixture>, IAsyncLifetime
{
    private static readonly string Zero = new('0', 40);

    private User _user = null!;
    private Repository _repo = null!;
    private GitClient _git = null!;
    private WebClient _web = null!;
    private Receiver _receiver = null!;
    private string _work = "";

    private string Settings => $"/{_user.Username}/proje/settings";

    public async Task InitializeAsync()
    {
        _user = await app.AddUserAsync("w" + Guid.NewGuid().ToString("N")[..8]);
        _repo = await app.AddRepoAsync(_user, "proje");
        _git = new GitClient(app.BaseAddress, _user.Username, app.TokenOf(_user.Username));
        _web = await WebClient.LoggedInAsync(app, _user.Username);
        _receiver = await Receiver.StartAsync();
        _work = await _git.CloneAsync(_user.Username, "proje");
        await _git.CommitAsync(_work, "a.txt", "1", "ilk");
    }

    public async Task DisposeAsync()
    {
        _git.Dispose();
        _web.Dispose();
        await _receiver.DisposeAsync();
    }

    [GeneratedRegex("<code>([A-Za-z0-9]{40})</code>")]
    private static partial Regex SecretPattern();

    /// <summary>Returns the secret from the page.</summary>
    private async Task<string> AddAsync(string url)
    {
        var html = await WebClient.TextAsync(await _web.PostAsync(Settings, "AddWebhook", ("url", url)));
        var secret = SecretPattern().Match(html).Groups[1].Value;
        Assert.NotEmpty(secret);
        Assert.DoesNotContain(secret, await _web.GetTextAsync(Settings));
        return secret;
    }

    private Task<Webhook> HookAsync() => app.WithServiceAsync((AppDbContext db) => db.Webhooks.AsNoTracking().SingleAsync(h => h.RepositoryId == _repo.Id));

    private Task<Webhook> SentAsync() => Eventually.GetAsync(HookAsync, hook => hook.LastSentAt is not null);

    private async Task<JsonElement> NextAsync()
    {
        var message = await _receiver.NextAsync();
        Assert.Equal("push", message.Headers["X-GitHub-Event"]);
        return JsonDocument.Parse(message.Body).RootElement;
    }

    [Fact]
    public async Task Push_is_told_with_its_commits_and_a_valid_signature()
    {
        var secret = await AddAsync(_receiver.Url + "/hook?x=1");
        await _git.CommitAsync(_work, "ş.txt", "2", "ikinci: <b>\n\nuzun açıklama");

        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");

        var message = await _receiver.NextAsync();
        Assert.Equal("/hook", message.Path);
        Assert.Equal("push", message.Headers["X-GitHub-Event"]);
        Assert.True(Guid.TryParse(message.Headers["X-GitHub-Delivery"], out _));
        Assert.StartsWith("application/json", message.Headers.ContentType);
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(message.Body)));
        Assert.Equal("sha256=" + signature, message.Headers["X-Hub-Signature-256"]);

        var json = JsonDocument.Parse(message.Body).RootElement;
        var head = await _git.DoAsync(_work, "rev-parse", "HEAD");
        var url = $"{app.BaseAddress}{_user.Username}/proje";
        Assert.Equal("refs/heads/main", json.GetProperty("ref").GetString());
        Assert.Equal(Zero, json.GetProperty("before").GetString());
        Assert.Equal(head, json.GetProperty("after").GetString());
        Assert.True(json.GetProperty("created").GetBoolean());
        Assert.False(json.GetProperty("deleted").GetBoolean());
        Assert.False(json.GetProperty("forced").GetBoolean());
        Assert.Equal(_user.Username, json.GetProperty("pusher").GetProperty("name").GetString());
        Assert.Equal($"{_user.Username}/proje", json.GetProperty("repository").GetProperty("full_name").GetString());
        Assert.Equal(url + ".git", json.GetProperty("repository").GetProperty("clone_url").GetString());
        Assert.Equal("main", json.GetProperty("repository").GetProperty("default_branch").GetString());
        var commits = json.GetProperty("commits").EnumerateArray().ToList();
        Assert.Equal(["ilk", "ikinci: <b>\n\nuzun açıklama"], commits.Select(c => c.GetProperty("message").GetString()));
        Assert.Equal($"{url}/commit/{head}", commits[1].GetProperty("url").GetString());
        Assert.Equal(head, json.GetProperty("head_commit").GetProperty("id").GetString());

        Assert.Equal((200, null), ((await SentAsync()) is var hook ? (hook.LastStatus, hook.LastError) : default));
        Assert.Contains("yanıt 200", await _web.GetTextAsync(Settings));
    }

    [Fact]
    public async Task Every_kind_of_change_is_told_and_a_refused_one_is_not()
    {
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        await AddAsync(_receiver.Url);
        var first = await _git.DoAsync(_work, "rev-parse", "HEAD");

        await _git.DoAsync(_work, "commit", "--amend", "--quiet", "-m", "başka");
        Assert.NotEqual(0, (await _git.RunAsync(_work, "push", "origin", "main")).ExitCode);
        await _git.DoAsync(_work, "push", "--quiet", "--force", "origin", "main");
        var forced = await NextAsync();
        Assert.True(forced.GetProperty("forced").GetBoolean());
        Assert.Equal(first, forced.GetProperty("before").GetString());
        Assert.Single(forced.GetProperty("commits").EnumerateArray());

        await _git.DoAsync(_work, "push", "--quiet", "origin", "main:dev");
        Assert.Empty((await NextAsync()).GetProperty("commits").EnumerateArray());

        await _git.DoAsync(_work, "push", "--quiet", "origin", ":dev", "HEAD:refs/tags/v1");
        var both = new[] { await NextAsync(), await NextAsync() }.ToDictionary(m => m.GetProperty("ref").GetString()!);
        Assert.True(both["refs/heads/dev"].GetProperty("deleted").GetBoolean());
        Assert.Equal(Zero, both["refs/heads/dev"].GetProperty("after").GetString());
        Assert.Equal(JsonValueKind.Null, both["refs/heads/dev"].GetProperty("head_commit").ValueKind);
        Assert.True(both["refs/tags/v1"].GetProperty("created").GetBoolean());

        // Undoing on the page is a push too.
        var id = await app.WithServiceAsync((AppDbContext db) =>
            db.PushedRefs.Where(r => r.Push.RepositoryId == _repo.Id && r.Change == RefChange.Rewritten).Select(r => r.Id).SingleAsync());
        await _web.PostAsync($"/{_user.Username}/proje/pushes", "Undo", ("id", $"{id}"));
        Assert.Equal(first, (await NextAsync()).GetProperty("after").GetString());
        Assert.Empty(_receiver.Messages);
    }

    [Fact]
    public async Task What_happened_before_a_webhook_was_added_is_not_told()
    {
        // The server is busy, so the push waits in the queue until the webhook is there.
        var free = new TaskCompletionSource();
        app.Services.GetRequiredService<JobQueue>().Add($"push:{_repo.Id}", async (_, _) =>
        {
            await free.Task;
            return null;
        });
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        await AddAsync(_receiver.Url);
        free.SetResult();
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main:dev");
        Assert.Equal("refs/heads/dev", (await NextAsync()).GetProperty("ref").GetString());
    }

    [Fact]
    public async Task Failing_receiver_gets_new_attempts_in_order()
    {
        await AddAsync(_receiver.Url);
        _receiver.Answer = (number, context) =>
        {
            context.Response.StatusCode = number < 3 ? 503 : 204;
            return Task.CompletedTask;
        };

        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main:dev");

        var messages = new[] { await _receiver.NextAsync(), await _receiver.NextAsync(), await _receiver.NextAsync(), await _receiver.NextAsync() };
        Assert.Single(messages.Take(3).Select(m => m.Headers["X-GitHub-Delivery"].ToString()).Distinct());
        Assert.Contains("refs/heads/dev", messages[3].Body);
        await Eventually.GetAsync(HookAsync, hook => hook is { LastStatus: 204, LastError: null });
    }

    [Theory]
    [InlineData(404, "Karşı taraf 404 yanıtı verdi.")]
    [InlineData(302, "Adres başka yere yönlendiriyor (302). Son adresi yazın.")]
    public async Task Clear_refusal_is_shown_and_not_repeated(int status, string message)
    {
        await AddAsync(_receiver.Url);
        _receiver.Answer = (_, context) =>
        {
            context.Response.StatusCode = status;
            context.Response.Headers.Location = "/baska";
            return Task.CompletedTask;
        };

        var id = (await HookAsync()).Id;
        Assert.Equal(HttpStatusCode.Redirect, (await _web.PostAsync(Settings, "TryWebhook", ("webhookId", $"{id}"))).StatusCode);

        Assert.Equal("ping", (await _receiver.NextAsync()).Headers["X-GitHub-Event"]);
        Assert.Equal((status, message), ((await SentAsync()) is var hook ? (hook.LastStatus!.Value, hook.LastError!) : default));
        Assert.Contains(message, await _web.GetTextAsync(Settings));
        await Task.Delay(200);
        Assert.Empty(_receiver.Messages);
    }

    [Fact]
    public async Task Receiver_that_cannot_be_reached_does_not_stop_a_push()
    {
        var url = _receiver.Url;
        await _receiver.DisposeAsync();
        await AddAsync(url);

        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");

        Assert.Equal("Karşı tarafa bağlanılamadı.", (await SentAsync()).LastError);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ci.example.com/hook")]
    [InlineData("ftp://ci.example.com")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://ali:parola@ci.example.com")]
    [InlineData("javascript:alert(1)")]
    public async Task Bad_address_is_refused(string url)
    {
        var html = await WebClient.TextAsync(await _web.PostAsync(Settings, "AddWebhook", ("url", url)));

        Assert.Contains("class=\"message error\"", html);
        Assert.False(await app.WithServiceAsync((AppDbContext db) => db.Webhooks.AnyAsync(h => h.RepositoryId == _repo.Id)));
    }

    [Fact]
    public async Task Only_owner_and_admin_manage_them_and_only_in_their_repository()
    {
        await AddAsync(_receiver.Url);
        var id = $"{(await HookAsync()).Id}";
        var writer = await app.AddUserAsync("y" + Guid.NewGuid().ToString("N")[..8]);
        await app.GrantAsync(_repo, writer, AccessLevel.Write);
        await app.AddRepoAsync(writer, "baska");
        using var web = await WebClient.LoggedInAsync(app, writer.Username);

        Assert.Equal(HttpStatusCode.Forbidden, (await web.PostAsync(Settings, "AddWebhook", ("url", _receiver.Url))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await web.PostAsync(Settings, "RemoveWebhook", ("webhookId", id))).StatusCode);
        var own = $"/{writer.Username}/baska/settings";
        Assert.Equal(HttpStatusCode.NotFound, (await web.PostAsync(own, "TryWebhook", ("webhookId", id))).StatusCode);
        await web.PostAsync(own, "RemoveWebhook", ("webhookId", id));
        Assert.Equal(id, $"{(await HookAsync()).Id}");

        await _web.PostAsync(Settings, "RemoveWebhook", ("webhookId", id));
        await _git.DoAsync(_work, "push", "--quiet", "origin", "main");
        Assert.False(await app.WithServiceAsync((AppDbContext db) => db.Webhooks.AnyAsync(h => h.RepositoryId == _repo.Id)));
        Assert.Empty(_receiver.Messages);
    }

    [Fact]
    public async Task Addresses_are_only_read_by_who_may_change_them()
    {
        await app.WithServiceAsync((WebhookService hooks) => hooks.AddAsync(_user, _repo.Id, "https://ci.example.com/gizli"));
        var writer = await app.AddUserAsync("adresokur" + _repo.Id);
        await app.GrantAsync(_repo, writer, AccessLevel.Write);

        Assert.Equal("https://ci.example.com/gizli", Assert.Single(await app.WithServiceAsync((WebhookService hooks) => hooks.ListAsync(_user, _repo.Id))).Url);
        Assert.Empty(await app.WithServiceAsync((WebhookService hooks) => hooks.ListAsync(writer, _repo.Id)));
    }

    [Fact]
    public async Task Number_of_webhooks_is_limited()
    {
        var results = new List<OpStatus>();
        for (var i = 0; i <= WebhookService.MaxPerRepo; i++)
        {
            results.Add((await app.WithServiceAsync((WebhookService hooks) => hooks.AddAsync(_user, _repo.Id, "https://ci.example.com"))).Result.Status);
        }

        Assert.Equal(OpStatus.Invalid, results[^1]);
        Assert.All(results.SkipLast(1), status => Assert.Equal(OpStatus.Ok, status));
    }
}

public class OutsideGuardTests(AppFixture app) : IClassFixture<AppFixture>
{
    private OutsideGuard Guard => app.Services.GetRequiredService<OutsideGuard>();

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.20.0.5")]
    [InlineData("192.168.20.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.100.1.1")]
    [InlineData("0.0.0.0")]
    [InlineData("255.255.255.255")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("64:ff9b::7f00:1")]
    [InlineData("2002:7f00:1::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    public async Task Private_places_are_closed(string address)
    {
        var error = await Assert.ThrowsAsync<OutsideException>(() => Guard.ResolveAsync("https", address));
        Assert.Contains("özel bir ağda", error.Message);
    }

    [Fact]
    public async Task Public_places_are_open_over_https()
    {
        Assert.Equal(IPAddress.Parse("8.8.8.8"), await Guard.ResolveAsync("https", "8.8.8.8"));
        Assert.Equal(IPAddress.Parse("2606:4700::1111"), await Guard.ResolveAsync("https", "2606:4700::1111"));
        Assert.Contains("https://", (await Assert.ThrowsAsync<OutsideException>(() => Guard.ResolveAsync("http", "8.8.8.8"))).Message);
    }

    [Theory]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://localhost")]
    [InlineData("http://2130706433")]
    [InlineData("http://[::ffff:127.0.0.1]")]
    public async Task Request_never_leaves_for_a_closed_place(string url)
    {
        await using var receiver = await Receiver.StartAsync();
        using var client = new HttpClient(Guard.CreateHandler());

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url + ":" + new Uri(receiver.Url).Port));

        Assert.IsType<OutsideException>(error.InnerException);
        Assert.Empty(receiver.Messages);
    }
}
