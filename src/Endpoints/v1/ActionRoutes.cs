using AuthGraph.Infrastructure;
using Microsoft.EntityFrameworkCore;
using AuthGraph.Models;
using System.Text.Json;
using Npgsql;

namespace AuthGraph.Endpoints.V1;

static class ActionRoutes
{
    public static RouteGroupBuilder MapActionRoutes(this RouteGroupBuilder app)
    {
        // GET ACTION BY ID
        app.MapGet("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var action = await dbContext.Actions
                .AsNoTracking()

                .Where(x => x.Id == id)

                .Select(x => new ActionResponse(x.Id, x.Name, x.Description, x.CreatedAt, x.UpdatedAt))

                .FirstOrDefaultAsync(ct);

            return action is not null ? Results.Ok(action) : Results.NotFound();
        });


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


        app.MapDelete("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var action = await dbContext.Actions.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (action is null)
                return Results.NotFound();
            if (await dbContext.Permissions.AnyAsync(x => x.ActionId == id, ct))
                return Results.Conflict();

            dbContext.Actions.Remove(action);
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.ForeignKeyViolation,
                ConstraintName: "FK_permissions_actions_ActionId"
            })
            {
                return Results.Conflict();
            }
            return Results.NoContent();
        })

        .WithSummary("Delete an action by ID")

        .Produces(StatusCodes.Status204NoContent)

        .Produces(StatusCodes.Status404NotFound)

        .Produces(StatusCodes.Status409Conflict);


        app.MapPatch("/{id:guid}", async (Guid id, UpdateActionRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            string? name = ValidateField(request.Name, nameof(request.Name), 256, errors);
            string? description = ValidateField(request.Description, nameof(request.Description), 1024, errors);

            if (request.Name.ValueKind == JsonValueKind.Undefined && request.Description.ValueKind == JsonValueKind.Undefined)
                errors["Request"] = ["At least one eligible field must be supplied."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);

            var action = await dbContext.Actions.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (action is null)
                return Results.NotFound();
            if (name is not null)
                action.Name = name;
            if (description is not null)
                action.Description = description;
            await dbContext.SaveChangesAsync(ct);
            return Results.Ok(new ActionResponse(action.Id, action.Name, action.Description, action.CreatedAt, action.UpdatedAt));
        })

        .WithName("UpdateAction")

        .WithSummary("Update an action")

        .Produces<ActionResponse>()

        .ProducesValidationProblem()

        .Produces(StatusCodes.Status404NotFound);


        return app;
    }

    private static string? ValidateField(JsonElement field, string name, int maxLength, Dictionary<string, string[]> errors)
    {
        if (field.ValueKind == JsonValueKind.Undefined)
            return null;
        var value = field.ValueKind == JsonValueKind.String ? field.GetString()?.Trim() : null;
        if (string.IsNullOrWhiteSpace(value))
            errors[name] = [$"{name} cannot be empty."];
        else if (value.Length > maxLength)
            errors[name] = [$"{name} cannot exceed {maxLength} characters."];
        return value;
    }
}

// DTOs
/// <summary>Represents an action returned by the API.</summary>
public sealed record ActionResponse(Guid Id, string Name, string Description, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

// DTOs
public sealed record CreateActionRequest(string Name, string Description);

/// <summary>Fields eligible for a partial action update.</summary>
public sealed record UpdateActionRequest
{
    public JsonElement Name { get; init; }
    public JsonElement Description { get; init; }
}
