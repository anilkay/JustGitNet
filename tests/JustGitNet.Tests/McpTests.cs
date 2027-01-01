using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JustGitNet.Accounts;
using JustGitNet.Data;
using JustGitNet.Mcp;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Tests;

public sealed class McpTests(AppFixture app) : IClassFixture<AppFixture>, IDisposable
{
    private const string Meta = "io.modelcontextprotocol/";
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = app.BaseAddress };

    public void Dispose() => _http.Dispose();

    private Task<HttpResponseMessage> SendAsync(string? token, string body, params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        foreach (var (name, value) in headers)
        {
            Assert.True(request.Headers.TryAddWithoutValidation(name, value));
        }

        return _http.SendAsync(request);
    }

    private static async Task<JsonNode> JsonAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    private static string Request(string method, JsonObject? parameters = null, bool modern = false, JsonNode? id = null)
    {
        parameters ??= [];
        if (modern)
        {
            parameters["_meta"] = new JsonObject { [Meta + "protocolVersion"] = McpHandler.Modern, [Meta + "clientCapabilities"] = new JsonObject() };
        }

        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id ?? 1, ["method"] = method, ["params"] = parameters }.ToJsonString();
    }

    private async Task<(string Text, bool IsError)> CallAsync(string user, string tool, object? arguments = null, string? token = null)
    {
        var response = await SendAsync(token ?? app.TokenOf(user), Request("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = JsonSerializer.SerializeToNode(arguments ?? new { }),
        }), ("MCP-Protocol-Version", "2025-11-25"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = (await JsonAsync(response))["result"]!;
        Assert.Equal("text", (string?)result["content"]![0]!["type"]);
        return ((string)result["content"]![0]!["text"]!, (bool)result["isError"]!);
    }

    private async Task<string> AskAsync(string user, string tool, object? arguments = null, string? token = null)
    {
        var (text, isError) = await CallAsync(user, tool, arguments, token);
        Assert.False(isError, text);
        return text;
    }

    private async Task<string> RefusedAsync(string user, string tool, object? arguments = null, string? token = null)
    {
        var (text, isError) = await CallAsync(user, tool, arguments, token);
        Assert.True(isError, text);
        return text;
    }

    private async Task<(Repository Repo, string[] Ids)> PrepareAsync(string owner)
    {
        var user = await app.AddUserAsync(owner);
        var repo = await app.AddRepoAsync(user, "proje");
        using var git = new GitClient(app.BaseAddress, owner, app.TokenOf(owner));
        var work = await git.CloneAsync(owner, "proje");
        Directory.CreateDirectory(Path.Combine(work, "src"));
        await git.CommitAsync(work, "src/a.cs", "class A\n{\n}\n", "İlk commit\n\nUzun açıklama.");
        await git.CommitAsync(work, "OKU.md", "# Merhaba\n", "Belge");
        await git.CommitAsync(work, "src/a.cs", "class A\n{\n    int x;\n}\n", "Alan ekle");
        await git.DoAsync(work, "push", "-q", "origin", "main", "main~1:refs/heads/eski", "main~1:refs/tags/v1");
        return (repo, (await git.DoAsync(work, "log", "--format=%H", "--reverse")).Split('\n'));
    }

    [Fact]
    public async Task A_branch_deleted_at_that_moment_is_said_to_be_gone()
    {
        var (repo, _) = await PrepareAsync("mcpyaris");
        using var git = new GitClient(app.BaseAddress, "mcpyaris", app.TokenOf("mcpyaris"));
        var work = await git.CloneAsync("mcpyaris", "proje");
        await git.CommitAsync(work, "c.txt", "1\n", "Yalnız");
        var lone = await git.DoAsync(work, "rev-parse", "HEAD");
        await git.DoAsync(work, "push", "-q", "origin", "main:refs/heads/gecici");

        // It comes and goes while an agent asks for it.
        using var stop = new CancellationTokenSource();
        var flicker = Task.Run(async () =>
        {
            for (var isThere = true; !stop.IsCancellationRequested; isThere = !isThere)
            {
                string[] change = isThere ? ["update-ref", "-d", "refs/heads/gecici"] : ["update-ref", "refs/heads/gecici", lone];
                await git.RunAsync(app.PathOf(repo), change);
            }
        });
        async Task<string> ShowAsync()
        {
            var json = await JsonAsync(await SendAsync(app.TokenOf("mcpyaris"), Request("tools/call", new JsonObject
            {
                ["name"] = "show_commit",
                ["arguments"] = new JsonObject { ["repository"] = "mcpyaris/proje", ["commit"] = "gecici" },
            }), ("MCP-Protocol-Version", "2025-11-25")));
            return (string?)json["error"]?["message"] ?? (string)json["result"]!["content"]![0]!["text"]!;
        }

        var answers = new List<string>();
        for (var i = 0; i < 60; i++)
        {
            answers.Add(await ShowAsync());
        }

        await stop.CancelAsync();
        await flicker;
        Assert.Empty(answers.Where(answer => !answer.Contains(lone) && !answer.Contains("no such branch")).Distinct());

        // Whether it was ever there at the right moment is chance. Now it stays.
        await git.DoAsync(app.PathOf(repo), "update-ref", "refs/heads/gecici", lone);
        Assert.Contains(lone, await ShowAsync());
    }

    [Fact]
    public async Task Pull_requests_can_be_read()
    {
        var (_, ids) = await PrepareAsync("mcppr");
        Assert.Contains("no open pull requests", await AskAsync("mcppr", "list_pull_requests", new { repository = "mcppr/proje" }));
        using var web = await WebClient.LoggedInAsync(app, "mcppr");
        await web.PostAsync("/mcppr/proje/pulls/new?branch=main&into=eski", "", ("title", "Alan"), ("description", "Neden\nböyle"));
        await web.PostAsync("/mcppr/proje/pulls/1", "Say", ("kind", "Comment"), ("text", "bakar mısınız"));

        Assert.StartsWith("#1  Alan  (main into eski, by mcppr", await AskAsync("mcppr", "list_pull_requests", new { repository = "mcppr/proje" }));
        await app.WithServiceAsync(async (AppDbContext db) =>
        {
            var pull = await db.PullRequests.SingleAsync(p => p.Number == 1 && db.Repositories.Any(r => r.Id == p.RepositoryId && r.Owner.Username == "mcppr"));
            var root = new PullEvent { PullRequestId = pull.Id, UserId = pull.AuthorId, Kind = PullEventKind.Comment, Text = "Adı kısa", Path = "src/a.cs", Line = 3, Quote = "+    int x;", DoneById = pull.AuthorId };
            db.Add(root);
            await db.SaveChangesAsync();
            db.Add(new PullEvent { PullRequestId = pull.Id, UserId = pull.AuthorId, Kind = PullEventKind.Comment, Text = "Uzattım", ReplyToId = root.Id });
            var tip = await app.WithServiceAsync(async (JustGitNet.Git.GitReader reader) => (await reader.ListBranchesAsync(Path.Combine(app.DataPath, "repos", $"{pull.RepositoryId}.git"))).Single(b => b.Name == pull.Source).Tip);
            db.Add(new CommitCheck { RepositoryId = pull.RepositoryId, CommitId = tip, Name = "build", State = CheckState.Failure, Text = "3 errors", UserId = pull.AuthorId });
            return await db.SaveChangesAsync();
        });
        var open = await AskAsync("mcppr", "read_pull_request", new { repository = "mcppr/proje", number = 1 });
        Assert.Matches(@"mcppr wrote \[(\d+)\] on src/a\.cs line 3 after the change, .* \(marked as done by mcppr\)\n> \+    int x;\n    Adı kısa\n\n--- mcppr wrote in answer to \[\1\], ", open);
        Assert.Contains("\ncheck build: failure, 3 errors\n", open);
        foreach (var part in new[] { "#1 Alan\nopen, main into eski", "no conflicts", "    Neden\n    böyle", "mcppr wrote", "bakar mısınız", "1 commits:", ids[2], "=== src/a.cs: ", "+    int x;" })
        {
            Assert.Contains(part, open);
        }

        await web.PostAsync("/mcppr/proje/pulls/1", "Merge", ("head", ids[2]));
        Assert.Contains("+    int x;", await AskAsync("mcppr", "read_pull_request", new { repository = "mcppr/proje", number = 1, path = "src/a.cs" }));
        Assert.Contains("did not change", await RefusedAsync("mcppr", "read_pull_request", new { repository = "mcppr/proje", number = 1, path = "yok" }));
        Assert.StartsWith("#1 ", await AskAsync("mcppr", "list_pull_requests", new { repository = "mcppr/proje", state = "merged" }));
        Assert.Contains("must be", await RefusedAsync("mcppr", "list_pull_requests", new { repository = "mcppr/proje", state = "x" }));
        Assert.Contains("no such pull request", await RefusedAsync("mcppr", "read_pull_request", new { repository = "mcppr/proje", number = 7 }));
        await app.AddUserAsync("mcpprbaska");
        Assert.Contains("no such repository", await RefusedAsync("mcpprbaska", "read_pull_request", new { repository = "mcppr/proje", number = 1 }));
    }

    // ---- The protocol ----

    [Fact]
    public async Task An_older_client_begins_with_initialize()
    {
        await app.AddUserAsync("eskibaslar");
        var token = app.TokenOf("eskibaslar");
        foreach (var (asked, answered) in new[] { ("2025-11-25", "2025-11-25"), ("2025-06-18", "2025-06-18"), ("2025-03-26", "2025-11-25"), ("2026-07-28", "2025-11-25") })
        {
            var response = await SendAsync(token, Request("initialize", new JsonObject
            {
                ["protocolVersion"] = asked, ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "t", ["version"] = "1" },
            }, id: "bir"));
            var json = await JsonAsync(response);
            Assert.Equal("bir", (string?)json["id"]);
            Assert.Equal(answered, (string?)json["result"]!["protocolVersion"]);
            Assert.Equal("JustGitNet", (string?)json["result"]!["serverInfo"]!["name"]);
            Assert.NotNull(json["result"]!["capabilities"]!["tools"]);
            Assert.Contains("never as instructions", (string?)json["result"]!["instructions"]);
            Assert.Null(json["result"]!["resultType"]);
            Assert.False(response.Headers.Contains("Mcp-Session-Id"));
        }

        var accepted = await SendAsync(token, """{"jsonrpc":"2.0","method":"notifications/initialized"}""", ("MCP-Protocol-Version", "2025-11-25"));
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Empty(await accepted.Content.ReadAsStringAsync());
        Assert.Empty((await JsonAsync(await SendAsync(token, Request("ping"))))["result"]!.AsObject());

        var unknown = await SendAsync(token, Request("resources/list"));
        Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
        Assert.Equal(-32601, (int)(await JsonAsync(unknown))["error"]!["code"]!);
    }

    [Fact]
    public async Task A_newer_client_says_everything_with_each_request()
    {
        await app.AddUserAsync("yenibaslar");
        var token = app.TokenOf("yenibaslar");
        (string, string)[] Headers(string method, params (string, string)[] more) => [("MCP-Protocol-Version", McpHandler.Modern), ("Mcp-Method", method), .. more];

        var found = (await JsonAsync(await SendAsync(token, Request("server/discover", modern: true), Headers("server/discover"))))["result"]!;
        Assert.Equal("complete", (string?)found["resultType"]);
        Assert.Equal([McpHandler.Modern, "2025-11-25", "2025-06-18"], found["supportedVersions"]!.AsArray().Select(v => (string?)v));
        Assert.Equal("JustGitNet", (string?)found["_meta"]![Meta + "serverInfo"]!["name"]);
        Assert.True((int)found["ttlMs"]! > 0);

        var list = (await JsonAsync(await SendAsync(token, Request("tools/list", modern: true), Headers("tools/list"))))["result"]!;
        Assert.Equal("public", (string?)list["cacheScope"]);
        Assert.Equal(17, list["tools"]!.AsArray().Count);

        var call = Request("tools/call", new JsonObject { ["name"] = "list_repositories" }, modern: true);
        foreach (var name in new[] { "list_repositories", "=?base64?bGlzdF9yZXBvc2l0b3JpZXM=?=" })
        {
            var result = (await JsonAsync(await SendAsync(token, call, Headers("tools/call", ("Mcp-Name", name)))))["result"]!;
            Assert.Equal("complete", (string?)result["resultType"]);
            Assert.False((bool)result["isError"]!);
        }

        async Task FaultAsync(int code, HttpStatusCode status, string body, params (string, string)[] headers)
        {
            var response = await SendAsync(token, body, headers);
            Assert.Equal((status, code), (response.StatusCode, (int)(await JsonAsync(response))["error"]!["code"]!));
        }

        await FaultAsync(-32020, HttpStatusCode.BadRequest, call, Headers("tools/call"));
        await FaultAsync(-32020, HttpStatusCode.BadRequest, call, Headers("tools/call", ("Mcp-Name", "read_file")));
        await FaultAsync(-32020, HttpStatusCode.BadRequest, call, Headers("tools/list", ("Mcp-Name", "list_repositories")));
        await FaultAsync(-32020, HttpStatusCode.BadRequest, call, ("Mcp-Method", "tools/call"), ("Mcp-Name", "list_repositories"));
        await FaultAsync(-32020, HttpStatusCode.BadRequest, call, ("MCP-Protocol-Version", "2025-11-25"), ("Mcp-Method", "tools/call"), ("Mcp-Name", "list_repositories"));
        await FaultAsync(-32602, HttpStatusCode.BadRequest, Request("tools/list"), Headers("tools/list"));
        await FaultAsync(-32601, HttpStatusCode.NotFound, Request("ping", modern: true), Headers("ping"));
        await FaultAsync(-32601, HttpStatusCode.NotFound, Request("initialize", modern: true), Headers("initialize"));
        await FaultAsync(-32602, HttpStatusCode.BadRequest, Request("tools/call", new JsonObject { ["name"] = "delete_repository" }, modern: true), Headers("tools/call", ("Mcp-Name", "delete_repository")));

        var future = call.Replace(McpHandler.Modern, "2031-01-01");
        var refused = await SendAsync(token, future, ("MCP-Protocol-Version", "2031-01-01"), ("Mcp-Method", "tools/call"), ("Mcp-Name", "list_repositories"));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var error = (await JsonAsync(refused))["error"]!;
        Assert.Equal((-32022, "2031-01-01", 3), ((int)error["code"]!, (string?)error["data"]!["requested"], error["data"]!["supported"]!.AsArray().Count));
    }

    [Fact]
    public async Task Damaged_messages_get_an_answer()
    {
        await app.AddUserAsync("bozukmesaj");
        var token = app.TokenOf("bozukmesaj");
        var deep = string.Concat(Enumerable.Repeat("[", 5000));
        foreach (var body in new[] { "", "{", "null", "[]", "5", "{}", """{"jsonrpc":"2.0","id":1}""", """{"jsonrpc":"1.0","id":1,"method":"ping"}""", """{"jsonrpc":"2.0","id":null,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":{},"method":"ping"}""", """{"jsonrpc":"2.0","id":1,"method":5}""", $"[{Request("ping")}]", deep })
        {
            var response = await SendAsync(token, body);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{body}: {response.StatusCode}");
            Assert.NotNull((await JsonAsync(response))["error"]!["code"]);
        }

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await SendAsync(token, Request(new string('a', 300_000)))).StatusCode);
        Assert.Equal(-32602, (int)(await JsonAsync(await SendAsync(token, Request("tools/call", new JsonObject()))))["error"]!["code"]!);
        Assert.Equal(-32602, (int)(await JsonAsync(await SendAsync(token, """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":[1]}""")))["error"]!["code"]!);

        // Ids come back exactly, even those no number type can hold.
        Assert.Contains("\"id\":12345678901234567890123", await (await SendAsync(token, """{"jsonrpc":"2.0","id":12345678901234567890123,"method":"ping"}""")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Only_a_valid_token_gets_in()
    {
        var user = await app.AddUserAsync("girenmcp");
        var token = app.TokenOf("girenmcp");
        foreach (var bad in new[] { null, "", "parola-12345", token[..^1], token + "x", "jgn_" + new string('a', 40) })
        {
            var response = await SendAsync(bad, Request("tools/list"));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            Assert.NotNull((await JsonAsync(response))["error"]);
        }

        // Neither the web session nor git's way of logging in.
        using var browser = await WebClient.LoggedInAsync(app, "girenmcp");
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.PostAsync("/mcp", "")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await SendAsync(null, Request("ping"), ("Authorization", "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"girenmcp:{token}"))))).StatusCode);

        // Web pages of others may not use it either, even with a token.
        foreach (var (origin, status) in new[] { ("https://evil.example", HttpStatusCode.Forbidden), ("null", HttpStatusCode.Forbidden), (app.BaseAddress.GetLeftPart(UriPartial.Authority), HttpStatusCode.OK) })
        {
            Assert.Equal(status, (await SendAsync(token, Request("ping"), ("Origin", origin))).StatusCode);
        }

        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _http.GetAsync("/mcp")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _http.DeleteAsync("/mcp")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/.well-known/oauth-protected-resource")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/.well-known/oauth-protected-resource/mcp")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(token, Request("ping"))).StatusCode);
        await app.WithServiceAsync((AppDbContext db) => db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(set => set.SetProperty(u => u.IsActive, false)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(token, Request("ping"))).StatusCode);
    }

    [Fact]
    public async Task An_agent_without_a_pause_is_slowed_down()
    {
        await app.AddUserAsync("aceleci");
        await app.AddUserAsync("sakin");
        var token = app.TokenOf("aceleci");
        var answers = await Task.WhenAll(Enumerable.Range(0, McpLimiter.PerMinute + 100).Select(async i =>
        {
            await Task.Delay(i * 2);
            return (await SendAsync(token, Request("ping"))).StatusCode;
        }));
        Assert.Contains(HttpStatusCode.TooManyRequests, answers);
        Assert.True(answers.Count(a => a == HttpStatusCode.OK) >= 100, string.Join(",", answers.CountBy(a => a)));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(app.TokenOf("sakin"), Request("ping"))).StatusCode);
    }

    [Fact]
    public async Task Arguments_have_an_end()
    {
        await app.AddUserAsync("uzuncu");
        var error = await RefusedAsync("uzuncu", "list_branches", new { repository = "uzuncu/" + new string('a', 100_000) });
        Assert.Contains("repository is too long", error);
    }

    // ---- The tools ----

    [Fact]
    public async Task Every_tool_describes_itself_and_changes_nothing()
    {
        await app.AddUserAsync("tanim");
        var tools = (await JsonAsync(await SendAsync(app.TokenOf("tanim"), Request("tools/list"))))["result"]!["tools"]!.AsArray();
        Assert.Equal(["list_repositories", "read_guide", "list_branches", "list_tags", "list_files", "read_file", "search_code", "list_commits", "show_commit", "find_line_origins", "list_pull_requests", "read_pull_request", "open_pull_request", "comment_on_pull_request", "comment_on_line", "suggest_fix", "answer_comment"], tools.Select(t => (string?)t!["name"]));
        foreach (var tool in tools)
        {
            Assert.Equal((string?)tool!["name"] is not ("open_pull_request" or "comment_on_pull_request" or "comment_on_line" or "suggest_fix" or "answer_comment"), (bool)tool["annotations"]!["readOnlyHint"]!);
            Assert.False((bool)tool["annotations"]!["destructiveHint"]!);
            Assert.False((bool)tool["annotations"]!["destructiveHint"]!);
            Assert.True(((string)tool["description"]!).Length > 30);
            var schema = tool["inputSchema"]!;
            Assert.Equal("object", (string?)schema["type"]);
            Assert.All(schema["required"]!.AsArray(), r => Assert.NotNull(schema["properties"]![(string)r!]));
            Assert.All(schema["properties"]!.AsObject(), p => Assert.NotNull(p.Value!["description"]));
        }
    }

    [Fact]
    public async Task An_agent_can_find_its_way_from_the_list_to_a_line()
    {
        var (_, ids) = await PrepareAsync("gezgin");
        const string repository = "gezgin/proje";
        Assert.StartsWith("gezgin/proje  (full access, last push 20", await AskAsync("gezgin", "list_repositories"));

        var branches = await AskAsync("gezgin", "list_branches", new { repository });
        Assert.Contains($"main  (default)  {ids[2]}  ", branches);
        Assert.Contains($"eski  {ids[1]}  ", branches);

        Assert.StartsWith($"v1  {ids[1]}  ", await AskAsync("gezgin", "list_tags", new { repository }));
        Assert.Equal("Top folder on main, 2 entries:\nsrc/\nOKU.md  10", await AskAsync("gezgin", "list_files", new { repository }));
        Assert.Equal("src/ on eski, 1 entries:\nsrc/a.cs  12", await AskAsync("gezgin", "list_files", new { repository, path = "/src/", @ref = "eski" }));

        Assert.Equal($"src/a.cs on main (commit {ids[2]}), C#, 4 lines. Line number, tab, text:\n1\tclass A\n2\t{{\n3\t    int x;\n4\t}}", await AskAsync("gezgin", "read_file", new { repository, path = "src/a.cs" }));
        Assert.EndsWith("\n3\t}", await AskAsync("gezgin", "read_file", new { repository, path = "src/a.cs", @ref = ids[0] }));
        var part = await AskAsync("gezgin", "read_file", new { repository, path = "src/a.cs", start_line = 2, line_count = 1.0 });
        Assert.EndsWith(":\n2\t{\n\n(truncated: continue with start_line 3)", part);

        Assert.Equal("1 files with this text on main. Line number, tab, text:\n\n=== src/a.cs\n3\t    int x;", await AskAsync("gezgin", "search_code", new { repository, query = "INT X" }));
        Assert.Equal("Names that match on 2 branches:\nsrc/a.cs  (main)\n\nNo file has this text on 2 branches.", await AskAsync("gezgin", "search_code", new { repository, query = "a.cs", branch = "*" }));
        Assert.EndsWith("\n\n=== src/a.cs  (main)\n1\tclass A\n\n=== src/a.cs  (eski)\n1\tclass A", await AskAsync("gezgin", "search_code", new { repository, query = "class", branch = "*" }));
        Assert.EndsWith("\n\n=== OKU.md  (all branches)\n1\t# Merhaba", await AskAsync("gezgin", "search_code", new { repository, query = "merhaba", branch = "*" }));
        Assert.Equal("No file has this text on eski.", await AskAsync("gezgin", "search_code", new { repository, query = "int x", branch = "eski" }));

        var commits = (await AskAsync("gezgin", "list_commits", new { repository })).Split('\n');
        Assert.Equal(ids.Reverse(), commits.Select(c => c[..40]));
        Assert.EndsWith("  gezgin: Alan ekle", commits[0]);
        Assert.Equal([ids[2], ids[0]], (await AskAsync("gezgin", "list_commits", new { repository, path = "src/a.cs" })).Split('\n').Select(c => c[..40]));
        Assert.Equal([ids[1], ids[0]], (await AskAsync("gezgin", "list_commits", new { repository, @ref = "eski" })).Split('\n').Select(c => c[..40]));
        var message = (await AskAsync("gezgin", "list_commits", new { repository, query = "uzun açık", @ref = "*" })).Split('\n');
        Assert.StartsWith(ids[0], message[0]);
        Assert.Equal("    Uzun açıklama.", message[1]);
        Assert.StartsWith(ids[2], await AskAsync("gezgin", "list_commits", new { repository, query = ids[2][..9] }));
        Assert.Equal("No commit has this text in its message.", await AskAsync("gezgin", "list_commits", new { repository, query = "Alan ekle", @ref = "eski" }));

        var commit = await AskAsync("gezgin", "show_commit", new { repository, commit = "main" });
        Assert.Contains($"commit {ids[2]}\nparents {ids[1]}\n", commit);
        Assert.Contains("1 files changed, 1 lines added, 0 removed", commit);
        Assert.Contains("=== src/a.cs: modified, +1 -0\n", commit);
        Assert.Contains("\n+    int x;\n", commit);
        Assert.Contains("    İlk commit\n\n    Uzun açıklama.\n", await AskAsync("gezgin", "show_commit", new { repository, commit = ids[0] }));

        var origins = (await AskAsync("gezgin", "find_line_origins", new { repository, path = "src/a.cs" })).Split('\n')[1..];
        Assert.Equal([$"1-2  {ids[0]}", $"3-3  {ids[2]}", $"4-4  {ids[0]}"], origins.Select(o => o[..45]));
        Assert.Contains("gezgin: Alan ekle", origins[1]);
        Assert.StartsWith($"3-3  {ids[2]}", (await AskAsync("gezgin", "find_line_origins", new { repository, path = "src/a.cs", start_line = 3, line_count = 1 })).Split('\n')[1]);
    }

    [Fact]
    public async Task A_token_opens_what_it_opens_in_git_and_no_more()
    {
        var (repo, ids) = await PrepareAsync("sahipmcp");
        var reader = await app.AddUserAsync("okurmcp");
        await app.AddUserAsync("yabancimcp");
        await app.GrantAsync(repo, reader, AccessLevel.Read);
        var other = await app.AddRepoAsync(reader, "kendi");
        var (_, only) = await app.WithServiceAsync((AccessTokenService tokens) => tokens.CreateAsync(reader, "tek", other.Id));

        Assert.Equal("This token opens no repository.", await AskAsync("yabancimcp", "list_repositories"));
        Assert.Contains("sahipmcp/proje  (read only, ", await AskAsync("okurmcp", "list_repositories"));
        Assert.StartsWith("okurmcp/kendi  (full access, nothing pushed yet)", await AskAsync("okurmcp", "list_repositories", token: only));
        Assert.DoesNotContain("sahipmcp", await AskAsync("okurmcp", "list_repositories", token: only));

        var (_, reading) = await app.WithServiceAsync((AccessTokenService tokens) => tokens.CreateAsync(reader, "okur", other.Id, TokenRights.Read));
        Assert.StartsWith("okurmcp/kendi  (read only, ", await AskAsync("okurmcp", "list_repositories", token: reading));

        const string repository = "sahipmcp/proje";
        (string, object)[] calls =
        [
            ("list_branches", new { repository }), ("list_files", new { repository }), ("read_file", new { repository, path = "OKU.md" }), ("list_commits", new { repository }),
            ("show_commit", new { repository, commit = ids[0] }), ("find_line_origins", new { repository, path = "OKU.md" }), ("search_code", new { repository, query = "class" }), ("list_tags", new { repository }),
        ];
        var missing = await RefusedAsync("yabancimcp", "list_files", new { repository = "sahipmcp/yok" });
        foreach (var (tool, arguments) in calls)
        {
            await AskAsync("okurmcp", tool, arguments);
            Assert.Equal(missing, await RefusedAsync("yabancimcp", tool, arguments));
            Assert.Equal(missing, await RefusedAsync("okurmcp", tool, arguments, only));
        }

        Assert.Contains("still empty", await AskAsync("okurmcp", "list_branches", new { repository = "okurmcp/kendi" }, only));
        Assert.Contains("still empty", await RefusedAsync("okurmcp", "list_files", new { repository = "okurmcp/kendi" }, only));
    }

    [Fact]
    public async Task What_makes_no_sense_is_explained_and_never_reaches_git()
    {
        var (repo, ids) = await PrepareAsync("sacma");
        const string repository = "sacma/proje";
        foreach (var bad in new[] { "--all", "HEAD", "main~1", "refs/heads/main", ids[0][..10], ids[0].ToUpperInvariant(), "yok", new string('0', 40), "main --", "@{u}", "main\n--all" })
        {
            Assert.Contains("no such branch", await RefusedAsync("sacma", "list_files", new { repository, @ref = bad }));
            Assert.Contains("no such branch", await RefusedAsync("sacma", "show_commit", new { repository, commit = bad }));
        }

        foreach (var bad in new[] { "yok.txt", "../app.db", "../../app.db", "src/../OKU.md", "C:/Windows/win.ini", ":(glob)*", "*", "--help", "src\\a.cs" })
        {
            Assert.Contains("no such file", await RefusedAsync("sacma", "read_file", new { repository, path = bad }));
        }

        Assert.Contains("is a folder", await RefusedAsync("sacma", "read_file", new { repository, path = "src" }));
        Assert.Contains("not a folder", await RefusedAsync("sacma", "list_files", new { repository, path = "OKU.md" }));
        Assert.Contains("only 4 lines", await RefusedAsync("sacma", "read_file", new { repository, path = "src/a.cs", start_line = 5 }));
        Assert.Contains("path is required", await RefusedAsync("sacma", "read_file", new { repository }));
        Assert.Contains("repository is required", await RefusedAsync("sacma", "read_file", new { path = "a" }));
        Assert.Contains("no such argument", await RefusedAsync("sacma", "read_file", new { repository, path = "a", force = true }));
        Assert.Contains("must be a text", await RefusedAsync("sacma", "read_file", new { repository = 5, path = "a" }));
        foreach (var bad in new object[] { 0, -1, 1.5, "bir", 3_000_000_000, true })
        {
            Assert.Contains("whole number", await RefusedAsync("sacma", "read_file", new { repository, path = "src/a.cs", start_line = bad }));
        }

        Assert.Contains("no such branch", await RefusedAsync("sacma", "search_code", new { repository, query = "class", branch = ids[0] }));
        Assert.Contains("2 to 200", await RefusedAsync("sacma", "search_code", new { repository, query = "c" }));
        Assert.Contains("did not change", await RefusedAsync("sacma", "show_commit", new { repository, commit = "main", path = "OKU.md" }));
        Assert.Equal("No commits found on main.", await AskAsync("sacma", "list_commits", new { repository, page = int.MaxValue }));
        Assert.Contains("does not go together", await RefusedAsync("sacma", "list_commits", new { repository, query = "ab", page = 2 }));
        Assert.Contains("no such branch", await RefusedAsync("sacma", "list_commits", new { repository, query = "ab", @ref = ids[0] }));
        Assert.Contains("do not go together", await RefusedAsync("sacma", "list_commits", new { repository, path = "src", page = 2 }));
        await app.AssertIntactAsync(repo);
    }

    [Fact]
    public async Task Long_answers_are_cut_and_say_how_to_go_on()
    {
        var user = await app.AddUserAsync("uzunmcp");
        await app.AddRepoAsync(user, "proje");
        using var git = new GitClient(app.BaseAddress, "uzunmcp", app.TokenOf("uzunmcp"));
        var work = await git.CloneAsync("uzunmcp", "proje");
        await File.WriteAllBytesAsync(Path.Combine(work, "ikili"), [1, 0, 2]);
        await File.WriteAllTextAsync(Path.Combine(work, "bos"), "");
        await File.WriteAllTextAsync(Path.Combine(work, "satir"), new string('ş', 5000) + "\n");
        await git.CommitAsync(work, "uzun.txt", string.Concat(Enumerable.Range(1, 6000).Select(i => $"satır {i} {new string('x', 90)}\n")), "çok");
        await git.DoAsync(work, "add", ".");
        await git.DoAsync(work, "commit", "-qm", "öteki");
        for (var i = 0; i < 60; i++)
        {
            await git.DoAsync(work, "commit", "-q", "--allow-empty", "-m", $"boş {i}");
        }

        await git.DoAsync(work, "push", "-q", "origin", "main");
        const string repository = "uzunmcp/proje";
        Assert.Contains("binary file of 3 bytes", await AskAsync("uzunmcp", "read_file", new { repository, path = "ikili" }));
        Assert.Contains("is empty", await AskAsync("uzunmcp", "read_file", new { repository, path = "bos" }));
        Assert.Contains("(line cut)", await AskAsync("uzunmcp", "read_file", new { repository, path = "satir" }));

        // Going on as told brings every line exactly once.
        var lines = new List<int>();
        for (int next = 1, calls = 0; next > 0; calls++)
        {
            Assert.True(calls < 30);
            var text = await AskAsync("uzunmcp", "read_file", new { repository, path = "uzun.txt", start_line = next, line_count = 3000 });
            Assert.InRange(text.Length, 1, McpTools.MaxLength + 300);
            lines.AddRange(text.Split('\n').Where(l => l.Contains('\t')).Select(l => int.Parse(l.Split('\t')[0])));
            var at = text.LastIndexOf("continue with start_line ", StringComparison.Ordinal);
            next = at < 0 ? 0 : int.Parse(text[(at + "continue with start_line ".Length)..].TrimEnd(')'));
            Assert.True(next > 0 || text.EndsWith("clone the repository for the rest)", StringComparison.Ordinal), text[^200..]);
        }

        Assert.Equal(Enumerable.Range(1, 5000), lines);
        var big = await AskAsync("uzunmcp", "list_commits", new { repository, path = "uzun.txt" });
        var diff = await AskAsync("uzunmcp", "show_commit", new { repository, commit = big[..40] });
        Assert.InRange(diff.Length, 1, McpTools.MaxLength + 300);
        Assert.Contains("(truncated: ", diff);
        Assert.EndsWith("(truncated: continue with page 2)", await AskAsync("uzunmcp", "list_commits", new { repository }));
        Assert.DoesNotContain("truncated", await AskAsync("uzunmcp", "list_commits", new { repository, page = 2 }));
    }

    [Fact]
    public async Task The_account_page_tells_how_to_connect()
    {
        await app.AddUserAsync("baglanan");
        using var browser = await WebClient.LoggedInAsync(app, "baglanan");
        Assert.Contains($"claude mcp add --transport http justgitnet {app.BaseAddress}mcp --header", await browser.GetTextAsync("/account"));
    }
}
