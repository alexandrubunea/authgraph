using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuthGraph.Utils;

public static class GeneralValidation
{
    public static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }
        || ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}