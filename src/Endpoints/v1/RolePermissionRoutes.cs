using AuthGraph.Enums;
using AuthGraph.Infrastructure;
using AuthGraph.Models;
using AuthGraph.Utils;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuthGraph.Endpoints.V1;

public static class RolePermissionRoutes
{
    public static RouteGroupBuilder MapRolePermissionRoutes(this RouteGroupBuilder app)
    {
        app.MapPost("/", async (CreateRolePermissionRequest request, AuthGraphDbContext db, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (request.RoleId == Guid.Empty)
                errors[nameof(request.RoleId)] = ["RoleId is required."];
            if (request.PermissionId == Guid.Empty)
                errors[nameof(request.PermissionId)] = ["PermissionId is required."];
            if (!request.Effect.HasValue || !Enum.IsDefined(request.Effect.Value))
                errors[nameof(request.Effect)] = ["Effect must be a defined value."];
            if (request.ResourceScope?.Length > 1024)
                errors[nameof(request.ResourceScope)] = ["ResourceScope cannot exceed 1024 characters."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            if (!await db.Roles.AsNoTracking().AnyAsync(role => role.Id == request.RoleId, ct))
                return Results.NotFound();
            var permission = await db.Permissions.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == request.PermissionId, ct);
            if (permission is null || !await db.Resources.AsNoTracking().AnyAsync(resource => resource.Id == permission.ResourceId, ct) || !await db.Actions.AsNoTracking().AnyAsync(action => action.Id == permission.ActionId, ct))
                return Results.NotFound();
            if (await db.RolePermissions.AsNoTracking().AnyAsync(item => item.RoleId == request.RoleId && item.PermissionId == request.PermissionId && item.ResourceScope == request.ResourceScope, ct))
                return Results.Conflict();
            var rolePermission = new RolePermission
            {
                RoleId = request.RoleId,
                PermissionId = request.PermissionId,
                Effect = request.Effect!.Value,
                ResourceScope = request.ResourceScope
            };
            db.RolePermissions.Add(rolePermission);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (GeneralValidation.IsUniqueViolation(ex) || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } || ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                return Results.Conflict();
            }

            return Results.Created($"/api/v1/role-permissions/{rolePermission.Id}", new RolePermissionCreateResponse(rolePermission.Id, rolePermission.RoleId, rolePermission.PermissionId, rolePermission.Effect, rolePermission.ResourceScope, rolePermission.CreatedAt, rolePermission.UpdatedAt));
        });

        app.MapGet("/{id:guid}", async Task<Results<Ok<RolePermissionByIdResponse>, NotFound>> (Guid id, AuthGraphDbContext db, CancellationToken cancellationToken) =>
        {
            var response = await (
                from rolePermission in db.RolePermissions.AsNoTracking()
                join role in db.Roles.AsNoTracking() on rolePermission.RoleId equals role.Id
                join permission in db.Permissions.AsNoTracking() on rolePermission.PermissionId equals permission.Id
                join resource in db.Resources.AsNoTracking() on permission.ResourceId equals resource.Id
                join action in db.Actions.AsNoTracking() on permission.ActionId equals action.Id
                where rolePermission.Id == id
                select new RolePermissionByIdResponse(rolePermission.Id, rolePermission.RoleId, rolePermission.PermissionId, rolePermission.Effect, rolePermission.ResourceScope, rolePermission.CreatedAt, rolePermission.UpdatedAt)).SingleOrDefaultAsync(cancellationToken);
            return response is null ? TypedResults.NotFound() : TypedResults.Ok(response);
        })
        .WithName("GetRolePermissionById")
        .WithSummary("Get a role permission by ID");

