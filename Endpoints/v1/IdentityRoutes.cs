using AuthGraph.Infrastructure;
using AuthGraph.Models;
using AuthGraph.Utils;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuthGraph.Endpoints.V1;

public static class IdentityEndpoints
{
    public static RouteGroupBuilder MapIdentityEndpoints(this RouteGroupBuilder app)
    {
        // LIST ALL IDENTITIES 
        app.MapGet("/", async (AuthGraphDbContext dbContext, CancellationToken ct = default) =>
        {
            var identities = await dbContext.Identities
                .AsNoTracking()
                .OrderBy(x => x.CreatedAt)
                .ToListAsync();
            
            return Results.Ok(identities);
        });

        // CREATE IDENTITY ROUTE
        app.MapPost("/", async (CreateIdentityRequest request, AuthGraphDbContext dbContext, CancellationToken ct = default) =>
        {
            if(!IdentityValidator.TryNormalizeExternalId(request.ExternalId, out string normalizedExternalId))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(request.ExternalId)] = ["ExternalId is invalid."]
                });
            }

            bool alreadyExists = await dbContext.Identities.AnyAsync(x => x.ExternalId == normalizedExternalId, ct);

            if (alreadyExists)
                return Results.Conflict();

            Identity newIdentity = new Identity {
                ExternalId = normalizedExternalId
            };
            
            dbContext.Identities.Add(newIdentity);

            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsUniqueViolation(ex))
            {
                return Results.Conflict();
            }
            
            return Results.Created($"/api/v1/identities/{newIdentity.Id}", newIdentity);
        });
        return app;
    }
    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }
        || ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}

// DTOs
public sealed record CreateIdentityRequest(
    string ExternalId
);