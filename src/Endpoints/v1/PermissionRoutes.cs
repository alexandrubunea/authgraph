using AuthGraph.Infrastructure;
using AuthGraph.Models;
using AuthGraph.Utils;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuthGraph.Endpoints.V1;

public static class PermissionRoutes
{
    public static RouteGroupBuilder MapPermissionRoutes(this RouteGroupBuilder app)
    {
        app.MapPost("/", async (CreatePermissionRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (request.ResourceId == Guid.Empty)
                errors[nameof(request.ResourceId)] = ["ResourceId cannot be empty."];
            if (request.ActionId == Guid.Empty)
                errors[nameof(request.ActionId)] = ["ActionId cannot be empty."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            if (!await dbContext.Resources.AsNoTracking().AnyAsync(x => x.Id == request.ResourceId, ct) || !await dbContext.Actions.AsNoTracking().AnyAsync(x => x.Id == request.ActionId, ct))
                return Results.NotFound();
            if (await dbContext.Permissions.AsNoTracking().AnyAsync(x => x.ResourceId == request.ResourceId && x.ActionId == request.ActionId, ct))
                return Results.Conflict();
            var permission = new Permission
            {
                ResourceId = request.ResourceId,
                ActionId = request.ActionId
            };
            dbContext.Permissions.Add(permission);
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (GeneralValidation.IsUniqueViolation(ex) || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } || ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                return Results.Conflict();
            }

            return Results.Created($"/api/v1/permissions/{permission.Id}", new PermissionCreateResponse(permission.Id, permission.ResourceId, permission.ActionId, permission.CreatedAt, permission.UpdatedAt));
        })
        .WithName("CreatePermission")
        .WithSummary("Create a permission");

        app.MapGet("/{id:guid}", async Task<Results<Ok<PermissionResponse>, NotFound>> (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var result = await (
                from permission in dbContext.Permissions.AsNoTracking()
                join resource in dbContext.Resources.AsNoTracking() on permission.ResourceId equals resource.Id
                join action in dbContext.Actions.AsNoTracking() on permission.ActionId equals action.Id
                where permission.Id == id
                select new PermissionResponse(permission.Id, permission.ResourceId, permission.ActionId, permission.CreatedAt, permission.UpdatedAt)).SingleOrDefaultAsync(ct);
            return result is null ? TypedResults.NotFound() : TypedResults.Ok(result);
        })
        .WithName("GetPermissionById")
        .WithSummary("Get a permission by ID");

        app.MapDelete("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var permission = await dbContext.Permissions.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (permission is null)
                return Results.NotFound();
            // Do not load role permissions: the database owns their cascade deletion.
            dbContext.Permissions.Remove(permission);
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict();
            }

            return Results.NoContent();
        })
        .WithName("DeletePermissionById")
        .WithSummary("Delete a permission by ID")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        app.MapGet("/by-key", async Task<Results<Ok<PermissionByKeyResponse>, NotFound, ValidationProblem>> (string? resourceId, string? actionId, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (!Guid.TryParse(resourceId, out var resourceGuid))
                errors["ResourceId"] = ["ResourceId must be a valid GUID."];
            if (!Guid.TryParse(actionId, out var actionGuid))
                errors["ActionId"] = ["ActionId must be a valid GUID."];
            if (errors.Count != 0)
                return TypedResults.ValidationProblem(errors);
            var permission = await dbContext.Permissions.AsNoTracking()
                .Where(x => x.ResourceId == resourceGuid && x.ActionId == actionGuid)
                .Where(x => dbContext.Resources.Any(r => r.Id == x.ResourceId) && dbContext.Actions.Any(a => a.Id == x.ActionId))
                .Select(x => new PermissionByKeyResponse(x.Id, x.ResourceId, x.ActionId, x.CreatedAt, x.UpdatedAt))
                .SingleOrDefaultAsync(ct);
            return permission is null ? TypedResults.NotFound() : TypedResults.Ok(permission);
        })
        .WithName("GetPermissionByKey")
        .WithSummary("Get a permission by resource and action")
        .Produces(StatusCodes.Status400BadRequest);

        return app;
    }
}

/// <summary>Represents a permission and its referenced resource and action IDs.</summary>
public sealed record PermissionResponse(Guid Id, Guid ResourceId, Guid ActionId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>A permission associated with a resource and action.</summary>
public sealed record PermissionByKeyResponse(Guid Id, Guid ResourceId, Guid ActionId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Identifies the resource and action for a new permission.</summary>
public sealed record CreatePermissionRequest(Guid ResourceId, Guid ActionId);

/// <summary>Represents a created permission.</summary>
public sealed record PermissionCreateResponse(Guid Id, Guid ResourceId, Guid ActionId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
