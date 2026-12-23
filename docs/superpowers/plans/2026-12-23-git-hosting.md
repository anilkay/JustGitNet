# JustGitNet Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A git server for a small team that offers login, per-repository and per-branch authorization, git access over HTTP(S) and commit/branch viewing, has no other features, and runs as a single container with no external dependencies.

**Architecture:** One ASP.NET Core application. The Razor Pages interface and the git HTTP endpoints ask the same `AccessService`. The installed `git upload-pack` / `git receive-pack` run the git protocol; the application reads a push's command list and makes git refuse unauthorized branches through git settings.

**Tech Stack:** .NET 11 (`net11.0`), Razor Pages, EF Core 11 + SQLite, xUnit, `Microsoft.AspNetCore.Mvc.Testing` 11 (on a real Kestrel port), the system `git`. Delivery: an `aspnet:11.0-alpine` + `git` image, GitHub Actions + GHCR.

**Spec:** `docs/superpowers/specs/2026-12-23-git-hosting-design.md`

## Global Constraints

- Target `net11.0`. The primary deployment is a single Linux container; running without a container on Windows Server and Linux is supported too.
- The application listens for plain HTTP only (8080). TLS belongs to the proxy in front; the application has no certificates, HTTPS redirect or HTTPS requirement.
- The repository is public from the first task on, and every push is visible at once: no secrets, real server names, personal email addresses or references to private projects. Examples use `example.com`.
- Podman Quadlet, tunnel and server configuration files do not enter this repository; they are kept elsewhere and are in `.gitignore`.
- README, spec, plan, code comments and commit messages are in English. The interface and all messages shown to users are in Turkish.
- No other service or internet access is needed at run time. All persistent data is in one folder (`/data`).
- Code is culture-independent: Alpine has no ICU, so date formats are written explicitly with `CultureInfo.InvariantCulture`.
- The only additional runtime package is `Microsoft.EntityFrameworkCore.Sqlite`. Password hashing uses the framework's `PasswordHasher<User>`. No JavaScript framework, no CDN.
- `git` is started without a shell, through `ProcessStartInfo.ArgumentList`. A name supplied by a user never enters a file path; the repository path is `repos/{id}.git`.
- Hooks do not run. Request bodies are not collected in memory.
- Passwords and the `Authorization` header are not logged. Commit, author and branch text is never rendered with `Html.Raw`.
- Passwords: at least 10 characters. Attempt limit: 5 in 15 minutes. Session: 14 days, sliding. Commit page: 50 entries. Default push limit: 2 GB (2147483648).
- Git tests connect a real `git` client to the fixture's real port.
- `progress.md` (ignored by git, in Turkish) is updated when a task starts and when it ends: status, test count, open issues.

## Review Focus

1. Turkish characters: cloning with a password such as `şifreğüİı123`, a branch named `özellik/şifre` and a Turkish commit message must all work intact. (Tasks 5, 6, 7)
2. Case tricks: a branch rule must not be bypassed with `refs/heads/MAIN` or `refs/Heads/main`. (Task 6)
3. A push cut off midway: the repository must stay intact and no `git` process may be left hanging on the server. (Task 5)
4. Two simultaneous pushes to the same branch: one must succeed, the other must get a normal git rejection, and the repository must not be corrupted. (Task 5)
5. Invalid page numbers (`?page=0`, `-1`, `abc`, very large): the first page or an empty list, not an error page. (Task 7)

## Verified facts

Tried on Windows during planning (git 2.52, SDK 11.0.100):

- The route `/{owner}/{repo}.git/info/refs` gives `repo = "a.b"` for `a.b.git` and does not clash with `/{owner}/{repo}`.
- `WebApplicationFactory.UseKestrel(0)` + `StartServer()` opens a real port; its address is in `ClientOptions.BaseAddress`.
- When `receive.hideRefs` is given only on the POST, that ref is refused and the others in the same push go through.
- A channel 2 sideband packet written before git's output appears as `remote: ...` on the client.
- Before a large push, git sends a probe POST whose body is just `0000`; it must get a normal response.
- `receive.denyNonFastForwards` applies only to the exact prefix `refs/heads/`.

## File Structure

```
JustGitNet.slnx   .gitignore   .dockerignore   Containerfile   README.md   LICENSE   SECURITY.md   .config/dotnet-tools.json (dotnet-ef 11.0.1)
src/JustGitNet/
  Program.cs                    services, middleware, command-line branch
  AppOptions.cs                 settings
  Data/Entities.cs  Data/AppDbContext.cs  Data/Migrations/
  Accounts/Names.cs             username and repository name rules
  Accounts/LoginThrottle.cs     attempt limit
  Accounts/AccountService.cs    user operations
  Accounts/ClientIp.cs          real client address behind a proxy
  Accounts/Session.cs           cookie creation and validation
  Accounts/AdminCommands.cs     admin create / reset-password
  Access/BranchPattern.cs       pattern validation and matching
  Access/AccessService.cs       authorization queries
  Access/PermissionService.cs   access and rule changes
  Repos/RepoService.cs          repository creation and deletion
  Git/GitRunner.cs              starting processes
  Git/GitReader.cs              reading branches and commits, fixing HEAD
  Git/PushCommands.cs           reading a push's command list
  Git/PushPolicy.cs             decision per ref
  Git/LimitedStream.cs          size-limited reading
  Git/GitHttpEndpoints.cs       git HTTP endpoints and Basic login
  Pages/                        Login, Index, Account, Error, Repos/New, Admin/Users,
                                Repo/{Commits,Branches,Settings}, Shared/{_Layout,_RepoHeader}
  Pages/RelativeTime.cs
  wwwroot/css/site.css  wwwroot/js/site.js
tests/JustGitNet.Tests/
  AppFixture.cs  GitClient.cs  WebClient.cs  and one test file per part
tests/container/smoke.sh        end-to-end check of the image
.github/workflows/container.yml builds, checks and publishes the image
```

