using AuthGraph.Models;
using AuthGraph.Infrastructure;
using Microsoft.EntityFrameworkCore;
using AuthGraph.Enums;

namespace AuthGraph.Endpoints.V1;

public static class GroupEndpoints
{
    public static RouteGroupBuilder MapGroupEndpoints(this RouteGroupBuilder app)
    {
        // CREATE GROUP ROUTE
        app.MapPost("/", async (CreateGroupRequest request, AuthGraphDbContext dbContext, CancellationToken ct = default) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    { "Name", new[] { "Group name cannot be empty." } }
                });
            }

            Group newGroup = new Group {
                Name = request.Name
            };
            
            dbContext.Groups.Add(newGroup);
            await dbContext.SaveChangesAsync(ct);

            return Results.Created($"/api/v1/groups/{newGroup.Id}", newGroup);
        });

        // LIST ALL GROUPS ROUTE
        app.MapGet("/", async (AuthGraphDbContext dbContext, CancellationToken ct = default) =>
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

// DTOs for Group endpoints
public sealed record CreateGroupRequest(
    string Name
);