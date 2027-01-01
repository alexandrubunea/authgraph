using AuthGraph.Infrastructure;
using Microsoft.EntityFrameworkCore;
using AuthGraph.Models;

namespace AuthGraph.Endpoints.V1;

static class ActionRoutes
{
    public static RouteGroupBuilder MapActionRoutes(this RouteGroupBuilder app)
    {
        // LIST ALL ACTIONS
        app.MapGet("/", async (AuthGraphDbContext dbContext, CancellationToken ct = default) =>
        {
            return await dbContext.Actions
                .AsNoTracking()
                .OrderBy(x => x.CreatedAt)
                .ToListAsync(ct);
        });

        // CREATE ACTION
        app.MapPost("/", async (CreateActionRequest request, AuthGraphDbContext dbContext, CancellationToken ct = default) =>
        {
            
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Description))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(request.Name)] = ["Name cannot be empty."],
                    [nameof(request.Description)] = ["Description cannot be empty."]
                });
            }

            string normalizedName = request.Name.Trim();
            string normalizedDescription = request.Description.Trim();

            Models.Action newAction = new Models.Action
            {
                Name = normalizedName,
                Description = normalizedDescription
            };

            dbContext.Actions.Add(newAction);
            await dbContext.SaveChangesAsync(ct);

            return Results.Created($"/api/v1/actions/{newAction.Id}", newAction);
        });

        return app;
    }
}

// DTOs
public sealed record CreateActionRequest(string Name, string Description);