---

### Task 1: Skeleton, data model and test infrastructure

**Files:**
- Create: `JustGitNet.slnx`, `.config/dotnet-tools.json`, `src/JustGitNet/{JustGitNet.csproj,Program.cs,AppOptions.cs}`, `src/JustGitNet/Data/*`, `src/JustGitNet/Git/GitRunner.cs`, `tests/JustGitNet.Tests/{JustGitNet.Tests.csproj,AppFixture.cs}`
- Test: `tests/JustGitNet.Tests/StartupTests.cs`

**Interfaces (Produces):**

```csharp
public sealed class AppOptions {            // configuration section "JustGitNet"
    public string DataPath { get; set; } = "justgitnet-data";   // relative paths are under ContentRoot
    public string GitPath { get; set; } = "git";
    public long MaxPushBytes { get; set; } = 2147483648;
    public string? PublicUrl { get; set; }           // clone address; taken from the request if empty
    public string[] TrustedProxyNetworks { get; set; } = [];  // empty: loopback and private networks
}
// Entities.cs: Ids are int
User(Id, Username, PasswordHash, SecurityStamp, IsAdmin, IsActive, CreatedAt)
Repository(Id, OwnerId, Owner, Name, CreatedAt, LastPushAt?)
RepositoryAccess(RepositoryId, UserId, User, Level, CanForce)   // enum AccessLevel { Read, Write }
BranchRule(Id, RepositoryId, Pattern, Users)
BranchRuleUser(BranchRuleId, UserId, User, CanForce)

public sealed record GitResult(int ExitCode, string Output, string Error);
public sealed class GitRunner {
    public Process Start(IReadOnlyList<string> args, string? gitProtocol = null);
    public Task<GitResult> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default);
}
// Test: AppFixture : IAsyncLifetime
Uri BaseAddress; string DataPath; IServiceProvider Services;
Task<User> AddUserAsync(string name, string password = "parola-12345", bool admin = false);  // writes to the DB directly in Task 1
```

- [ ] **Step 1:** `git init -b main`. For this repository only, set `user.email` to the GitHub `noreply` address (`<id>+<username>@users.noreply.github.com`; the id comes from `gh api user -q .id`); do not touch the global git config. Create the solution and the `webapp` and `xunit` projects; delete the template's sample pages and its bootstrap/jquery files. Keep the existing `.gitignore`. Do not add a `data/` rule: on Windows it would also ignore the `Data/` source folder. Include `docs/` in the first commit.
- [ ] **Step 2:** Write `StartupTests`:
  - `App_starts_and_creates_database`: the fixture starts; `File.Exists(DataPath/app.db)`, `Directory.Exists(DataPath/repos)` and `DataPath/keys`.
  - `Missing_git_stops_startup`: starting with `GitPath = "no-such-git"` throws an `InvalidOperationException` whose message contains `git bulunamadı`.
  - `Repo_name_is_unique_ignoring_case`: saving `Proje` and `proje` for the same owner throws `DbUpdateException`.
  - `Runner_ignores_machine_config`: the output of `RunAsync(["config","--list","--show-scope"])` contains no `system` or `global` scope.
- [ ] **Step 3:** Run `dotnet test`; it must fail to compile.
- [ ] **Step 4:** Implement.
  - The `Username`, `Repository.Name` and `BranchRule.Pattern` columns use `NOCASE` collation. Create the unique indexes from spec section 8. Relations cascade when a repository is deleted; those pointing at users are `Restrict`.
  - Startup order: folders, `git --version` check, `Database.MigrateAsync()`. Data Protection keys live in `DataPath/keys`.
  - `GitRunner` environment: `GIT_TERMINAL_PROMPT=0`, `GIT_CONFIG_NOSYSTEM=1`, `GIT_CONFIG_GLOBAL` = the null device (`NUL` / `/dev/null`). Every command is prefixed with `-c safe.directory=*`, because the data folder's owner may differ from the service account. `Start` reads and logs stderr in the background; otherwise the process blocks once the pipe is full. `RunAsync` kills the process tree on cancellation.
  - Migration: `dotnet ef migrations add Initial --project src/JustGitNet --output-dir Data/Migrations`.
- [ ] **Step 5:** `dotnet test`; 4 tests must pass. Commit: `feat: add project skeleton and data model`

### Task 2: Accounts and admin commands

**Files:**
- Create: `src/JustGitNet/Accounts/{Names,LoginThrottle,AccountService,AdminCommands}.cs`
- Modify: `src/JustGitNet/Program.cs`, `tests/JustGitNet.Tests/AppFixture.cs` (`AddUserAsync` now uses `CreateAsync`)
- Test: `NamesTests.cs`, `LoginThrottleTests.cs`, `AccountServiceTests.cs`, `AdminCommandsTests.cs`