        app.MapPatch("/{id:guid}", async (Guid id, PatchRolePermissionByIdRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            if (request.Effect is null || !Enum.IsDefined(request.Effect.Value))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.Effect)] = ["A valid effect is required."] });
            }

            var rolePermission = await dbContext.RolePermissions.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (rolePermission is null || !await dbContext.Roles.AsNoTracking().AnyAsync(x => x.Id == rolePermission.RoleId, ct))
                return Results.NotFound();
            var permission = await dbContext.Permissions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == rolePermission.PermissionId, ct);
            if (permission is null || !await dbContext.Resources.AsNoTracking().AnyAsync(x => x.Id == permission.ResourceId, ct) || !await dbContext.Actions.AsNoTracking().AnyAsync(x => x.Id == permission.ActionId, ct))
                return Results.NotFound();
            rolePermission.Effect = request.Effect.Value;
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.NotFound();
            }

            return Results.Ok(new RolePermissionByIdPatchResponse(rolePermission.Id, rolePermission.RoleId, rolePermission.PermissionId, rolePermission.Effect, rolePermission.ResourceScope, rolePermission.CreatedAt, rolePermission.UpdatedAt));
        })
        .WithName("PatchRolePermissionById")
        .WithSummary("Update a role permission effect")
        .Produces<RolePermissionByIdPatchResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status404NotFound);

        app.MapDelete("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var rolePermission = await dbContext.RolePermissions.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (rolePermission is null)
                return Results.NotFound();
            var permission = await dbContext.Permissions.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == rolePermission.PermissionId, ct);
            if (permission is null || !await dbContext.Roles.AsNoTracking().AnyAsync(x => x.Id == rolePermission.RoleId, ct) || !await dbContext.Resources.AsNoTracking().AnyAsync(x => x.Id == permission.ResourceId, ct) || !await dbContext.Actions.AsNoTracking().AnyAsync(x => x.Id == permission.ActionId, ct))
                return Results.NotFound();
            dbContext.RolePermissions.Remove(rolePermission);
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.NotFound();
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } || ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                return Results.Conflict();
            }

            return Results.NoContent();
        })
        .WithName("DeleteRolePermissionById")
        .WithSummary("Delete a role permission by ID")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        app.MapGet("/by-key", async (HttpRequest request, AuthGraphDbContext db, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (!Guid.TryParse(request.Query["roleId"], out var roleId) || roleId == Guid.Empty)
                errors["roleId"] = ["A non-empty roleId is required."];
            if (!Guid.TryParse(request.Query["permissionId"], out var permissionId) || permissionId == Guid.Empty)
                errors["permissionId"] = ["A non-empty permissionId is required."];
            // Read the query collection directly: optional string binding turns an empty value into null.
            var hasScope = request.Query.TryGetValue("resourceScope", out var scope);
            string? resourceScope = hasScope ? scope[0] ?? string.Empty : null;
            if (hasScope && scope.Count != 1)
                errors["resourceScope"] = ["Resource scope must be supplied at most once."];
            if (resourceScope?.Length > 1024)
                errors["resourceScope"] = ["Resource scope must not exceed 1024 characters."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            var result = await db.RolePermissions.AsNoTracking()
                .Where(rp => rp.RoleId == roleId && rp.PermissionId == permissionId && rp.ResourceScope == resourceScope)
                .Where(rp => db.Roles.AsNoTracking().Any(role => role.Id == rp.RoleId))
                .Where(rp => db.Permissions.AsNoTracking().Any(permission => permission.Id == rp.PermissionId && db.Resources.AsNoTracking().Any(resource => resource.Id == permission.ResourceId) && db.Actions.AsNoTracking().Any(action => action.Id == permission.ActionId)))
                .Select(rp => new RolePermissionByKeyResponse(rp.Id, rp.RoleId, rp.PermissionId, rp.Effect, rp.ResourceScope, rp.CreatedAt, rp.UpdatedAt))
                .SingleOrDefaultAsync(ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        })
        .WithName("GetRolePermissionByKey")
        .WithSummary("Get a role permission by its exact key")
        .Produces<RolePermissionByKeyResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status404NotFound);

        app.MapPatch("/by-key", async (HttpRequest httpRequest, PatchRolePermissionByKeyRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var query = httpRequest.Query;
            var errors = new Dictionary<string, string[]>();
            if (!Guid.TryParse(query["roleId"], out var roleId) || roleId == Guid.Empty)
                errors["roleId"] = ["A valid non-empty roleId is required."];
            if (!Guid.TryParse(query["permissionId"], out var permissionId) || permissionId == Guid.Empty)
                errors["permissionId"] = ["A valid non-empty permissionId is required."];
            // Read the query directly: model binding can convert an empty string to null.
            var hasScope = query.TryGetValue("resourceScope", out var scopeValues);
            string? resourceScope = hasScope ? scopeValues[0] ?? string.Empty : null;
            if (hasScope && scopeValues.Count != 1)
                errors["resourceScope"] = ["Resource scope must be supplied at most once."];
            if (resourceScope?.Length > 1024)
                errors["resourceScope"] = ["Resource scope cannot exceed 1024 characters."];
            if (request.Effect is null || !Enum.IsDefined(request.Effect.Value))
                errors[nameof(request.Effect)] = ["A valid effect is required."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            var rolePermission = await dbContext.RolePermissions.FirstOrDefaultAsync(x => x.RoleId == roleId && x.PermissionId == permissionId && x.ResourceScope == resourceScope, ct);
            if (rolePermission is null || !await dbContext.Roles.AsNoTracking().AnyAsync(x => x.Id == roleId, ct))
                return Results.NotFound();
            var permission = await dbContext.Permissions.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == permissionId, ct);
            if (permission is null || !await dbContext.Resources.AsNoTracking().AnyAsync(x => x.Id == permission.ResourceId, ct) || !await dbContext.Actions.AsNoTracking().AnyAsync(x => x.Id == permission.ActionId, ct))
                return Results.NotFound();
            rolePermission.Effect = request.Effect!.Value;
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.NotFound();
            }

            return Results.Ok(new RolePermissionByKeyPatchResponse(rolePermission.Id, rolePermission.RoleId, rolePermission.PermissionId, rolePermission.Effect, rolePermission.ResourceScope, rolePermission.CreatedAt, rolePermission.UpdatedAt));
        })
        .WithName("PatchRolePermissionByKey")
        .WithSummary("Update a role permission effect by its exact key")
        .Produces<RolePermissionByKeyPatchResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status404NotFound);

        return app;
    }
}

