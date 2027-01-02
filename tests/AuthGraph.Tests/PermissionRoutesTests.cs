using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthGraph.Endpoints.V1;
using AuthGraph.Infrastructure;
using AuthGraph.Infrastructure.Interceptors;
using AuthGraph.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace AuthGraph.Tests;

public class PermissionByIdGetRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/permissions";
    private readonly PermissionApplication factory = new();
    private readonly HttpClient client;
    public PermissionByIdGetRouteTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Get_returns_permission_ids_and_audit_fields()
    {
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource"
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read",
            Description = "Read"
        };
        var createdAt = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var updatedAt = createdAt.AddDays(1);
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.AddRange(resource, action, permission);
            await db.SaveChangesAsync();
        }

        var response = await client.GetAsync($"{BasePath}/{permission.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        var result = json.Deserialize<PermissionResponse>(JsonSerializerOptions.Web);
        Assert.Equal(new PermissionResponse(permission.Id, resource.Id, action.Id, createdAt, updatedAt), result);
        Assert.Equal(new[] { "actionId", "createdAt", "id", "resourceId", "updatedAt" }, json.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray());
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("4b0d6152-6b60-44a7-93fb-7c32bb755c13")]
    public async Task Get_returns_not_found_for_invalid_or_nonexistent_id(string id)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{id}")).StatusCode);
    }

    [Theory]
    [InlineData("deleted-resource")]
    [InlineData("missing-resource")]
    [InlineData("missing-action")]
    public async Task Get_returns_not_found_when_a_required_reference_is_not_visible(string missing)
    {
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource",
            DeletedAt = missing == "deleted-resource" ? DateTimeOffset.UtcNow : null
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read",
            Description = "Read"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Permissions.Add(permission);
            if (missing != "missing-resource")
                db.Resources.Add(resource);
            if (missing != "missing-action")
                db.Actions.Add(action);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{permission.Id}")).StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class PermissionApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>(options => options.UseInMemoryDatabase(databaseName));
            });
        }
    }
}