**Interfaces (Produces):**

```csharp
public enum OpStatus { Ok, Invalid, Forbidden, NotFound }
public sealed record OpResult(OpStatus Status, string? Message = null);      // Accounts/AccountService.cs
public static class Names { public static bool IsValidUsername(string s); public static bool IsValidRepoName(string s); }
public sealed class LoginThrottle(TimeProvider time) {                       // singleton
    public bool IsBlocked(string username, IPAddress? ip);
    public void RecordFailure(string username, IPAddress? ip);
    public void Reset(string username, IPAddress? ip);
}
public enum LoginStatus { Success, Failed, Throttled }
public sealed record LoginResult(LoginStatus Status, User? User);
public sealed class AccountService {
    Task<LoginResult> LoginAsync(string username, string password, IPAddress? ip, CancellationToken ct = default);
    Task<OpResult> CreateAsync(string username, string password, bool isAdmin);
    Task<OpResult> ChangePasswordAsync(int userId, string current, string next);
    Task<OpResult> ResetPasswordAsync(int userId, string next);
    Task<OpResult> SetAdminAsync(int userId, bool value);
    Task<OpResult> SetActiveAsync(int userId, bool value);
    Task<bool> AnyUserAsync();
}
public static class AdminCommands {   // exit code: 0 success, 1 error
    public static Task<int> RunAsync(string[] args, IServiceProvider services, Func<string, string?> readPassword, TextWriter output);
}
```

- [ ] **Step 1:** Write the tests:
  - Valid usernames: `ali`, `a`, `ali-2`, 39 characters. Invalid: `Ali`, `-ali`, `ali-`, `şule`, `""`, 40 characters, `admin`, `login`, `logout`, `account`, `repos`, `new`, `error`, `health`, `css`, `js`.
  - Valid repository names: `JustGitNet`, `a.b`, `x_1`, 100 characters. Invalid: `.hidden`, `-x`, `a.git`, `a.GIT`, `a/b`, `..`, `şey`, 101 characters.
  - Limit (fake `TimeProvider`): open after 4 failures; blocked after 5; another IP or user is unaffected; open again after 15 minutes; `Reset` clears the counter.
  - Accounts: a 9-character password is `Invalid`; the same name a second time is `Invalid`; logging in as `ALI` opens the `ali` account; a deactivated account, a wrong password and an unknown user all give the same `Failed` result; the correct password while blocked gives `Throttled`; changing or resetting a password and deactivating an account change `SecurityStamp`; `SetAdminAsync(false)` and `SetActiveAsync(false)` for the last active admin are `Invalid`.
  - Commands: `admin create ali` creates an admin and returns 0; a mismatched password confirmation returns 1; after `admin reset-password ali` the new password works; an unknown command prints usage and returns 1.
- [ ] **Step 2:** `dotnet test`; the new tests must not compile.
- [ ] **Step 3:** Implement. For an unknown user, verify against a fixed hash as well, so response time does not reveal whether the account exists. The last-admin check and the change happen in one transaction. Expired counters are cleaned up when a new one is added. If `args[0] == "admin"`, `Program.cs` applies migrations without starting the web server, runs the command and exits. The password is read without echo, or as a line when input is redirected.
- [ ] **Step 4:** `dotnet test`; all must pass. Commit: `feat: add accounts and admin commands`

### Task 3: Web login, session and page layout

**Files:**
- Create: `src/JustGitNet/Accounts/{Session,ClientIp}.cs`, `Pages/{Login,Account,Error,Index}.cshtml(.cs)`, `Pages/Shared/_Layout.cshtml`, `wwwroot/css/site.css`, `wwwroot/js/site.js`, `tests/JustGitNet.Tests/WebClient.cs`
- Modify: `Program.cs`
- Test: `WebLoginTests.cs`

**Interfaces:**
- Consumes: `AccountService`.
- Produces:

```csharp
public static class Session {
    public static Task SignInAsync(HttpContext context, User user);
    public static User CurrentUser(this HttpContext context);   // the record loaded during validation
}
public static class ClientIp { public static IPAddress? Of(HttpContext context); }   // IPv6: the /64 network address
// Policy name: "Admin". All pages require login by default, except Login and Error.
// Test: WebClient(Uri baseAddress), does not follow redirects, carries cookies
Task LoginAsync(string user, string password);
Task<HttpResponseMessage> GetAsync(string path);
Task<HttpResponseMessage> PostAsync(string path, string handler, params (string Key, string Value)[] form);  // GETs first to obtain the CSRF token
```

- [ ] **Step 1:** Write the tests:
  - `/` without a login redirects to `/login?ReturnUrl=%2F`; `200` after a correct login.
  - A failed login shows `Kullanıcı adı veya şifre hatalı.`; after 5 failures the correct password gets `429`.
  - An external `ReturnUrl=https://evil.example` is ignored and the user goes to `/`.
  - `/login` contains `JustGitNet admin create` while there are no users, and does not once there is one.
  - After a password change, the other session falls to `/login` on its next request while the session that made the change stays open. Deactivating the account ends its session.
  - A POST without a CSRF token gets `400`.
  - The cookie carries `HttpOnly` and `SameSite=Lax`.
  - With `X-Forwarded-Proto: https` from a trusted network the cookie is `Secure`; over plain HTTP it is not; login works in both cases.
  - `ClientIp`: when `X-Forwarded-For` or `CF-Connecting-IP` comes from a trusted network, that address is used; from an untrusted address, the connection's own address is used. Two IPv6 addresses in the same /64 give the same result. Two visitors behind the same proxy do not use up each other's attempt limit.
  - `/health` returns `200` without a login.
