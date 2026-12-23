using JustGitNet.Accounts;

namespace JustGitNet.Tests;

public class NamesTests
{
    public static TheoryData<string> ValidUsernames => ["ali", "a", "7", "ali-2", new string('a', 39)];

    public static TheoryData<string> InvalidUsernames =>
    [
        "", "Ali", "-ali", "ali-", "ali veli", "ali\n", "a.b", "a_b", "şule", new string('a', 40),
        "admin", "login", "logout", "account", "repos", "new", "error", "health", "css", "js",
    ];

    public static TheoryData<string> ValidRepoNames => ["JustGitNet", "a", "a.b", "x_1", "a-b", "git", new string('a', 100)];

    public static TheoryData<string> InvalidRepoNames =>
    [
        "", ".hidden", "-x", "_x", "a.git", "a.GIT", "a/b", "a\\b", "..", "a b", "a\n", "şey", new string('a', 101),
    ];

    [Theory, MemberData(nameof(ValidUsernames))]
    public void Accepts_username(string name) => Assert.True(Names.IsValidUsername(name));

    [Theory, MemberData(nameof(InvalidUsernames))]
    public void Rejects_username(string name) => Assert.False(Names.IsValidUsername(name));

    [Theory, MemberData(nameof(ValidRepoNames))]
    public void Accepts_repo_name(string name) => Assert.True(Names.IsValidRepoName(name));

    [Theory, MemberData(nameof(InvalidRepoNames))]
    public void Rejects_repo_name(string name) => Assert.False(Names.IsValidRepoName(name));
}
