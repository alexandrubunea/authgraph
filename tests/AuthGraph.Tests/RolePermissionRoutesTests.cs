using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthGraph.Endpoints.V1;
using AuthGraph.Enums;
using AuthGraph.Infrastructure;
using AuthGraph.Infrastructure.Interceptors;
using AuthGraph.Models;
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

public sealed class RolePermissionByKeyGetRouteTests : IDisposable
{
    private const string Path = "/api/v1/role-permissions/by-key";
    private readonly TestApplication factory = new();
    private readonly HttpClient client;
    public RolePermissionByKeyGetRouteTests() => client = factory.CreateClient();
    [Fact]
    public async Task Lookup_distinguishes_omitted_empty_exact_case_and_whitespace()
    {
        var role = new Role
        {
            Name = "reader"
        };
        var resource = new Resource
        {
            Name = "documents",
            FriendlyId = "documents"
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read",
            Description = "read"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        var scopes = new string?[]
        {
            null,
            "",
            "Docs",
            "docs",
            " docs ",
            new string ('x', 1024)
        };
        var entries = scopes.Select(scope => new RolePermission { RoleId = role.Id, PermissionId = permission.Id, ResourceScope = scope, Effect = PolicyEffect.Deny }).ToArray();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.AddRange(role, resource, action, permission);
            db.RolePermissions.AddRange(entries);
            await db.SaveChangesAsync();
        }

        foreach (var entry in entries)
        {
            var suffix = entry.ResourceScope is null ? "" : $"&resourceScope={Uri.EscapeDataString(entry.ResourceScope)}";
            var response = await client.GetAsync($"{Path}?roleId={role.Id}&permissionId={permission.Id}{suffix}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<RolePermissionByKeyResponse>();
            Assert.NotNull(result);
            Assert.Equal(entry.Id, result.Id);
            Assert.Equal(role.Id, result.RoleId);
            Assert.Equal(permission.Id, result.PermissionId);
            Assert.Equal(entry.ResourceScope, result.ResourceScope);
            Assert.Equal(entry.Effect, result.Effect);
            Assert.Equal(entry.CreatedAt, result.CreatedAt);
            Assert.Equal(entry.UpdatedAt, result.UpdatedAt);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(JsonValueKind.Number, json.RootElement.GetProperty("effect").ValueKind);
            Assert.Equal((int)PolicyEffect.Deny, json.RootElement.GetProperty("effect").GetInt32());
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Path}?roleId={role.Id}&permissionId={permission.Id}&resourceScope=DOCS")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Path}?roleId={Guid.NewGuid()}&permissionId={permission.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Path}?roleId={role.Id}&permissionId={Guid.NewGuid()}")).StatusCode);
    }

    [Theory]
    [InlineData("", "permissionId")]
    [InlineData("roleId=", "roleId")]
    [InlineData("roleId=00000000-0000-0000-0000-000000000000", "roleId")]
    [InlineData("roleId=bad", "roleId")]
    [InlineData("permissionId=", "permissionId")]
    [InlineData("permissionId=00000000-0000-0000-0000-000000000000", "permissionId")]
    [InlineData("permissionId=bad", "permissionId")]
    public async Task Invalid_or_missing_identifiers_return_validation_problem(string query, string errorKey)
    {
        var response = await client.GetAsync($"{Path}?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains(errorKey, problem.Errors.Keys);
    }

    [Fact]
    public async Task Scope_longer_than_limit_returns_validation_problem()
    {
        var response = await client.GetAsync($"{Path}?roleId={Guid.NewGuid()}&permissionId={Guid.NewGuid()}&resourceScope={new string('x', 1025)}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("resourceScope", problem.Errors.Keys);
    }

    [Fact]
    public async Task Repeated_scope_parameters_return_validation_problem()
    {
        var response = await client.GetAsync($"{Path}?roleId={Guid.NewGuid()}&permissionId={Guid.NewGuid()}&resourceScope=a&resourceScope=b");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("resourceScope", problem.Errors.Keys);
    }

    [Theory]
    [InlineData("role")]
    [InlineData("deleted-role")]
    [InlineData("permission")]
    [InlineData("resource")]
    [InlineData("deleted-resource")]
    [InlineData("action")]
    public async Task Missing_or_deleted_parent_returns_not_found(string missing)
    {
        var role = new Role
        {
            Name = "reader"
        };
        var resource = new Resource
        {
            Name = "documents",
            FriendlyId = "documents"
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read",
            Description = "read"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        var entry = new RolePermission
        {
            RoleId = role.Id,
            PermissionId = permission.Id
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            if (missing != "role")
                db.Roles.Add(role);
            if (missing != "resource")
                db.Resources.Add(resource);
            if (missing != "action")
                db.Actions.Add(action);
            if (missing != "permission")
                db.Permissions.Add(permission);
            db.RolePermissions.Add(entry);
            await db.SaveChangesAsync();
        }

        if (missing is "deleted-role" or "deleted-resource")
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            if (missing == "deleted-role")
                db.Remove(await db.Roles.SingleAsync());
            else
                db.Remove(await db.Resources.SingleAsync());
            await db.SaveChangesAsync();
        }

        var response = await client.GetAsync($"{Path}?roleId={role.Id}&permissionId={permission.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        if (missing is "deleted-role" or "deleted-resource")
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            if (missing == "deleted-role")
            {
                Assert.NotNull((await db.Roles.IgnoreQueryFilters().SingleAsync()).DeletedAt);
                Assert.Empty(await db.Roles.ToListAsync());
            }
            else
            {
                Assert.NotNull((await db.Resources.IgnoreQueryFilters().SingleAsync()).DeletedAt);
                Assert.Empty(await db.Resources.ToListAsync());
            }

            Assert.True(await db.RolePermissions.AnyAsync());
        }
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class TestApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>((sp, options) => options.UseInMemoryDatabase(databaseName).AddInterceptors(sp.GetRequiredService<AuditableInterceptor>()));
            });
        }
    }
}