- [ ] **Step 2:** `dotnet test --filter WebLoginTests`; must fail.
- [ ] **Step 3:** Implement.
  - Cookie validation reads the user from the DB on every request and rejects it if the user is inactive or `SecurityStamp` differs.
  - `SecurePolicy = SameAsRequest`. `UseForwardedHeaders` runs first; the default trusted networks are `127.0.0.0/8`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `::1/128`, `fc00::/7`. If the connection address is still in a trusted network after `UseForwardedHeaders` and there is a valid `CF-Connecting-IP`, `ClientIp` uses that. It converts IPv4-mapped IPv6 addresses to IPv4.
  - Logout is `POST /logout`. Error pages are in Turkish through `/error/{code}`, except for paths containing `.git/`.
  - Layout: application name, username, "Kullanıcılar" (for admins) and "Çıkış" at the top. Light/dark theme through `prefers-color-scheme`; a single column on narrow screens.
- [ ] **Step 4:** `dotnet test`; all must pass. Commit: `feat: add web login and layout`

### Task 4: Permission model and repository creation/deletion

**Files:**
- Create: `src/JustGitNet/Access/{BranchPattern,AccessService,PermissionService}.cs`, `src/JustGitNet/Repos/RepoService.cs`, `Pages/Repos/New.cshtml(.cs)`
- Modify: `Pages/Index.cshtml(.cs)`, `Program.cs`, `AppFixture.cs`
- Test: `BranchPatternTests.cs`, `AccessServiceTests.cs`, `PermissionServiceTests.cs`, `RepoServiceTests.cs`

**Interfaces:**
- Consumes: `GitRunner.RunAsync`, `OpResult`, `Names`.
- Produces:

```csharp
public static class BranchPattern {
    public static bool IsValid(string pattern);
    public static BranchRule? FindBest(IEnumerable<BranchRule> rules, string branch);
}
public enum RepoLevel { Read, Write, Full }                 // Full: owner or admin
public sealed record RepoAccess(Repository Repo, RepoLevel Level, bool CanForce);
public readonly record struct BranchRights(bool CanPush, bool CanForce);
public sealed class AccessService {
    Task<RepoAccess?> FindAsync(User user, string owner, string repo, CancellationToken ct = default);  // missing or no access: null
    Task<IReadOnlyList<RepoAccess>> ListAsync(User user, CancellationToken ct = default);
    Task<Func<string, BranchRights>> BranchRightsAsync(User user, RepoAccess access, CancellationToken ct = default);  // reads the rules once
}
public sealed class PermissionService {   // Forbidden if the actor lacks permission
    Task<OpResult> SetAccessAsync(User actor, int repoId, string username, AccessLevel? level);        // null: remove
    Task<OpResult> SetForceAsync(User actor, int repoId, int userId, bool value);                      // admin only
    Task<OpResult> AddRuleAsync(User actor, int repoId, string pattern);
    Task<OpResult> RemoveRuleAsync(User actor, int repoId, int ruleId);
    Task<OpResult> SetRuleUserAsync(User actor, int repoId, int ruleId, int userId, bool listed);
    Task<OpResult> SetRuleForceAsync(User actor, int repoId, int ruleId, int userId, bool value);      // admin only
}
public sealed class RepoService {
    string PathOf(int repoId);
    Task<(OpResult Result, Repository? Repo)> CreateAsync(User owner, string name);
    Task<OpResult> DeleteAsync(User actor, int repoId, string confirmation);   // must equal "owner/repo"
}
// AppFixture: Task<Repository> AddRepoAsync(User owner, string name);
//             Task GrantAsync(Repository repo, User user, AccessLevel level, bool force = false);
//             Task AddRuleAsync(Repository repo, string pattern, params (User User, bool Force)[] users);
```

- [ ] **Step 1:** Write the tests:
  - Valid patterns: `main`, `release/*`, `*`, `özellik/*`, `rel*`. Invalid: `""`, `a*b`, `**`, `a b`, `a..b`, `/x`, `refs/heads/main`.
  - Matching with `*`, `release/*` and `release/1.0` present: `release/1.0` matches the exact name, `release/2` matches `release/*`, `dev` matches `*`; `MAIN` matches a `main` rule; `null` when there is no rule.
  - `FindAsync`: `null` for a user without access and for a missing repository; `Read` for read access; `Full` + `CanForce` for the owner and admins; names ignore case.
  - `BranchRights` table:

    | User | Rule | `CanPush` | `CanForce` |
    |---|---|:-:|:-:|
    | Write | none | yes | no |
    | Write + force | none | yes | yes |
    | Write + force | not in the matching rule | no | no |
    | Write + force | in the rule, force not set | yes | no |
    | Write | in the rule, force set | yes | yes |
    | Read | none | no | no |
    | Owner / admin | not in the matching rule | yes | yes |

  - Permission changes: the owner manages access and rules; the owner's `SetForceAsync` and `SetRuleForceAsync` calls are `Forbidden`; every call by a user with write access is `Forbidden`; giving force to a user with read access or adding them to a rule is `Invalid`; when a user drops from write to read, their force permission and rule entries are deleted and do not return with write access; the owner cannot be granted access to their own repository; a `ruleId` from another repository is `NotFound`.
  - Repositories: creation leaves `ref: refs/heads/main` in `repos/{id}.git/HEAD` and no `hooks` folder; a name clash is `Invalid` and leaves no stray folder; wrong confirmation text deletes nothing; deleting a repository that contains commits removes the folder (including read-only files on Windows); a user without permission cannot delete.
  - Web: creating through `/repos/new` redirects to `/{owner}/{repo}`; `/` lists only accessible repositories, with access level and last push time.
