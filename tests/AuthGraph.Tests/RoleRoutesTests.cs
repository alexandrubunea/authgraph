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
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace AuthGraph.Tests;

public class RoleRoutesTests
{
    private const string BasePath = "/api/v1/roles";
    [Fact]
    public async Task Get_returns_requested_role_with_default_json_shape()
    {
        await using var app = await CreateApplication();
        var createdAt = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var updatedAt = createdAt.AddDays(1);
        var role = new Role
        {
            Name = "reader",
            CreatedAt = createdAt,
            UpdatedAt = updatedAt
        };
        await Seed(app, role, new Role { Name = "other" });
        using var client = app.GetTestClient();
        var response = await client.GetAsync($"{BasePath}/{role.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var body = json.RootElement;
        Assert.Equal(5, body.EnumerateObject().Count());
        Assert.Equal(role.Id, body.GetProperty("id").GetGuid());
        Assert.Equal("reader", body.GetProperty("name").GetString());
        Assert.Equal(createdAt, body.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(updatedAt, body.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("deletedAt").ValueKind);
    }

    [Fact]
    public async Task Get_uses_application_json_settings()
    {
        await using var app = await CreateApplication(usePascalCase: true);
        var role = new Role
        {
            Name = "reader"
        };
        await Seed(app, role);
        using var client = app.GetTestClient();
        var response = await client.GetAsync($"{BasePath}/{role.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(role.Id, json.RootElement.GetProperty("Id").GetGuid());
        Assert.Equal("reader", json.RootElement.GetProperty("Name").GetString());
        Assert.False(json.RootElement.TryGetProperty("id", out _));
    }

    [Fact]
    public async Task Get_returns_not_found_for_deleted_missing_and_invalid_ids()
    {
        await using var app = await CreateApplication();
        var deleted = new Role
        {
            Name = "deleted",
            DeletedAt = DateTimeOffset.UtcNow
        };
        await Seed(app, deleted);
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{deleted.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/not-a-guid")).StatusCode);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.NotNull(await db.Roles.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Id == deleted.Id));
    }

    private static async Task<WebApplication> CreateApplication(bool usePascalCase = false)
    {
        var builder = WebApplication.CreateBuilder();
        var databaseName = Guid.NewGuid().ToString();
        builder.WebHost.UseTestServer();
        if (usePascalCase)
            builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.PropertyNamingPolicy = null);
        builder.Services.AddDbContext<AuthGraphDbContext>(options => options.UseInMemoryDatabase(databaseName));
        var app = builder.Build();
        app.MapGroup(BasePath).MapRoleRoutes();
        await app.StartAsync();
        return app;
    }

    private static async Task Seed(WebApplication app, params Role[] roles)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Roles.AddRange(roles);
        await db.SaveChangesAsync();
    }
}

public sealed class RoleByIdDeleteRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/roles";
    private readonly RoleApplication factory = new();
    private readonly HttpClient client;

    public RoleByIdDeleteRouteTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Delete_soft_deletes_role_and_hides_it_from_active_queries()
    {
        var role = new Role { Name = "administrator" };
        DateTimeOffset createdAt;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Roles.Add(role);
            await db.SaveChangesAsync();
            createdAt = role.CreatedAt;
        }

        var response = await client.DeleteAsync($"{BasePath}/{role.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            Assert.Null(await db.Roles.SingleOrDefaultAsync(x => x.Id == role.Id));
            var stored = await db.Roles.IgnoreQueryFilters().SingleAsync(x => x.Id == role.Id);
            Assert.Equal("administrator", stored.Name);
            Assert.Equal(createdAt, stored.CreatedAt);
            Assert.NotNull(stored.DeletedAt);
            Assert.Equal(stored.DeletedAt, stored.UpdatedAt);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{role.Id}")).StatusCode);
    }

    [Fact]
    public async Task Delete_missing_role_returns_not_found()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Delete_with_invalid_guid_returns_not_found()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/not-a-guid")).StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class RoleApplication : WebApplicationFactory<Program>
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
                    options.UseInMemoryDatabase(databaseName)
                        .AddInterceptors(sp.GetRequiredService<AuditableInterceptor>()));
            });
        }
    }
}

public class RoleByNameGetRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/roles/by-name";
    private readonly RoleApplication factory = new();
    private readonly HttpClient client;

    public RoleByNameGetRouteTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Get_returns_active_role_with_matching_name()
    {
        var active = new Role { Name = "administrator" };
        var deleted = new Role { Name = active.Name, DeletedAt = DateTimeOffset.UtcNow };
        await SeedAsync(deleted, active);

        var response = await client.GetAsync($"{BasePath}/administrator");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var role = await response.Content.ReadFromJsonAsync<RoleByNameResponse>();
        Assert.Equal(new RoleByNameResponse(active.Id, active.Name), role);
    }

    [Fact]
    public async Task Get_returns_not_found_for_missing_name()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/missing")).StatusCode);
    }

    [Fact]
    public async Task Get_hides_soft_deleted_role()
    {
        var deleted = new Role { Name = "retired", DeletedAt = DateTimeOffset.UtcNow };
        await SeedAsync(deleted);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/retired")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await db.Roles.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(deleted.Id, stored.Id);
        Assert.NotNull(stored.DeletedAt);
    }

    private async Task SeedAsync(params Role[] roles)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Roles.AddRange(roles);
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class RoleApplication : WebApplicationFactory<Program>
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

