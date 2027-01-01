# JustGitNet: Design

Date: 2026-12-23
Status: Core design approved. Later additions await review: branch rules (4.1), container (8.1) and public repository (8.2).

Items marked **[Decision]** were not discussed; they were chosen while writing and are open to objection.

## 1. Purpose

A git-only hosting application that lets a small team keep its code on its own server. The assumed motivation is to work without the extras of tools such as GitHub or GitLab.

### In scope

- Login and user accounts
- Authorization per repository and per branch
- `clone`, `fetch` and `push` over HTTP(S)
- A small web interface showing commit history, what a commit changed, files with their history, branches, and what a merge or a cherry-pick would change
- Pull requests: asking for a merge, talking about it, and merging on the web
- Agents over MCP: reading, comments on pull requests, suggested fixes, and pull requests from branches of their own
- Small changes to a text file, and solving the conflicts of a pull request, on the web
- Webhooks, which tell other programs about a push, and an address where those say how the commit did
- Help for those new to git: short lessons on the pages and a personal line of first steps
- Running as a single container with no external dependencies

### Out of scope

- Issues, wiki, CI, stars, forks
- Creating, renaming, deleting or uploading files on the web; searching several repositories at once, commit messages or the past
- SSH, Git LFS, two-factor authentication, external login (OAuth/LDAP)
- Open registration, sending email, publicly readable hosted repositories
- Transferring the ownership of a repository
- A general-purpose REST API; changing files, branches or settings over MCP, and approving or merging there

Releases with files or notes of their own are out of scope too; the interface lists the tags that git has.

## 2. Approaches

| Approach | Pros | Cons |
|---|---|---|
| **A. ASP.NET Core + the `git` executable** (chosen) | Git itself runs the protocol, full client compatibility, little code | Git must be installed on the server |
| B. ASP.NET Core + LibGit2Sharp | No separate process for reading repositories | Does not provide the server side of the git protocol; we would have to write it |
| C. An existing product (Gitea/Forgejo) with extras disabled | No code to write | Brings the upkeep and interface of a large product; never quite as simple as wanted |

## 3. Users and login

- User fields: username, password hash, is admin, is active, creation date.
- Only an admin creates accounts and sets the first password. Users can change their own password.
- Username: lowercase letters, digits and hyphens; 1-39 characters; cannot start or end with a hyphen. It never changes. `login`, `logout`, `account`, `admin`, `repos`, `new`, `error`, `health` and the names of static file folders are reserved.
- **[Decision]** Passwords are at least 10 characters, with no other rules. They are stored with the ASP.NET Core Identity password hasher.
- **[Decision]** Users are deactivated, never deleted, so their repositories are not orphaned. The last active admin cannot be deactivated or lose the admin role.
- The **first admin** is created with a command on the server. The password is prompted for, not passed on the command line:

  ```
  JustGitNet admin create alice
  JustGitNet admin reset-password alice
  ```

  While there are no users, the login page shows this command. There is no web setup screen, because whoever reached it first would become admin.

### Sessions

- Web: a cookie that is `HttpOnly`, `SameSite=Lax`, and `Secure` over HTTPS, or if the request is for the host of a `PublicUrl` that starts with `https://`; 14 days, extended with use.
- When a password changes or an account is deactivated, web sessions become invalid on their next request.
- **[Decision]** After 5 failed attempts within 15 minutes for the same username and IP pair, `429` is returned for 15 minutes. So it is after 100 failures for a username from everywhere, and after 50 from one address with any username, since addresses can be many or, behind a proxy that is trusted too widely, made up. These two do not hold for the address from where that user logged in last; otherwise anybody could lock anybody out. The counters live in memory and reset on restart. They cover the web login only. Whoever changes their password gets five attempts at the current one in the same way.
- The error message does not reveal whether the username or the password was wrong, or that the account is deactivated.

### Access tokens

Git uses HTTP Basic with the username and an **access token**. The password works on the web pages only, and tokens work in git and for agents (section 6.1) only.

- Users create and revoke their own tokens on `/account`. Each has a name, such as the device it is for. Nobody else sees them, admins included.
- A token is `jgn_` followed by 40 random letters and digits. It is shown once, right after its creation; only its SHA-256 hash is stored.
- A token opens either every repository its user may open, also later ones, or a single repository chosen when it is created. The choice cannot be changed. For any other repository, a single-repository token gets the same `404` as for a missing one.
- **[Decision]** A single-repository token still belongs to the user who created it, so branch rules and force permission apply as usual. Anyone who can open a repository can create one for it. It is deleted with the repository.
- A token may read and write, work as an agent, read and comment, or only read. The two in the middle are for agents (section 6.1). With the last two both requests of a push get `403`, whatever its user may do. That of an agent pushes to branches that begin with `agent/` and nowhere else, tags included, and only as far as its user may; it cannot skip the check for secrets (6.2). The choice cannot be changed. Tokens from before this choice read and write.
- A token gives its user's own rights in git, no more. A revoked token, or one of a deactivated user, is refused on the next git request.
- **[Decision]** Git never checks a password, not even to say that it was the right one. It is therefore no place to guess passwords, needs no attempt limit, and an old password saved in a git client cannot lock its user out of the web login.
- **[Decision]** Changing one's own password keeps the tokens; the page says so and lists them. When a password is reset, by an admin or with the command, the user's tokens are deleted, because the account may be in the wrong hands.
- **[Decision]** Tokens do not expire. The page shows when each was last used. A user can have at most 50.

## 4. Authorization

Every hosted repository is private and has one owner. The owner grants other users read or write access. A user with write access can additionally be given **force permission** for that repository; only an admin can do this.

| Action | Read | Write | Write + force | Owner | Admin |
|---|:-:|:-:|:-:|:-:|:-:|
| See the repository, commits and branches | ✓ | ✓ | ✓ | ✓ | ✓ |
| `clone` / `fetch` | ✓ | ✓ | ✓ | ✓ | ✓ |
| Open pull requests, comment, review | ✓ | ✓ | ✓ | ✓ | ✓ |
| Normal `push`, creating branches, tag operations, merging a pull request | | ✓ | ✓ | ✓ | ✓ |
| Force push and branch deletion | | | ✓ | ✓ | ✓ |
| Manage read/write access and branch rules | | | | ✓ | ✓ |
| Grant and revoke force permission | | | | | ✓ |
| Delete the repository | | | | ✓ | ✓ |
| Manage users | | | | | ✓ |

The write and force columns apply to branches without a rule; section 4.1 governs branches that have one.

- Force permission is off by default. The repository owner can see who has it but cannot change it.
- **[Decision]** Deleting a branch also requires force permission. Otherwise the restriction could be bypassed by deleting a branch and pushing it again.
- **[Decision]** Owners have force permission in their own repositories, since they can already delete the whole repository.
- **[Decision]** Deleting and moving tags does not require force permission. Git's built-in restrictions cover branches only.
- If write access is reduced to read or removed, the user's force permission and entries in branch rules are deleted too. They do not come back on their own when access is granted again.
- **[Decision]** Admins have full access to all repositories. This is the only way to manage the repositories of a deactivated user.
- **[Decision]** Every active user can create repositories under their own name.
- Authorization is decided in one place; the web pages and the git endpoints use the same code.

Responses:

| Situation | Web | Git |
|---|---|---|
| Not logged in | Redirect to the login page | `401` + `WWW-Authenticate: Basic` (whether or not the repository exists) |
| No such repository, or no read access | `404` | `404` |
| Can read, but not allowed to do this | `403` | `403` |
| Can write, but may not push to or force that branch | (no web equivalent) | Only that branch is refused with `remote rejected`; the HTTP response is `200` |

### 4.1 Branch rules

A rule is a branch name or pattern plus the list of users who may push to the matching branches. Example:

| Rule | Who can push | Force |
|---|---|---|
| `main` | Ayşe | Nobody |
| `release/*` | Ayşe, Mehmet | Mehmet |
| (branches without a rule) | Everyone with write access | Those with repository-level force permission |