- [ ] **Step 2:** `dotnet test`; the new tests must not compile.
- [ ] **Step 3:** Implement.
  - The folder name is the record id, so: open a transaction, insert the record (which produces the id), run `git init --bare --template= -b main <path>`, commit. If git fails, roll back and delete the folder; if the commit fails, delete the folder. No record is ever left without a folder.
  - On deletion the record goes first. Folder deletion clears the read-only attribute, tries 3 times, and logs if it still fails.
  - Creation, deletion, access and rule changes are logged at `Information` level with the acting user.
- [ ] **Step 4:** `dotnet test`; all must pass. Commit: `feat: add repositories and permission model`

### Task 5: Git HTTP access

**Files:**
- Create: `src/JustGitNet/Git/{LimitedStream,GitHttpEndpoints,GitReader}.cs` (only `FixHeadAsync` in `GitReader` for now), `tests/JustGitNet.Tests/GitClient.cs`
- Modify: `Program.cs`
- Test: `GitHttpTests.cs`

**Interfaces:**
- Consumes: `AccountService.LoginAsync`, `ClientIp.Of`, `AccessService.FindAsync`, `GitRunner.Start`, `RepoService.PathOf`.
- Produces:

```csharp
public static class GitHttpEndpoints { public static void MapGitHttp(this WebApplication app); }
public sealed class LimitedStream(Stream inner, long maxBytes) : Stream;   // PayloadTooLargeException when exceeded
public sealed class PayloadTooLargeException : IOException;
public sealed class GitReader { public Task FixHeadAsync(string repoPath, CancellationToken ct = default); }
// Test: GitClient(Uri baseAddress, string user, string password), works in a temporary folder,
// does not use the machine's git config or credential manager; credentials go percent-encoded in the URL
Task<GitResult> RunAsync(string workDir, params string[] args);
Task<string> CloneAsync(string owner, string repo);          // returns the working folder
Task CommitAsync(string workDir, string file, string content, string message);
```

- [ ] **Step 1:** Write the tests:
  - Clone, commit, push, second clone: the file content is the same; `LastPushAt` is set.
  - Status codes (`info/refs`): without credentials `401` and `WWW-Authenticate: Basic realm="JustGitNet"`, the same for a missing repository; without access `404`; `git-receive-pack` with read access `403`; `400` if `service` is missing or is `git-upload-archive`; `429` after 5 wrong passwords.
  - After access is removed or the account is deactivated, the next `fetch` fails.
  - Cloning a repository whose first push was `master` yields its files; if `main` and `master` are pushed together, `HEAD` stays on `main`; if only `b` and `a` are pushed, `a` is chosen.
  - Protocol v2: `version 2` appears with `GIT_TRACE_PACKET`. A value such as `Git-Protocol: version=2; rm` is not passed to git.
  - A `git-upload-pack` request with a gzipped body works (`fetch` in a repository with many commits).
  - Pushing a 100 MB random file succeeds; `GC.GetTotalMemory(false)` grows by less than 50 MB during the push.
  - With `MaxPushBytes = 1 MB`, a 5 MB push fails and creates no ref.
  - **Review Focus 1:** cloning works with the password `şifreğüİı123`.
  - **Review Focus 3:** the client is killed in the middle of a 100 MB push; within 10 seconds no `git` process started by the fixture remains, `git fsck` is clean and a new push succeeds.
  - **Review Focus 4:** two different commits on the same base are pushed to the same branch concurrently; exactly one succeeds and `git fsck` is clean.
- [ ] **Step 2:** `dotnet test --filter GitHttpTests`; must fail.
- [ ] **Step 3:** Implement the four endpoints from spec section 6.
  - Order: Basic login, `FindAsync`, level check. The username and password are decoded as UTF-8 and split at the first `:`.
  - Kestrel's body limit is lifted on these endpoints; `LimitedStream` applies the limit after gzip decompression: `MaxPushBytes` for pushes, 64 MB for `git-upload-pack`. `413` if the response has not started, otherwise the connection is aborted.
  - Writing the body to git and copying git's output to the response run at the same time; otherwise a full pipe deadlocks both sides. Every chunk read from the output is flushed immediately, so git's 5-second keepalive packets prevent proxy timeouts. If git closes its input early, the resulting `IOException` is swallowed and the output is read to the end.
  - `receive-pack` runs with `-c gc.autoDetach=false -c maintenance.autoDetach=false`. A maintenance process detached to the background would be orphaned in a container and would block repository deletion on Windows.
  - `RequestAborted` and every exception path kill the process tree.
  - `Git-Protocol` is passed on only if it matches `^version=[0-2]$`.
  - If `receive-pack` exits with 0, `FixHeadAsync` runs, `LastPushAt` is updated and the push is logged with user and repository. None of this happens for a probe containing only `0000`.
