using AuthGraph.Infrastructure;
using AuthGraph.Models;
using AuthGraph.Utils;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using HttpResults = Microsoft.AspNetCore.Http.HttpResults;

namespace AuthGraph.Endpoints.V1;

public static class GroupMembershipRoutes
{
    private static bool IsForeignKeyViolation(DbUpdateException ex) => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } || ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation };
    public static RouteGroupBuilder MapGroupMembershipRoutes(this RouteGroupBuilder app)
    {
        app.MapPost("/", async (PostGroupMembershipRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (request.IdentityId == Guid.Empty)
                errors[nameof(request.IdentityId)] = ["IdentityId cannot be empty."];
            if (request.GroupId == Guid.Empty)
                errors[nameof(request.GroupId)] = ["GroupId cannot be empty."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            if (!await dbContext.Identities.AsNoTracking().AnyAsync(x => x.Id == request.IdentityId, ct) || !await dbContext.Groups.AsNoTracking().AnyAsync(x => x.Id == request.GroupId, ct))
                return Results.NotFound();
            if (await dbContext.GroupMemberships.AsNoTracking().AnyAsync(x => x.IdentityId == request.IdentityId && x.GroupId == request.GroupId, ct))
                return Results.Conflict();
            var membership = new GroupMembership
            {
                IdentityId = request.IdentityId,
                GroupId = request.GroupId
            };
            dbContext.GroupMemberships.Add(membership);
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (GeneralValidation.IsUniqueViolation(ex) || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } || ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            {
                return Results.Conflict();
            }

            var response = new PostGroupMembershipResponse(membership.Id, membership.IdentityId, membership.GroupId, membership.CreatedAt);
            return Results.Created($"/api/v1/group-memberships/{membership.Id}", response);
        });

        app.MapGet("/{id:guid}", async Task<HttpResults.Results<HttpResults.Ok<GroupMembershipByIdResponse>, HttpResults.NotFound>> (Guid id, AuthGraphDbContext dbContext, CancellationToken cancellationToken) =>
        {
            var membership = await (
                from groupMembership in dbContext.GroupMemberships.AsNoTracking()
                join identity in dbContext.Identities.AsNoTracking() on groupMembership.IdentityId equals identity.Id
                join parentGroup in dbContext.Groups.AsNoTracking() on groupMembership.GroupId equals parentGroup.Id
                where groupMembership.Id == id
                select new GroupMembershipByIdResponse(groupMembership.Id, groupMembership.IdentityId, groupMembership.GroupId, groupMembership.CreatedAt)).SingleOrDefaultAsync(cancellationToken);
            return membership is null ? TypedResults.NotFound() : TypedResults.Ok(membership);
        })
        .WithName("GetGroupMembershipById")
        .WithSummary("Get a group membership by ID")
        .WithDescription("Returns a membership only when its identity and group are active.")
        .Produces<GroupMembershipByIdResponse>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        app.MapDelete("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var membership = await dbContext.GroupMemberships.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (membership is null)
                return Results.NotFound();
            var identityExists = await dbContext.Identities.AnyAsync(x => x.Id == membership.IdentityId, ct);
            var groupExists = await dbContext.Groups.AnyAsync(x => x.Id == membership.GroupId, ct);
            if (!identityExists || !groupExists)
                return Results.NotFound();
            dbContext.GroupMemberships.Remove(membership);
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (IsForeignKeyViolation(ex))
            {
                return Results.Conflict();
            }

            return Results.NoContent();
        })
        .WithName("DeleteGroupMembershipById")
        .WithSummary("Delete a group membership by ID")
        .WithDescription("Permanently deletes a membership when its identity and group are active.")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        app.MapGet("/by-key", async (Guid? identityId, Guid? groupId, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (identityId is null || identityId == Guid.Empty)
                errors["IdentityId"] = ["IdentityId must be a nonempty GUID."];
            if (groupId is null || groupId == Guid.Empty)
                errors["GroupId"] = ["GroupId must be a nonempty GUID."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            var membership = await dbContext.GroupMemberships.AsNoTracking()
                .Where(x => x.IdentityId == identityId && x.GroupId == groupId)
                .Where(x => dbContext.Identities.Any(identity => identity.Id == x.IdentityId) && dbContext.Groups.Any(group => group.Id == x.GroupId))
                .Select(x => new GroupMembershipByKeyResponse(x.Id, x.IdentityId, x.GroupId, x.CreatedAt))
                .FirstOrDefaultAsync(ct);
            return membership is null ? Results.NotFound() : Results.Ok(membership);
        })
        .WithName("GetGroupMembershipByKey")
        .WithSummary("Get a group membership by identity and group IDs")
        .Produces<GroupMembershipByKeyResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status404NotFound);

        return app;
    }
}

/// <summary>Represents a group membership returned by the API.</summary>
public sealed record GroupMembershipByIdResponse(Guid Id, Guid IdentityId, Guid GroupId, DateTimeOffset CreatedAt);

/// <summary>Represents a membership of an identity in a group.</summary>
public sealed record GroupMembershipByKeyResponse(Guid Id, Guid IdentityId, Guid GroupId, DateTimeOffset CreatedAt);

/// <summary>Identifies the identity and group to associate.</summary>
public sealed record PostGroupMembershipRequest(Guid IdentityId, Guid GroupId);

/// <summary>Represents a newly created group membership.</summary>
public sealed record PostGroupMembershipResponse(Guid Id, Guid IdentityId, Guid GroupId, DateTimeOffset CreatedAt);