- Only listed users can create and update a branch that matches a rule. A listed user must also have write access to the repository.
- A rule can be added for a branch that does not exist yet. It takes effect at once: only listed users can create that branch. Deleting a branch does not delete its rule.
- **[Decision]** On the settings page, an exact-name rule without a matching branch is labelled "branch henüz yok", which also makes typos easy to spot.
- Repository-level force permission does not apply to a branch that matches a rule; the rule's own force flag does. Only an admin sets this flag too. As at repository level, force permission includes deleting the branch.
- The list of a rule does not limit the repository owner and admins.
- A rule can demand a pull request with 0 to 5 approvals. A matching branch then changes only by merging a pull request on the web: every push that updates, rewrites or deletes it is refused, and so is undoing. Creating it by a push stays possible, for otherwise there would be nothing to open a pull request into. Those listed in the rule may merge.
- **[Decision]** This demand holds for the owner and admins too. They can take it out of the rule, which the log of changes then shows.
- **[Decision]** An approval counts if it is of the source's current commit, by somebody who has write access now and whose account is active, and not by whoever pushed that commit; the author cannot approve anyway. A request for changes by somebody with write access holds the merge up until the same person approves.
- Such a rule can also name up to 10 checks (section 6.4). Each must have the state `success` on the source's current commit before the merge. **[Decision]** A result does not count if it was sent by the one who opened the pull request or pushed that commit, or by somebody who may not write. Those of the owner and of admins always count, since they could change the rule as well. The settings page offers the names that have been reported. The page of the pull request names everything that is missing at once.
- **[Decision]** The results come from anybody with a token that may write. They guard against mistakes, not against somebody who has write access and cheats.
- **[Decision]** A pattern is either an exact name or has a single `*` at the end (`release/*`, `*`). When several rules match, the exact name wins, then the longest pattern. For example, if the `*` rule is empty and the `dev` rule lists Ali, Ali can push only to `dev`.
- **[Decision]** A rule's pattern cannot be edited; the rule is deleted and created again. Otherwise an owner could extend force permission granted by an admin to other branches.
- **[Decision]** Matching ignores case. On Windows and macOS, a push to `MAIN` would reach the file of the `main` branch. There, a push is refused that names a branch or tag which exists in other upper and lower case.
- **[Decision]** Read access stays at repository level: anyone who can read the repository sees all branches. Rules do not cover tags.
- A push with `--atomic` that contains a branch the user may not push to is refused as a whole.

## 5. Repositories

