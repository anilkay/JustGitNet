using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace JustGitNet.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    private const string IgnoreCase = "NOCASE";

    public DbSet<User> Users => Set<User>();
    public DbSet<AccessToken> AccessTokens => Set<AccessToken>();
    public DbSet<StationVisit> StationVisits => Set<StationVisit>();
    public DbSet<Repository> Repositories => Set<Repository>();
    public DbSet<RepositoryAccess> RepositoryAccess => Set<RepositoryAccess>();
    public DbSet<Push> Pushes => Set<Push>();
    public DbSet<PushedRef> PushedRefs => Set<PushedRef>();
    public DbSet<PullRequest> PullRequests => Set<PullRequest>();
    public DbSet<PullEvent> PullEvents => Set<PullEvent>();
    public DbSet<PullLook> PullLooks => Set<PullLook>();
    public DbSet<PullCall> PullCalls => Set<PullCall>();
    public DbSet<RepoImport> RepoImports => Set<RepoImport>();
    public DbSet<Mirror> Mirrors => Set<Mirror>();
    public DbSet<Webhook> Webhooks => Set<Webhook>();
    public DbSet<CommitCheck> CommitChecks => Set<CommitCheck>();
    public DbSet<BranchRule> BranchRules => Set<BranchRule>();
    public DbSet<BranchRuleUser> BranchRuleUsers => Set<BranchRuleUser>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // SQLite cannot sort DateTimeOffset values, so they are stored as UTC ticks.
        builder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<User>(user =>
        {
            user.Property(u => u.Username).UseCollation(IgnoreCase);
            user.HasIndex(u => u.Username).IsUnique();
        });

        model.Entity<AccessToken>(token =>
        {
            token.HasIndex(t => t.Hash).IsUnique();
            token.HasOne<User>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);

            // Never SetNull: that would turn a token for one repository into a token for all.
            token.HasOne(t => t.Repository).WithMany().HasForeignKey(t => t.RepositoryId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<StationVisit>(visit =>
        {
            visit.HasKey(v => new { v.UserId, v.Station });
            visit.HasOne<User>().WithMany().HasForeignKey(v => v.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<Repository>(repo =>
        {
            repo.Property(r => r.Name).UseCollation(IgnoreCase);
            repo.HasIndex(r => new { r.OwnerId, r.Name }).IsUnique();
            repo.HasOne(r => r.Owner).WithMany().HasForeignKey(r => r.OwnerId).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<Push>(push =>
        {
            push.HasIndex(p => new { p.RepositoryId, p.Id });
            push.HasOne<Repository>().WithMany().HasForeignKey(p => p.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            push.HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Restrict);
            push.HasMany(p => p.Refs).WithOne(r => r.Push).HasForeignKey(r => r.PushId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<PullRequest>(pull =>
        {
            pull.HasIndex(p => new { p.RepositoryId, p.Number }).IsUnique();

            // Two open ones for the same branches would be two talks about the same thing.
            pull.HasIndex(p => new { p.RepositoryId, p.Source, p.Target }).IsUnique().HasFilter("State = 1");
            pull.HasOne<Repository>().WithMany().HasForeignKey(p => p.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            pull.HasOne(p => p.Author).WithMany().HasForeignKey(p => p.AuthorId).OnDelete(DeleteBehavior.Restrict);
            pull.HasMany(p => p.Events).WithOne().HasForeignKey(e => e.PullRequestId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<PullEvent>(entry =>
        {
            entry.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
            entry.HasOne(e => e.DoneBy).WithMany().HasForeignKey(e => e.DoneById).OnDelete(DeleteBehavior.Restrict);
            entry.HasOne<PullEvent>().WithMany().HasForeignKey(e => e.ReplyToId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<PullCall>(call =>
        {
            call.HasKey(c => new { c.PullRequestId, c.UserId });
            call.HasOne<PullRequest>().WithMany(p => p.Calls).HasForeignKey(c => c.PullRequestId).OnDelete(DeleteBehavior.Cascade);
            call.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<PullLook>(look =>
        {
            look.HasKey(l => new { l.PullRequestId, l.UserId });
            look.HasOne<PullRequest>().WithMany().HasForeignKey(l => l.PullRequestId).OnDelete(DeleteBehavior.Cascade);
            look.HasOne<User>().WithMany().HasForeignKey(l => l.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<RepoImport>(import =>
        {
            import.HasKey(i => i.RepositoryId);
            import.HasOne<Repository>().WithOne().HasForeignKey<RepoImport>(i => i.RepositoryId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<Mirror>(mirror =>
        {
            mirror.HasKey(m => m.RepositoryId);
            mirror.HasOne<Repository>().WithOne().HasForeignKey<Mirror>(m => m.RepositoryId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<Webhook>(hook => hook.HasOne<Repository>().WithMany().HasForeignKey(h => h.RepositoryId).OnDelete(DeleteBehavior.Cascade));

        model.Entity<RepositoryAccess>(access =>
        {
            access.HasKey(a => new { a.RepositoryId, a.UserId });
            access.HasOne<Repository>().WithMany().HasForeignKey(a => a.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            access.HasOne(a => a.User).WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<CommitCheck>(check =>
        {
            check.HasIndex(c => new { c.RepositoryId, c.CommitId, c.Name }).IsUnique();
            check.HasOne<Repository>().WithMany().HasForeignKey(c => c.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            check.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<BranchRule>(rule =>
        {
            rule.Property(r => r.Pattern).UseCollation(IgnoreCase);
            rule.HasIndex(r => new { r.RepositoryId, r.Pattern }).IsUnique();
            rule.HasOne<Repository>().WithMany().HasForeignKey(r => r.RepositoryId).OnDelete(DeleteBehavior.Cascade);
            rule.HasMany(r => r.Users).WithOne().HasForeignKey(u => u.BranchRuleId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<BranchRuleUser>(entry =>
        {
            entry.HasKey(u => new { u.BranchRuleId, u.UserId });
            entry.HasOne(u => u.User).WithMany().HasForeignKey(u => u.UserId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
        value => value.UtcTicks,
        ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
}