public sealed class RolePermissionCreateRouteTests : IDisposable
{
    private const string Path = "/api/v1/role-permissions";
    private readonly TestApplication factory = new();
    private readonly HttpClient client;
    public RolePermissionCreateRouteTests() => client = factory.CreateClient();
    [Fact]
    public async Task Create_returns_response_location_and_audited_persisted_values()
    {
        var (role, permission) = await Seed();
        var before = DateTimeOffset.UtcNow;
        var response = await Post(role.Id, permission.Id, PolicyEffect.Deny, "  Scope/A  ");
        var after = DateTimeOffset.UtcNow;
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, json.RootElement.GetProperty("effect").GetInt32());
        var created = Assert.IsType<RolePermissionCreateResponse>(await response.Content.ReadFromJsonAsync<RolePermissionCreateResponse>());
        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal($"{Path}/{created.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal(role.Id, created.RoleId);
        Assert.Equal(permission.Id, created.PermissionId);
        Assert.Equal(PolicyEffect.Deny, created.Effect);
        Assert.Equal("  Scope/A  ", created.ResourceScope);
        Assert.InRange(created.CreatedAt, before, after);
        Assert.Equal(created.CreatedAt, created.UpdatedAt);
        using var scope = factory.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().RolePermissions.SingleAsync();
        Assert.Equal(created.Id, stored.Id);
        Assert.Equal(created.ResourceScope, stored.ResourceScope);
        Assert.Equal(created.CreatedAt, stored.CreatedAt);
        Assert.Equal(created.UpdatedAt, stored.UpdatedAt);
    }

