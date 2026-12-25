using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace JustGitNet.Data;

public static class DbErrors
{
    private const int UniqueConstraint = 2067; // SQLITE_CONSTRAINT_UNIQUE
    private const int PrimaryKeyConstraint = 1555; // SQLITE_CONSTRAINT_PRIMARYKEY

    public static bool IsUniqueViolation(this DbUpdateException error) =>
        IsUniqueViolation(error.InnerException);

    public static bool IsUniqueViolation(Exception? error) =>
        error is SqliteException { SqliteExtendedErrorCode: UniqueConstraint or PrimaryKeyConstraint };
}