- [ ] **Step 4:** `dotnet test`; all must pass. Commit: `feat: serve git over http`

### Task 6: Enforcing branch rules and force permission

**Files:**
- Create: `src/JustGitNet/Git/{PushCommands,PushPolicy}.cs`
- Modify: `src/JustGitNet/Git/GitHttpEndpoints.cs`
- Test: `PushCommandsTests.cs`, `PushPolicyTests.cs`, `BranchRuleGitTests.cs`

**Interfaces:**
- Consumes: `AccessService.BranchRightsAsync`, `BranchRights`.
- Produces:

```csharp
public sealed record RefCommand(string OldId, string NewId, string RefName) { public bool IsDelete { get; } }  // NewId is all zeros
public sealed record PushCommands(IReadOnlyList<RefCommand> Commands, bool SideBand, byte[] Raw) {
    public static Task<PushCommands> ReadAsync(Stream body, CancellationToken ct);   // up to the first flush; Raw is verbatim
}
public sealed record DeniedRef(string RefName, string Message);
public sealed record PushDecision(IReadOnlyList<DeniedRef> Denied, bool DenyNonFastForwards);
public static class PushPolicy {
    public static PushDecision Decide(IReadOnlyList<RefCommand> commands, Func<string, BranchRights> rights);
}
```

- [ ] **Step 1:** Write the unit tests:
  - Reading: two commands and the capability list are split correctly, `Raw` equals the input and the stream is left at the start of the pack (`PACK`); `0000` gives zero commands; `shallow <id>` lines do not count as commands but stay in `Raw`.
  - Malformed input gives `InvalidDataException`: a non-hexadecimal length, `0001`-`0003`, a missing field, invalid UTF-8, `push-cert`, a list over 8 MB.
  - Decisions:

    | Command | Rights | Result |
    |---|---|---|
    | update `refs/heads/main` | no push | denied: `main branch'ine push yetkiniz yok.` |
    | create `refs/heads/yeni` | no push | denied, same message form |
    | delete `refs/heads/dev` | push, no force | denied: `dev branch'ini silme yetkiniz yok.` |
    | delete `refs/heads/dev` | force | allowed |
    | update `refs/heads/dev` | push, no force | allowed, `DenyNonFastForwards = true` |
    | only updates with force | force | allowed, `DenyNonFastForwards = false` |
    | update or delete `refs/tags/v1` | no push | allowed |
    | `refs/Heads/dev`, `REFS/heads/dev` | force | denied: `geçersiz branch adı.` |

- [ ] **Step 2:** Write the end-to-end tests with a real client:
  - A user without force permission: a normal push goes through, `--force` and `:dev` are refused. Both go through once an admin grants force permission and are refused again once it is revoked.
  - A user not in the `main` rule runs `git push origin main dev`: `dev` advances, `main` does not, and stderr contains `JustGitNet: main branch'ine push yetkiniz yok.` Once added to the rule, `main` goes through too.
  - The `*` rule is empty and the `dev` rule contains Ali: Ali pushes to `dev` and cannot create the branch `yeni`.
  - A rule is added for `release/1.0` while the repository has no such branch: a user with write access who is not listed cannot create it, a listed user can. After the branch is deleted, the rule still applies.
  - The default branch cannot be deleted even with force permission.
  - The owner and an admin push without being in the rule.
  - **Review Focus 1:** a rule for `özellik/*` applies to the branch `özellik/şifre`; the name in the message is intact.
  - **Review Focus 2:** with a `main` rule in place, a hand-crafted POST to `refs/heads/MAIN` carrying `main`'s correct old id is refused and `main` does not change. The same for `refs/Heads/main`.
- [ ] **Step 3:** `dotnet test --filter "Push|BranchRule"`; must fail.
- [ ] **Step 4:** Implement. The endpoint reads the commands, calls `Decide` and starts git as `[-c receive.hideRefs=<ref>]... [-c receive.denyNonFastForwards=true] receive-pack --stateless-rpc <path>`, keeping the settings from Task 5. `Raw` is written to stdin first, then the rest of the body. If `SideBand` is set, a `JustGitNet: <message>\n` packet on channel `\x02` is written for each denial before git's output. `InvalidDataException` becomes `400`. With more than 100 denials, the whole push gets `403` because of the command-line length limit.
- [ ] **Step 5:** `dotnet test`; all must pass. Commit: `feat: enforce branch rules and force permission`

### Task 7: Commit and branch pages

**Files:**
- Create: `Pages/Repo/{Commits,Branches}.cshtml(.cs)`, `Pages/Shared/_RepoHeader.cshtml`, `Pages/RelativeTime.cs`
- Modify: `src/JustGitNet/Git/GitReader.cs`, `wwwroot/js/site.js`, `wwwroot/css/site.css`
- Test: `GitReaderTests.cs`, `RelativeTimeTests.cs`, `RepoPagesTests.cs`

**Interfaces:**
- Consumes: `AccessService.FindAsync`, `BranchPattern.FindBest`, `RepoService.PathOf`.
- Produces:

