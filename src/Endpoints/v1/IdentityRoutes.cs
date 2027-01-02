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
        app.MapGet("/by-external-id/{externalId}", async (string externalId, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            if (!IdentityValidator.TryNormalizeExternalId(externalId, out string normalizedExternalId))
                return Results.NotFound();

            var identity = await dbContext.Identities
                .AsNoTracking()

                .Where(x => x.ExternalId == normalizedExternalId)

                .Select(x => new IdentityResponse(x.Id, x.ExternalId, x.CreatedAt, x.UpdatedAt, x.DeletedAt))

                .FirstOrDefaultAsync(ct);

            return identity is null ? Results.NotFound() : Results.Ok(identity);
        });


        app.MapGet("/by-id/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var identity = await dbContext.Identities
                .AsNoTracking()

                .Where(x => x.Id == id)

                .Select(x => new IdentityResponse(x.Id, x.ExternalId, x.CreatedAt, x.UpdatedAt, x.DeletedAt))

                .FirstOrDefaultAsync(ct);

            return identity is null ? Results.NotFound() : Results.Ok(identity);
        });


        // LIST IDENTITY USING GUID OR EXTERNALID
        app.MapGet("/{lookup}", async (string lookup, AuthGraphDbContext dbContext, CancellationToken ct = default) =>
        {
            Identity? identity = await FindIdentityAsync(lookup, dbContext, ct);

            return identity is null
                ? Results.NotFound()
                : Results.Ok(identity);
        });


        // LIST ALL IDENTITIES 
        app.MapGet("/", async (AuthGraphDbContext dbContext, CancellationToken ct = default) =>
        {
            var identities = await dbContext.Identities
                .AsNoTracking()
                .OrderBy(x => x.CreatedAt)

                .ToListAsync();

            return Results.Ok(identities);
        });


        // DELETE IDENTITY USING GUID OR EXTERNALID
        app.MapDelete("/{lookup}", async (string lookup, AuthGraphDbContext dbContext, CancellationToken ct = default) =>
        {
            Identity? identity = await FindIdentityAsync(lookup, dbContext, ct);

            if (identity is null)
                return Results.NotFound();

            dbContext.Identities.Remove(identity);
            await dbContext.SaveChangesAsync(ct);

            return Results.NoContent();
        });


        // CREATE IDENTITY ROUTE
        app.MapPost("/", async (CreateIdentityRequest request, AuthGraphDbContext dbContext, CancellationToken ct = default) =>
        {
            if (!IdentityValidator.TryNormalizeExternalId(request.ExternalId, out string normalizedExternalId))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(request.ExternalId)] = ["ExternalId is invalid."]
                });
            }

            bool alreadyExists = await dbContext.Identities.AnyAsync(x => x.ExternalId == normalizedExternalId, ct);

            if (alreadyExists)
                return Results.Conflict();

            Identity newIdentity = new Identity
            {
                ExternalId = normalizedExternalId
            };

            dbContext.Identities.Add(newIdentity);

            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (GeneralValidation.IsUniqueViolation(ex))
            {
                return Results.Conflict();
            }

            return Results.Created($"/api/v1/identities/{newIdentity.Id}", newIdentity);
        });


        return app;
    }
    private static async Task<Identity?> FindIdentityAsync(string lookup, AuthGraphDbContext dbContext, CancellationToken ct)
    {
        if (Guid.TryParse(lookup, out Guid id))
            return await dbContext.Identities.FirstOrDefaultAsync(x => x.Id == id, ct);

        if (!IdentityValidator.TryNormalizeExternalId(lookup, out string normalizedExternalId))
            return null;

        return await dbContext.Identities.FirstOrDefaultAsync(x => x.ExternalId == normalizedExternalId, ct);
    }
}

// DTOs
/// <summary>Identity fields returned by the ID lookup.</summary>
public sealed record IdentityResponse(
    Guid Id,
    string ExternalId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt
);

// DTOs
public sealed record CreateIdentityRequest(
    string ExternalId
);
