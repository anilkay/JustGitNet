# JustGitNet

A git server that only hosts git: login, permissions, repositories, and a small page to look at commits and branches.
No issues, no pull requests, no wiki, no CI.

> **Status: under development.** It is not ready for use yet.

What it will do:

- `clone`, `fetch` and `push` over HTTP, with the same username and password as the web pages
- Read and write access per repository, and rules for who may push to which branch
- Force pushes and branch deletion only for those an admin allows
- Commit history and branch list in the browser (the interface is in Turkish)
- One container, one data folder, no other services

The [design](docs/superpowers/specs/2026-12-23-git-hosting-design.md) and the
[implementation plan](docs/superpowers/plans/2026-12-23-git-hosting.md) describe it in detail.

## License

[MIT](LICENSE)
