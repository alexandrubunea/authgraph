using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AuthGraph.Endpoints.V1;
using AuthGraph.Enums;
using AuthGraph.Infrastructure;
using AuthGraph.Infrastructure.Interceptors;
using AuthGraph.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AuthGraph.Tests;

public sealed class ResourceByFriendlyIdPatchRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/resources/by-friendly-id";
    private readonly ResourcePatchApplication factory = new();
    private readonly HttpClient client;

    public ResourceByFriendlyIdPatchRouteTests() => client = factory.CreateClient();

    [Fact]
    public async Task Patch_updates_only_requested_fields_and_returns_explicit_response()
    {
        var owner = Guid.NewGuid();
        var resource = new Resource { FriendlyId = "target", Name = "original", ResourceType = ResourceType.Service, OwnerIdentityId = owner };
        var before = await SeedAsync(resource);

        var response = await client.PatchAsJsonAsync($"{BasePath}/target", new
        {
            Name = "  updated  ",
            ResourceType = ResourceType.Document,
            Id = Guid.NewGuid(),
            FriendlyId = "replacement",
            OwnerIdentityId = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UnixEpoch,
            UpdatedAt = DateTimeOffset.UnixEpoch,
            DeletedAt = DateTimeOffset.UtcNow
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(3, body.RootElement.EnumerateObject().Count());
        Assert.Equal(resource.Id, body.RootElement.GetProperty("id").GetGuid());
        Assert.Equal("updated", body.RootElement.GetProperty("name").GetString());
        Assert.Equal((int)ResourceType.Document, body.RootElement.GetProperty("resourceType").GetInt32());

        var stored = await GetStoredAsync(resource.Id);
        Assert.Equal("target", stored.FriendlyId);
        Assert.Equal("updated", stored.Name);
        Assert.Equal(ResourceType.Document, stored.ResourceType);
        Assert.Equal(owner, stored.OwnerIdentityId);
        Assert.Equal(before.CreatedAt, stored.CreatedAt);
        Assert.True(stored.UpdatedAt >= before.UpdatedAt);
        Assert.Null(stored.DeletedAt);
    }

    [Fact]
    public async Task Patch_accepts_individual_fields_without_resetting_the_other()
    {
        var resource = new Resource { FriendlyId = "single", Name = "original", ResourceType = ResourceType.Service };
        await SeedAsync(resource);

        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync($"{BasePath}/single", new { Name = " changed " })).StatusCode);
        var afterName = await GetStoredAsync(resource.Id);
        Assert.Equal("changed", afterName.Name);
        Assert.Equal(ResourceType.Service, afterName.ResourceType);

        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync($"{BasePath}/single", new { ResourceType = ResourceType.Project })).StatusCode);
        var afterType = await GetStoredAsync(resource.Id);
        Assert.Equal("changed", afterType.Name);
        Assert.Equal(ResourceType.Project, afterType.ResourceType);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"friendlyId\":\"different\"}")]
    [InlineData("{\"name\":null}")]
    [InlineData("{\"name\":\"\"}")]
    [InlineData("{\"name\":\"   \"}")]
    [InlineData("{\"resourceType\":null}")]
    [InlineData("{\"resourceType\":0}")]
    [InlineData("{\"resourceType\":99}")]
    [InlineData("{\"resourceType\":-1}")]
    [InlineData("{\"name\":\"valid\",\"resourceType\":0}")]
    [InlineData("{\"name\":\"valid\",\"resourceType\":99}")]
    [InlineData("{\"name\":123}")]
    [InlineData("{")]
    public async Task Patch_rejects_invalid_payloads_without_modifying_resource(string json)
    {
        var resource = new Resource { FriendlyId = "invalid", Name = "original", ResourceType = ResourceType.Service };
        await SeedAsync(resource);

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        var response = await client.PatchAsync($"{BasePath}/invalid", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var stored = await GetStoredAsync(resource.Id);
        Assert.Equal("original", stored.Name);
        Assert.Equal(ResourceType.Service, stored.ResourceType);
    }

    [Fact]
    public async Task Patch_enforces_normalized_name_length_limit()
    {
        var resource = new Resource { FriendlyId = "length", Name = "original" };
        await SeedAsync(resource);

        var invalid = await client.PatchAsJsonAsync($"{BasePath}/length", new { Name = new string('x', 257) });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("Name", problem!.Errors.Keys);
        Assert.Equal("original", (await GetStoredAsync(resource.Id)).Name);

        var valid = await client.PatchAsJsonAsync($"{BasePath}/length", new { Name = $" {new string('x', 256)} " });
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        Assert.Equal(new string('x', 256), (await GetStoredAsync(resource.Id)).Name);
    }

    [Fact]
    public async Task Patch_looks_up_exact_active_friendly_id_only()
    {
        var deleted = new Resource { FriendlyId = "same", Name = "deleted", DeletedAt = DateTimeOffset.UtcNow };
        var active = new Resource { FriendlyId = "same", Name = "active" };
        await SeedAsync(deleted, active);
        var deletedOnly = new Resource { FriendlyId = "deleted-only", Name = "deleted", DeletedAt = DateTimeOffset.UtcNow };
        await SeedAsync(deletedOnly);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"{BasePath}/missing", new { Name = "new" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"{BasePath}/deleted-only", new { Name = "new" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"{BasePath}/SAME", new { Name = "new" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"{BasePath}/{active.Id}", new { Name = "new" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync($"{BasePath}/same", new { Name = "new" })).StatusCode);
        Assert.Equal("new", (await GetStoredAsync(active.Id)).Name);
        Assert.Equal("deleted", (await GetStoredAsync(deleted.Id)).Name);
    }

    private async Task<Resource> SeedAsync(params Resource[] resources)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Resources.AddRange(resources);
        await db.SaveChangesAsync();
        return resources[0];
    }

    private async Task<Resource> GetStoredAsync(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        return await db.Resources.IgnoreQueryFilters().AsNoTracking().SingleAsync(resource => resource.Id == id);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class ResourcePatchApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>((sp, options) =>
                    options.UseInMemoryDatabase(databaseName).AddInterceptors(sp.GetRequiredService<AuditableInterceptor>()));
            });
        }
    }
}

public sealed class ResourceByFriendlyIdGetRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/resources/by-friendly-id";
    private readonly ResourceApplication factory = new();
    private readonly HttpClient client;

    public ResourceByFriendlyIdGetRouteTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Get_returns_active_resource_matching_friendly_id()
    {
        var resource = new Resource
        {
            FriendlyId = "project-alpha",
            Name = "Project Alpha",
            ResourceType = ResourceType.Project,
            OwnerIdentityId = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.Parse("2025-01-01T00:00:00Z"),
            UpdatedAt = DateTimeOffset.Parse("2025-02-01T00:00:00Z")
        };
        await SeedAsync(resource, new Resource
        {
            FriendlyId = resource.FriendlyId,
            Name = "Deleted predecessor",
            DeletedAt = DateTimeOffset.UtcNow
        });

        var response = await client.GetAsync($"{BasePath}/{resource.FriendlyId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = Assert.IsType<ResourceByFriendlyIdResponse>(
            await response.Content.ReadFromJsonAsync<ResourceByFriendlyIdResponse>());
        Assert.Equal(new ResourceByFriendlyIdResponse(
            resource.Id, resource.OwnerIdentityId, resource.FriendlyId, resource.Name,
            resource.ResourceType, resource.CreatedAt, resource.UpdatedAt), body);
    }

    [Fact]
    public async Task Get_missing_friendly_id_does_not_match_resource_guid()
    {
        var resource = new Resource { FriendlyId = "other", Name = "Other" };
        await SeedAsync(resource);

        var response = await client.GetAsync($"{BasePath}/{resource.Id}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_does_not_return_soft_deleted_resource()
    {
        var resource = new Resource
        {
            FriendlyId = "deleted",
            Name = "Deleted",
            DeletedAt = DateTimeOffset.UtcNow
        };
        await SeedAsync(resource);

        var response = await client.GetAsync($"{BasePath}/{resource.FriendlyId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await db.Resources.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(resource.DeletedAt, stored.DeletedAt);
    }

    private async Task SeedAsync(params Resource[] resources)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Resources.AddRange(resources);
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class ResourceApplication : WebApplicationFactory<Program>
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

public sealed class ResourceByIdPatchRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/resources";
    private readonly ResourcePatchApplication factory = new();
    private readonly HttpClient client;

    public ResourceByIdPatchRouteTests() => client = factory.CreateClient();

    [Fact]
    public async Task Patch_updates_only_allowed_fields_and_returns_explicit_response()
    {
        var resource = await SeedAsync();
        var fakeId = Guid.NewGuid();
        var response = await client.PatchAsJsonAsync($"{BasePath}/{resource.Id}", new
        {
            Name = "  new name  ",
            ResourceType = ResourceType.Document,
            Id = fakeId,
            OwnerIdentityId = fakeId,
            FriendlyId = "changed",
            CreatedAt = DateTimeOffset.UnixEpoch,
            UpdatedAt = DateTimeOffset.UnixEpoch,
            DeletedAt = DateTimeOffset.UtcNow
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var body = json.RootElement;
        Assert.Equal(3, body.EnumerateObject().Count());
        Assert.Equal(resource.Id, body.GetProperty("id").GetGuid());
        Assert.Equal("new name", body.GetProperty("name").GetString());
        Assert.Equal((int)ResourceType.Document, body.GetProperty("resourceType").GetInt32());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await db.Resources.SingleAsync();
        Assert.Equal(resource.Id, stored.Id);
        Assert.Equal(resource.OwnerIdentityId, stored.OwnerIdentityId);
        Assert.Equal(resource.FriendlyId, stored.FriendlyId);
        Assert.Equal(resource.CreatedAt, stored.CreatedAt);
        Assert.True(stored.UpdatedAt >= resource.UpdatedAt);
        Assert.NotEqual(DateTimeOffset.UnixEpoch, stored.UpdatedAt);
        Assert.Null(stored.DeletedAt);
        Assert.Equal("new name", stored.Name);
        Assert.Equal(ResourceType.Document, stored.ResourceType);
    }

    [Fact]
    public async Task Patch_allows_each_field_independently_and_enforces_length_after_trimming()
    {
        var resource = await SeedAsync();
        var name = new string('n', 256);
        var first = await client.PatchAsJsonAsync($"{BasePath}/{resource.Id}", new { Name = $" {name} " });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<PatchResourceByIdResponse>();
        Assert.Equal(name, firstBody?.Name);
        Assert.Equal(ResourceType.Service, firstBody?.ResourceType);

        var second = await client.PatchAsJsonAsync($"{BasePath}/{resource.Id}", new { ResourceType = ResourceType.Project });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var secondBody = await second.Content.ReadFromJsonAsync<PatchResourceByIdResponse>();
        Assert.Equal(name, secondBody?.Name);
        Assert.Equal(ResourceType.Project, secondBody?.ResourceType);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"name\":null}")]
    [InlineData("{\"name\":\"   \"}")]
    [InlineData("{\"resourceType\":null}")]
    [InlineData("{\"resourceType\":0}")]
    [InlineData("{\"resourceType\":999}")]
    [InlineData("{\"resourceType\":-1}")]
    [InlineData("{\"name\":\"valid\",\"resourceType\":0}")]
    [InlineData("{\"friendlyId\":\"other\"}")]
    [InlineData("{\"name\":\"valid\",\"resourceType\":999}")]
    public async Task Patch_rejects_invalid_or_empty_payload_without_changes(string payload)
    {
        var resource = await SeedAsync();
        var response = await client.PatchAsync($"{BasePath}/{resource.Id}", JsonContent(payload));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull(await response.Content.ReadFromJsonAsync<ValidationProblemDetails>());
        using var scope = factory.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().Resources.SingleAsync();
        Assert.Equal(resource.Name, stored.Name);
        Assert.Equal(resource.ResourceType, stored.ResourceType);
    }

    [Fact]
    public async Task Patch_rejects_name_over_configured_limit()
    {
        var resource = await SeedAsync();
        var response = await client.PatchAsJsonAsync($"{BasePath}/{resource.Id}", new { Name = new string('x', 257) });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Patch_requires_guid_primary_key_and_excludes_soft_deleted_resources()
    {
        var deleted = await SeedAsync(deleted: true);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PatchAsJsonAsync($"{BasePath}/{deleted.Id}", new { Name = "new" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PatchAsJsonAsync($"{BasePath}/{Guid.NewGuid()}", new { Name = "new" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PatchAsJsonAsync($"{BasePath}/{deleted.FriendlyId}", new { Name = "new" })).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await db.Resources.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(deleted.Name, stored.Name);
        Assert.Equal(deleted.DeletedAt, stored.DeletedAt);
    }

    [Fact]
    public async Task Patch_does_not_lookup_a_guid_shaped_friendly_id()
    {
        var friendlyId = Guid.NewGuid().ToString();
        var resource = await SeedAsync(friendlyId: friendlyId);

        var response = await client.PatchAsJsonAsync($"{BasePath}/{friendlyId}", new { Name = "new" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().Resources.SingleAsync();
        Assert.Equal(resource.Name, stored.Name);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("{\"name\":42}")]
    [InlineData("{\"resourceType\":\"Service\"}")]
    public async Task Patch_rejects_malformed_or_wrong_typed_json(string payload)
    {
        var resource = await SeedAsync();
        var response = await client.PatchAsync($"{BasePath}/{resource.Id}", JsonContent(payload));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static StringContent JsonContent(string payload) => new(payload, Encoding.UTF8, "application/json");

    private async Task<Resource> SeedAsync(bool deleted = false, string friendlyId = "resource-friendly-id")
    {
        var resource = new Resource
        {
            FriendlyId = friendlyId,
            Name = "original",
            ResourceType = ResourceType.Service,
            DeletedAt = deleted ? DateTimeOffset.UtcNow : null
        };
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Resources.Add(resource);
        await db.SaveChangesAsync();
        return resource;
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class ResourcePatchApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>((sp, options) =>
                    options.UseInMemoryDatabase(databaseName)
                        .AddInterceptors(sp.GetRequiredService<AuditableInterceptor>()));
            });
        }
    }
}

public sealed class ResourceRoutesTests
{
    private const string BasePath = "/api/v1/resources";
    [Fact]
    public async Task Get_returns_the_requested_resource_with_default_json_serialization()
    {
        await using var app = await CreateApplicationAsync();
        var resource = new Resource
        {
            OwnerIdentityId = Guid.NewGuid(),
            FriendlyId = "documents/report",
            Name = "Report",
            ResourceType = ResourceType.Document,
            CreatedAt = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2024, 2, 3, 4, 5, 6, TimeSpan.Zero)
        };
        await SeedAsync(app, resource, new Resource { FriendlyId = "other", Name = "Other" });
        var response = await app.GetTestClient().GetAsync($"{BasePath}/{resource.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var body = json.RootElement;
        Assert.Equal(8, body.EnumerateObject().Count());
        Assert.Equal(resource.Id, body.GetProperty("id").GetGuid());
        Assert.Equal(resource.OwnerIdentityId, body.GetProperty("ownerIdentityId").GetGuid());
        Assert.Equal(resource.FriendlyId, body.GetProperty("friendlyId").GetString());
        Assert.Equal(resource.Name, body.GetProperty("name").GetString());
        Assert.Equal((int)resource.ResourceType, body.GetProperty("resourceType").GetInt32());
        Assert.Equal(resource.CreatedAt, body.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(resource.UpdatedAt, body.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("deletedAt").ValueKind);
    }

    [Fact]
    public async Task Get_respects_application_json_options()
    {
        await using var app = await CreateApplicationAsync(customJsonOptions: true);
        var resource = new Resource
        {
            FriendlyId = "project",
            Name = "Project",
            ResourceType = ResourceType.Project
        };
        await SeedAsync(app, resource);
        var response = await app.GetTestClient().GetAsync($"{BasePath}/{resource.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Project", json.RootElement.GetProperty("ResourceType").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("OwnerIdentityId").ValueKind);
    }

    [Fact]
    public async Task Get_returns_not_found_for_deleted_missing_and_invalid_ids()
    {
        await using var app = await CreateApplicationAsync();
        var deleted = new Resource
        {
            FriendlyId = "deleted",
            Name = "Deleted",
            DeletedAt = DateTimeOffset.UtcNow
        };
        await SeedAsync(app, deleted);
        var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{deleted.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/not-a-guid")).StatusCode);
    }

    private static async Task<WebApplication> CreateApplicationAsync(bool customJsonOptions = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        if (customJsonOptions)
        {
            builder.Services.ConfigureHttpJsonOptions(options =>
            {
                options.SerializerOptions.PropertyNamingPolicy = null;
                options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            });
        }

        var databaseName = Guid.NewGuid().ToString();
        builder.Services.AddDbContext<AuthGraphDbContext>(options => options.UseInMemoryDatabase(databaseName));
        var app = builder.Build();
        app.MapGroup(BasePath).MapResourceRoutes();
        await app.StartAsync();
        return app;
    }

    private static async Task SeedAsync(WebApplication app, params Resource[] resources)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Resources.AddRange(resources);
        await db.SaveChangesAsync();
    }
}

// The resource routes are hosted directly, independently of registration in Program.cs.
public sealed class ResourceByIdDeleteRouteTests : IAsyncLifetime
{
    private const string BasePath = "/api/v1/resources";
    private WebApplication app = null!;
    private HttpClient client = null!;

    public async Task InitializeAsync()
    {
        var databaseName = Guid.NewGuid().ToString();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<AuditableInterceptor>();
        builder.Services.AddDbContext<AuthGraphDbContext>((sp, options) =>
            options.UseInMemoryDatabase(databaseName)
                .AddInterceptors(sp.GetRequiredService<AuditableInterceptor>()));

        app = builder.Build();
        app.MapGroup(BasePath).MapResourceRoutes();
        await app.StartAsync();
        client = app.GetTestClient();
    }

    [Fact]
    public async Task Delete_soft_deletes_only_the_requested_resource_and_hides_it_from_reads()
    {
        var resource = await SeedAsync("documents");
        var other = await SeedAsync("reports");

        var response = await client.DeleteAsync($"{BasePath}/{resource.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.Equal(other.Id, (await db.Resources.SingleAsync()).Id);

        var stored = await db.Resources.IgnoreQueryFilters().SingleAsync(x => x.Id == resource.Id);
        Assert.NotNull(stored.DeletedAt);
        Assert.Equal(stored.DeletedAt, stored.UpdatedAt);
        Assert.Equal(resource.CreatedAt, stored.CreatedAt);
        Assert.Equal("documents", stored.Name);
    }

    [Fact]
    public async Task Delete_returns_not_found_for_a_missing_resource()
    {
        var resource = await SeedAsync("documents");

        var response = await client.DeleteAsync($"{BasePath}/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.Equal(resource.Id, (await db.Resources.SingleAsync()).Id);
    }

    [Fact]
    public async Task Delete_returns_not_found_for_an_already_deleted_resource_without_changing_it()
    {
        var deletedAt = DateTimeOffset.UtcNow.AddDays(-1);
        var resource = await SeedAsync("documents", deletedAt);

        var response = await client.DeleteAsync($"{BasePath}/{resource.Id}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await db.Resources.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(deletedAt, stored.DeletedAt);
        Assert.Equal(resource.UpdatedAt, stored.UpdatedAt);
    }

    [Fact]
    public async Task Delete_returns_not_found_for_a_non_guid_id()
    {
        var response = await client.DeleteAsync($"{BasePath}/not-a-guid");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
    }

    private async Task<Resource> SeedAsync(string name, DateTimeOffset? deletedAt = null)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var resource = new Resource { FriendlyId = name, Name = name, DeletedAt = deletedAt };
        db.Resources.Add(resource);
        await db.SaveChangesAsync();
        return resource;
    }
}

public sealed class ResourceCreateRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/resources";
    private readonly ResourceCreateApplication factory = new();
    private readonly HttpClient client;

    public ResourceCreateRouteTests() => client = factory.CreateClient();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Create_normalizes_and_persists_with_optional_active_owner(bool hasOwner)
    {
        var owner = new Identity { ExternalId = "owner" };
        if (hasOwner)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Identities.Add(owner);
            await db.SaveChangesAsync();
        }

        var before = DateTimeOffset.UtcNow;
        var response = await client.PostAsJsonAsync(BasePath, new
        {
            FriendlyId = "  path/to/resource  ",
            Name = "  Example  ",
            ResourceType = ResourceType.Document,
            OwnerIdentityId = hasOwner ? (Guid?)owner.Id : null,
            Id = Guid.Empty,
            DeletedAt = DateTimeOffset.UtcNow
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = Assert.IsType<ResourceCreateResponse>(await response.Content.ReadFromJsonAsync<ResourceCreateResponse>());
        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal($"{BasePath}/{created.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal("path/to/resource", created.FriendlyId);
        Assert.Equal("Example", created.Name);
        Assert.Equal(ResourceType.Document, created.ResourceType);
        Assert.Equal(hasOwner ? owner.Id : null, created.OwnerIdentityId);
        Assert.InRange(created.CreatedAt, before, DateTimeOffset.UtcNow);
        Assert.Equal(created.CreatedAt, created.UpdatedAt);

        using var checkScope = factory.Services.CreateScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await checkDb.Resources.SingleAsync();
        Assert.Equal(created.Id, stored.Id);
        Assert.Null(stored.DeletedAt);
    }

    [Theory]
    [InlineData(null, "name")]
    [InlineData("", "name")]
    [InlineData("  ", "name")]
    [InlineData("id", null)]
    [InlineData("id", "")]
    [InlineData("id", "   ")]
    public async Task Create_rejects_empty_fields(string? friendlyId, string? name)
    {
        var response = await client.PostAsJsonAsync(BasePath, new { FriendlyId = friendlyId, Name = name, ResourceType = ResourceType.Service });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains(string.IsNullOrWhiteSpace(friendlyId) ? "FriendlyId" : "Name", problem.Errors.Keys);
    }

    [Theory]
    [InlineData(512, 256, HttpStatusCode.Created)]
    [InlineData(513, 256, HttpStatusCode.BadRequest)]
    [InlineData(512, 257, HttpStatusCode.BadRequest)]
    public async Task Create_enforces_lengths_after_trimming(int friendlyLength, int nameLength, HttpStatusCode expected)
    {
        var response = await client.PostAsJsonAsync(BasePath, new
        {
            FriendlyId = $" {new string('f', friendlyLength)} ",
            Name = $" {new string('n', nameLength)} ",
            ResourceType = ResourceType.Project
        });
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    public async Task Create_rejects_undefined_numeric_enum_values(int resourceType)
    {
        var response = await client.PostAsJsonAsync(BasePath, new { FriendlyId = "id", Name = "name", ResourceType = resourceType });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("ResourceType", problem.Errors.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_rejects_missing_or_deleted_owner(bool deleted)
    {
        var owner = new Identity { ExternalId = "deleted", DeletedAt = DateTimeOffset.UtcNow };
        if (deleted)
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Identities.Add(owner);
            await db.SaveChangesAsync();
        }
        var response = await client.PostAsJsonAsync(BasePath, new
        {
            FriendlyId = "id",
            Name = "name",
            ResourceType = ResourceType.Service,
            OwnerIdentityId = owner.Id
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("OwnerIdentityId", problem.Errors.Keys);
    }

    [Fact]
    public async Task Create_rejects_active_duplicate_but_allows_deleted_friendly_id()
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Resources.Add(new Resource { FriendlyId = "old", Name = "old", DeletedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        var request = new { FriendlyId = " old ", Name = "name", ResourceType = ResourceType.Directory };
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(BasePath, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(BasePath, request)).StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class ResourceCreateApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>((sp, options) =>
                    options.UseInMemoryDatabase(databaseName).AddInterceptors(sp.GetRequiredService<AuditableInterceptor>()));
            });
        }
    }
}
