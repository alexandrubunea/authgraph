using System.Text.Json.Serialization;
using AuthGraph.Enums;
using AuthGraph.Infrastructure;
using AuthGraph.Models;
using AuthGraph.Utils;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AuthGraph.Endpoints.V1;

public static class ResourceRoutes
{
    public static RouteGroupBuilder MapResourceRoutes(this RouteGroupBuilder app)
    {
        app.MapGet("/{id:guid}", async Task<Results<Ok<ResourceResponse>, NotFound>> (Guid id, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var resource = await dbContext.Resources.AsNoTracking()
                .Where(x => x.Id == id)
                .Select(x => new ResourceResponse(x.Id, x.OwnerIdentityId, x.FriendlyId, x.Name, x.ResourceType, x.CreatedAt, x.UpdatedAt, x.DeletedAt))
                .SingleOrDefaultAsync(ct);
            return resource is null ? TypedResults.NotFound() : TypedResults.Ok(resource);
        })
        .WithName("GetResourceById")
        .WithSummary("Get a resource by ID");

        app.MapPost("/", async (CreateResourceRequest request, AuthGraphDbContext db, CancellationToken ct) =>
        {
            var friendlyId = request.FriendlyId?.Trim();
            var name = request.Name?.Trim();
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(friendlyId) || friendlyId.Length > 512)
                errors[nameof(request.FriendlyId)] = ["FriendlyId must be between 1 and 512 characters."];
            if (string.IsNullOrWhiteSpace(name) || name.Length > 256)
                errors[nameof(request.Name)] = ["Name must be between 1 and 256 characters."];
            if (request.ResourceType == ResourceType.Undefined || !Enum.IsDefined(request.ResourceType))
                errors[nameof(request.ResourceType)] = ["Invalid resource type."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            if (request.OwnerIdentityId is Guid ownerId && !await db.Identities.AsNoTracking().AnyAsync(x => x.Id == ownerId, ct))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { [nameof(request.OwnerIdentityId)] = ["Owner identity must be active."] });
            }

            if (await db.Resources.AsNoTracking().AnyAsync(x => x.FriendlyId == friendlyId, ct))
                return Results.Conflict();
            var resource = new Resource
            {
                FriendlyId = friendlyId!,
                Name = name!,
                OwnerIdentityId = request.OwnerIdentityId,
                ResourceType = request.ResourceType
            };
            db.Resources.Add(resource);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (GeneralValidation.IsUniqueViolation(ex) && ex.GetBaseException() is PostgresException { ConstraintName: "IX_resources_FriendlyId" })
            {
                return Results.Conflict();
            }
            catch (DbUpdateException ex) when (ex.GetBaseException() is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation, ConstraintName: "FK_resources_identities_OwnerIdentityId" })
            {
                return Results.Conflict();
            }

