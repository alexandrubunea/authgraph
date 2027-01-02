using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthGraph.Endpoints.V1;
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

public sealed class ActionPatchRoutesTests : IDisposable
{
    private const string BasePath = "/api/v1/actions";
    private readonly ActionApplication factory = new();
    private readonly HttpClient client;
    public ActionPatchRoutesTests() => client = factory.CreateClient();
    [Fact]
    public async Task Patch_updates_each_field_independently_and_returns_explicit_response()
    {
        var original = await CreateAction();
        var response = await client.PatchAsJsonAsync($"{BasePath}/{original.Id}", new { nAmE = "  new name  " });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = Assert.IsType<ActionResponse>(await response.Content.ReadFromJsonAsync<ActionResponse>());
        Assert.Equal(original.Id, updated.Id);
        Assert.Equal("new name", updated.Name);
        Assert.Equal(original.Description, updated.Description);
        Assert.Equal(original.CreatedAt, updated.CreatedAt);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "createdAt", "description", "id", "name", "updatedAt" }, json.RootElement.EnumerateObject().Select(x => x.Name).OrderBy(x => x).ToArray());
        var second = await client.PatchAsJsonAsync($"{BasePath}/{original.Id}", new { Description = "  new description  " });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var result = Assert.IsType<ActionResponse>(await second.Content.ReadFromJsonAsync<ActionResponse>());
        Assert.Equal("new name", result.Name);
        Assert.Equal("new description", result.Description);
        var stored = await GetStored(original.Id);
        Assert.Equal(result.Name, stored.Name);
        Assert.Equal(result.Description, stored.Description);
    }

    [Fact]
    public async Task Patch_trims_both_fields_and_accepts_the_maximum_lengths()
    {
        var original = await CreateAction();
        var name = new string('n', 256);
        var description = new string('d', 1024);
        var response = await client.PatchAsJsonAsync($"{BasePath}/{original.Id}", new { Name = $" {name} ", Description = $" {description} " });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = Assert.IsType<ActionResponse>(await response.Content.ReadFromJsonAsync<ActionResponse>());
        Assert.Equal(name, result.Name);
        Assert.Equal(description, result.Description);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"id\":\"a8a2507d-9004-4a56-b265-098733c24b25\"}")]
    [InlineData("{\"name\":null}")]
    [InlineData("{\"name\":\"\"}")]
    [InlineData("{\"name\":\"   \"}")]
    [InlineData("{\"description\":null}")]
    [InlineData("{\"description\":\"\"}")]
    [InlineData("{\"description\":\"   \"}")]
    [InlineData("{\"name\":123}")]
    [InlineData("{\"description\":true}")]
    [InlineData("{\"name\":\"valid\",\"description\":null}")]
    public async Task Patch_rejects_invalid_values_without_partial_changes(string json)
    {
        var original = await CreateAction();
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        var response = await client.PatchAsync($"{BasePath}/{original.Id}", content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotEmpty(Assert.IsType<ValidationProblemDetails>(problem).Errors);
        var stored = await GetStored(original.Id);
        Assert.Equal(original.Name, stored.Name);
        Assert.Equal(original.Description, stored.Description);
        Assert.Equal(original.UpdatedAt, stored.UpdatedAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Patch_rejects_values_exceeding_field_limits(bool nameTooLong)
    {
        var original = await CreateAction();
        object payload = nameTooLong ? new
        {
            Name = new string('n', 257)
        }

        : new
        {
            Description = new string('d', 1025)
        };
        var response = await client.PatchAsJsonAsync($"{BasePath}/{original.Id}", payload);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = Assert.IsType<ValidationProblemDetails>(await response.Content.ReadFromJsonAsync<ValidationProblemDetails>());
        Assert.Contains(nameTooLong ? "Name" : "Description", problem.Errors.Keys);
        var stored = await GetStored(original.Id);
        Assert.Equal(original.Name, stored.Name);
        Assert.Equal(original.Description, stored.Description);
    }

    [Fact]
    public async Task Patch_ignores_immutable_fields_and_uses_server_audit_timestamps()
    {
        var original = await CreateAction();
        var otherId = Guid.NewGuid();
        var fakeTime = DateTimeOffset.Parse("2001-01-01T00:00:00Z");
        var before = DateTimeOffset.UtcNow;
        var response = await client.PatchAsJsonAsync($"{BasePath}/{original.Id}", new { Name = " changed ", Id = otherId, CreatedAt = fakeTime, UpdatedAt = fakeTime, DeletedAt = fakeTime });
        var after = DateTimeOffset.UtcNow;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = Assert.IsType<ActionResponse>(await response.Content.ReadFromJsonAsync<ActionResponse>());
        var stored = await GetStored(original.Id);
        Assert.Equal(original.Id, result.Id);
        Assert.Equal(original.Id, stored.Id);
        Assert.Equal(original.CreatedAt, result.CreatedAt);
        Assert.Equal(original.CreatedAt, stored.CreatedAt);
        Assert.InRange(result.UpdatedAt, before, after);
        Assert.Equal(result.UpdatedAt, stored.UpdatedAt);
        Assert.NotEqual(fakeTime, stored.UpdatedAt);
        Assert.Equal("changed", stored.Name);
    }

    [Fact]
    public async Task Patch_missing_or_invalid_id_returns_not_found()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"{BasePath}/{Guid.NewGuid()}", new { Name = "valid" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"{BasePath}/not-a-guid", new { Name = "valid" })).StatusCode);
    }

    private async Task<AuthGraph.Models.Action> CreateAction()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var action = new AuthGraph.Models.Action
        {
            Name = "original",
            Description = "original description"
        };
        db.Actions.Add(action);
        await db.SaveChangesAsync();
        return action;
    }

    private async Task<AuthGraph.Models.Action> GetStored(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        return await db.Actions.AsNoTracking().SingleAsync(x => x.Id == id);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class ActionApplication : WebApplicationFactory<Program>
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

public class DeleteActionRoutesTests : IDisposable
{
    private const string BasePath = "/api/v1/actions";
    private readonly ActionApplication factory = new();
    private readonly HttpClient client;
    public DeleteActionRoutesTests() => client = factory.CreateClient();
    [Fact]
    public async Task Delete_unreferenced_action_hard_deletes_only_that_action()
    {
        var target = new Models.Action
        {
            Name = "read",
            Description = "Read"
        };
        var other = new Models.Action
        {
            Name = "write",
            Description = "Write"
        };
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource"
        };
        var permission = new Permission
        {
            ActionId = other.Id,
            ResourceId = resource.Id
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.AddRange(target, other, resource, permission);
            await db.SaveChangesAsync();
        }

        var response = await client.DeleteAsync($"{BasePath}/{target.Id}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync());
        using var verification = factory.Services.CreateScope();
        var stored = verification.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.False(await stored.Actions.AnyAsync(x => x.Id == target.Id));
        Assert.True(await stored.Actions.AnyAsync(x => x.Id == other.Id));
        Assert.True(await stored.Permissions.AnyAsync(x => x.Id == permission.Id));
    }

    [Fact]
    public async Task Delete_missing_action_returns_not_found()
    {
        var response = await client.DeleteAsync($"{BasePath}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Delete_referenced_action_returns_conflict_even_if_resource_is_deleted()
    {
        var action = new Models.Action
        {
            Name = "read",
            Description = "Read"
        };
        var resource = new Resource
        {
            Name = "resource",
            FriendlyId = "resource",
            DeletedAt = DateTimeOffset.UtcNow
        };
        var permission = new Permission
        {
            ActionId = action.Id,
            ResourceId = resource.Id
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.AddRange(action, resource, permission);
            await db.SaveChangesAsync();
        }

        var response = await client.DeleteAsync($"{BasePath}/{action.Id}");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var verification = factory.Services.CreateScope();
        var stored = verification.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.True(await stored.Actions.AnyAsync(x => x.Id == action.Id));
        Assert.True(await stored.Permissions.AnyAsync(x => x.Id == permission.Id));
    }

    [Fact]
    public async Task Delete_maps_concurrent_permission_fk_violation_to_conflict()
    {
        var action = await SeedAction();
        factory.Failure.Exception = ForeignKeyFailure("FK_permissions_actions_ActionId");
        var response = await client.DeleteAsync($"{BasePath}/{action.Id}");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().Actions.AnyAsync(x => x.Id == action.Id));
    }

    [Fact]
    public async Task Delete_does_not_hide_unrelated_persistence_failures()
    {
        var action = await SeedAction();
        factory.Failure.Exception = ForeignKeyFailure("FK_unrelated");
        var response = await client.DeleteAsync($"{BasePath}/{action.Id}");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().Actions.AnyAsync(x => x.Id == action.Id));
    }

    private async Task<Models.Action> SeedAction()
    {
        var action = new Models.Action
        {
            Name = "read",
            Description = "Read"
        };
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Actions.Add(action);
        await db.SaveChangesAsync();
        return action;
    }

    private static DbUpdateException ForeignKeyFailure(string constraint) => new("Simulated database error", new PostgresException("Foreign key violation", "ERROR", "ERROR", PostgresErrorCodes.ForeignKeyViolation, constraintName: constraint));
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
            if (Exception is not null)
                throw Exception;
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class ActionApplication : WebApplicationFactory<Program>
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

public sealed class GetActionByIdTests : IDisposable
{
    private const string BasePath = "/api/v1/actions";
    private readonly ActionApplication factory = new();
    private readonly HttpClient client;
    public GetActionByIdTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Get_returns_requested_action_with_expected_json()
    {
        var action = new AuthGraph.Models.Action
        {
            Name = "read",
            Description = "Read a resource",
            CreatedAt = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2025, 2, 3, 4, 5, 6, TimeSpan.Zero)
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Actions.AddRange(action, new AuthGraph.Models.Action { Name = "other", Description = "Other" });
            await db.SaveChangesAsync();
        }

        var response = await client.GetAsync($"{BasePath}/{action.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var body = json.RootElement;
        Assert.Equal(5, body.EnumerateObject().Count());
        Assert.Equal(action.Id, body.GetProperty("id").GetGuid());
        Assert.Equal(action.Name, body.GetProperty("name").GetString());
        Assert.Equal(action.Description, body.GetProperty("description").GetString());
        Assert.Equal(action.CreatedAt, body.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(action.UpdatedAt, body.GetProperty("updatedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Get_missing_action_returns_not_found()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{Guid.NewGuid()}")).StatusCode);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("123")]
    public async Task Get_invalid_guid_returns_not_found(string id)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{id}")).StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class ActionApplication : WebApplicationFactory<Program>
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