```csharp
public sealed record BranchInfo(string Name, string Tip, string Subject, DateTimeOffset CommittedAt, bool IsDefault);
public sealed record CommitInfo(string Id, string Author, DateTimeOffset CommittedAt, string Subject);
public sealed record CommitPage(IReadOnlyList<CommitInfo> Items, bool HasNext);
// Added to GitReader:
Task<IReadOnlyList<BranchInfo>> ListBranchesAsync(string repoPath, CancellationToken ct = default);  // default first, then newest to oldest
Task<CommitPage> ListCommitsAsync(string repoPath, string tip, int page, int pageSize = 50, CancellationToken ct = default);
public static class RelativeTime { public static string Format(DateTimeOffset value, DateTimeOffset now); }
```

- [ ] **Step 1:** Write the tests:
  - 120 commits: pages of 50, 50, 20; `HasNext` true, true, false; the order of ids matches `git log --format=%H`, also for a history with a merge commit.
  - Branch names are the same set as `git branch`; order and `IsDefault` are correct; an empty repository gives an empty list.
  - Relative time: 30 s `az önce`, 5 min `5 dakika önce`, 2 h `2 saat önce`, 30 h `dün`, 3 days `3 gün önce`, 40 days `dd.MM.yyyy`; a future date gives `az önce`.
  - Pages: `/{owner}/{repo}` shows the default branch; `?branch=dev` shows the other; `?branch=yok` and `?branch=--all` give `404`; a user without access gets `404`.
  - A `<script>alert(1)</script>` message and author name appear escaped.
  - An empty repository shows the clone address and `git push -u origin main`; if `PublicUrl` is set, the address starts with it.
  - On the branches page, the `main` row contains `kurallı` when a `main` rule exists.
  - **Review Focus 1:** a Turkish commit message and author, and the link of the branch `özellik/şifre`, work.
  - **Review Focus 5:** `?page=0`, `-1` and `abc` give the first page; `?page=999999999` gives `200` with an empty list and a link to the first page.
- [ ] **Step 2:** `dotnet test --filter "GitReader|RelativeTime|RepoPages"`; must fail.
- [ ] **Step 3:** Implement. Branches: `git for-each-ref --format=%(refname:lstrip=2)%00%(objectname)%00%(subject)%00%(committerdate:unix) refs/heads`; the default comes from `git symbolic-ref HEAD`. Commits: `git log -z --format=%H%x00%an%x00%ct%x00%s --skip=N -n <pageSize+1> <tip> --`; `tip` is always an id from the branch list, so user text never reaches git. The skip count is computed as `long` to avoid overflow. The look follows the sketch in spec section 7. The copy button serves the clone address and the full hash. Without JavaScript, branch selection works with a "Git" button.
- [ ] **Step 4:** `dotnet test`; all must pass. Commit: `feat: add commit and branch pages`

### Task 8: Repository settings and user management pages

**Files:**
- Create: `Pages/Repo/Settings.cshtml(.cs)`, `Pages/Admin/Users.cshtml(.cs)`
- Test: `SettingsPageTests.cs`, `AdminUsersPageTests.cs`

**Interfaces:**
- Consumes: `PermissionService`, `RepoService.{DeleteAsync,PathOf}`, `GitReader.ListBranchesAsync`, `AccountService`, `Session.CurrentUser`, the `"Admin"` policy.
- Produces: POST handlers. Settings: `SetAccess(username, level)`, `RemoveAccess(username)`, `SetForce(userId, value)`, `AddRule(pattern)`, `RemoveRule(ruleId)`, `SetRuleUser(ruleId, userId, listed)`, `SetRuleForce(ruleId, userId, value)`, `Delete(confirmation)`. Users: `Create(username, password, isAdmin)`, `ResetPassword(userId, password)`, `SetAdmin(userId, value)`, `SetActive(userId, value)`.

- [ ] **Step 1:** Write the tests:
  - The settings page gives `200` to the owner and admins, `403` with write access, `404` without access.
  - The owner sees force status as text without a control; hand-crafted `SetForce` and `SetRuleForce` requests get `403`. An admin changes both.
  - The owner grants access, adds a rule and adds a user to it; the result is checked with `BranchRightsAsync`. An invalid pattern shows an error message on the page. Rules can be added in an empty repository and for a branch that does not exist; the exact-name rule then shows `branch henüz yok`, and stops showing it once the branch is pushed.
  - Deleting with the wrong confirmation keeps the repository; the correct one redirects to `/` and the repository gives `404`.
  - `/admin/users` gives `403` to non-admins. An admin adds a user, who then logs in. Trying to deactivate the last admin shows `Son etkin yönetici devre dışı bırakılamaz.`
- [ ] **Step 2:** `dotnet test --filter "SettingsPage|AdminUsersPage"`; must fail.
- [ ] **Step 3:** Implement. `OpResult` mapping: `Ok` redirects to the same page, `Invalid` shows a message on the page, `Forbidden` is `403`, `NotFound` is `404`. The rules section follows the example table in spec 4.1; only users with write access can be chosen for a rule. The pattern is a free text field that suggests existing branches (`datalist`) but does not require one. An empty rule shows `Bu branch'lere yalnızca sahip ve yönetici push yapabilir.`
- [ ] **Step 4:** `dotnet test`; all must pass. Commit: `feat: add settings and user management pages`

### Task 9: Container image and CI

**Files:**
- Create: `Containerfile`, `.dockerignore`, `tests/container/smoke.sh`, `.github/workflows/container.yml`

