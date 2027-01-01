# JustGitNet

A small git server. It offers login, permissions, repositories, pull requests, and pages to look at files, branches, the
commit graph, what each commit changed and what a merge or a cherry-pick would change. There are no issues, wikis or CI,
and none are planned.

It is meant for a small team that wants its code on its own server:

- `clone`, `fetch` and `push` over HTTP, with access tokens that each user creates and revokes on the web pages
- every repository is private; its owner gives others read or write access
- rules for who may push to which branch, including branches that do not exist yet
- force pushes and branch deletion only for those an admin allows
- pull requests with comments on single lines, approvals and passed checks that a branch can demand, reviewers and `@names`, what is new since your last look, and a check for conflicts, merged on the web or with git
- descriptions, renaming, and an archive for finished repositories: still readable, no longer writable
- what waits for you on the home page: pull requests to review, answers, suggestions; below them the latest pushes
- small changes to a text file on its page, and conflicts of a pull request solved on the web
- changes one below the other or side by side, with coloured code, the changed part of a line marked, and pictures before and after
- co-authors beside the author, whether people or tools such as Claude Code
- a list of tags with their messages, and a zip file of any branch, tag or commit
- a window that finds a file while you type its name, and shortcuts for the keyboard (press `?`)
- statistics of a branch: languages, commits and changed lines of the last year, merged pull requests, a timetable of the hours
  commits were written in, and who wrote them
- a search in the code, file names and commit messages of one branch or of all of them
- a check that refuses a push with a key or token in it, before it is too late
- a record of who pushed what and when, with a button that undoes a force push or a deletion for 90 days
- a door for agents over MCP, limited to what their token opens: they read the repositories, comment on pull requests, suggest
  fixes that a person applies with a button, and work on branches of their own for which they open pull requests
- import of a repository with its whole history from GitHub or any other git server
- sync with a repository on GitHub, GitLab, Azure DevOps, Gitea or any other git server: both ways, or only one
- webhooks with the message format of GitHub, to start a CI job or a deployment after a push, and the results of that job beside
  the commit
- a log for admins of who changed which account, permission, token or setting
- weekly packing of repositories, and a page that shows admins what takes up the space
- a teaching mode that explains each page, for those new to git
- one container and one data folder; no database server, no internet access needed

The web interface is in Turkish. It follows the light or dark setting of the device, and a button switches it:

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/commits-dark.png">
  <img src="docs/screenshots/commits.png" alt="Commit history of a repository, with lines that show where branches left and were merged">
</picture>

Every file has a line of its own. Its stations are the commits that changed it, and the train takes you to the file as it
was that day:

<img src="docs/screenshots/file-line.gif" alt="A train riding between the stations of a file, while the code below changes to what it was at each of them">

