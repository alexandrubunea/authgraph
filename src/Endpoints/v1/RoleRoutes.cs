using System.Text;
using AuthGraph.Infrastructure;
using AuthGraph.Models;
using AuthGraph.Utils;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuthGraph.Endpoints.V1;

public static class RoleRoutes
{
    public static RouteGroupBuilder MapRoleRoutes(this RouteGroupBuilder app)
    {
        app.MapGet("/{id:guid}", async Task<Results<Ok<RoleResponse>, NotFound>> (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var role = await dbContext.Roles.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == id, ct);
            return role is null ? TypedResults.NotFound() : TypedResults.Ok(new RoleResponse(role.Id, role.Name, role.CreatedAt, role.UpdatedAt, role.DeletedAt));
        })
        .WithName("GetRoleById")
        .WithSummary("Get a role by ID");

        app.MapPost("/", async (CreateRoleRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var name = request.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.EnumerateRunes().Count() > 256)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(request.Name)] = ["Role name must be between 1 and 256 characters."]
                });
            }

            if (await dbContext.Roles.AnyAsync(role => role.Name == name, ct))
                return Results.Conflict();

            var role = new Role { Name = name };
            dbContext.Roles.Add(role);

            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (
                GeneralValidation.IsUniqueViolation(ex) &&
                (ex.InnerException is PostgresException { ConstraintName: "IX_roles_Name" } ||
                 ex.GetBaseException() is PostgresException { ConstraintName: "IX_roles_Name" }))
            {
                return Results.Conflict();
            }

            return Results.Created($"/api/v1/roles/{role.Id}", new RoleCreateResponse(role.Id, role.Name));
        })

        .WithName("CreateRole")

        .WithSummary("Create a role")
        .Produces<RoleCreateResponse>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status409Conflict);

        app.MapDelete("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var role = await dbContext.Roles.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (role is null)
                return Results.NotFound();

            dbContext.Roles.Remove(role);
            await dbContext.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("DeleteRoleById")
        .WithSummary("Soft delete a role by ID")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound);

        app.MapGet("/by-name/{name}", async Task<Results<Ok<RoleByNameResponse>, NotFound>> (
            string name, AuthGraphDbContext dbContext, CancellationToken cancellationToken) =>
        {
            var role = await dbContext.Roles
                .AsNoTracking()

                .Where(x => x.Name == name)

                .Select(x => new RoleByNameResponse(x.Id, x.Name))

                .SingleOrDefaultAsync(cancellationToken);

            return role is null ? TypedResults.NotFound() : TypedResults.Ok(role);
        })

        .WithName("GetRoleByName")

        .WithSummary("Get an active role by name");

        return app;
    }
}

/// <summary>Represents an active role returned by name.</summary>
public sealed record RoleByNameResponse(Guid Id, string Name);

/// <summary>Payload for creating a role.</summary>
public sealed record CreateRoleRequest(string? Name);

/// <summary>Role data returned after creation.</summary>
public sealed record RoleCreateResponse(Guid Id, string Name);

/// <summary>Represents a role returned by the API.</summary>
public sealed record RoleResponse(Guid Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? DeletedAt);