            return Results.Created($"/api/v1/resources/{resource.Id}", new ResourceCreateResponse(resource.Id, resource.OwnerIdentityId, resource.FriendlyId, resource.Name, resource.ResourceType, resource.CreatedAt, resource.UpdatedAt));
        })
        .WithName("CreateResource")
        .WithSummary("Create a resource")
        .Produces<ResourceCreateResponse>(StatusCodes.Status201Created)
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status409Conflict);

        app.MapPatch("/{id:guid}", async (Guid id, PatchResourceByIdRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            string? normalizedName = request.Name?.Trim();

            if (!request.HasName && !request.HasResourceType)
                errors["Request"] = ["At least one patchable field is required."];

            if (request.HasName && (string.IsNullOrWhiteSpace(normalizedName) || normalizedName.Length > 256))
                errors[nameof(request.Name)] = ["Name must contain between 1 and 256 characters."];

            if (request.HasResourceType && (request.ResourceType is null || request.ResourceType == AuthGraph.Enums.ResourceType.Undefined || !Enum.IsDefined(request.ResourceType.Value)))
                errors[nameof(request.ResourceType)] = ["ResourceType is invalid."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            var resource = await dbContext.Resources.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (resource is null)
                return Results.NotFound();
            if (request.HasName)
                resource.Name = normalizedName!;
            if (request.HasResourceType)
                resource.ResourceType = request.ResourceType!.Value;
            await dbContext.SaveChangesAsync(ct);
            return Results.Ok(new PatchResourceByIdResponse(resource.Id, resource.Name, resource.ResourceType));
        })
        .WithName("PatchResourceById")
        .WithSummary("Patch a resource by its primary key")
        .Produces<PatchResourceByIdResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status404NotFound);

        // DELETE RESOURCE BY ID
        app.MapDelete("/{id:guid}", async (Guid id, AuthGraphDbContext dbContext, CancellationToken ct = default) =>
        {
            var resource = await dbContext.Resources.SingleOrDefaultAsync(x => x.Id == id, ct);

            if (resource is null)
                return Results.NotFound();
            // AuditableInterceptor turns this into a soft delete.
            dbContext.Resources.Remove(resource);
            await dbContext.SaveChangesAsync(ct);

            return Results.NoContent();
        })
        .WithName("DeleteResourceById")
        .WithSummary("Soft delete a resource by ID")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound);

        app.MapGet("/by-friendly-id/{friendlyId}", async Task<Results<Ok<ResourceByFriendlyIdResponse>, NotFound>> (
            string friendlyId, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var resource = await dbContext.Resources
                .AsNoTracking()

                .Where(x => x.FriendlyId == friendlyId)

                .Select(x => new ResourceByFriendlyIdResponse(
                    x.Id, x.OwnerIdentityId, x.FriendlyId, x.Name, x.ResourceType, x.CreatedAt, x.UpdatedAt))

                .SingleOrDefaultAsync(ct);

            return resource is null ? TypedResults.NotFound() : TypedResults.Ok(resource);
        })

        .WithName("GetResourceByFriendlyId")

        .WithSummary("Get an active resource by friendly ID");

        app.MapPatch("/by-friendly-id/{friendlyId}", async (string friendlyId, PatchResourceByFriendlyIdRequest request, AuthGraphDbContext dbContext, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            string? normalizedName = request.Name?.Trim();

            if (!request.HasName && !request.HasResourceType)
                errors["Request"] = ["At least one patchable field is required."];

            if (request.HasName && (string.IsNullOrWhiteSpace(normalizedName) || normalizedName.Length > 256))
                errors[nameof(request.Name)] = ["Name must contain between 1 and 256 characters."];

            if (request.HasResourceType && (request.ResourceType is null || request.ResourceType == AuthGraph.Enums.ResourceType.Undefined || !Enum.IsDefined(request.ResourceType.Value)))
                errors[nameof(request.ResourceType)] = ["ResourceType is invalid."];
            if (errors.Count != 0)
                return Results.ValidationProblem(errors);
            var resource = await dbContext.Resources.FirstOrDefaultAsync(x => x.FriendlyId == friendlyId, ct);
            if (resource is null)
                return Results.NotFound();
            if (request.HasName)
                resource.Name = normalizedName!;
            if (request.HasResourceType)
                resource.ResourceType = request.ResourceType!.Value;
            await dbContext.SaveChangesAsync(ct);
            return Results.Ok(new PatchResourceByFriendlyIdResponse(resource.Id, resource.Name, resource.ResourceType));
        })
        .WithName("PatchResourceByFriendlyId")
        .WithSummary("Patch a resource by its friendly ID")
        .Produces<PatchResourceByFriendlyIdResponse>()
        .ProducesValidationProblem()
        .Produces(StatusCodes.Status404NotFound);

        return app;
    }
}

/// <summary>Fields that can be patched on a resource.</summary>
public sealed record PatchResourceByIdRequest
{
    private string? name;
    private ResourceType? resourceType;

    public string? Name
    {
        get => name;
        init { name = value; HasName = true; }
    }

    public ResourceType? ResourceType
    {
        get => resourceType;
        init { resourceType = value; HasResourceType = true; }
    }

    [JsonIgnore]
    public bool HasName { get; private set; }

    [JsonIgnore]
    public bool HasResourceType { get; private set; }
}

/// <summary>The resource fields returned after a patch.</summary>
public sealed record PatchResourceByIdResponse(Guid Id, string Name, ResourceType ResourceType);

/// <summary>Represents a resource returned by the API.</summary>
public sealed record ResourceResponse(Guid Id, Guid? OwnerIdentityId, string FriendlyId, string Name, ResourceType ResourceType, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? DeletedAt);

/// <summary>Represents an active resource.</summary>
public sealed record ResourceByFriendlyIdResponse(
    Guid Id,
    Guid? OwnerIdentityId,
    string FriendlyId,
    string Name,
    ResourceType ResourceType,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Fields accepted when creating a resource.</summary>
public sealed record CreateResourceRequest(
    string? FriendlyId,
    string? Name,
    ResourceType ResourceType,
    Guid? OwnerIdentityId);

/// <summary>The created resource.</summary>
public sealed record ResourceCreateResponse(
    Guid Id,
    Guid? OwnerIdentityId,
    string FriendlyId,
    string Name,
    ResourceType ResourceType,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Fields that can be patched on a resource by friendly ID.</summary>
public sealed record PatchResourceByFriendlyIdRequest
{
    private string? name;
    private ResourceType? resourceType;

    public string? Name
    {
        get => name;
        init { name = value; HasName = true; }
    }

    public ResourceType? ResourceType
    {
        get => resourceType;
        init { resourceType = value; HasResourceType = true; }
    }

    [JsonIgnore]
    public bool HasName { get; private set; }

    [JsonIgnore]
    public bool HasResourceType { get; private set; }
}

/// <summary>The resource fields returned after a patch by friendly ID.</summary>
public sealed record PatchResourceByFriendlyIdResponse(Guid Id, string Name, ResourceType ResourceType);