    [Fact]
    public async Task Scopes_are_exact_and_null_and_empty_are_distinct()
    {
        var (role, permission) = await Seed();
        foreach (var value in new string?[]
        {
            null,
            "",
            "Scope",
            "scope",
            " Scope ",
            new string ('x', 1024)
        }

        )
        {
            var response = await Post(role.Id, permission.Id, PolicyEffect.Allow, value);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var created = Assert.IsType<RolePermissionCreateResponse>(await response.Content.ReadFromJsonAsync<RolePermissionCreateResponse>());
            Assert.Equal(value, created.ResourceScope);
        }

        using var scope = factory.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().RolePermissions.ToListAsync();
        Assert.Equal(6, stored.Count);
        Assert.Contains(stored, item => item.ResourceScope is null);
        Assert.Contains(stored, item => item.ResourceScope == "");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Scope")]
    public async Task Duplicate_scope_conflicts_even_with_a_different_effect(string? value)
    {
        var (role, permission) = await Seed();
        Assert.Equal(HttpStatusCode.Created, (await Post(role.Id, permission.Id, PolicyEffect.Allow, value)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(role.Id, permission.Id, PolicyEffect.Deny, value)).StatusCode);
    }

    [Fact]
    public async Task Omitted_scope_is_null_and_duplicates_explicit_null()
    {
        var (role, permission) = await Seed();
        var response = await client.PostAsJsonAsync(Path, new { RoleId = role.Id, PermissionId = permission.Id, Effect = 0 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Null((await response.Content.ReadFromJsonAsync<RolePermissionCreateResponse>())!.ResourceScope);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(role.Id, permission.Id, PolicyEffect.Deny, null)).StatusCode);
    }

    [Theory]
    [InlineData("role")]
    [InlineData("permission")]
    [InlineData("effect-null")]
    [InlineData("effect-undefined")]
    [InlineData("scope")]
    public async Task Invalid_input_returns_validation_problem(string field)
    {
        var (role, permission) = await Seed();
        var response = await client.PostAsJsonAsync(Path, new { RoleId = field == "role" ? Guid.Empty : role.Id, PermissionId = field == "permission" ? Guid.Empty : permission.Id, Effect = field == "effect-null" ? (int?)null : field == "effect-undefined" ? 99 : 0, ResourceScope = field == "scope" ? new string('x', 1025) : null });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        var key = field switch
        {
            "role" => "RoleId",
            "permission" => "PermissionId",
            "scope" => "ResourceScope",
            _ => "Effect"
        };
        Assert.Contains(key, problem!.Errors.Keys);
    }

    [Fact]
    public async Task Omitted_effect_is_invalid_not_default_allow()
    {
        var (role, permission) = await Seed();
        var response = await client.PostAsJsonAsync(Path, new { RoleId = role.Id, PermissionId = permission.Id });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Effect", (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Keys);
    }

    [Theory]
    [InlineData("role-missing")]
    [InlineData("role-deleted")]
    [InlineData("permission-missing")]
    [InlineData("resource-missing")]
    [InlineData("resource-deleted")]
    [InlineData("action-missing")]
    public async Task Missing_or_deleted_parent_returns_not_found(string missing)
    {
        var (role, permission) = await Seed(missing);
        var response = await Post(role.Id, permission.Id, PolicyEffect.Allow, null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().RolePermissions.ToListAsync());
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation)]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation)]
    public async Task Database_unique_and_foreign_key_conflicts_map_to_conflict(string sqlState)
    {
        var (role, permission) = await Seed();
        factory.Failure.Exception = new DbUpdateException("failure", new PostgresException("failure", "ERROR", "ERROR", sqlState));
        Assert.Equal(HttpStatusCode.Conflict, (await Post(role.Id, permission.Id, PolicyEffect.Allow, null)).StatusCode);
    }

    [Fact]
    public async Task Unrelated_database_error_is_not_hidden()
    {
        var (role, permission) = await Seed();
        factory.Failure.Exception = new DbUpdateException("unrelated", new InvalidOperationException("unrelated"));
        var response = await Post(role.Id, permission.Id, PolicyEffect.Allow, null);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().RolePermissions.ToListAsync());
    }

    private Task<HttpResponseMessage> Post(Guid roleId, Guid permissionId, PolicyEffect effect, string? resourceScope) => client.PostAsJsonAsync(Path, new { RoleId = roleId, PermissionId = permissionId, Effect = effect, ResourceScope = resourceScope });
    private async Task<(Role role, Permission permission)> Seed(string? missing = null)
    {
        var role = new Role
        {
            Name = "role",
            DeletedAt = missing == "role-deleted" ? DateTimeOffset.UtcNow : null
        };
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource",
            DeletedAt = missing == "resource-deleted" ? DateTimeOffset.UtcNow : null
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "action",
            Description = "description"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        if (missing != "role-missing")
            db.Roles.Add(role);
        if (missing != "resource-missing")
            db.Resources.Add(resource);
        if (missing != "action-missing")
            db.Actions.Add(action);
        if (missing != "permission-missing")
            db.Permissions.Add(permission);
        await db.SaveChangesAsync();
        return (role, permission);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class FailureInterceptor : SaveChangesInterceptor
    {
        public Exception? Exception { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Exception is not null && eventData.Context!.ChangeTracker.Entries<RolePermission>().Any(e => e.State == EntityState.Added))
                throw Exception;
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class TestApplication : WebApplicationFactory<Program>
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
                services.AddDbContext<AuthGraphDbContext>((sp, options) => options.UseInMemoryDatabase(databaseName).AddInterceptors(sp.GetRequiredService<AuditableInterceptor>(), Failure));
            });
        }
    }
}

