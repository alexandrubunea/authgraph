using AuthGraph.Infrastructure;
using AuthGraph.Models;
using AuthGraph.Utils;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuthGraph.Endpoints.V1;

public static class RoleAssignmentRoutes
{
    private static bool IsRoleAssignmentForeignKeyViolation(DbUpdateException exception)
    {
        var postgresException = exception.InnerException as PostgresException ?? exception.GetBaseException() as PostgresException;
        return postgresException?.SqlState == PostgresErrorCodes.ForeignKeyViolation && postgresException.ConstraintName is "FK_role_assignments_groups_GroupId" or "FK_role_assignments_roles_RoleId";
    }

    public static RouteGroupBuilder MapRoleAssignmentRoutes(this RouteGroupBuilder app)
    {
        app.MapPost("/", async (PostRoleAssignmentRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (request.GroupId == Guid.Empty)
                errors[nameof(request.GroupId)] = ["GroupId must not be empty."];
            if (request.RoleId == Guid.Empty)
                errors[nameof(request.RoleId)] = ["RoleId must not be empty."];
            if (request.ResourceScope is null)
                errors[nameof(request.ResourceScope)] = ["ResourceScope is required."];
            else if (request.ResourceScope.Length > 1024)
                errors[nameof(request.ResourceScope)] = ["ResourceScope must not exceed 1024 characters."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            if (!await dbContext.Groups.AsNoTracking().AnyAsync(x => x.Id == request.GroupId, ct) || !await dbContext.Roles.AsNoTracking().AnyAsync(x => x.Id == request.RoleId, ct))
                return Results.NotFound();
            if (await dbContext.RoleAssignments.AsNoTracking().AnyAsync(x => x.GroupId == request.GroupId && x.RoleId == request.RoleId && x.ResourceScope == request.ResourceScope, ct))
                return Results.Conflict();
            var assignment = new RoleAssignment
            {
                GroupId = request.GroupId,
                RoleId = request.RoleId,
                ResourceScope = request.ResourceScope!
            };
            dbContext.RoleAssignments.Add(assignment);
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (GeneralValidation.IsUniqueViolation(ex) || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } || ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                return Results.Conflict();
            }

            var response = new PostRoleAssignmentResponse(assignment.Id, assignment.GroupId, assignment.RoleId, assignment.ResourceScope, assignment.CreatedAt, assignment.UpdatedAt);
            return Results.Created($"/api/v1/role-assignments/{assignment.Id}", response);
        });

        app.MapGet("/{id:guid}", async Task<Results<Ok<GetRoleAssignmentByIdResponse>, NotFound>> (Guid id, AuthGraphDbContext dbContext, CancellationToken cancellationToken) =>
        {
            var assignment = await dbContext.RoleAssignments.AsNoTracking()
                .FirstOrDefaultAsync(roleAssignment => roleAssignment.Id == id, cancellationToken);
            if (assignment is null)
                return TypedResults.NotFound();
            var groupExists = await dbContext.Groups.AsNoTracking().AnyAsync(group => group.Id == assignment.GroupId, cancellationToken);
            if (!groupExists)
                return TypedResults.NotFound();
            var roleExists = await dbContext.Roles.AsNoTracking().AnyAsync(role => role.Id == assignment.RoleId, cancellationToken);
            if (!roleExists)
                return TypedResults.NotFound();
            return TypedResults.Ok(new GetRoleAssignmentByIdResponse(assignment.Id, assignment.GroupId, assignment.RoleId, assignment.ResourceScope, assignment.CreatedAt, assignment.UpdatedAt));
        })
        .WithName("GetRoleAssignmentById")
        .WithSummary("Get a role assignment by ID")
        .WithDescription("Returns a role assignment when it and its related group and role are active.")
        .Produces<GetRoleAssignmentByIdResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        app.MapDelete("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var roleAssignment = await dbContext.RoleAssignments.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (roleAssignment is null)
                return Results.NotFound();
            var groupExists = await dbContext.Groups.AnyAsync(x => x.Id == roleAssignment.GroupId, ct);
            var roleExists = await dbContext.Roles.AnyAsync(x => x.Id == roleAssignment.RoleId, ct);
            if (!groupExists || !roleExists)
                return Results.NotFound();
            dbContext.RoleAssignments.Remove(roleAssignment);
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsRoleAssignmentForeignKeyViolation(ex))
            {
                return Results.Conflict();
            }

            return Results.NoContent();
        })
        .WithName("DeleteRoleAssignmentById")
        .WithSummary("Soft-deletes a role assignment by ID.")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        app.MapGet("/by-key", async (Guid? groupId, Guid? roleId, HttpRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (groupId is null || groupId == Guid.Empty)
                errors["GroupId"] = ["GroupId must be a nonempty GUID."];
            if (roleId is null || roleId == Guid.Empty)
                errors["RoleId"] = ["RoleId must be a nonempty GUID."];
            var hasScope = request.Query.TryGetValue("ResourceScope", out var scopeValues);
            var resourceScope = hasScope && scopeValues.Count == 1 ? scopeValues[0] ?? string.Empty : string.Empty;
            if (!hasScope || scopeValues.Count != 1 || resourceScope.Length > 1024)
                errors["ResourceScope"] = ["ResourceScope is required and must be at most 1024 characters."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            var assignment = await dbContext.RoleAssignments.AsNoTracking()
                .Where(x => x.GroupId == groupId && x.RoleId == roleId && x.ResourceScope == resourceScope)
                .Where(x => dbContext.Groups.Any(group => group.Id == x.GroupId) && dbContext.Roles.Any(role => role.Id == x.RoleId))
                .Select(x => new RoleAssignmentByKeyResponse(x.Id, x.GroupId, x.RoleId, x.ResourceScope, x.CreatedAt, x.UpdatedAt))
                .FirstOrDefaultAsync(ct);
            return assignment is null ? Results.NotFound() : Results.Ok(assignment);
        })
        .WithName("GetRoleAssignmentByKey")
        .WithSummary("Get a role assignment by its exact key");

        return app;
    }
}

/// <summary>Represents a role assignment returned by the get-by-ID endpoint.</summary>
public sealed record GetRoleAssignmentByIdResponse(Guid Id, Guid GroupId, Guid RoleId, string ResourceScope, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Input for creating a role assignment.</summary>
public sealed record PostRoleAssignmentRequest(Guid GroupId, Guid RoleId, string? ResourceScope);

/// <summary>The newly created role assignment.</summary>
public sealed record PostRoleAssignmentResponse(Guid Id, Guid GroupId, Guid RoleId, string ResourceScope, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Represents a role assignment returned by its key.</summary>
public sealed record RoleAssignmentByKeyResponse(Guid Id, Guid GroupId, Guid RoleId, string ResourceScope, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