**Interfaces:**
- Consumes: `AdminCommands` (reading the password from redirected input), `/health`.
- Produces: `ghcr.io/anilkay/justgitnet:latest`. Port 8080, volume `/data`, the `JustGitNet` command on `PATH`.

**Environment:** `smoke.sh` needs Docker or Podman. If neither is available locally, it runs in GitHub Actions or on the user's server during the internal trial (Task 10, Steps 7 and 8); until then this task is reported as "container not tested".

- [ ] **Step 1:** Write `smoke.sh` (`ENGINE=${ENGINE:-podman}`, an `IMAGE` parameter, stops at the first error, cleans up containers and volumes at the end):
  1. Starts with `--network none`; within 30 seconds `wget -q -O /dev/null http://127.0.0.1:8080/health` must succeed from inside the container.
  2. Starts with a new volume and `-p 127.0.0.1:18080:8080`; passes a test password on stdin to `exec -i ... JustGitNet admin create ali`.
  3. Checks that `id -u` prints `1654`.
  4. Logs in over the web (`curl` with a cookie file and the CSRF token) and creates the repository `proje`; clones, commits and pushes with the host's `git`.
  5. Removes the container and starts it again with the same volume; the old session cookie gets `200` for `/` and a new clone contains the same commit.
- [ ] **Step 2:** Write the `Containerfile`. Build stage `sdk:11.0-alpine`, runtime stage `aspnet:11.0-alpine`; `apk add --no-cache git tzdata`. `/data` is created owned by the `app` user (a new volume takes its ownership from this), `USER app`, `ENV JustGitNet__DataPath=/data ASPNETCORE_HTTP_PORTS=8080`, `EXPOSE 8080`. `/usr/local/bin/JustGitNet` leads to the application; the content root must remain `/app`. `.dockerignore`: `bin obj justgitnet-data deploy .git .vs docs tests *.env progress.md` (including subfolders).
- [ ] **Step 3:** Write `container.yml`. Triggers: `push` (`main`), `pull_request`, `workflow_dispatch`; `pull_request_target` is not used. Top-level permission `contents: read`.
  - `test`: `dotnet test` on `ubuntu-latest` and `windows-latest` (`dotnet-version: 11.0.x`).
  - `image` (`needs: test`): builds the image locally (`load: true`) and runs `smoke.sh` with `ENGINE=docker`.
  - `publish` (`needs: image`, `if: github.event_name != 'pull_request' && github.ref == 'refs/heads/main'`, `packages: write`): pushes to GHCR.
  - The image name is `ghcr.io/${{ github.repository }}`, lowercased by `metadata-action`; the tags are `latest` and the long commit id.
  - Pins: `docker/setup-buildx-action@8d2750c68a42422c14e847fe6c8ac0403b4cbd6f`, `docker/login-action@c94ce9fb468520275223c153574b00df6fe4bcc9`, `docker/metadata-action@c299e40c65443455700f0fdfc63efafe5b349051`, `docker/build-push-action@10e90e3645eae34f1e60eeb005ba3a3d33f178e8`, `actions/checkout@v4`, `actions/setup-dotnet@v4`.
- [ ] **Step 4:** Commit: `feat: add container image and ci`

### Task 10: README, final verification and release

**Files:**
- Modify: `README.md` (a short version exists since Task 1; `LICENSE` and `SECURITY.md` are done)
- Modify: `src/JustGitNet/appsettings.json` (a `JustGitNet` section with the defaults from Task 1)

- [ ] **Step 1:** Write the README in English, in this order: what it is and what it deliberately does not do, a note that the interface is in Turkish, trying it with a single `podman run` or `docker run`, `admin create`, the image's interface (the table in spec 8.1), a settings table, a warning that TLS needs a reverse proxy and that 8080 must not be exposed to the internet directly, branch rule examples and the mixed force-push limitation, backup (stop first), running from source and testing, known limits (Cloudflare's 100 MB, one sentence). Quadlet is not covered. `SECURITY.md` asks for vulnerabilities to be reported on GitHub with "Report a vulnerability".
- [ ] **Step 2:** Run the output of `dotnet publish src/JustGitNet -c Release` with an empty data folder. Follow the README's run-from-source section to the letter: create an admin, create a repository, clone and push. Fix any step in the README that does not work.
- [ ] **Step 3:** Review the pages in a browser at desktop width and at 375 px, in light and dark themes.
- [ ] **Step 4:** Map each of the first 17 criteria in spec section 10 to a passing test; add a test for any without one. All of `dotnet test` must pass.
- [ ] **Step 5:** Commit: `docs: add readme, license and security policy`
- [ ] **Step 6:** Scan the full history once more (criterion 20; it was also scanned before the repository was made public). `git ls-files` contains no `.container`, `.network`, `.volume` or `.env` file, no `deploy/` and no `progress.md`. `git log --all --format='%ae %ce'` prints only `noreply` addresses. `git log --all -p` contains no personal email address, user folder path, private project name, token or private key. The private names searched for are not written into the repository. Anything found is removed from the history before publishing.
- [ ] **Step 7:** Internal trial first. The user builds the image from the `Containerfile` on their own server, runs `smoke.sh` there and tries the application on the internal network. The application is not exposed to the internet until they say the trial is over.
- [ ] **Step 8:** All three Actions jobs must be green (criteria 18 and 19). Check that the image can be pulled without logging in; if not, ask the user to make the package public.