public class RoleCreateRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/roles";
    private readonly RoleCreateApplication factory = new();
    private readonly HttpClient client;

    public RoleCreateRouteTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Create_trims_name_returns_explicit_body_and_location_and_persists_role()
    {
        var response = await client.PostAsJsonAsync(BasePath, new
        {
            Name = "  administrator  ",
            Id = Guid.NewGuid(),
            DeletedAt = DateTimeOffset.UtcNow
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, json.EnumerateObject().Count());
        var id = json.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal("administrator", json.GetProperty("name").GetString());
        Assert.Equal($"{BasePath}/{id}", response.Headers.Location?.OriginalString);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await db.Roles.SingleAsync();
        Assert.Equal(id, stored.Id);
        Assert.Equal("administrator", stored.Name);
        Assert.Null(stored.DeletedAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \t ")]
    public async Task Create_rejects_empty_names(string? name)
    {
        var response = await client.PostAsJsonAsync(BasePath, new { Name = name });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("Name", problem.Errors.Keys);
    }

    [Fact]
    public async Task Create_rejects_missing_name()
    {
        var response = await client.PostAsJsonAsync(BasePath, new { });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("Name", problem.Errors.Keys);
    }

    [Fact]
    public async Task Create_validates_length_after_trimming()
    {
        var maxLength = new string('a', 256);
        var valid = await client.PostAsJsonAsync(BasePath, new { Name = $" {maxLength} " });
        var invalid = await client.PostAsJsonAsync(BasePath, new { Name = new string('b', 257) });

        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
        var created = await valid.Content.ReadFromJsonAsync<RoleCreateResponse>();
        Assert.Equal(maxLength, created?.Name);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Create_counts_unicode_characters_instead_of_utf16_code_units()
    {
        var maxLength = string.Concat(Enumerable.Repeat("😀", 256));
        var valid = await client.PostAsJsonAsync(BasePath, new { Name = maxLength });
        var invalid = await client.PostAsJsonAsync(BasePath, new { Name = maxLength + "😀" });

        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    [Fact]
    public async Task Create_rejects_active_duplicate_after_trimming()
    {
        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsJsonAsync(BasePath, new { Name = "administrator" })).StatusCode);

        var response = await client.PostAsJsonAsync(BasePath, new { Name = " administrator " });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.Equal(1, await db.Roles.CountAsync());
    }

    [Fact]
    public async Task Create_allows_reuse_of_soft_deleted_name()
    {
        var deleted = new Role { Name = "administrator", DeletedAt = DateTimeOffset.UtcNow };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Roles.Add(deleted);
            await db.SaveChangesAsync();
        }

        var response = await client.PostAsJsonAsync(BasePath, new { Name = "administrator" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<RoleCreateResponse>();
        Assert.NotNull(created);
        Assert.NotEqual(deleted.Id, created.Id);
        using var verification = factory.Services.CreateScope();
        var verifyDb = verification.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.Equal(2, await verifyDb.Roles.IgnoreQueryFilters().CountAsync());
        Assert.Equal(1, await verifyDb.Roles.CountAsync());
    }

    [Fact]
    public async Task Create_maps_role_name_unique_violation_to_conflict()
    {
        using var failingFactory = new RoleCreateApplication(UniqueViolation("IX_roles_Name"));
        using var failingClient = failingFactory.CreateClient();

        var response = await failingClient.PostAsJsonAsync(BasePath, new { Name = "administrator" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Create_does_not_hide_unrelated_persistence_errors()
    {
        using var failingFactory = new RoleCreateApplication(UniqueViolation("some_other_index"));
        using var failingClient = failingFactory.CreateClient();
        var response =

        await failingClient.PostAsJsonAsync(BasePath, new { Name = "administrator" });
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    private static DbUpdateException UniqueViolation(string constraintName) =>
        new("Database update failed", new PostgresException(
            "duplicate", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: constraintName));

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class RoleCreateApplication(DbUpdateException? saveException = null) : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>(options =>
                {
                    options.UseInMemoryDatabase(databaseName);
                    if (saveException is not null)
                        options.AddInterceptors(new FailingSaveInterceptor(saveException));
                });
            });
        }

        private sealed class FailingSaveInterceptor(DbUpdateException exception) : SaveChangesInterceptor
        {
            public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
                DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
                => ValueTask.FromException<InterceptionResult<int>>(exception);
        }
    }
}
