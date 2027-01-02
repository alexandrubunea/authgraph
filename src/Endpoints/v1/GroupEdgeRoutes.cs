using System.Data;
using AuthGraph.Infrastructure;
using AuthGraph.Models;
using AuthGraph.Utils;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuthGraph.Endpoints.V1;

public static class GroupEdgeRoutes
{
    // All instances creating group edges must use the same transaction-scoped lock key.
    public const long GraphAdvisoryLockKey = 4707761680626504775L;
    public static RouteGroupBuilder MapGroupEdgeRoutes(this RouteGroupBuilder app)
    {
        app.MapGet("/{id:guid}", async Task<Results<Ok<GroupEdgeByIdResponse>, NotFound>> (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var edge = await dbContext.GroupEdges.AsNoTracking()
                .Where(x => x.Id == id && dbContext.Groups.Any(group => group.Id == x.ChildGroupId) && dbContext.Groups.Any(group => group.Id == x.ParentGroupId))
                .Select(x => new GroupEdgeByIdResponse(x.Id, x.ChildGroupId, x.ParentGroupId, x.CreatedAt, x.UpdatedAt))
                .FirstOrDefaultAsync(ct);
            return edge is null ? TypedResults.NotFound() : TypedResults.Ok(edge);
        })
        .WithName("GetGroupEdgeById")
        .WithSummary("Get a group edge by ID");

        app.MapDelete("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var edge = await dbContext.GroupEdges.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (edge is null)
                return Results.NotFound();
            dbContext.GroupEdges.Remove(edge);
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
        .WithName("DeleteGroupEdgeById")
        .WithSummary("Delete a group edge by ID")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        app.MapGet("/by-key", async (Guid childGroupId, Guid parentGroupId, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var edge = await dbContext.GroupEdges.AsNoTracking()
                .Where(x => x.ChildGroupId == childGroupId && x.ParentGroupId == parentGroupId)
                .Where(x => dbContext.Groups.Any(g => g.Id == x.ChildGroupId) && dbContext.Groups.Any(g => g.Id == x.ParentGroupId))
                .Select(x => new GroupEdgeByKeyResponse(x.Id, x.ChildGroupId, x.ParentGroupId, x.CreatedAt, x.UpdatedAt))
                .SingleOrDefaultAsync(ct);
            return edge is null ? Results.NotFound() : Results.Ok(edge);
        });

        app.MapPost("/", async (CreateGroupEdgeRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (request.ChildGroupId == Guid.Empty)
                errors[nameof(request.ChildGroupId)] = ["Child group ID is required."];
            if (request.ParentGroupId == Guid.Empty)
                errors[nameof(request.ParentGroupId)] = ["Parent group ID is required."];
            if (request.ChildGroupId != Guid.Empty && request.ChildGroupId == request.ParentGroupId)
                errors[nameof(request.ParentGroupId)] = ["A group cannot be its own parent."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct) : null;
            if (transaction is not null)
                await dbContext.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({GraphAdvisoryLockKey})", ct);
            var groupCount = await dbContext.Groups.AsNoTracking().CountAsync(x => x.Id == request.ChildGroupId || x.Id == request.ParentGroupId, ct);
            if (groupCount != 2)
                return Results.NotFound();
            // GroupEdge has no query filter or group navigation: include edges touching deleted groups.
            var edges = await dbContext.GroupEdges.AsNoTracking()
                .Select(x => new { x.ChildGroupId, x.ParentGroupId })
                .ToListAsync(ct);
            if (edges.Any(x => x.ChildGroupId == request.ChildGroupId && x.ParentGroupId == request.ParentGroupId))
                return Results.Conflict();
            var parents = edges.ToLookup(x => x.ChildGroupId, x => x.ParentGroupId);
            var visited = new HashSet<Guid>();
            var pending = new Stack<Guid>();
            pending.Push(request.ParentGroupId);
            while (pending.TryPop(out var current))
            {
                if (current == request.ChildGroupId)
                    return Results.Conflict();
                if (!visited.Add(current))
                    continue;
                foreach (var parent in parents[current])
                    pending.Push(parent);
            }

            var edge = new GroupEdge
            {
                ChildGroupId = request.ChildGroupId,
                ParentGroupId = request.ParentGroupId
            };
            dbContext.GroupEdges.Add(edge);
            try
            {
                await dbContext.SaveChangesAsync(ct);
                if (transaction is not null)
                    await transaction.CommitAsync(ct);
            }
            catch (DbUpdateException ex) when (GeneralValidation.IsUniqueViolation(ex) || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } || ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                return Results.Conflict();
            }

            return Results.Created($"/api/v1/group-edges/{edge.Id}", new GroupEdgeCreateResponse(edge.Id, edge.ChildGroupId, edge.ParentGroupId, edge.CreatedAt, edge.UpdatedAt));
        })
        .WithName("CreateGroupEdge")
        .WithSummary("Create a directed group edge")
        .Produces<GroupEdgeCreateResponse>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        return app;
    }
}

/// <summary>Groups to connect from child to parent.</summary>
public sealed record CreateGroupEdgeRequest(Guid ChildGroupId, Guid ParentGroupId);

/// <summary>The created directed group edge.</summary>
public sealed record GroupEdgeCreateResponse(Guid Id, Guid ChildGroupId, Guid ParentGroupId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Represents a direct group edge.</summary>
public sealed record GroupEdgeByKeyResponse(Guid Id, Guid ChildGroupId, Guid ParentGroupId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Represents a group hierarchy edge.</summary>
public sealed record GroupEdgeByIdResponse(Guid Id, Guid ChildGroupId, Guid ParentGroupId, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