- Address: `/{owner}/{repo}`; git address: `https://{host}/{owner}/{repo}.git`.
- Repository name: ASCII letters, digits, `-`, `_`, `.`; 1-100 characters; starts with a letter or digit and cannot end with `.git`. It is shown as typed, ignores case in addresses, and is unique per owner on that basis (`JustGitNet` and `justgitnet` are the same repository).
- Stored on disk as `repos/{id}.git`. A name supplied by a user never becomes part of a file path.
- **Creation:** `git init --bare --template= -b main`. If any step fails, neither a database record nor a folder is left behind.
- **Description:** One line of up to 200 characters, set by the owner or an admin when creating the repository or later. It is shown on the home page and above the pages of the repository.
- **Renaming:** By the owner or an admin. Everything stays with the repository, because the folder is named after its id. **[Decision]** The old address leads nowhere: a redirect would stop working without notice as soon as someone creates a repository with the old name.
- **Archiving:** An archived repository can be read, cloned and searched as before, but nobody, admins included, can push to it, undo a push or import into it. The refusal says why. The owner or an admin takes it out of the archive again. On the home page archived repositories come last.
- **Deletion:** Permanent. The user types `owner/repo` to confirm. The record is deleted first, then the folder. If the folder cannot be deleted, the error is logged and the repository is inaccessible anyway. Git objects are read-only on Windows, so that attribute is cleared before deletion.
- **Default branch:** Initially `main`. If `HEAD` points to a branch that does not exist after a push, the first of `main`, `master` or the alphabetically first branch is chosen. Otherwise a repository whose first push was `master` would clone empty.
- The default branch cannot be deleted by a push, even with force permission (git's own behavior).

### 5.1 Record of pushes

- Every push that changes something is recorded: user, time, and for each ref its old and new commit, what happened to it (created, updated, rewritten, deleted) and how many commits it gained and lost. Everyone who can read the repository can see the list.
- What a push has changed is read from git's own report to the client. Refs that git or a rule refused are not recorded, and "last push" does not move for them. If the client disconnects, the push is still recorded.
- Before git takes a push, the server makes a hidden ref (`refs/justgitnet/kept/...`) for the old commit of every ref that is to be moved or deleted. After the push it removes those that are not needed. Afterwards would be too late, because git cleans up at the end of a push.
- Hidden refs are neither listed nor served to clients, and a push to them is refused. They are part of a backup.
- **Undo:** puts a branch or tag back to its old commit, if it is still where that push left it. It is a push of its own in the list and can be undone. It needs the permission the same push would need: force for a rewritten branch, push for a deleted one.
- If the branch has moved on, the old commits can be opened as a new branch, `{branch}-kurtarilan-{short id}`. This changes nothing else.
- **[Decision]** Old commits are kept for 90 days. Hidden refs older than that are removed at the next push to the repository; the record stays.
- **[Decision]** Of a push that changes more than 200 refs, the first 200 are recorded and can be undone. For the others there is only their number.

### 5.2 Upkeep

- Once a week, a repository that has changed since the last time is packed with `git gc`, one repository after the other. Commits that the record of pushes keeps stay; those older than 90 days are let go here too.
- Admins see the free space, the size of each repository and of the database, and folders that belong to no repository. Such a folder is named and never deleted, because it may hold someone's work.
- When less than 2 GB or 5% of the disk is free, admins read it on the home page.
- **[Decision]** There is no size limit for a user or repository. In a small team the list of sizes is enough.

### 5.3 Pull requests

A pull request asks for one branch (the source) to be merged into another (the target) of the same repository. It has a title, a description, and a number that counts from 1 in each repository.

- Everyone who can read the repository may open one, comment, approve it or ask for changes. Nobody reviews their own. The author and those with write access may edit, close and reopen it. In an archived repository nothing can be done.
- A comment can be on a single line of the changes, before or after them. It keeps the line and up to three before it. Others answer below it, and who began it or may edit the pull request marks it as done. The page shows it below its line and in the talk.
- The author and those with write access choose who should review it, among all who can read the repository. `@name` in a description or comment calls such a person; other names stay plain text. Both lead to the list of what waits for that user (section 7). Whoever loses access is no longer listed.
- **[Decision]** Such a comment moves with its line when the branch gets new commits, and is found again by its text, not by its number. Once the line has changed, the comment is only in the talk, with the old line and the mark "eski hâli için". Comments that are not done do not stop a merge.
- An agent's comment can suggest other lines for up to 50 lines that end with its own. Whoever may push to the source applies it with a button. That makes a commit in their name, with the agent as co-author, which is recorded like a push and checked for secrets.
- **[Decision]** Git merges the suggestion into the branch as it is by then, so it still fits after commits elsewhere in the file. If its lines have changed, or a line right beside them, it is refused and nothing happens. Encoding, line ends and the byte order mark of the file stay as they are.
- **[Decision]** Merging needs the same permission as a push to the target, branch rules included. Approvals only inform, unless the rule of the target demands them (4.1).
- A conflict about lines of text can be solved on a page by whoever may push to the source. For each place that both sides have changed, one side is chosen, or both one after the other, or other lines are written. The answers become a merge commit on the source, with the source's commit as its first parent; the target stays as it is. It is recorded like a push and checked for secrets.
- **[Decision]** The page is computed from the two commits, and an answer to other commits than the current ones is refused. Git's marks carry the ids of the commits, so no line of a file is taken for one; if somebody wrote such a line there on purpose, the conflict is left to git. Deleted files, binary files, files over 1 MB, more than 20 files or 100 conflicts, and places where the middle mark is not clear are left to git.
- Whoever said something about an older commit of the source is shown how many commits are new, and gets a page with only the changes since. It compares two merges into the target as it is now, one with the older commit and one with the current one, so that changes of the target, merged or rebased into the source, are left out. With a conflict in either, the two commits themselves are compared. The page opens only for commits that a review or a comment in the pull request is about.
- **[Decision]** Two ways to merge: a merge commit, which is always made, or a single commit with all changes (squash) whose author is the author of the source's last commit. The committer is the user who merged. The message holds the title and the number, and a `Co-authored-by` line for everybody else who worked on the commits. Such lines in the description of the pull request are quoted, so that it cannot name authors.
- Deleting the source after the merge is offered to those who could delete it with git. The default branch is never offered.
- Nothing is merged when there is a conflict, when the source has changed since the user loaded the page, when it was closed meanwhile, or when the source or the target moves at the same moment. An approval of a source that has changed is refused in the same way, and older ones are marked as given to an earlier state.
- A merge on the web is a push: it is in the record, can be undone, and is told to webhooks and the sync.
- If a push with git brings the source into the target, the pull request counts as merged. If one of its branches is deleted, it is closed, and can be reopened when the branch is back.
- **[Decision]** Only one can be open for the same two branches.
- When one ends, hidden refs (`refs/justgitnet/pulls/{number}/...`) keep its commits, so its changes stay visible after the branch is gone.
- Texts are Markdown of at most 20,000 characters, without pictures. All texts of a page share what looking for the ends of marks may cost, and each has a part of its own that is enough for what people write; links lead only to `http`, `https` and `mailto` addresses. Comments can be deleted by who wrote them, by the owner and by admins, as long as nobody has answered them; approvals and requests for changes stay.
- The first push of a new branch prints the address where a pull request can be opened.

## 6. Git access

Git's "smart HTTP" protocol:

| Request | Command run | Required access |
|---|---|---|
| `GET /{owner}/{repo}.git/info/refs?service=git-upload-pack` | `git upload-pack --stateless-rpc --http-backend-info-refs` | Read |
| `GET /{owner}/{repo}.git/info/refs?service=git-receive-pack` | `git receive-pack --stateless-rpc --http-backend-info-refs` | Write |
| `POST /{owner}/{repo}.git/git-upload-pack` | `git upload-pack --stateless-rpc` | Read |
| `POST /{owner}/{repo}.git/git-receive-pack` | `git receive-pack --stateless-rpc` | Write |

- The command list at the start of a push request (old id, new id, ref) is read and permission is checked for each branch. Git is made to refuse unauthorized pushes and deletions by passing `-c receive.hideRefs=<ref>` to `receive-pack`. That hides all names below the ref as well, so authorized ones among them (`a/b` with a refused `a`) are named again with `!`. Authorized branches in the same push go through.
- For each refused branch the user sees a message such as `JustGitNet: main branch'ine push yetkiniz yok.`
- If force permission is missing for any branch in the push, `-c receive.denyNonFastForwards=true` is added. Git does not apply this setting per branch: if branches with and without force permission are force-pushed together, the permitted one is refused too, and succeeds when pushed on its own.
- Permissions are read again on every push and are never written to the repository's config file.
- Other `service` values and old "dumb HTTP" requests are refused.
- The `info/refs` response starts with the `# service=...` pkt-line and a flush. Responses carry the correct `application/x-git-*` type and `Cache-Control: no-cache`.
- The `Git-Protocol` header is passed to the `GIT_PROTOCOL` environment variable only if it has the expected form (protocol v2).
- Clients may gzip large request bodies; the server decompresses them.
- Bodies and responses are streamed, never collected in memory.
- ASP.NET Core's default 30 MB limit is raised for `git-receive-pack`. **[Decision]** The limit is configurable and defaults to 2 GB. It also applies to the size after decompression. A body may take six hours at most.
- A user gets at most 8 git requests at the same time over all tokens; 40 more wait for their turn, and beyond that the answer is `429`. All users together get 32 at the same time; the rest waits. Failed logins with a token are logged at most 30 times a minute, with the number of those left out.
- `git` is started without a shell, with an argument list. If the client disconnects, the process is terminated.
- No hooks of the hosted repositories run. The only hook is the server's own, see section 6.2.

### 6.1 Agents (MCP)

`POST /mcp` speaks the Model Context Protocol over Streamable HTTP. There are no sessions and no streams: each request gets one JSON answer.

- Served are revision 2026-07-28, where every request says its version, and 2025-11-25 and 2025-06-18, which begin with `initialize`. For 2026-07-28 the headers must say the same as the body.
- The client sends an access token as `Authorization: Bearer`. It opens the same repositories as in git; others look like missing ones. The web session is not accepted. A request with an `Origin` other than the server's own gets `403`.
- The tools for reading are `list_repositories`, `list_branches`, `list_tags`, `list_files`, `read_file`, `search_code`, `list_commits`, `show_commit`, `find_line_origins`, `list_pull_requests`, `read_pull_request` and `read_guide`. Those for writing are `comment_on_pull_request`, `comment_on_line`, `suggest_fix` and `answer_comment`, which need a token that may at least comment, and `open_pull_request`, which needs one of an agent or one that may write.
- The server also teaches how to work here: reviewing a pull request, doing a task and opening one, and answering a review. **[Decision]** There is one text (`AgentGuide`) and three ways to it: the tool `read_guide`, which works in every client and which the server's instructions name; the prompts `review_pull_request`, `do_task` and `answer_review`, which clients offer as commands; and a skill at `GET /mcp/SKILL.md`. The skill has the server's address in it and is served without a login, since it says nothing that this document does not.
- The arguments of a prompt end up in what the user seems to say, so only a repository's name and a number are accepted. The task itself is told in the conversation.
- An agent works on a branch `agent/...` that it pushes with git, and opens a pull request from it, with reviewers if it likes. The pull request belongs to the token's user, waits on that user's home page until looked at, and shows the token's name.
- **[Decision]** Over MCP an agent can say something, but change no file or branch. Changes go through git, where the branch rules, the force check and the record of pushes are, or through a person who applies a suggestion (section 5.3). An agent cannot approve, ask for changes, merge, delete or mark as done.
- A comment of an agent belongs to the token's user, who can delete it, and is shown under the token's name with the mark "agent". It does not count as a look of the user at the pull request. Agents can write 200 on one pull request, of the 1,000 there can be.
- A comment on a line names the last commit the agent has read. If there is a newer one, nothing is written. The answer repeats the line, so that a wrong number is noticed.
- A branch must be one from the list and a commit must be a full id that a branch or tag leads to, as on the pages. No text from an agent reaches git as an option, pattern or revision.
- Answers are plain text of at most about 60,000 characters. A longer one ends with how to get the rest. A wrong argument gets an answer that says what to do instead.
- A user gets at most 300 requests a minute and 4 at the same time over all tokens; beyond that the answer is `429`. The address for build servers (6.4) counts for itself.
- **[Decision]** Tool names, descriptions and answers are English, unlike the pages, because models read them. The server tells the agent to treat contents, descriptions and comments as data and not as instructions. What people wrote is indented in the answers, so that it cannot pass for a line of the server's own.
- **[Decision]** The protocol is implemented here and not with a library. The part needed is small.

### 6.2 Secrets in a push

A password that was pushed is hard to take back: the record of pushes keeps old commits, and whoever has fetched keeps them too. So the server looks for keys and tokens before git accepts a push.

- It looks at the lines that the new commits add, in every commit and not only the last one. Of a merge, only what the merge itself adds counts. Commits the server already has are not looked at again.
- It knows about 20 kinds by their form, such as private keys, GitHub, AWS and Slack tokens, and its own access tokens. **[Decision]** Texts that merely look random, or a `password = ...`, are not reported. A check that is often wrong is one that people learn to skip.
- If it finds something, the whole push is refused. The answer names file, line, commit and kind, never the secret itself.
- `git push -o sifre-degil` skips the check for one push. Everyone who may push may do so, and the list of pushes shows it.
- Git keeps the objects of a push in a folder of their own until its `pre-receive` hook has agreed, and deletes them otherwise. The server's hook only passes the question on to the application. It lives in the data folder, which therefore must allow programs to run. This is tried at every start, and if git does not run the hook, the server does not start.
- **[Decision]** After five minutes the check gives up and the push is refused. A person can send it in parts or insist with `-o sifre-degil`, which the list of pushes shows; an agent cannot. If the check itself fails, the push is refused too.
- Files whose changes git does not print, because they are binary, in UTF-16 or over 10 MB, are read as a whole. A key that such a file had before is no news.
- What is saved, solved or applied on a page is looked at before it gets into the repository, and refused if there was no time for that.
- Not looked at: the inside of compressed files such as zip or PDF, commit messages, and commits that came in by an import.

### 6.3 Calling other servers

Webhooks (6.4) call addresses that users type. The server stands where its users do not: next to databases, routers and a cloud's own services. So

- it calls public addresses only, and those only over HTTPS. Private networks are closed until an admin opens them with `AllowedPrivateNetworks`; there plain HTTP is allowed too.
- the address that was checked is the one it connects to, so a name cannot lead elsewhere the second time. Redirects are not followed.
- keys and tokens it has to use itself are stored encrypted. The key for them is in the data folder and not in a backup; after a restore they must be entered again.

### 6.4 Webhooks

An owner or admin adds up to 10 addresses to a repository. After each push that changed something, and after an undo, each of them gets a `POST` with JSON.

- **[Decision]** One request for each changed ref, with the field names and headers of GitHub's `push` event (`ref`, `before`, `after`, `commits`, `X-GitHub-Event`, `X-Hub-Signature-256`). Most programs that wait for a push already understand them. Of a push that changes more than 20 refs, the first 20 are told.
- When a pull request is opened, closed, merged or reopened, a `pull_request` event is sent in the same way.
- What happened before an address was added is not told to it.
- The secret for the signature is made by the server and shown once.
- Of the address, only the server is stored readable. The rest is often a secret itself, so the whole is encrypted like the tokens (6.3) and shown to those who manage the repository.
- An answer in the range 200-299 within 10 seconds counts as received. Otherwise there are two more attempts, after 10 and 60 seconds, unless the answer is a clear refusal such as `404`. Later messages to the same address wait meanwhile, so that an old one never comes last.
- The user who pushes does not wait for any of this. The settings page shows how the last attempt went, and a button sends a `ping`.
- **[Decision]** Waiting messages are kept in memory only. Those not sent before the server stops are lost.

#### Results of other programs

- `POST /api/v3/repos/{owner}/{repo}/statuses/{commit}` saves how a commit did, with the fields of GitHub's commit statuses: `state` (`pending`, `success`, `failure`, `error`), `context`, `description`, `target_url`. It needs an access token with write access, and never takes the web session.
- There is one result for each `context` of a commit; a later one of the same user or of the owner replaces it. Anybody who may write can replace one that came from whoever pushed the commit. A commit can have 50. The commit must be on a branch or tag, and is named by its full id. Links are `http` or `https` only.
- The results inform, and stop a merge only if the rule of the target names them (4.1). Nothing is run on the server.

### 6.5 Import

A repository can begin with the content of one on another git server, given its clone address and, if needed, a token.

- All branches and tags come with their history, and the default branch is the same. Only an empty repository can be filled, by its owner or an admin.
- It happens in the background; the page says so and shows the result. Meanwhile pushes to that repository get `409`. If it fails, the repository stays empty and the page has a form to try again.
- The token goes to git through its environment, not as an argument, and is never stored. If the server stops during an import, the user has to begin again.
- The rules of section 6.3 hold for git too: it is given the checked address, follows no redirects and speaks nothing but HTTP(S).
- An import that makes the repository grow beyond the maximum push size is given up, and so is a connection that stays nearly silent for a minute, and one that takes longer than three hours. At most two imports into the repositories of one user run at the same time. Imports, syncs and messages to webhooks do not wait for one another.
- **[Decision]** It is a copy and not a link: what changes on the other server later does not come along, unless a sync is set up (6.6). The imported commits are not in the list of pushes and are not checked for secrets.

### 6.6 Sync

An owner or admin can name a repository on another server that is kept the same as this one: both ways, only from here to there, or only from there to here.

- One other repository for each, with a token. Only a public repository that is read and never written needs none. The token is stored encrypted (6.3), and is used again without being typed only as long as the address stays the same.
- Synced are branches and tags. From here they are sent after each push, undo, merge and import. The other side is asked every five minutes, and at once when an owner presses the button. **[Decision]** It is asked and does not have to call: many of these servers stand in networks that the other cannot reach, and nobody has to set up a webhook.
- Hidden refs remember for each branch and tag where both sides were last equal (`refs/justgitnet/mirror/...`), and what the other side has (`refs/justgitnet/incoming/...`). If one side has changed since, the other follows, also with a rewrite or a deletion. If both have, the one that contains the other wins; something new counts for more than a deletion; otherwise nothing is changed and the settings page names the branch. So commits are never lost.
- What comes from there is in the list of pushes under the name of the one who set up the sync, marked with the other server's name, can be undone there, ends pull requests and is told to webhooks.
- **[Decision]** Branch rules and the check for secrets do not hold for it. The commits are public to the other side already, and refusing them would only leave the two apart.
- If the other repository is suddenly empty, nothing is deleted here. The default branch is deleted here only if the other side names another one.
- An archived repository is not synced.
- It happens in the background. If the other side cannot be reached, there are new attempts after a minute, ten minutes and an hour, and with each push; the time between two looks doubles with each failure, up to six hours. An unfinished one goes on after a restart.
- **[Decision]** The refs are sent one by one and not all or nothing: a branch that the other side refuses does not keep the others from arriving.

## 7. Interface

Plain, server-rendered pages. The interface language is Turkish. JavaScript is used only for the copy button, branch selection, filtering the repositories, the theme button, teaching mode, changes side by side, the keyboard, the window that finds a file and scrolling a file's line to its train. **[Decision]** The light/dark theme follows the device until the user switches it with the button in the header; the browser remembers the choice. **[Decision]** The look follows a transit map: branches are lines, commits are stations, the tabs of a repository are stops on a line. No fonts are loaded; headings use a road-sign typeface where the device has one. Pages are readable on a phone.

| Page | Content |
|---|---|
| `/login` | Username, password |
| `/` | Accessible repositories: name, access, description, time of last push; from six repositories on, a field that filters the list while typing; "Yeni repo" button; what waits for the user; the newest 5 other open pull requests and 8 pushes in them |
| `/repos/new` | Repository name and description, or the address of a repository on another server to begin with |
| `/{owner}/{repo}` | Commit history |
| `/{owner}/{repo}/commit/{id}` | One commit and what it changed |
| `/{owner}/{repo}/files/{path}` | A folder with its README, or a file with its line |
| `/{owner}/{repo}/edit/{path}` | Changes a text file |
| `/{owner}/{repo}/raw/{path}` | Downloads a file |
| `/{owner}/{repo}/branches` | Branch list |
| `/{owner}/{repo}/pulls` | Open, merged and closed pull requests, 30 per page |
| `/{owner}/{repo}/pulls/new` | Choose two branches and open a pull request |
| `/{owner}/{repo}/pulls/{number}` | One pull request: commits, talk, merge, changes |
| `/{owner}/{repo}/pulls/{number}/solve` | The conflicts of a pull request, with a choice for each |
| `/{owner}/{repo}/pushes` | Who pushed what and when, with buttons to undo |
| `/{owner}/{repo}/tags` | Tags with their messages, newest first |
| `/{owner}/{repo}/archive` | All files of a branch, tag or commit as one zip file |
| `/{owner}/{repo}/stats` | Numbers of one branch: languages, commits by week, day and hour, lines added and removed by week, pull requests merged into it by month and how long the middle one was open, and who wrote the commits |
| `/{owner}/{repo}/file-list` | The paths of all files as JSON, for the window that finds a file |
| `/{owner}/{repo}/search` | Finds a text in the files and file names of one branch or all |
| `/{owner}/{repo}/pulls/{number}/since/{commit}` | What is new in a pull request since somebody looked at that commit |
| `/{owner}/{repo}/merge-preview` | What merging one branch into another would change |
| `/{owner}/{repo}/cherry` | Commits of one branch that another lacks |
| `/{owner}/{repo}/cherry-pick/{id}` | What taking one commit into a branch would change |
| `/{owner}/{repo}/settings` | Name and description, access, branch rules, force permissions (only an admin can change them), webhooks, the sync, archiving and deleting the repository |
| `/account` | Change password, access tokens, turning the git line on or off |
| `/journey` | The user's own git line |
| `/admin/log` | Who changed accounts, tokens, permissions and settings |
| `/admin/storage` | Free space, size of each repository, a button that packs one |
| `/admin/users` | Add users, reset passwords, admin role, deactivation |

**Commit history**

```
ali/proje                        [branch: main ▾]
https://git.example.com/ali/proje.git     [kopyala]

Commitler | Dosyalar | Branch'ler (3)
a1b2c3d  Login hatası düzeltildi    Ali   2 saat önce
9f8e7d6  İlk sürüm                  Ayşe  dün
                                   [daha eski →]
```

- Commits of the selected branch, newest first, 50 per page.
- Each row shows the short hash (the full hash can be copied), the first line of the message, the author name and the commit time.
- Beside the rows, lines and dots show the graph: where branches left and where they were merged. A merge is a larger, dark ring. The lines continue across pages. **[Decision]** At most 12 lines run side by side, and the graph is left out more than 10,000 commits down.
- The first line of the message opens the commit.
- The author name is shown as written in the commit. Git does not verify it, so it is not matched to accounts.
- The branch comes from `?branch=` in the address. Only a branch that really exists in the repository is accepted; otherwise `404`.

**A commit:** The whole message, author, time, links to its parents, and the changed files with added and removed lines.

- The address takes only a full commit id. A commit that no branch or tag leads to gets `404`: it was taken back and cannot be cloned, so it is not shown either.
- A merge shows what it brought to the branch it was made on (the difference from its first parent).
- The changed files are listed at the top, each with a link to its change, and each change has a link to the file as it was at that commit.
- A changed picture is shown before and after.
- **[Decision]** On wide screens a button lays out all changes with the old file beside the new one, here and in both previews; the browser remembers it. The server sends the lines once, and a script arranges them, so the pages stay as small as before and are complete without JavaScript.
- Beside a name stands a round sign with its initials. Its colour is computed from the name, so it is the same on every page; nothing is loaded from elsewhere.
- **[Decision]** Limits: 300 files, 1,000 lines per file and 5,000 lines in total. Files over 1 MB and binary files are listed without content. The page says when something is left out, and the totals still cover every file.

**Files:** The folders and files of a branch (`?branch=`, by default the default branch) or of a commit (`?commit=`), folders first. Below them the folder's README. A commit's page links to its files.

- Branches and commits from the address are accepted as everywhere else. A path is given to git as it is and never as a pattern or an option. Nothing is written to disk.
- If the branch exists but the path does not, the page answers `404`, says so and still lets the user choose another branch.
- **[Decision]** Limits: 1,000 entries per folder; 5,000 lines and 1 MB per file. The page says when something is left out. Binary files are not shown, except pictures.
- Markdown files are shown formatted, with a link to their source, up to 256 KB. **[Decision]** The application formats them itself and covers what README files use (headings, lists, tables, code, quotes, links, pictures). HTML in them is left out, and whatever is not understood stays as typed. Links and pictures within the repository keep the branch or commit. Pictures from other sites become links.
- Symbolic links show where they lead, submodules which commit they mean. Neither is followed.
- A download is always sent as an attachment, never as a page of this site.
- Code is coloured in the language that the file's name tells, or else its first line; the language is named above the file. Code blocks in Markdown that name a language are coloured too. The track beside the code keeps the colours of the stations.
- **[Decision]** The server colours the code itself, without a library or a script in the page. It recognises comments, texts, keywords, values, types and names, not what the code means. Unknown languages, and files with a line over 5,000 characters, stay plain. The time it takes grows with the length of the text and no faster, whatever the text is.
- Changes are coloured too, on the pages of a commit, a merge preview and a cherry-pick preview. The text before and the text after are read separately. Only the shown part of a file is known there, so whether it begins inside a comment is concluded from its lines.
- When a block of removed lines is followed by added ones, they are compared in pairs, first with first. If at least half of the longer line is the same, the part between the common beginning and end is marked, in whole words.
- Every colour has a contrast of at least 4.5:1 on every background a line can have, in both themes.

**A file's line:** Above a file, a line whose stations are the commits that changed it, oldest on the left. The train stands at the station whose file is shown. **[Decision]**

- Choosing a station shows the file as it was when it left that station, with the lines that got on there marked. On the way the train rides from one station to the other, except on devices set to reduced motion.
- Every line of code has a track beside it in the colour of the station where it got on, as `git blame` finds it. Pointing at a station marks its lines and the other way around.
- At most 20 stations are shown; "…" leads to the earlier ones. A commit that deleted the file is no station, and a renamed file starts with its new name.
- Finding the history gets 4 seconds. If it takes longer, the file is shown without its line.

**Branches:** Name, and the message and time of the last commit. Branches with a rule carry a "kurallı" label. The default branch is marked and listed first; the rest are sorted by last commit time. Clicking a name opens that branch's history; "Merge önizle" opens the preview of merging it into the default branch.

**Merge preview:** Two branches are chosen (`?branch=` and `?into=`, by default the default branch). The page says whether there would be conflicts and in which files, and shows the changes the merge would make to the receiving branch, within the limits of a commit's page.

- Nothing is merged here. A button opens a pull request for the two branches, or a link leads to the one that is open.
- The result is git's own (`git merge-tree`), not a plain comparison of the two branches: what the receiving branch did meanwhile does not appear as undone.
- With conflicts, the changes contain both sides between git's conflict markers.
- It says so when there is nothing to merge, and when the branches have no common commit, which git refuses to merge.
- Looking at the page does not write to the repository. Git puts the merged files into a temporary folder that is deleted afterwards. This and the cherry-pick preview need git 2.40 or newer; without a container that is up to the server.

**A pull request:** Its state, branches, title and description, its commits, what was said in order of time, whether it can be merged and how, and last the changes, as the merge preview shows them. With a conflict, the page leads to where it can be solved and has the commands for it. Of one that has ended, the changes are those from where the branches parted to its last commit.

**What waits for the user:** On the home page, open pull requests in repositories that are not archived, each with a word that says why: the user was asked to review it, or nobody has reviewed it and nobody in particular was asked; there are commits after the user's review; somebody has answered or called the user by name since the last look; it is the user's own and was approved, objected to, or got a suggestion; the user's agent opened it.

- **[Decision]** Nothing is ticked off by hand. An entry leaves the list once its reason is gone. Opening the page of a pull request counts as a look.
- **[Decision]** Unreviewed pull requests wait only for the owner and those with write access, not for every admin.

**Editing a file:** The text of a file on a branch, a commit message, and the choice between the same branch and a new one, from which a pull request is opened next.

- Saving is a push: it needs the same rights, is recorded, and is checked for secrets.
- If the branch has moved since the page was opened, git merges the change. If that is not possible, nothing is saved and the text stays in the form.
- **[Decision]** Lines that were not changed keep their bytes, and new ones get the line ends of their neighbours. Files a form cannot bring back unchanged (not UTF-8, over 1 MB, or with control characters) are not offered.

**Missing commits:** For the same two branches, the commits of one that the other lacks, newest first, as `git cherry` finds them. The merge preview and this page link to each other.

- A commit whose change the other branch already has under another id is marked "zaten alınmış". Merges are left out, because `git cherry` does not compare them.
- **[Decision]** At most 200 commits are listed. The page says when there are more.

**Cherry-pick preview:** For one commit and a branch (`?into=`, by default the first branch that lacks the commit), the page says whether there would be conflicts and in which files, shows the changes, and gives the git commands for it. It opens from the missing commits and from a commit's page.

- The result is git's own, and the repository is not written to, as for the merge preview.
- For a merge it shows what `git cherry-pick -m 1` does: everything the merged branch brought, as one commit.
- It says so when the branch already contains the commit, and when the commit would change nothing there.
- Nothing can be picked here.

**Finding a file:** A button on the page of files, or the key `t` on any page of a repository, opens a window that finds a file while its name is typed. The letters may be apart, as long as their order is right; matches in the file's own name come first.

- The browser gets the list of paths once per page and does the search, so typing causes no requests. The list has at most 20,000 paths, and the window says when some are missing.

**Keys:** `/` goes to the search, `g` and a letter to a tab of the repository, `?` shows all of them. They do nothing while something is being typed, and every place they lead to can also be reached without them.

**Statistics:** For one branch: the number of commits, people and files, the languages, the commits of each week of the last year, a timetable with a dot for each hour of the week, and the 15 people with the most commits.

- Languages are told apart by file names and measured in bytes. Data, settings and prose count only when there is nothing else; folders such as `node_modules` and `vendor` and minified files never do. Five are named, the others are added up.
- **[Decision]** Nothing is stored. Git is asked each time, for the newest 20,000 commits at most and 10 seconds at most; the page says when it stopped there.
- The hours are those of the author's own clock, as git keeps them. Names are shown as in the commits, so one person with two names is counted twice.
- **[Decision]** Lines added and removed per person are not shown: they reward the wrong thing. The lesson of the page says that few commits do not mean little work.

**Teaching mode:** A button in the header shows one short lesson on each page: what the page shows, the idea behind it and the matching git command. The lessons are part of every page and hidden until asked for; the browser remembers the choice.

**Git line:** Eight stations: create a token, clone, push, open a branch, look at a commit, preview a merge, push a merge, push a tag. **[Decision]**

- A station is reached by doing the step, not by clicking it off. For pushes, only what git accepted counts, and merges in the first push of an old repository do not.
- Any successful read by git counts as a clone, because the server cannot tell them apart reliably.
- The next page tells the user once about a new station. The home page shows the progress and the next step.
- It is a game for one: there are no rankings or points, and nobody, admins included, sees another user's line in the interface. Commit counts are not used, because they reward the wrong thing.
- Each user can turn it off on the account page. It is then shown nowhere and nothing is recorded; earlier stations are kept for when it is turned on again.
- A new station is announced with a small train that rides to it, the last one with confetti. The animations are plain CSS, and there are none on devices set to reduced motion.
- Nothing depends on it. If a station cannot be recorded, the push or page still succeeds.

**Empty repository:** Clone and first-push commands are shown instead of the commit list, with a link to the page for access tokens.

**Tags:** The newest 500 tags with name, commit, message and time, each with links to the commit, the files and a zip file. A tag that marks no commit is listed without links. The commit list shows the names of up to three tags at a commit.

- The zip file is made by git when asked and never stored. Its files are in a folder named after the repository and the branch, tag or commit. Files marked `export-ignore` in `.gitattributes` are left out, as git does.
- Tags are made, moved and deleted with git only.

### 7.1 Search

- The text is found as it was typed, within one line, in upper or lower case. It is not a pattern. It has 2 to 200 characters.
- One branch is searched, the default one at first, or all of them. For all, each result names the branches that have this content at this path.
- **[Decision]** There is no index: git searches when asked. The first branch is searched completely and of the others only the files that differ from it, each content once, so the time depends on how different the branches are and not on how many there are. An index would have to be built after every push and kept in step.
- At most 100 files with 10 lines each, 20 names and 500 branches. A search ends after 10 seconds and shows what it has found by then. At most two run at the same time on the server. The page says when something is missing.
- Files that are not text, links and submodules are not searched, but their names are.
- The messages of commits are searched too, on the same branches. The newest 20 are shown, with the matching line if it is not the first. A text that is the beginning of a commit's id finds that commit, unless no branch searched leads to it. This part ends after 5 seconds.

## 8. Technical structure

- A single ASP.NET Core application (.NET 11, Razor Pages), with SQLite through EF Core.
- The primary form of deployment is a container (section 8.1). It also runs without one on Windows Server and Linux, in which case git must be installed. Git is checked at startup; if it is missing, the application stops with a clear error. The data folder is closed to other users of the machine (`0700`), unless an admin has opened it to a group only.

| Part | Responsibility |
|---|---|
| Accounts | Users, password verification, attempt limit, access tokens |
| Access | The single answer to "may this user do this in this repository and on this branch?" |
| Repository management | Creation, deletion, access |
| Git runner | Starting `git` safely, streaming, cancellation |
| Git HTTP endpoints | Section 6 |
| MCP | Section 6.1; asks the same readers as the pages, and writes comments through the same service |
| Tree editor | Reading a file, and making a tree with other content for some files, with `git read-tree`, `update-index` and `write-tree` |
| Line fixer | Making a commit of a suggestion or of an edited file, merged into the branch with `git merge-tree` |
| Conflict solver | Finding the conflicts of a merge, and making its tree with an answer to each |
| Waiting | What a user has to look at, over all repositories |
| Git reader | Producing commit and branch lists, the graph and changes from `git log` / `git for-each-ref` / `git diff-tree` output, missing commits from `git log --cherry-mark`, previews of merges and cherry-picks from `git merge-tree`, and a file's line from `git log` and `git blame` |
| File reader | Folders and files from `git ls-tree` / `git cat-file` |
| Push log | The record of pushes, keeping old commits, undoing |
| Pull requests | Opening, reviewing, merging and closing them; noticing what a push means for them |
| Merger | Making the commit of a merge with `git merge-tree` and `git commit-tree`, without a working folder |
| Learning | Which stations of the git line a user has reached |
| Pages | Section 7 |

### Data

The default folder is `justgitnet-data`; in the container it is `/data`:

```
justgitnet-data/
  app.db          users, access tokens, repositories, permissions
  repos/{id}.git  bare repositories
  keys/           session cookie keys
  hooks/          the server's own git hook, written at every start
```

- `User`: Id, Username (unique), PasswordHash, SecurityStamp, IsAdmin, IsActive, IsJourneyOff, CreatedAt
- `AccessToken`: Id, UserId, RepositoryId (empty for all repositories), IsReadOnly, CanComment, IsForAgent, Name, Hash (unique), CreatedAt, LastUsedAt
- `StationVisit`: UserId, Station, ReachedAt, IsSeen; (UserId, Station) unique
- `Repository`: Id, OwnerId, Name, Description, IsArchived, CreatedAt, LastPushAt, MaintainedAt; (OwnerId, Name) unique
- `PullRequest`: Id, RepositoryId, Number, Title, Description, Source, Target, AuthorId, Agent (the token's name if an agent opened it), CreatedAt, State, EndedAt, BaseId, HeadId, MergeId; (RepositoryId, Number) unique, and (RepositoryId, Source, Target) unique among open ones
- `PullEvent`: Id, PullRequestId, UserId, At, Kind (comment, approval, request for changes, merge, closing, reopening), Text, Agent (the token's name if an agent wrote it), CommitId; for a comment on a line Path, IsOld, Line, Quote, DoneById, and Fix, FixLines, FixStart and FixedBy for a suggestion; ReplyToId for an answer to one
- `PullCall`: PullRequestId, UserId, IsReviewer, NamedIn (the last text that calls the user by name)
- `PullLook`: PullRequestId, UserId, LastEventId (the last thing said when the user looked)
- `Push`: Id, RepositoryId, UserId, Agent, PushedAt, MoreRefs, PullNumber, IsUndo, IsUnchecked (the check for secrets was skipped), SyncedFrom (the other server it came from)
- `PushedRef`: Id, PushId, RefName, OldId, NewId, Change, Added, Lost, KeptAs (the hidden ref, or null)
- `RepositoryAccess`: RepositoryId, UserId, Level (Read/Write), CanForce (true only with Write); (RepositoryId, UserId) unique
- `RepoImport`: RepositoryId, Url, StartedAt, Error (null while it runs); deleted when it is done
- `Mirror`: RepositoryId, Url, Username, ProtectedToken, CreatedAt, IsPending, LastSyncAt, LastError, Direction, UserId, Failures
- `Webhook`: Id, RepositoryId, Url (the server only), ProtectedUrl, ProtectedSecret, CreatedAt, LastSentAt, LastStatus, LastError
- `CommitCheck`: Id, RepositoryId, CommitId, Name, State, Text, Link, UserId, At; (RepositoryId, CommitId, Name) unique
- `BranchRule`: Id, RepositoryId, Pattern, Approvals (null if pushes are allowed), Checks; (RepositoryId, Pattern) unique
- `BranchRuleUser`: BranchRuleId, UserId, CanForce; (BranchRuleId, UserId) unique
- `AuditEntry`: Id, At, Actor, RepoName, Text (no references, see "Log of changes")

**Backup:** `JustGitNet admin backup <file>` writes one `tar.gz` while the application is running; `-` means the standard output. `JustGitNet admin restore <file>` fills an empty data folder from it.

- The file holds a consistent copy of the database (`app.db`), a git bundle of each repository with all its refs (`repos/{id}.bundle`) and, last, `manifest.json`: format, time, and each repository's default branch, number of refs and state. Without the manifest a backup is incomplete.
- The database is copied first. Repositories created later are not in the backup; those deleted meanwhile are taken out of the copy.
- **[Decision]** The session keys are left out. Whoever finds a backup could make a session of an admin with them. After a restore everyone logs in again.
- A repository git cannot read does not stop the backup. It is reported, the exit code is 1, and a restore makes an empty repository in its place.
- A restore refuses a data folder that holds anything, a damaged or incomplete file, and a file from a newer version. It takes only the names listed above from the file, and moves nothing into place before everything has been checked; if that fails, the folder is empty again. What does not fit on the disk is refused. An older backup gets the current tables.
- A file written by the application itself is readable only by its owner, never replaces another one, and gets its name when it is complete.

**Log of changes:**

- Recorded are: users created, activated and deactivated, the admin role, passwords changed and reset, tokens created and revoked, repositories created, renamed, described, archived and deleted, access, force permission and branch rules, webhooks, syncs and imports. Each entry has the time, the user, the repository as it was called then, and what was done. A change that changes nothing is not recorded.
- Pushes are not in it, because each repository has a record of its own (section 5.1). Failed logins are in the application's log only: otherwise anyone could fill the table.
- **[Decision]** Entries hold names and texts instead of references, so they still say the same after a repository is gone. They never hold a password, a token or more of an outside address than its host.
- What a command on the server did is shown as such, without a user.
- Only admins can read it. Nothing on the pages changes or deletes an entry, and there is no time limit: a small team makes few of them. Someone with access to the server can still change the database.

**Settings:** Data folder, git path, maximum push size, public address, trusted proxy networks, private networks the server may call.

### 8.1 Container

The application is a single container that runs without any other service. Git is inside the image and the database is embedded SQLite. It listens for plain HTTP on port 8080; there are no certificate or HTTPS settings.

To try it on its own:

```
podman run -d --name justgitnet -p 127.0.0.1:8085:8080 -v justgitnet-data:/data ghcr.io/anilkay/justgitnet
podman exec -it justgitnet JustGitNet admin create alice
```

This repository contains only the application and its image. Podman Quadlet, tunnel and server configuration are kept elsewhere and do not belong here. What the image offers to that side:

| What | Value |
|---|---|
| Image | `ghcr.io/anilkay/justgitnet:latest` |
| Port | 8080, plain HTTP |
| Volume | `/data` (all persistent data) |
| Settings | `JustGitNet__...` environment variables, all optional |
| Health check | `wget -q -O /dev/null http://127.0.0.1:8080/health` |

- TLS is terminated by a proxy in front, such as Cloudflare. The application also works without one.
- GitHub Actions tests every branch and checks its image. Only `main` is published, and only after the tests and the container check pass.
- Everything in `/data` survives replacing the container. Only one container at a time may use a volume.
- **[Decision]** The base image is `aspnet:11.0-alpine`, with only `git` added. The process runs as the non-root `app` user (UID 1654).
- `GET /health` needs no login and returns `200` if the database is reachable.

**Known limit:** On its Free and Pro plans, Cloudflare refuses requests over 100 MB, and therefore large pushes, with `413`. This version does not address it; it is deferred.

### 8.2 Public repository

The project's source code lives in a public GitHub repository. (Repositories hosted in the application stay private, see section 4.)

- The repository contains no secrets, real server names, personal email addresses or references to private projects. Examples use `example.com`.
- Podman Quadlet files, the `deploy/` folder, `.env` files and the local progress notes in `progress.md` are in `.gitignore`. They stay out of the repository even if they sit in this folder.
- There is no default password or ready-made account. Test passwords exist only in test code.
- The README, spec and plan are in English. Setup instructions are not tied to a particular server.
- **[Decision]** The license is MIT.
- **[Decision]** `SECURITY.md` asks for vulnerabilities to be reported through GitHub's private reporting rather than public issues.
- **[Decision]** Commits use a GitHub `noreply` address, so no personal email enters the history.
- Pull requests from outside run only the tests and the container check; they publish no image and have no access to secrets.
- The image is public too and can be pulled without logging in.

## 9. Security

- The application speaks HTTP. Access tokens are sent with every git request and passwords at login, so it is exposed to the internet only through a proxy that terminates TLS. Port 8080 is not opened to the outside directly.
- `X-Forwarded-For`, `X-Forwarded-Proto` and `CF-Connecting-IP` are trusted only on connections from the machine itself, or from the networks in the settings. **[Decision]** Private networks are not trusted by default, because colleagues are there too. The log says so once when an unknown proxy sends such headers. The attempt limit uses the real client address; IPv6 addresses are grouped by /64.
- `CF-Connecting-IP` counts only when no `X-Forwarded-For` was applied. Otherwise a visitor on the local network could send it through a proxy and escape the attempt limit.
- Git's replace refs (`refs/replace/*`) are stored but ignored by the server. They would let anyone who may push get past the force check.
- A client that stays silent in the middle of a request for 10 minutes (`IdleTimeout`) gets `408`, and its git process is stopped.
- Access is checked again after the list of branches in a push has arrived, so permissions removed in the meantime count.
- If the visitor came over HTTPS, the session cookie is `Secure`.
- Forms are protected against CSRF.
- Commit messages, author names, branch names, file names and file contents are untrusted data and are HTML-escaped everywhere. In formatted Markdown every tag is written by the application itself.
- Downloads carry `Content-Disposition: attachment`, `nosniff` and a sandboxing content policy, so a pushed HTML or SVG file cannot run as a page of this site.
- Every response except static files forbids shared caches to keep it. Otherwise a proxy that stores addresses by their ending, such as `.png`, could hand a private file to someone else.
- Passwords, access tokens and the `Authorization` header are not logged. A failed git login is logged without the name, because some clients send the token there.
- Logged: successful and failed web logins, failed git logins, access tokens created and revoked (by number), pushes, repository creation and deletion, permission and user changes.

## 10. Acceptance criteria

Tests connect a real `git` client to the running application.

1. An admin is created with the command, logs in and adds a second user.
2. A new repository is created; clone, commit, push and a second clone give the same content.
3. A user without access gets `404` on the web and in git. A user with read access can clone and gets `403` on push. A user with write access can push.
4. After access is removed or an account is deactivated, the next request is refused.
5. Cloning a repository whose first push was `master` yields its files.
6. A 100 MB push succeeds, and the application's memory does not grow in proportion to the push size.
7. The commit list and its order match `git log`, and the branch list matches `git branch`; paging works beyond 50 commits.
8. A commit whose message contains `<script>` is shown as plain text.
9. After five failed attempts to log in, the sixth gets `429` even with the correct password.
10. Deleting a repository removes its folder from disk, on Windows too.
11. The last active admin cannot be deactivated.
12. A user with write access has force pushes and branch deletions refused, while normal pushes go through. Both succeed once an admin grants force permission and are refused again once it is revoked.
13. A repository owner cannot give anyone else force permission; even a hand-crafted request gets `403`.
14. When a user with write access who is not in the `main` rule pushes `main` and `dev` together, `dev` goes through and `main` is refused with an explanatory message. Once the user is added to the rule, `main` goes through too.
15. With an empty `*` rule and a `dev` rule listing Ali, Ali can push only to `dev` and cannot create new branches.
16. A rule can be added for a branch that does not exist. A user with write access who is not listed cannot create that branch; a listed user can.
17. The `main` rule cannot be bypassed with the name `MAIN`.
18. The image starts as a single container with networking off (`--network none`) and becomes healthy.
19. An admin is created in the container, and clone and push work. After the container is removed and started again with the same volume, users, repositories and the web session are preserved.
20. Before the repository is made public, its history is scanned and found free of secrets, personal email addresses and private project names.
21. The graph shows where a branch left and where it was merged, also when the two are on different pages.
22. A commit's page shows the same files and line counts as git. A commit removed by a force push gets `404`.
23. Git works with an access token and refuses the password. The token does not open the web pages, and once revoked it is refused on the next git request. A token for one repository opens no other. A read-only token clones and does not push.
24. Several people clone and push at the same time. Pushes to different branches all succeed. Of several pushes to the same branch one wins, and the others succeed after a pull; no commit is lost.
25. The merge preview shows the same files, line counts and conflicts as a real `git merge`, and leaves the repository's folder unchanged.
26. Each station of the git line is reached by doing its step with a real git client or on the pages. A refused push reaches none, and neither does anything done while the user has it turned off.
27. Every page of a logged-in user has a lesson, except the git line itself, which is one.
28. The missing commits are those `git cherry` names, with the same marks. The cherry-pick preview shows the same files, line counts and conflicts as a real `git cherry-pick`, and leaves the repository's folder unchanged.
29. Folders, file contents, stations and the origin of each line match `git ls-tree`, `git show`, `git log` and `git blame`, also for file names that look like options, patterns or HTML.
30. A pushed file cannot put a tag or a script into any page, and a download of it never opens as a page.
31. A backup made during pushes restores to a server with the same refs, default branches, users, tokens, permissions and rules, and every repository passes `git fsck`. A damaged file restores nothing.
32. After a force push that removed commits, a deleted branch or a moved tag, and after `git gc --prune=now`, one click brings the old commits back. Without the permission for such a push there is no button, and a hand-crafted request gets `403`.
33. A client with an access token lists over MCP exactly the repositories the token opens in git, and reads files, commits, changes and line origins there. The official C# client connects in each served revision.
34. A search in all branches finds a text that only another branch has, names each branch that has it, and finds texts with signs that are special in patterns or options. Commits are found by their messages and ids, but not those that were taken back.
35. Tags with and without a message, inside each other and on things other than commits are listed correctly, and the zip file of a tag has exactly the files of its commit, without those marked `export-ignore`.

36. A push whose commits contain a key is refused with file and line, also if a later commit removed it or only a merge added it, and leaves nothing behind. With `-o sifre-degil` it goes through and is marked in the list.
37. After each kind of change a webhook receives a signed message with the new commits, in order, also when the receiver fails at first. Addresses in a private network are never called unless an admin has opened it.
38. An import brings the same branches, tags and default branch as the source. A wrong token, a redirect and an address in a closed network are explained on the page, and the token appears nowhere.
39. A mirror has the same branches and tags after a push, a force push, a deletion and an undo, and also after a restart in between. A branch that someone else has changed there is left as it is and named on the settings page.
40. Packing a repository loses no commit, not even one that only an undo could bring back.
41. A renamed repository keeps its commits, permissions and record of pushes. An archived one refuses pushes from everyone, over git and on the page of pushes, and can still be cloned.
42. The page of a commit shows a changed picture before and after, whatever characters its path has, and each file can be opened from there. Side by side shows the same lines as one below the other.
43. The window finds a file of the chosen branch by letters of its path, with the keyboard alone, also when the path has spaces or letters outside ASCII. Those who cannot read a repository cannot get its list of paths.
44. The statistics count commits by person, week and hour correctly, also when a commit's clock was wrong, and do not count files of others as code of the repository. Lines are counted by week without those of merges and of files of others; a week far larger than the rest is cut off in the drawing and says so. Counting lines is given up after five seconds, and the rest of the page is shown without it.
45. Every change to accounts, permissions, tokens and settings appears once in the log of changes, with the user who made it, and stays there when the repository is deleted. No secret appears in it, and only admins can open it.
46. A pull request merged on the web gives the target the same files as `git merge` would, appears in the record of pushes, and is merged once however often the button is pressed. With a conflict nothing changes.
47. Nobody can merge a pull request into a branch they could not push to. Those who cannot read a repository cannot see its pull requests.
48. What a user has not seen is neither merged nor approved: a commit pushed after the page was loaded stops both.
49. A merge made with git ends the pull request too, and its changes stay visible after the branch is deleted.
50. Whoever a commit's message names in a `Co-authored-by` line, a person or a tool like Claude Code, is shown beside its author wherever the author is, and counted in the statistics. Such a line counts only where git itself takes it for one: in the last paragraph of the message.
51. A comment on a line stays with that line when lines are added before it, and is never shown at another line. It can be written with the keyboard, and without JavaScript.
52. After a review, a rebase of the source or a merge of the target into it shows no changes as new; one more commit shows only its own.
53. Nobody, the owner and admins included, gets a commit into a branch whose rule demands an approval without an approval that counts: not by a push, by force, by deleting the branch, by undoing, or by approving what they pushed themselves.
54. A build server can save a result with a token that may write to the repository, and with no other. It appears with the commit and with its pull request, and text and links in it cannot run anything in a browser.
55. An agent with a token that may only comment can write about a pull request and suggest a fix, and by no means changes a file, a branch or a review. With a token that may only read it cannot write anything.
56. An applied suggestion changes exactly its lines, also after other commits have moved them, and is never applied to lines that say something else by now. Only those who may push to the source can apply it.
57. An agent's token pushes to `agent/...` and opens pull requests from there only. It changes no other branch and no tag, not even those its user may push to, and cannot skip the check for secrets.
58. Whoever is asked to review a pull request, or called by name in it, finds it on the home page, and no longer once they have answered or looked. Nobody is told of a pull request they cannot read.
59. If a rule names checks, nothing is merged before each of them has passed on the last commit, whoever merges.
60. A file saved on its page differs from the one before in the changed lines only, whatever its line ends are. A change that came in between is kept.
61. The conflicts of a pull request solved on its page give the files a merge with the same answers in git would give. The target does not change, and only those who may push to the source can do it.
62. An agent learns how to work here without anything installed. The tool, the prompts and the downloaded skill say the same, name only tools that exist, and a prompt accepts nothing but a repository and a number.
63. Two repositories that are synced both ways have the same branches and tags after pushes, force pushes and deletions on either side. A branch changed on both sides at once keeps the commits of each where they are and is named on the settings page.

## 11. Left to the developer

Visual details, class and project layout, log format, test framework, and the service form of an installation without a container (Windows service or systemd).
