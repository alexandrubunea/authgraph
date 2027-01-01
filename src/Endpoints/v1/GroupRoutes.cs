using AuthGraph.Enums;
using AuthGraph.Infrastructure;
using AuthGraph.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using AuthGraph.Utils;

namespace AuthGraph.Endpoints.V1;

public static class GroupEndpoints
{
    public static RouteGroupBuilder MapGroupEndpoints(this RouteGroupBuilder app)
    {
        // UPDATE GROUP STATUS BY ID
        app.MapPatch("/{id:guid}/status", async (Guid id, UpdateGroupStatusRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            if (int.TryParse(request.Status, out _) || !Enum.TryParse<GroupStatus>(request.Status, true, out var status) || status == GroupStatus.Deleted)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(request.Status)] = ["Invalid group status."]
                });
            }

            var group = await dbContext.Groups
                .FirstOrDefaultAsync(x => x.Id == id, ct);

            if (group is null)
                return Results.NotFound();

            if (group.Status == status)
                return Results.NoContent();

            group.Status = status;
            await dbContext.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // UPDATE GROUP NAME BY ID
        app.MapPatch("/{id:guid}", async (Guid id, UpdateGroupRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var normalizedName = request.Name?.Trim();
            if (string.IsNullOrWhiteSpace(normalizedName))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(request.Name)] = ["Group name cannot be empty."]
                });
            }

            var group = await dbContext.Groups
                .FirstOrDefaultAsync(x => x.Id == id, ct);

            if (group is null)
                return Results.NotFound();
            
            if (group.Name == normalizedName)
                return Results.NoContent();

            group.Name = normalizedName;
            await dbContext.SaveChangesAsync(ct);
            return Results.NoContent();
        });
        
        // DELETE GROUP BY ID
        app.MapDelete("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var group = await dbContext.Groups
                .FirstOrDefaultAsync(x => x.Id == id, ct);

            if (group is null)
                return Results.NotFound();

            group.DeletedAt = DateTime.UtcNow;
            group.Status = GroupStatus.Deleted;

            await dbContext.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        // GET GROUP BY ID
        app.MapGet("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var group = await dbContext.Groups
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == id, ct);

            return group is not null ? Results.Ok(group) : Results.NotFound();
        });

        // CREATE GROUP
        app.MapPost("/", async (CreateGroupRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var normalizedName = request.Name?.Trim();
            if (string.IsNullOrWhiteSpace(normalizedName))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(request.Name)] = ["Group name cannot be empty."]
                });
            }

            Group newGroup = new()
            {
                Name = normalizedName
            };

            dbContext.Groups.Add(newGroup);

            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (GeneralValidation.IsUniqueViolation(ex))
            {
                return Results.Conflict();
            }

            return Results.Created($"/api/v1/groups/{newGroup.Id}", newGroup);
        });

        // LIST ALL GROUPS
        app.MapGet("/", async (AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var groups = await dbContext.Groups
                .AsNoTracking()
                .OrderBy(x => x.CreatedAt)
                .ToListAsync(ct);

            return Results.Ok(groups);
        });

        return app;
    }
}

// DTOs
public sealed record UpdateGroupStatusRequest(string Status);
public sealed record CreateGroupRequest(string Name);
public sealed record UpdateGroupRequest(string Name);