/// <summary>Represents a direct role-permission assignment.</summary>
public sealed record RolePermissionByIdResponse(Guid Id, Guid RoleId, Guid PermissionId, PolicyEffect Effect, string? ResourceScope, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Effect to assign to the selected role permission.</summary>
public sealed record PatchRolePermissionByKeyRequest(PolicyEffect? Effect);

/// <summary>The updated role permission.</summary>
public sealed record RolePermissionByKeyPatchResponse(Guid Id, Guid RoleId, Guid PermissionId, PolicyEffect Effect, string? ResourceScope, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Represents a role permission and its exact resource scope.</summary>
public sealed record RolePermissionByKeyResponse(Guid Id, Guid RoleId, Guid PermissionId, PolicyEffect Effect, string? ResourceScope, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Specifies the role, permission, effect and optional resource scope.</summary>
public sealed record CreateRolePermissionRequest(Guid RoleId, Guid PermissionId, PolicyEffect? Effect, string? ResourceScope);

/// <summary>Describes a newly created role permission.</summary>
public sealed record RolePermissionCreateResponse(Guid Id, Guid RoleId, Guid PermissionId, PolicyEffect Effect, string? ResourceScope, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Specifies the effect to assign to a role permission.</summary>
public sealed record PatchRolePermissionByIdRequest(PolicyEffect? Effect);

/// <summary>Represents the updated role permission.</summary>
public sealed record RolePermissionByIdPatchResponse(Guid Id, Guid RoleId, Guid PermissionId, PolicyEffect Effect, string? ResourceScope, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