More: [files and README](docs/screenshots/files.png), [a file's line](docs/screenshots/file-line.png),
[colours in code](docs/screenshots/colours.png), [search](docs/screenshots/search.png),
[a commit](docs/screenshots/commit.png), [changes side by side](docs/screenshots/side-by-side.png),
[statistics](docs/screenshots/stats.png), [finding a file](docs/screenshots/find.png), [branches](docs/screenshots/branches.png),
[a pull request](docs/screenshots/pull.png), [a comment on a line](docs/screenshots/line-comment.png),
[a fix suggested by an agent](docs/screenshots/agent.png),
[what is new since your last look](docs/screenshots/since.png),
[what waits for you](docs/screenshots/waiting.png), [editing a file](docs/screenshots/edit.png),
[solving conflicts](docs/screenshots/solve.png),
[a merge preview with a conflict](docs/screenshots/merge-preview.png),
[commits another branch lacks](docs/screenshots/cherry.png), [a cherry-pick preview](docs/screenshots/cherry-pick.png),
[permissions and branch rules](docs/screenshots/settings.png),
[sync with another server](docs/screenshots/sync.png),
[the list of pushes](docs/screenshots/pushes.png).

## Try it

With Podman, or with `docker` in place of `podman`:

```
podman run -d --name justgitnet -p 127.0.0.1:8085:8080 -v justgitnet-data:/data ghcr.io/anilkay/justgitnet
podman exec -it justgitnet JustGitNet admin create alice
```

The second command asks for a password and creates the first admin. There is no default account. Open
<http://127.0.0.1:8085>, log in and create a repository; its page shows the commands for the first push. Git asks for a
username and a password: enter an **access token** as the password. You create one on your account page, which opens when
you click your username.

If a password is lost: `podman exec -it justgitnet JustGitNet admin reset-password alice`

## Before others can reach it

**The application speaks plain HTTP, and git sends the access token with every request.** Put a reverse proxy that handles
HTTPS in front of it (Caddy, nginx, a Cloudflare tunnel, ...) and do not open port 8080 to the internet.

The proxy should

- send `X-Forwarded-For` and `X-Forwarded-Proto`. **They are believed only if the proxy runs on the same machine, outside of a
  container, or if you name its network**, for example `-e JustGitNet__TrustedProxyNetworks__0=10.89.0.0/24` for a container
  network. Otherwise all visitors count as one for the login limit, and cookies and links are those of plain HTTP. The log
  names the address of a proxy that is not known. Do not name a network that your users are in.
- belong to an address that is set as `PublicUrl`. If that one starts with `https://`, the cookies are marked as HTTPS only even
  when the proxy does not say how the visitor came.
- keep the original `Host` header, or set `PublicUrl`, so that the clone addresses on the pages are right.
- allow large request bodies and not collect them first. In nginx: `client_max_body_size 0` and
  `proxy_request_buffering off`.

Cloudflare's Free and Pro plans refuse requests over 100 MB, so larger pushes fail there.

## The image

| What | Value |
|---|---|
| Image | `ghcr.io/anilkay/justgitnet:latest`, or a full commit id as the tag |
| Port | 8080, plain HTTP |
| Volume | `/data`, everything that must be kept |
| User | `app` (UID 1654), not root |
| Health check | `wget -q -O /dev/null http://127.0.0.1:8080/health` |

The application closes `/data` to other users of the machine. The volume must allow programs to run (no `noexec`), because git
runs a small hook there; otherwise the server does not start.

Only one container at a time may use a volume. Database changes are applied at startup.

## Settings

All of them are optional. In a container they are environment variables such as `JustGitNet__PublicUrl`; elsewhere they
can also go into the `JustGitNet` section of `appsettings.json`.

| Setting | Default | Meaning |
|---|---|---|
| `DataPath` | `justgitnet-data`, in the image `/data` | Database, repositories and session keys |
| `GitPath` | `git` | The git executable |
| `MaxPushBytes` | `2147483648` (2 GB) | Largest push, measured after decompression |
| `IdleTimeout` | `00:10:00` | How long a client may stay silent in the middle of a request |
| `PublicUrl` | taken from the request | Start of the clone addresses, e.g. `https://git.example.com` |
| `AllowedPrivateNetworks` | none | Private networks the server may call when a user names an address there, e.g. `JustGitNet__AllowedPrivateNetworks__0=10.20.0.0/16` |
| `TrustedProxyNetworks` | loopback | Networks whose forwarded headers are believed, e.g. `JustGitNet__TrustedProxyNetworks__0=10.89.0.0/24` |

## Who may do what

| | Read | Write | Write + force | Owner | Admin |
|---|:-:|:-:|:-:|:-:|:-:|
| Look at it, `clone`, `fetch` | ✓ | ✓ | ✓ | ✓ | ✓ |
| Push, create branches, push and delete tags | | ✓ | ✓ | ✓ | ✓ |
| Force push, delete branches | | | ✓ | ✓ | ✓ |
| Manage access and branch rules, delete the repository | | | | ✓ | ✓ |
| Grant force permission, manage users | | | | | ✓ |

A **branch rule** narrows this down. Only the users listed in it, the owner and admins may push to a branch it matches:

| Rule | Who can push | Force |
|---|---|---|
| `main` | Ayşe | nobody |
| `release/*` | Ayşe, Mehmet | Mehmet |
| *(no rule)* | everyone with write access | those with force permission |

A rule is a full branch name, or a beginning followed by `*`. The full name wins over a pattern, and a longer pattern
over a shorter one. An empty `*` rule closes every branch that has no rule of its own. Upper and lower case are treated
as the same. Tags have no rules.

A rule can also ask for a **pull request**, with up to five approvals. Then nobody pushes to such a branch, not even the owner
or an admin; those listed merge pull requests into it. Only approvals by people with write access count, not the one of whoever
pushed the last commit, and none from before that commit. If somebody has asked for changes, that person has to approve first.

Such a rule can also name up to 10 **checks**, the results of your build server. All of them must have passed on the last commit
before anybody can merge. A result does not count if it comes from whoever opened the pull request or pushed that commit, unless
that is the owner or an admin. So give the build server an account of its own, or a token of the owner. A name nobody ever
reports keeps the branch closed until it is taken out of the rule.

If one push contains several branches, those you may not push to are refused and the others go through; with `--atomic`
nothing goes through. Force is the
exception: when it is missing for any branch in the push, no branch in that push is rewritten. Push the permitted branch
on its own.

## Working at the same time

Any number of people may clone, fetch and push at once. Pushes to different branches do not get in each other's way.
When two people push to the same branch, the first one wins and the other is refused, as on any git server. Nothing is
lost: run `git pull --rebase` and push again.

Only a force push can remove someone else's commits, and only those an admin allows can do one. For them,
`--force-with-lease` is the safer choice: it stops when the branch has commits they have not seen yet.

## Files, and where each line of code got on

"Dosyalar" shows the folders and files of a branch, with the README below them. "Dosyalar" on a commit's page shows them as
they were at that commit.

Above a file is its line, as on a transit map. Each station is a commit that changed the file, up to 20 of them; "…" leads
to earlier ones. Choose a station and the train rides there: the file is shown as it was, with the lines that got on at
that station marked. The colour beside every line of code is the one of its station. Point at a station to see its lines, or
at a line to see its station. In git's words this is `git log` and `git blame` of one file at once.

- A file starts a new line when it is renamed.
- If finding the history takes longer than 4 seconds, the file is shown without it.
- Code is coloured in about 45 languages, from Java, C#, Python and TypeScript to YAML, SQL and Dockerfiles, and so are the
  changes on a commit's page and the code blocks of a README. The language is recognised by the file's name, or by its first line (`#!/usr/bin/env python3`).
  The colours follow words, not meaning, and lines over 5,000 characters stay plain.
- Pictures in a README are shown if they are in the repository. Those from other sites are links, so that no other server
  learns who reads the page. HTML in a README is left out.

"Düzenle" above a text file opens it for small changes. "Kaydet" makes a commit in your name, on the same branch if you may push
to it, or on a new one from which you open a pull request. If others have changed the file meanwhile, git merges the two; where that is not
possible, nothing is saved and your text stays on the page. Lines you did not touch keep their bytes, line ends included. Files that are not
UTF-8 text or are over 1 MB cannot be edited there, and new files need a push.

## Before a merge or a cherry-pick

"Merge önizle" in the branch list shows what merging a branch would change, and which files would conflict. Any two
branches can be compared this way.

"Eksik commit'ler" next to it lists the commits of one branch that the other lacks, like `git cherry`. Those whose change
was already taken over, under another id, are marked. "Cherry-pick önizle" there, or on a commit's page, shows what taking
that one commit into a branch would change, with the commands for it.

These pages only look. Cherry-pick with git on your own machine and push the result; for a merge, open a pull request or do
the same.

## Pull requests

After the first push of a branch, git prints the address where a pull request can be opened. Everyone who can read the
repository may open one, comment, approve it or ask for changes. Merging needs the permission to push to the receiving
branch, so a branch rule on `main` also decides who can merge into it. Approvals and results of checks are
for information, unless the rule of the receiving branch asks for them.

You can choose who should review it, and call anybody who can read the repository by writing `@name` in a text. There is no e-mail:
such a pull request appears on their home page under "Sizi bekleyenler", with a word about why. So do those nobody has reviewed yet,
answers to you, new commits after your review, and suggestions to your own pull requests. What you have dealt with leaves the list by itself.

"Merge et" makes a merge commit, or a single commit with all changes; that one names everybody else who worked on it in
`Co-authored-by` lines, as GitHub does. If you merge with git and push, the pull request ends by itself.

With a conflict, "Burada çöz" shows each place that both branches have changed, side by side. Take one side or both, or write the
lines yourself. The answers become a merge commit on the branch of the pull request, never on the receiving one. Whoever may
not push to that branch does not get the button. A deleted file, a picture, or more than 20 files or 100 conflicts are left to git on your own machine; the page has the
commands.

To comment on a single line, click its number in the changes. The comment moves along when the branch gets new commits, until
that line itself changes. Others can answer it, and it can be marked as done.

When new commits arrive after your review, "Ne değişti?" shows only what is new to you. It compares what the merge would have
brought then with what it brings now, so a rebase or a merge from `main` adds no noise.

## Learning git

The cap in the header turns on **teaching mode**: each page then explains what it shows, with the git command for it. It
is off at first, and the browser remembers the choice.

The **Git hattı** ("git line") has eight stations, from the first token to the first tag. A station lights up when you
have really done that step. Everyone sees only their own line; there are no rankings. Each user can turn it off on the
account page.

[Teaching mode](docs/screenshots/teaching.png), [the git line](docs/screenshots/journey.png)

## Access tokens

Git accepts access tokens only; the password works on the web pages only. Create a token for each device or CI job on
the account page. It is shown once. When a device is lost, revoke its token there and the others keep working.

A token opens either every repository you may open or a single one, which suits CI jobs. It can also be limited to reading:
`clone` and `fetch` work, `push` is refused. Two more kinds are for [agents](#agents).

A token gives its user's own rights in git and does not expire. Changing your password keeps your tokens; when someone
else has to reset it, the tokens are deleted.

Git asks every time unless a credential helper remembers the token, for example
`git config --global credential.helper cache` on Linux or Git Credential Manager on Windows.

## Bringing a repository from elsewhere

On "Yeni repo", open "Başka bir sunucudan içe aktar" and enter the clone address. For a private repository add a token of
that server; it is used once and not stored. All branches and tags come with their history, so commit ids stay the same and existing
clones only need `git remote set-url origin <new address>`.

Issues, pull requests and Git LFS files do not come along. For a server in your own network, see `AllowedPrivateNetworks` in
the settings.

## Sync with GitHub and others

"Senkron" on a repository's settings page keeps it the same as a repository on another server. Choose a direction:

| Direction | What happens |
|---|---|
| İki yönlü | A push here goes there, a push there comes here |
| Yalnızca buradan oraya | The other one is a copy of this one |
| Yalnızca oradan buraya | This one is a copy of the other one. A public repository needs no token |

Branches, tags and their commits are synced, with every push, force push and deletion. Issues, pull requests and Git LFS files are not.
What is pushed here is sent at once. The other server is asked every five minutes, and at once with "Şimdi eşitle".

It takes the clone address and a token of the other server. Give the token access to that one repository only:

| Server | What the token needs |
|---|---|
| GitHub | A fine-grained token with *Contents: Read and write*, and *Workflows: Read and write* if there are files in `.github/workflows` |
| GitLab | A project access token with `write_repository` |
| Azure DevOps | A personal access token with *Code: Read & write*. Paste the address as "Clone" shows it |
| Gitea, Forgejo | A token with *repository: Read and Write* |
| Bitbucket | A repository access token with *Repositories: Write*; the username is `x-token-auth` |

**Nothing is overwritten that has changed on both sides.** Such a branch stays as it is on each side, and the settings page names it.
Merge one into the other and push, and they are the same again. What the sync changes here is in the list of pushes with the name
of the other server, and a force push or a deletion that came from there can be undone like any other.

Keep in mind:

- Branch rules, required reviews and the check for keys and passwords hold for pushes to this server. What comes from the other one
  was accepted there, so protect the branch there as well.
- If the other repository is public, so is your code.
- It does not replace a backup, because users and permissions are not in it, and a deletion is synced too.

## Webhooks

An owner can add addresses on a repository's settings page. Each of them gets a `POST` after every push, with the fields and
headers of GitHub's `push` event, so most CI and deployment tools that know GitHub understand it. One request is sent for each branch or tag.
Pull requests send a `pull_request` event when they are opened, closed, merged or reopened.

Check the signature on the other side: `X-Hub-Signature-256` is the HMAC-SHA256 of the body with the key that is shown once
when you add the webhook. "Dene" sends a `ping`, and the page shows how the last message went. If the other side does not
answer, there are two more attempts within about a minute.

**Set `PublicUrl` if you use webhooks.** Without it, the addresses in a message, such as `clone_url`, start with the host name that
the client named in its push, and whoever may push could name another one.

The server calls public addresses only, over HTTPS. For a CI server in your own network, an admin has to open that network
with the setting `AllowedPrivateNetworks`. Do not open the network where your databases are.

## Results of a build server

JustGitNet runs nothing itself, but shows what your CI found out: a mark in the list of commits, and the details on the page of
the commit and of its pull request. The address and the fields are those of GitHub's commit statuses. Use an access token that may
write, best one for this repository only:

```bash
curl -H "Authorization: Bearer $TOKEN" https://git.example.com/api/v3/repos/ali/proje/statuses/$COMMIT \
  -d '{"state": "success", "context": "tests", "description": "212 passed", "target_url": "https://ci.example.com/118"}'
```

The state is `pending`, `success`, `failure` or `error`. A later result with the same `context` replaces the earlier one, if it
comes from the same user or the owner. The results are for information, unless a [branch rule](#who-may-do-what) names them. Then those
of the people who wrote the code do not count.

## Agents

Agents such as Claude Code can read the repositories over the [Model Context Protocol](https://modelcontextprotocol.io) at
`/mcp`, with the same access tokens as git:

```
claude mcp add --transport http justgitnet https://git.example.com/mcp --header "Authorization: Bearer jgn_..."
```

They can list repositories, branches, folders and commits, read and search files, search commit messages, see what a commit changed, find which
commit a line came from, and read pull requests.

They can also take part in a pull request: comment on it as a whole or on single lines, answer, and suggest other lines for up to
50 lines at a time. Ask, for example, "review pull request 3, write the problems on their lines and suggest fixes". What they
write is marked as theirs, with the name of the token, so call it something like `claude-code`. A suggestion changes nothing
until someone who may push to the branch presses **Uygula**, which makes a commit with the agent as co-author.

An agent can also do a whole task: it pushes a branch with git and opens a pull request for it, which then waits for you on your
home page. For this, create a token with the right **Agent**. It pushes only to branches whose names begin with `agent/`, whatever
you yourself may do, and cannot skip the check for keys and passwords.

### Teaching the agent

The server explains to agents how to review a pull request, how to do a task and open one, and how to answer a review: in which
order, how to weigh a finding, when to suggest a fix. There are three ways to it, all with the same text:

- **Nothing to install.** Every connected agent is told to call the tool `read_guide` before such work.
- **Commands.** Clients that support MCP prompts offer them. In Claude Code:

  ```
  /mcp__justgitnet__review_pull_request alice/website 3
  /mcp__justgitnet__do_task alice/website
  /mcp__justgitnet__answer_review alice/website 3
  ```

- **A skill**, which the agent finds by itself whenever a task fits. Your server writes its own address into it:

  ```
  curl -fsS --create-dirs -o "$HOME/.claude/skills/justgitnet/SKILL.md" https://git.example.com/mcp/SKILL.md
  ```

  Put it into a repository as `.claude/skills/justgitnet/SKILL.md` and everybody's agent has it there. It holds no secret and
  can be fetched without a login. It is a copy: fetch it again after an update of the server.

### What an agent may do

| Right of the token | Read | Comment, suggest | Push to `agent/...`, open pull requests | Push everywhere you may |
|---|:-:|:-:|:-:|:-:|
| Only reading | ✓ | | | |
| Reading and commenting | ✓ | ✓ | | |
| Agent | ✓ | ✓ | ✓ | |
| Reading and writing | ✓ | ✓ | ✓ | ✓ |

No token approves or merges. A pull request of your agent counts as yours, so if a rule asks for an approval, somebody else
has to give it. Give agents one of the first three, and limit it to one repository.

What an agent reads was written by whoever may push. A file can contain text that tries to give it orders; the server says
so to the agent, but cannot prevent it from listening. An agent that listens could write what it reads in one repository into a
comment in another, which is one more reason for a token that opens a single one.

## When someone pushes the wrong thing

Each repository has a page that lists its pushes. After a force push or a deletion it has a button that puts the branch or
tag back, as long as nobody has pushed to it since; otherwise it opens the old commits as a new branch. This needs the same
permission as the push itself, and can be undone too.

The server therefore keeps such commits for 90 days, hidden from git clients. So a force push does not remove a password or
key that was pushed by mistake: treat it as leaked and replace it.

## Keys and passwords in a push

Before the server accepts a push, it looks for private keys and for tokens of about 20 kinds (GitHub, GitLab, AWS, Google,
Slack, Stripe, npm and others, and its own) in every line the new commits add. If it finds one, the push is refused:

```
remote: JustGitNet: Push reddedildi: içinde şifre ya da anahtar var.
remote:   config/app.env, satır 2 (commit 1a2b3c4): GitHub token'ı
```

Take it out of that commit, with `git commit --amend` or `git rebase -i`; a new commit that deletes it is not enough. If it
is not a real one, `git push -o sifre-degil` skips the check for this push, and the list of pushes shows that.

Binary files, files in UTF-16 and big ones are looked at too. If all of it takes longer than five minutes, the push is refused; send it in
parts, or skip the check as above.

This is a safety net, not a guarantee: a plain `password=...` and what is inside of a zip file are not recognised. A key
that has been anywhere else should be replaced in any case.

## Disk space

Admins find a page "Disk" in the header: free space, the size of every repository, and a button that packs one with `git gc`.
Repositories that have changed are packed once a week without it. The home page warns admins when less than 2 GB or 5% is free.

## Backup

One command writes users, permissions and all repositories into one file. The application goes on working meanwhile:

```
podman exec justgitnet JustGitNet admin backup - > justgitnet-backup.tar.gz
```

Leave out `-t`, which would damage the file. The exit code is 0 only if everything is in it, so a scheduled job can tell. If
git cannot read a repository, the others are still saved and the command names the broken one.

To restore, begin with a new, empty volume. Data that is already there is never overwritten:

```
podman run --rm -i -v justgitnet-new:/data ghcr.io/anilkay/justgitnet admin restore - < justgitnet-backup.tar.gz
```

Then start the application with that volume. Passwords and access tokens work as before; everyone logs in again, because the
backup leaves out the session keys. A token revoked or a user disabled after the backup was made is valid again.

Webhooks and tokens for syncing have to be entered again after a restore: their secrets are encrypted with a key that is
not in the file.

The file holds the code, password hashes, and hashes of access tokens, so keep it as safe as the server itself. It is an
ordinary `tar.gz` with a [git bundle](https://git-scm.com/docs/git-bundle) of each repository: `git clone 1.bundle` opens
one without JustGitNet. Try a restore now and then; a backup that was never restored is only a hope.

## Run from source

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download) and git 2.40 or newer, on Windows or Linux.

```
dotnet run --project src/JustGitNet -- admin create alice
dotnet run --project src/JustGitNet
```

The application listens on <http://localhost:5080> and keeps its data in `src/JustGitNet/justgitnet-data`.

```
dotnet test
```

The tests use a real git client against the running application and push a 100 MB file; they take about a minute.
`ENGINE=podman tests/container/smoke.sh IMAGE` checks a container image.

To install it without a container, run `dotnet publish src/JustGitNet -c Release -o <folder>` and start `JustGitNet` in
that folder, for example from a systemd unit; as a Windows service it needs a wrapper. It then listens on port 5000 of the local machine; `ASPNETCORE_HTTP_PORTS=8080` opens another
port on all network interfaces.

The [design](docs/superpowers/specs/2026-12-23-git-hosting-design.md) explains the decisions behind all this.

## Security

Please report vulnerabilities [privately](SECURITY.md).

## License

[MIT](LICENSE)