public sealed class RolePermissionByIdGetRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/role-permissions";
    private readonly TestApplication factory = new();
    private readonly HttpClient client;
    public RolePermissionByIdGetRouteTests() => client = factory.CreateClient();
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  Project/AbC  ")]
    public async Task Get_returns_exact_assignment_and_numeric_effect(string? resourceScope)
    {
        var assignment = await SeedAsync(resourceScope: resourceScope);
        var response = await client.GetAsync($"{BasePath}/{assignment.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<RolePermissionByIdResponse>();
        Assert.NotNull(body);
        Assert.Equal(assignment.Id, body.Id);
        Assert.Equal(assignment.RoleId, body.RoleId);
        Assert.Equal(assignment.PermissionId, body.PermissionId);
        Assert.Equal(PolicyEffect.Deny, body.Effect);
        Assert.Equal(resourceScope, body.ResourceScope);
        Assert.Equal(assignment.CreatedAt, body.CreatedAt);
        Assert.Equal(assignment.UpdatedAt, body.UpdatedAt);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Number, json.RootElement.GetProperty("effect").ValueKind);
        Assert.Equal((int)PolicyEffect.Deny, json.RootElement.GetProperty("effect").GetInt32());
        Assert.Equal(resourceScope is null ? JsonValueKind.Null : JsonValueKind.String, json.RootElement.GetProperty("resourceScope").ValueKind);
    }

    [Theory]
    [InlineData("role")]
    [InlineData("permission")]
    [InlineData("resource")]
    [InlineData("action")]
    [InlineData("deleted-role")]
    [InlineData("deleted-resource")]
    public async Task Get_returns_not_found_when_a_required_parent_is_missing_or_deleted(string missing)
    {
        var assignment = await SeedAsync(missing);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{assignment.Id}")).StatusCode);
    }

    [Fact]
    public async Task Get_returns_not_found_for_missing_assignment()
    {
        await SeedAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Get_returns_not_found_for_non_guid_path()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/not-a-guid")).StatusCode);
    }

    private async Task<RolePermission> SeedAsync(string? missing = null, string? resourceScope = null)
    {
        var role = new Role
        {
            Name = "role"
        };
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource"
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read",
            Description = "read"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        var assignment = new RolePermission
        {
            RoleId = role.Id,
            PermissionId = permission.Id,
            Effect = PolicyEffect.Deny,
            ResourceScope = resourceScope
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            if (missing != "role")
                db.Roles.Add(role);
            if (missing != "resource")
                db.Resources.Add(resource);
            if (missing != "action")
                db.Actions.Add(action);
            if (missing != "permission")
                db.Permissions.Add(permission);
            db.RolePermissions.Add(assignment);
            await db.SaveChangesAsync();
        }

        // Separate context avoids cascading to tracked dependents during soft deletion.
        if (missing is "deleted-role" or "deleted-resource")
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            if (missing == "deleted-role")
                db.Roles.Remove(await db.Roles.SingleAsync(x => x.Id == role.Id));
            else
                db.Resources.Remove(await db.Resources.SingleAsync(x => x.Id == resource.Id));
            await db.SaveChangesAsync();
        }

        return assignment;
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class TestApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>((sp, options) => options.UseInMemoryDatabase(databaseName).AddInterceptors(sp.GetRequiredService<AuditableInterceptor>()));
            });
        }
    }
}

public sealed class RolePermissionByIdPatchRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/role-permissions";
    private readonly TestApplication factory = new();
    private readonly HttpClient client;
    public RolePermissionByIdPatchRouteTests() => client = factory.CreateClient();
    [Fact]
    public async Task Patch_updates_only_effect_and_preserves_created_at()
    {
        var original = await SeedAsync();
        await Task.Delay(25);
        var response = await client.PatchAsJsonAsync($"{BasePath}/{original.Id}", new { Effect = PolicyEffect.Deny, Id = Guid.NewGuid(), RoleId = Guid.NewGuid(), PermissionId = Guid.NewGuid(), ResourceScope = "changed", CreatedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch, DeletedAt = DateTimeOffset.UtcNow });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = Assert.IsType<RolePermissionByIdPatchResponse>(await response.Content.ReadFromJsonAsync<RolePermissionByIdPatchResponse>());
        Assert.Equal(original.Id, body.Id);
        Assert.Equal(original.RoleId, body.RoleId);
        Assert.Equal(original.PermissionId, body.PermissionId);
        Assert.Equal(PolicyEffect.Deny, body.Effect);
        Assert.Equal(original.ResourceScope, body.ResourceScope);
        Assert.Equal(original.CreatedAt, body.CreatedAt);
        Assert.True(body.UpdatedAt > original.UpdatedAt);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)PolicyEffect.Deny, json.RootElement.GetProperty("effect").GetInt32());
        var stored = await GetStoredAsync(original.Id);
        Assert.Equal(body.Effect, stored.Effect);
        Assert.Equal(original.RoleId, stored.RoleId);
        Assert.Equal(original.PermissionId, stored.PermissionId);
        Assert.Equal(original.ResourceScope, stored.ResourceScope);
        Assert.Equal(original.CreatedAt, stored.CreatedAt);
        Assert.Equal(body.UpdatedAt, stored.UpdatedAt);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"effect\":null}")]
    [InlineData("{\"effect\":999}")]
    [InlineData("{\"effect\":-1}")]
    public async Task Invalid_effect_returns_validation_problem_without_changes(string payload)
    {
        var original = await SeedAsync();
        using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
        var response = await client.PatchAsync($"{BasePath}/{original.Id}", content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("Effect", problem.Errors.Keys);
        var stored = await GetStoredAsync(original.Id);
        Assert.Equal(original.Effect, stored.Effect);
        Assert.Equal(original.CreatedAt, stored.CreatedAt);
        Assert.Equal(original.UpdatedAt, stored.UpdatedAt);
        Assert.Equal(original.ResourceScope, stored.ResourceScope);
    }

    [Fact]
    public async Task Missing_role_permission_returns_not_found()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"{BasePath}/{Guid.NewGuid()}", new { Effect = PolicyEffect.Deny })).StatusCode);
    }

    [Theory]
    [InlineData("missing-role")]
    [InlineData("deleted-role")]
    [InlineData("missing-permission")]
    [InlineData("missing-resource")]
    [InlineData("deleted-resource")]
    [InlineData("missing-action")]
    public async Task Missing_or_deleted_parent_returns_not_found_without_changes(string missing)
    {
        var original = await SeedAsync(missing);
        var response = await client.PatchAsJsonAsync($"{BasePath}/{original.Id}", new { Effect = PolicyEffect.Deny });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var stored = await GetStoredAsync(original.Id);
        Assert.Equal(original.Effect, stored.Effect);
        Assert.Equal(original.UpdatedAt, stored.UpdatedAt);
    }

    private async Task<RolePermission> SeedAsync(string? missing = null)
    {
        var role = new Role
        {
            Name = "role",
            DeletedAt = missing == "deleted-role" ? DateTimeOffset.UtcNow : null
        };
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource",
            DeletedAt = missing == "deleted-resource" ? DateTimeOffset.UtcNow : null
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read",
            Description = "read"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        var rolePermission = new RolePermission
        {
            RoleId = role.Id,
            PermissionId = permission.Id,
            Effect = PolicyEffect.Allow,
            ResourceScope = "scope"
        };
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        if (missing != "missing-role")
            db.Roles.Add(role);
        if (missing != "missing-resource")
            db.Resources.Add(resource);
        if (missing != "missing-action")
            db.Actions.Add(action);
        if (missing != "missing-permission")
            db.Permissions.Add(permission);
        db.RolePermissions.Add(rolePermission);
        await db.SaveChangesAsync();
        return rolePermission;
    }

    private async Task<RolePermission> GetStoredAsync(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        return await db.RolePermissions.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class TestApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>((sp, options) => options.UseInMemoryDatabase(databaseName).AddInterceptors(sp.GetRequiredService<AuditableInterceptor>()));
            });
        }
    }
}

public sealed class RolePermissionByKeyPatchRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/role-permissions/by-key";
    private readonly TestApplication factory = new();
    private readonly HttpClient client;
    public RolePermissionByKeyPatchRouteTests() => client = factory.CreateClient();
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Team")]
    [InlineData("team")]
    [InlineData(" Team ")]
    [InlineData("Team/Child")]
    public async Task Patch_matches_exact_scope_and_preserves_other_rows_and_created_timestamp(string? target)
    {
        var role = new Role
        {
            Name = "role"
        };
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource"
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        var rows = new[]
        {
            null,
            "",
            "Team",
            "team",
            " Team ",
            "Team/Child"
        }.Select(value => new RolePermission { RoleId = role.Id, PermissionId = permission.Id, ResourceScope = value, Effect = PolicyEffect.Allow }).ToArray();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.AddRange(role, resource, action, permission);
            db.RolePermissions.AddRange(rows);
            await db.SaveChangesAsync();
        }

        var selected = rows.Single(x => x.ResourceScope == target);
        var createdAt = selected.CreatedAt;
        var updatedAt = selected.UpdatedAt;
        var query = $"?roleId={role.Id}&permissionId={permission.Id}" + (target is null ? "" : $"&resourceScope={Uri.EscapeDataString(target)}");
        var before = DateTimeOffset.UtcNow;
        var response = await client.PatchAsJsonAsync(BasePath + query, new { Effect = PolicyEffect.Deny, Id = Guid.NewGuid(), RoleId = Guid.NewGuid(), PermissionId = Guid.NewGuid(), ResourceScope = "injected", CreatedAt = DateTimeOffset.MinValue, UpdatedAt = DateTimeOffset.MinValue, DeletedAt = DateTimeOffset.UtcNow });
        var after = DateTimeOffset.UtcNow;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = Assert.IsType<RolePermissionByKeyPatchResponse>(await response.Content.ReadFromJsonAsync<RolePermissionByKeyPatchResponse>());
        Assert.Equal(selected.Id, body.Id);
        Assert.Equal(role.Id, body.RoleId);
        Assert.Equal(permission.Id, body.PermissionId);
        Assert.Equal(target, body.ResourceScope);
        Assert.Equal(PolicyEffect.Deny, body.Effect);
        Assert.Equal(createdAt, body.CreatedAt);
        Assert.True(body.UpdatedAt >= before && body.UpdatedAt <= after);
        Assert.True(body.UpdatedAt > updatedAt);
        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await verifyDb.RolePermissions.AsNoTracking().ToListAsync();
        Assert.Equal(6, stored.Count);
        foreach (var row in stored)
        {
            var original = rows.Single(x => x.Id == row.Id);
            Assert.Equal(original.RoleId, row.RoleId);
            Assert.Equal(original.PermissionId, row.PermissionId);
            Assert.Equal(original.ResourceScope, row.ResourceScope);
            Assert.Equal(original.CreatedAt, row.CreatedAt);
            Assert.Equal(row.Id == selected.Id ? PolicyEffect.Deny : PolicyEffect.Allow, row.Effect);
            Assert.Equal(row.Id == selected.Id ? body.UpdatedAt : original.UpdatedAt, row.UpdatedAt);
        }
    }

    [Theory]
    [InlineData("missing-role")]
    [InlineData("empty-role")]
    [InlineData("zero-role")]
    [InlineData("malformed-role")]
    [InlineData("missing-permission")]
    [InlineData("empty-permission")]
    [InlineData("zero-permission")]
    [InlineData("malformed-permission")]
    [InlineData("long-scope")]
    public async Task Invalid_query_returns_validation_problem(string scenario)
    {
        var role = Guid.NewGuid().ToString();
        var permission = Guid.NewGuid().ToString();
        var rolePart = scenario == "missing-role" ? "" : $"roleId={scenario switch { "empty-role" => "", "zero-role" => Guid.Empty.ToString(), "malformed-role" => "oops", _ => role }}&";
        var permissionPart = scenario == "missing-permission" ? "" : $"permissionId={scenario switch { "empty-permission" => "", "zero-permission" => Guid.Empty.ToString(), "malformed-permission" => "oops", _ => permission }}";
        var scopePart = scenario == "long-scope" ? "&resourceScope=" + new string((char)120, 1025) : "";
        var response = await client.PatchAsJsonAsync(BasePath + "?" + rolePart + permissionPart + scopePart, new { Effect = PolicyEffect.Deny });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains(scenario.Contains("role") ? "roleId" : scenario.Contains("permission") ? "permissionId" : "resourceScope", problem.Errors.Keys);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"effect\":null}")]
    [InlineData("{\"effect\":99}")]
    [InlineData("{\"effect\":-1}")]
    public async Task Invalid_effect_returns_validation_problem(string json)
    {
        var response = await client.PatchAsync($"{BasePath}?roleId={Guid.NewGuid()}&permissionId={Guid.NewGuid()}", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("Effect", problem.Errors.Keys);
    }

    [Fact]
    public async Task Repeated_scope_parameters_return_validation_problem()
    {
        var response = await client.PatchAsJsonAsync($"{BasePath}?roleId={Guid.NewGuid()}&permissionId={Guid.NewGuid()}&resourceScope=a&resourceScope=b", new { Effect = PolicyEffect.Deny });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("resourceScope", problem.Errors.Keys);
    }

    [Theory]
    [InlineData("missing-row")]
    [InlineData("wrong-case")]
    [InlineData("missing-role")]
    [InlineData("deleted-role")]
    [InlineData("missing-permission")]
    [InlineData("missing-resource")]
    [InlineData("deleted-resource")]
    [InlineData("missing-action")]
    public async Task Missing_row_or_parent_returns_not_found_without_updating(string scenario)
    {
        var role = new Role
        {
            Name = "role",
            DeletedAt = scenario == "deleted-role" ? DateTimeOffset.UtcNow : null
        };
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource",
            DeletedAt = scenario == "deleted-resource" ? DateTimeOffset.UtcNow : null
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        var row = new RolePermission
        {
            RoleId = role.Id,
            PermissionId = permission.Id,
            ResourceScope = "Team",
            Effect = PolicyEffect.Allow
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            if (scenario != "missing-role")
                db.Roles.Add(role);
            if (scenario != "missing-resource")
                db.Resources.Add(resource);
            if (scenario != "missing-action")
                db.Actions.Add(action);
            if (scenario != "missing-permission")
                db.Permissions.Add(permission);
            if (scenario != "missing-row")
                db.RolePermissions.Add(row);
            await db.SaveChangesAsync();
        }

        var requestedScope = scenario == "wrong-case" ? "team" : "Team";
        var response = await client.PatchAsJsonAsync($"{BasePath}?roleId={role.Id}&permissionId={permission.Id}&resourceScope={requestedScope}", new { Effect = PolicyEffect.Deny });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await verifyDb.RolePermissions.AsNoTracking().SingleOrDefaultAsync();
        if (scenario == "missing-row")
            Assert.Null(stored);
        else
        {
            Assert.NotNull(stored);
            Assert.Equal(PolicyEffect.Allow, stored.Effect);
            Assert.Equal(row.UpdatedAt, stored.UpdatedAt);
        }
    }

    [Fact]
    public async Task Repeating_the_existing_effect_leaves_audit_timestamp_unchanged()
    {
        var role = new Role
        {
            Name = "role"
        };
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource"
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        var row = new RolePermission
        {
            RoleId = role.Id,
            PermissionId = permission.Id,
            Effect = PolicyEffect.Allow
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.AddRange(role, resource, action, permission, row);
            await db.SaveChangesAsync();
        }

        var response = await client.PatchAsJsonAsync($"{BasePath}?roleId={role.Id}&permissionId={permission.Id}", new { Effect = PolicyEffect.Allow });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = Assert.IsType<RolePermissionByKeyPatchResponse>(await response.Content.ReadFromJsonAsync<RolePermissionByKeyPatchResponse>());
        Assert.Equal(PolicyEffect.Allow, body.Effect);
        Assert.Equal(row.CreatedAt, body.CreatedAt);
        Assert.Equal(row.UpdatedAt, body.UpdatedAt);
    }

    [Fact]
    public async Task Scope_at_length_limit_is_accepted()
    {
        var role = new Role
        {
            Name = "role"
        };
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource"
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        var row = new RolePermission
        {
            RoleId = role.Id,
            PermissionId = permission.Id,
            ResourceScope = new string((char)120, 1024),
            Effect = PolicyEffect.Allow
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.AddRange(role, resource, action, permission, row);
            await db.SaveChangesAsync();
        }

        var response = await client.PatchAsJsonAsync($"{BasePath}?roleId={role.Id}&permissionId={permission.Id}&resourceScope={row.ResourceScope}", new { Effect = PolicyEffect.Deny });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class TestApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>((sp, options) => options.UseInMemoryDatabase(databaseName).AddInterceptors(sp.GetRequiredService<AuditableInterceptor>()));
            });
        }
    }
}

public sealed class RolePermissionByIdDeleteRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/role-permissions";
    private readonly TestApplication factory = new();
    private readonly HttpClient client;
    public RolePermissionByIdDeleteRouteTests() => client = factory.CreateClient();
    [Fact]
    public async Task Delete_removes_only_the_role_permission_and_repeat_returns_not_found()
    {
        var ids = await SeedAsync();
        var response = await client.DeleteAsync($"{BasePath}/{ids.RolePermissionId}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{ids.RolePermissionId}")).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.False(await db.RolePermissions.AnyAsync(x => x.Id == ids.RolePermissionId));
        Assert.True(await db.Roles.AnyAsync(x => x.Id == ids.RoleId));
        Assert.True(await db.Permissions.AnyAsync(x => x.Id == ids.PermissionId));
        Assert.True(await db.Resources.AnyAsync(x => x.Id == ids.ResourceId));
        Assert.True(await db.Actions.AnyAsync(x => x.Id == ids.ActionId));
    }

    [Fact]
    public async Task Delete_missing_id_returns_not_found()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{Guid.NewGuid()}")).StatusCode);
    }

    [Theory]
    [InlineData("missing-role")]
    [InlineData("deleted-role")]
    [InlineData("missing-permission")]
    [InlineData("missing-resource")]
    [InlineData("deleted-resource")]
    [InlineData("missing-action")]
    public async Task Delete_with_inaccessible_parent_leaves_role_permission_untouched(string missing)
    {
        var ids = await SeedAsync(missing);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{ids.RolePermissionId}")).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.True(await db.RolePermissions.AnyAsync(x => x.Id == ids.RolePermissionId));
    }

    [Fact]
    public async Task Delete_maps_foreign_key_violation_to_conflict()
    {
        var ids = await SeedAsync();
        factory.Failure.Exception = new DbUpdateException("failed", new PostgresException("fk", "ERROR", "ERROR", PostgresErrorCodes.ForeignKeyViolation));
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{BasePath}/{ids.RolePermissionId}")).StatusCode);
        await AssertRolePermissionExists(ids.RolePermissionId);
    }

    [Fact]
    public async Task Delete_does_not_hide_unrelated_database_errors()
    {
        var ids = await SeedAsync();
        factory.Failure.Exception = new DbUpdateException("unrelated", new PostgresException("unique", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation));
        var response = await client.DeleteAsync($"{BasePath}/{ids.RolePermissionId}");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await AssertRolePermissionExists(ids.RolePermissionId);
    }

    private async Task AssertRolePermissionExists(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.True(await db.RolePermissions.AnyAsync(x => x.Id == id));
    }

    private async Task<Ids> SeedAsync(string? missing = null)
    {
        var role = new Role
        {
            Name = "role",
            DeletedAt = missing == "deleted-role" ? DateTimeOffset.UtcNow : null
        };
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource",
            DeletedAt = missing == "deleted-resource" ? DateTimeOffset.UtcNow : null
        };
        var action = new AuthGraph.Models.Action
        {
            Name = "read",
            Description = "read"
        };
        var permission = new Permission
        {
            ResourceId = resource.Id,
            ActionId = action.Id
        };
        var rolePermission = new RolePermission
        {
            RoleId = role.Id,
            PermissionId = permission.Id
        };
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        if (missing != "missing-role")
            db.Roles.Add(role);
        if (missing != "missing-resource")
            db.Resources.Add(resource);
        if (missing != "missing-action")
            db.Actions.Add(action);
        if (missing != "missing-permission")
            db.Permissions.Add(permission);
        db.RolePermissions.Add(rolePermission);
        await db.SaveChangesAsync();
        return new(rolePermission.Id, role.Id, permission.Id, resource.Id, action.Id);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed record Ids(Guid RolePermissionId, Guid RoleId, Guid PermissionId, Guid ResourceId, Guid ActionId);
    private sealed class FailureInterceptor : SaveChangesInterceptor
    {
        public Exception? Exception { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Exception is not null && eventData.Context!.ChangeTracker.Entries<RolePermission>().Any(x => x.State == EntityState.Deleted))
                throw Exception;
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class TestApplication : WebApplicationFactory<Program>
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
                services.AddDbContext<AuthGraphDbContext>((sp, options) => options.UseInMemoryDatabase(databaseName).AddInterceptors(sp.GetRequiredService<AuditableInterceptor>(), Failure));
            });
        }
    }
}
