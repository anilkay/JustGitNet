using JustGitNet.Access;
using JustGitNet.Git;

namespace JustGitNet.Tests;

public class PushPolicyTests
{
    private static readonly string A = new('a', 40);
    private static readonly string B = new('b', 40);
    private static readonly string Zero = new('0', 40);

    private static readonly BranchRights None = default;
    private static readonly BranchRights Push = new(CanPush: true, CanForce: false);
    private static readonly BranchRights Force = new(CanPush: true, CanForce: true);

    private static RefCommand Update(string name) => new(A, B, name);

    private static RefCommand Create(string name) => new(Zero, B, name);

    private static RefCommand Delete(string name) => new(A, Zero, name);

    private static PushDecision Decide(RefCommand command, BranchRights rights) => PushPolicy.Decide([command], _ => rights, atomic: false);

    private static void AssertDenied(PushDecision decision, string refName, string message) =>
        Assert.Equal(new DeniedRef(refName, message), Assert.Single(decision.Denied));

    [Fact]
    public void Git_hides_what_is_denied_and_nothing_below_it()
    {
        RefCommand[] commands = [Create("refs/heads/a/b/c/d"), Create("refs/heads/a/b"), Create("refs/heads/a"), Create("refs/heads/a/b/c"), Create("refs/heads/ab")];
        var decision = new PushDecision([new DeniedRef("refs/heads/a/b/c", ""), new DeniedRef("refs/heads/a", "")], DenyNonFastForwards: false);
        Assert.Equal(["refs/heads/a", "!refs/heads/a/b", "refs/heads/a/b/c", "!refs/heads/a/b/c/d"], decision.HideRules(commands, 2, 1000));

        // Too many for a command: then all below are refused as well, never more allowed.
        Assert.Equal(["refs/heads/a", "refs/heads/a/b/c"], decision.HideRules(commands, 1, 1000));
        Assert.Equal(["refs/heads/a", "refs/heads/a/b/c"], decision.HideRules(commands, 2, 10));
    }

    [Fact]
    public void Where_the_disk_sees_no_difference_a_name_has_one_spelling()
    {
        IReadOnlyList<DeniedRef> Denied(IReadOnlyCollection<string>? taken, params RefCommand[] commands) =>
            PushPolicy.Decide(commands, _ => Force, atomic: false, isAgent: false, taken).Denied;
        string[] taken = ["refs/heads/main", "refs/tags/v1"];

        foreach (var command in new[] { Delete("refs/heads/MAIN"), Update("refs/heads/Main"), Create("refs/tags/V1") })
        {
            Assert.Contains("büyük/küçük harfi", Assert.Single(Denied(taken, command)).Message);
            Assert.Empty(Denied(null, command));
        }

        Assert.Empty(Denied(taken, Delete("refs/heads/main"), Create("refs/heads/yeni"), Update("refs/tags/v1")));
        Assert.Equal("refs/heads/YENI", Assert.Single(Denied(taken, Create("refs/heads/yeni"), Create("refs/heads/YENI"))).RefName);
    }

    [Fact]
    public void Pushing_needs_the_right_to_push()
    {
        AssertDenied(Decide(Update("refs/heads/main"), None), "refs/heads/main", "main branch'ine push yetkiniz yok.");
        AssertDenied(Decide(Create("refs/heads/yeni"), None), "refs/heads/yeni", "yeni branch'ine push yetkiniz yok.");
        Assert.Empty(Decide(Update("refs/heads/main"), Push).Denied);
        Assert.Empty(Decide(Create("refs/heads/yeni"), Push).Denied);
    }

    [Fact]
    public void Deleting_needs_force()
    {
        AssertDenied(Decide(Delete("refs/heads/dev"), None), "refs/heads/dev", "dev branch'ini silme yetkiniz yok.");
        AssertDenied(Decide(Delete("refs/heads/dev"), Push), "refs/heads/dev", "dev branch'ini silme yetkiniz yok.");
        Assert.Empty(Decide(Delete("refs/heads/dev"), Force).Denied);
    }

    [Fact]
    public void Rewriting_is_allowed_only_if_every_pushed_branch_allows_it()
    {
        Assert.True(Decide(Update("refs/heads/dev"), Push).DenyNonFastForwards);
        Assert.False(Decide(Update("refs/heads/dev"), Force).DenyNonFastForwards);
        Assert.True(PushPolicy.Decide([Update("refs/heads/a"), Update("refs/heads/b")], name => name == "a" ? Force : Push, atomic: false).DenyNonFastForwards);

        // A refused branch does not take force away from the others.
        Assert.False(PushPolicy.Decide([Update("refs/heads/a"), Update("refs/heads/b")], name => name == "a" ? Force : None, atomic: false).DenyNonFastForwards);
    }

    [Fact]
    public void A_branch_that_changes_only_by_pull_requests_can_only_be_made()
    {
        var pull = new BranchRights { OnlyByPull = true, Approvals = 0 };
        AssertDenied(Decide(Update("refs/heads/main"), pull), "refs/heads/main", "main branch'i yalnızca PR ile değişir. Başka bir branch'e push'layıp PR açın.");
        AssertDenied(Decide(Delete("refs/heads/main"), pull), "refs/heads/main", "main branch'i yalnızca PR ile değişir, silinemez.");
        Assert.Empty(Decide(Create("refs/heads/main"), pull).Denied);
        AssertDenied(Decide(Create("refs/heads/main"), new BranchRights { Approvals = 0 }), "refs/heads/main", "main branch'ine push yetkiniz yok.");
    }

    [Fact]
    public void Tags_follow_write_access_alone()
    {
        Assert.Empty(Decide(Update("refs/tags/v1"), None).Denied);
        Assert.Empty(Decide(Delete("refs/tags/v1"), None).Denied);
    }

    [Fact]
    public void Atomic_push_is_refused_as_a_whole()
    {
        RefCommand[] commands = [Update("refs/heads/a"), Update("refs/heads/b"), Create("refs/tags/v1")];

        var decision = PushPolicy.Decide(commands, name => name == "a" ? None : Push, atomic: true);
        Assert.Equal(["refs/heads/a", "refs/heads/b", "refs/tags/v1"], decision.Denied.Select(d => d.RefName).Order());

        Assert.Empty(PushPolicy.Decide(commands, _ => Push, atomic: true).Denied);
        Assert.Single(PushPolicy.Decide(commands, name => name == "a" ? None : Push, atomic: false).Denied);
    }

    [Theory]
    [InlineData("refs/Heads/dev")]
    [InlineData("REFS/heads/dev")]
    public void Misspelled_branch_folder_is_refused(string name) =>
        AssertDenied(Decide(Update(name), Force), name, "geçersiz branch adı.");
}