public sealed class PermissionCreateRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/permissions";
    private readonly PermissionApplication factory = new();
    private readonly HttpClient client;
    public PermissionCreateRouteTests() => client = factory.CreateClient();
    [Fact]
    public async Task Create_returns_location_and_persists_response()
    {
        var (resource, action) = await SeedParents();
        var response = await client.PostAsJsonAsync(BasePath, new { ResourceId = resource.Id, ActionId = action.Id });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = Assert.IsType<PermissionCreateResponse>(await response.Content.ReadFromJsonAsync<PermissionCreateResponse>());
        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal(resource.Id, created.ResourceId);
        Assert.Equal(action.Id, created.ActionId);
        Assert.Equal($"{BasePath}/{created.Id}", response.Headers.Location?.OriginalString);
        var retrieved = await client.GetAsync(response.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, retrieved.StatusCode);
        var retrievedPermission = await retrieved.Content.ReadFromJsonAsync<PermissionResponse>();
        Assert.NotNull(retrievedPermission);
        Assert.Equal(created.Id, retrievedPermission.Id);
        Assert.Equal(created.ResourceId, retrievedPermission.ResourceId);
        Assert.Equal(created.ActionId, retrievedPermission.ActionId);
        Assert.NotEqual(default, created.CreatedAt);
        Assert.Equal(created.CreatedAt, created.UpdatedAt);
        using var scope = factory.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().Permissions.SingleAsync();
        Assert.Equal(created.Id, stored.Id);
        Assert.Equal(created.CreatedAt, stored.CreatedAt);
        Assert.Equal(created.UpdatedAt, stored.UpdatedAt);
    }

    [Fact]
    public async Task Create_rejects_empty_and_missing_ids()
    {
        var empty = await client.PostAsJsonAsync(BasePath, new { ResourceId = Guid.Empty, ActionId = Guid.Empty });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        var problem = await empty.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("ResourceId", problem.Errors.Keys);
        Assert.Contains("ActionId", problem.Errors.Keys);
        var missing = await client.PostAsJsonAsync(BasePath, new { });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        var noResource = await client.PostAsJsonAsync(BasePath, new { ActionId = Guid.NewGuid() });
        var noAction = await client.PostAsJsonAsync(BasePath, new { ResourceId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, noResource.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noAction.StatusCode);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task Create_rejects_missing_or_deleted_parents(bool missingResource, bool missingAction, bool deletedResource)
    {
        var (resource, action) = await SeedParents(deletedResource);
        var response = await client.PostAsJsonAsync(BasePath, new { ResourceId = missingResource ? Guid.NewGuid() : resource.Id, ActionId = missingAction ? Guid.NewGuid() : action.Id });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().Permissions.ToListAsync());
    }

    [Fact]
    public async Task Create_rejects_only_the_same_resource_action_pair()
    {
        var (resource, action) = await SeedParents();
        var secondAction = new AuthGraph.Models.Action
        {
            Name = "write",
            Description = "write"
        };
        var secondResource = new Resource
        {
            Name = "other",
            FriendlyId = "other"
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Actions.Add(secondAction);
            db.Resources.Add(secondResource);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(BasePath, new { ResourceId = resource.Id, ActionId = action.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(BasePath, new { ResourceId = resource.Id, ActionId = action.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(BasePath, new { ResourceId = resource.Id, ActionId = secondAction.Id })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(BasePath, new { ResourceId = secondResource.Id, ActionId = action.Id })).StatusCode);
        using var finalScope = factory.Services.CreateScope();
        Assert.Equal(3, await finalScope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().Permissions.CountAsync());
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation)]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation)]
    public async Task Create_maps_known_database_conflicts(string sqlState)
    {
        var (resource, action) = await SeedParents();
        factory.Failure.SqlState = sqlState;
        var response = await client.PostAsJsonAsync(BasePath, new { ResourceId = resource.Id, ActionId = action.Id });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().Permissions.ToListAsync());
    }

    [Fact]
    public async Task Create_does_not_hide_unrelated_database_errors()
    {
        var (resource, action) = await SeedParents();
        factory.Failure.SqlState = PostgresErrorCodes.CheckViolation;
        var response = await client.PostAsJsonAsync(BasePath, new { ResourceId = resource.Id, ActionId = action.Id });
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    private async Task<(Resource, AuthGraph.Models.Action)> SeedParents(bool deleted = false)
    {
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource",
            DeletedAt = deleted ? DateTimeOffset.UtcNow : null
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read",
            Description = "read"
        };
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Resources.Add(resource);
        db.Actions.Add(action);
        await db.SaveChangesAsync();
        return (resource, action);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class PermissionApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        public FailureInterceptor Failure { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>(options => options.UseInMemoryDatabase(databaseName).AddInterceptors(new AuditableInterceptor(), Failure));
            });
        }
    }

    private sealed class FailureInterceptor : SaveChangesInterceptor
    {
        public string? SqlState { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (SqlState is not null && eventData.Context!.ChangeTracker.Entries<Permission>().Any(x => x.State == EntityState.Added))
                throw new DbUpdateException("Simulated database error", new PostgresException("Simulated", "ERROR", "ERROR", SqlState));
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}

public sealed class PermissionByIdDeleteRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/permissions";
    private readonly PermissionApplication factory = new();
    private readonly HttpClient client;
    public PermissionByIdDeleteRouteTests() => client = factory.CreateClient();
    [Fact]
    public async Task Delete_removes_permission_without_loading_dependents_and_preserves_other_records()
    {
        var permission = new Permission
        {
            ResourceId = Guid.NewGuid(),
            ActionId = Guid.NewGuid()
        };
        var other = new Permission
        {
            ResourceId = Guid.NewGuid(),
            ActionId = Guid.NewGuid()
        };
        var assignment = new RolePermission
        {
            RoleId = Guid.NewGuid(),
            PermissionId = permission.Id
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Permissions.AddRange(permission, other);
            db.RolePermissions.Add(assignment);
            await db.SaveChangesAsync();
        }

        factory.Interceptor.ObserveDelete = true;
        var response = await client.DeleteAsync($"{BasePath}/{permission.Id}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.True(factory.Interceptor.SawPermissionDelete);
        Assert.False(factory.Interceptor.SawTrackedRolePermission);
        using var verification = factory.Services.CreateScope();
        var stored = verification.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.False(await stored.Permissions.AnyAsync(x => x.Id == permission.Id));
        Assert.True(await stored.Permissions.AnyAsync(x => x.Id == other.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{permission.Id}")).StatusCode);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Delete_missing_or_invalid_id_returns_not_found(string id)
    {
        var response = await client.DeleteAsync($"{BasePath}/{id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Delete_concurrency_conflict_returns_conflict()
    {
        var permission = new Permission
        {
            ResourceId = Guid.NewGuid(),
            ActionId = Guid.NewGuid()
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Permissions.Add(permission);
            await db.SaveChangesAsync();
        }

        factory.Interceptor.ThrowConcurrency = true;
        var response = await client.DeleteAsync($"{BasePath}/{permission.Id}");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var verification = factory.Services.CreateScope();
        var stored = verification.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.True(await stored.Permissions.AnyAsync(x => x.Id == permission.Id));
    }

    [Fact]
    public async Task Delete_does_not_hide_unrelated_update_errors()
    {
        var permission = new Permission
        {
            ResourceId = Guid.NewGuid(),
            ActionId = Guid.NewGuid()
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Permissions.Add(permission);
            await db.SaveChangesAsync();
        }

        factory.Interceptor.ThrowUpdateError = true;
        var response = await client.DeleteAsync($"{BasePath}/{permission.Id}");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public void Permission_relationship_is_configured_for_database_cascade()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var relationship = db.Model.FindEntityType(typeof(RolePermission))!.GetForeignKeys().Single(x => x.PrincipalEntityType.ClrType == typeof(Permission));
        Assert.Equal(DeleteBehavior.Cascade, relationship.DeleteBehavior);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class PermissionApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        public DeleteObserver Interceptor { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>((sp, options) => options.UseInMemoryDatabase(databaseName).AddInterceptors(sp.GetRequiredService<AuditableInterceptor>(), Interceptor));
            });
        }
    }

    private sealed class DeleteObserver : SaveChangesInterceptor
    {
        public bool ObserveDelete { get; set; }
        public bool SawPermissionDelete { get; private set; }
        public bool SawTrackedRolePermission { get; private set; }
        public bool ThrowConcurrency { get; set; }
        public bool ThrowUpdateError { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (ThrowConcurrency)
                throw new DbUpdateConcurrencyException("Simulated concurrent delete.");
            if (ThrowUpdateError)
                throw new DbUpdateException("Simulated unrelated update error.");
            if (ObserveDelete)
            {
                SawPermissionDelete = eventData.Context!.ChangeTracker.Entries<Permission>().Any(x => x.State == EntityState.Deleted);
                SawTrackedRolePermission = eventData.Context.ChangeTracker.Entries<RolePermission>().Any();
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}

public class PermissionByKeyGetRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/permissions/by-key";
    private readonly PermissionApplication factory = new();
    private readonly HttpClient client;
    public PermissionByKeyGetRouteTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Get_returns_only_the_exact_resource_action_tuple()
    {
        var resource = new Resource();
        var otherResource = new Resource();
        var action = new Models.Action();
        var otherAction = new Models.Action();
        var expected = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        var sameResource = new Permission
        {
            ResourceId = resource.Id,
            ActionId = otherAction.Id
        };
        var sameAction = new Permission
        {
            ResourceId = otherResource.Id,
            ActionId = action.Id
        };
        await SeedAsync(db =>
        {
            db.Resources.AddRange(resource, otherResource);
            db.Actions.AddRange(action, otherAction);
            db.Permissions.AddRange(sameResource, sameAction, expected);
        });
        var response = await client.GetAsync($"{BasePath}?ResourceId={resource.Id}&ActionId={action.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = Assert.IsType<PermissionByKeyResponse>(await response.Content.ReadFromJsonAsync<PermissionByKeyResponse>());
        Assert.Equal(new PermissionByKeyResponse(expected.Id, resource.Id, action.Id, expected.CreatedAt, expected.UpdatedAt), body);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}?ResourceId={otherResource.Id}&ActionId={otherAction.Id}")).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?ResourceId=8a076fba-a312-4b8f-b531-0f9f129733e1")]
    [InlineData("?ActionId=8a076fba-a312-4b8f-b531-0f9f129733e1")]
    [InlineData("?ResourceId=invalid&ActionId=8a076fba-a312-4b8f-b531-0f9f129733e1")]
    [InlineData("?ResourceId=8a076fba-a312-4b8f-b531-0f9f129733e1&ActionId=invalid")]
    [InlineData("?ResourceId=&ActionId=8a076fba-a312-4b8f-b531-0f9f129733e1")]
    public async Task Missing_or_invalid_parameters_return_bad_request(string query)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(BasePath + query)).StatusCode);
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task Missing_or_deleted_parent_hides_permission(bool includeResource, bool includeAction, bool deletedResource)
    {
        var resource = new Resource
        {
            DeletedAt = deletedResource ? DateTimeOffset.UtcNow : null
        };
        var action = new Models.Action();
        await SeedAsync(db =>
        {
            if (includeResource)
                db.Resources.Add(resource);
            if (includeAction)
                db.Actions.Add(action);
            db.Permissions.Add(new Permission { ResourceId = resource.Id, ActionId = action.Id });
        });
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}?ResourceId={resource.Id}&ActionId={action.Id}")).StatusCode);
    }

    private async Task SeedAsync(System.Action<AuthGraphDbContext> seed)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        seed(db);
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class PermissionApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>(options => options.UseInMemoryDatabase(databaseName));
            });
        }
    }
}
