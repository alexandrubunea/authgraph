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

public sealed record CreateGroupRequest(string Name);