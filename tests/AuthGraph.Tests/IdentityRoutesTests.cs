using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using AuthGraph.Infrastructure;
using AuthGraph.Infrastructure.Interceptors;
using AuthGraph.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AuthGraph.Tests;

public sealed class IdentityDeleteRoutesTests : IDisposable
{
    private const string BasePath = "/api/v1/identities";
    private readonly IdentityApplication factory = new();
    private readonly HttpClient client;
    public IdentityDeleteRoutesTests()
    {
        client = factory.CreateClient();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_soft_deletes_without_changing_membership(bool useId)
    {
        var identity = new Identity
        {
            ExternalId = "alice@example.com"
        };
        var group = new Group
        {
            Name = "members"
        };
        var membership = new GroupMembership
        {
            IdentityId = identity.Id,
            GroupId = group.Id
        };
        DateTimeOffset createdAt;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.AddRange(identity, group, membership);
            await db.SaveChangesAsync();
            createdAt = identity.CreatedAt;
        }

        var lookup = useId ? identity.Id.ToString() : "%20alice%40example.com%20";
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{BasePath}/{lookup}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{identity.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/alice%40example.com")).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<Identity[]>(BasePath))!);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{lookup}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/missing")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{Guid.NewGuid()}")).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            Assert.Empty(await db.Identities.ToListAsync());
            var stored = await db.Identities.IgnoreQueryFilters().SingleAsync();
            Assert.Equal(identity.Id, stored.Id);
            Assert.Equal(identity.ExternalId, stored.ExternalId);
            Assert.Equal(createdAt, stored.CreatedAt);
            Assert.NotNull(stored.DeletedAt);
            Assert.Equal(stored.DeletedAt, stored.UpdatedAt);
            var storedMembership = await db.GroupMemberships.SingleAsync();
            Assert.Equal(membership.Id, storedMembership.Id);
            Assert.Equal(identity.Id, storedMembership.IdentityId);
            Assert.Equal(group.Id, storedMembership.GroupId);
            Assert.Equal(membership.CreatedAt, storedMembership.CreatedAt);
            var storedGroup = await db.Groups.SingleAsync();
            Assert.Equal(group.Name, storedGroup.Name);
            Assert.Equal(group.Status, storedGroup.Status);
            Assert.Equal(group.UpdatedAt, storedGroup.UpdatedAt);
            Assert.Null(storedGroup.DeletedAt);
        }
    }

    [Fact]
    public async Task Guid_shaped_lookup_does_not_fall_back_to_external_id()
    {
        var identity = new Identity
        {
            ExternalId = Guid.NewGuid().ToString()
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Identities.Add(identity);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{identity.ExternalId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{BasePath}/{identity.Id}")).StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class IdentityApplication : WebApplicationFactory<Program>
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

public sealed class IdentityByIdRoutesTests : IDisposable
{
    private const string BasePath = "/api/v1/identities";
    private readonly IdentityApplication factory = new();
    private readonly HttpClient client;
    public IdentityByIdRoutesTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Get_by_id_returns_existing_identity_json_fields()
    {
        var identity = new Identity
        {
            ExternalId = "active-identity",
            CreatedAt = DateTimeOffset.Parse("2024-01-02T03:04:05+00:00"),
            UpdatedAt = DateTimeOffset.Parse("2024-02-03T04:05:06+00:00")
        };
        await SeedAsync(identity);
        var response = await client.GetAsync($"{BasePath}/by-id/{identity.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        Assert.Equal(5, root.EnumerateObject().Count());
        Assert.Equal(identity.Id, root.GetProperty("id").GetGuid());
        Assert.Equal(identity.ExternalId, root.GetProperty("externalId").GetString());
        Assert.Equal(identity.CreatedAt, root.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal(identity.UpdatedAt, root.GetProperty("updatedAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("deletedAt").ValueKind);
        var oldResponse = await client.GetAsync($"{BasePath}/{identity.Id}");
        Assert.Equal(HttpStatusCode.OK, oldResponse.StatusCode);
        using var oldBody = JsonDocument.Parse(await oldResponse.Content.ReadAsStringAsync());
        Assert.True(JsonElement.DeepEquals(oldBody.RootElement, root));
    }

    [Fact]
    public async Task Get_by_id_hides_soft_deleted_identity()
    {
        var identity = new Identity
        {
            ExternalId = "deleted-identity",
            DeletedAt = DateTimeOffset.UtcNow
        };
        await SeedAsync(identity);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/by-id/{identity.Id}")).StatusCode);
    }

    [Fact]
    public async Task Get_by_id_returns_not_found_for_missing_or_invalid_guid()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/by-id/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/by-id/not-a-guid")).StatusCode);
    }

    [Fact]
    public async Task Guid_shaped_external_id_is_not_confused_with_identity_id()
    {
        var matchingId = Guid.NewGuid();
        var externalIdOwner = new Identity
        {
            ExternalId = matchingId.ToString()
        };
        await SeedAsync(externalIdOwner);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/by-id/{matchingId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{matchingId}")).StatusCode);
        var idOwner = new Identity
        {
            Id = matchingId,
            ExternalId = "different-external-id"
        };
        await SeedAsync(idOwner);
        var response = await client.GetAsync($"{BasePath}/by-id/{matchingId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(idOwner.Id, body.RootElement.GetProperty("id").GetGuid());
        Assert.Equal(idOwner.ExternalId, body.RootElement.GetProperty("externalId").GetString());
        var oldResponse = await client.GetAsync($"{BasePath}/{matchingId}");
        Assert.Equal(HttpStatusCode.OK, oldResponse.StatusCode);
        using var oldBody = JsonDocument.Parse(await oldResponse.Content.ReadAsStringAsync());
        Assert.Equal(idOwner.Id, oldBody.RootElement.GetProperty("id").GetGuid());
    }

    private async Task SeedAsync(params Identity[] identities)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Identities.AddRange(identities);
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class IdentityApplication : WebApplicationFactory<Program>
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

public class IdentityRoutesTests : IDisposable
{
    private const string BasePath = "/api/v1/identities";
    private readonly IdentityApplication factory = new();
    private readonly HttpClient client;
    public IdentityRoutesTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Create_normalizes_id_and_returns_a_retrievable_location()
    {
        var response = await client.PostAsJsonAsync(BasePath, new { ExternalId = "  alice@example.com  " });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = Assert.IsType<Identity>(await response.Content.ReadFromJsonAsync<Identity>());
        Assert.Equal("alice@example.com", created.ExternalId);
        Assert.Equal($"{BasePath}/{created.Id}", response.Headers.Location?.OriginalString);
        var byId = await client.GetFromJsonAsync<Identity>($"{BasePath}/{created.Id}");
        var byExternalId = await client.GetFromJsonAsync<Identity>($"{BasePath}/%20alice%40example.com%20");
        Assert.Equal(created.Id, byId?.Id);
        Assert.Equal(created.Id, byExternalId?.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("abcd\u200befgh")]
    public async Task Create_rejects_invalid_external_ids(string? externalId)
    {
        var response = await client.PostAsJsonAsync(BasePath, new { ExternalId = externalId });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(["ExternalId is invalid."], problem.Errors["ExternalId"]);
    }

    [Fact]
    public async Task Create_rejects_duplicate_normalized_ids()
    {
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(BasePath, new { ExternalId = "alice" })).StatusCode);
        var response = await client.PostAsJsonAsync(BasePath, new { ExternalId = " alice " });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task List_returns_active_identities_in_creation_order()
    {
        var older = new Identity
        {
            ExternalId = "older",
            CreatedAt = DateTimeOffset.UtcNow.AddDays(-1)
        };
        var newer = new Identity
        {
            ExternalId = "newer",
            CreatedAt = DateTimeOffset.UtcNow
        };
        var deleted = new Identity
        {
            ExternalId = "deleted",
            DeletedAt = DateTimeOffset.UtcNow
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Identities.AddRange(newer, deleted, older);
            await db.SaveChangesAsync();
        }

        var identities = await client.GetFromJsonAsync<Identity[]>(BasePath);
        Assert.NotNull(identities);
        Assert.Equal(new[] { older.Id, newer.Id }, identities.Select(identity => identity.Id));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("abc")]
    [InlineData("4b0d6152-6b60-44a7-93fb-7c32bb755c13")]
    public async Task Missing_or_invalid_lookups_return_not_found(string lookup)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{lookup}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{lookup}")).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_soft_deletes_by_id_or_external_id_and_allows_recreation(bool useId)
    {
        using var factory = new IdentityApplication(enableAudit: true);
        using var client = factory.CreateClient();
        var createdResponse = await client.PostAsJsonAsync(BasePath, new { ExternalId = "alice" });
        var created = Assert.IsType<Identity>(await createdResponse.Content.ReadFromJsonAsync<Identity>());
        var lookup = useId ? created.Id.ToString() : "alice";
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{BasePath}/{lookup}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/alice")).StatusCode);
        var identities = await client.GetFromJsonAsync<Identity[]>(BasePath);
        Assert.NotNull(identities);
        Assert.Empty(identities);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            var stored = await db.Identities.IgnoreQueryFilters().SingleAsync();
            Assert.NotNull(stored.DeletedAt);
        }

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(BasePath, new { ExternalId = "alice" })).StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class IdentityApplication(bool enableAudit = false) : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>((provider, options) =>
                {
                    options.UseInMemoryDatabase(databaseName);
                    if (enableAudit)
                        options.AddInterceptors(provider.GetRequiredService<AuditableInterceptor>());
                });
            });
        }
    }
}

public class IdentityExternalIdLookupTests : IDisposable
{
    private const string BasePath = "/api/v1/identities";
    private readonly IdentityApplication factory = new();
    private readonly HttpClient client;
    public IdentityExternalIdLookupTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Lookup_normalizes_whitespace_and_matches_existing_identity_json()
    {
        var identity = new Identity
        {
            ExternalId = "alice@example.com",
            CreatedAt = DateTimeOffset.Parse("2025-01-01T10:00:00Z"),
            UpdatedAt = DateTimeOffset.Parse("2025-01-02T10:00:00Z")
        };
        await SeedAsync(identity);
        var response = await client.GetAsync($"{BasePath}/by-external-id/%20alice%40example.com%20");
        var existing = await client.GetAsync($"{BasePath}/{identity.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, existing.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonObject>();
        var existingBody = await existing.Content.ReadFromJsonAsync<JsonObject>();
        Assert.NotNull(body);
        Assert.Equal(5, body.Count);
        Assert.Equal(identity.Id, body["id"]!.GetValue<Guid>());
        Assert.Equal(identity.ExternalId, body["externalId"]!.GetValue<string>());
        Assert.Equal(identity.CreatedAt, body["createdAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(identity.UpdatedAt, body["updatedAt"]!.GetValue<DateTimeOffset>());
        Assert.True(body.ContainsKey("deletedAt"));
        Assert.Null(body["deletedAt"]);
        Assert.True(JsonNode.DeepEquals(existingBody, body));
    }

    [Fact]
    public async Task Guid_shaped_external_id_is_not_interpreted_as_an_internal_id()
    {
        var internalId = Guid.NewGuid();
        var internalMatch = new Identity
        {
            Id = internalId,
            ExternalId = "internal-match"
        };
        var externalMatch = new Identity
        {
            ExternalId = internalId.ToString()
        };
        var idOnly = new Identity
        {
            ExternalId = "id-only"
        };
        await SeedAsync(internalMatch, externalMatch, idOnly);
        var response = await client.GetAsync($"{BasePath}/by-external-id/{internalId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(externalMatch.Id, body!["id"]!.GetValue<Guid>());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/by-external-id/{idOnly.Id}")).StatusCode);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("abc")]
    [InlineData("%20%20")]
    [InlineData("ab%E2%80%8Bcd")]
    public async Task Missing_or_invalid_external_id_returns_not_found(string externalId)
    {
        var response = await client.GetAsync($"{BasePath}/by-external-id/{externalId}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Overlength_external_id_returns_not_found()
    {
        var response = await client.GetAsync($"{BasePath}/by-external-id/{new string('a', 257)}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Lookup_excludes_deleted_identities_and_matches_external_id_exactly()
    {
        var deleted = new Identity
        {
            ExternalId = "deleted-user",
            DeletedAt = DateTimeOffset.UtcNow
        };
        var active = new Identity
        {
            ExternalId = "Alice"
        };
        await SeedAsync(deleted, active);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/by-external-id/deleted-user")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/by-external-id/alice")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{BasePath}/by-external-id/Alice")).StatusCode);
    }

    private async Task SeedAsync(params Identity[] identities)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Identities.AddRange(identities);
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class IdentityApplication : WebApplicationFactory<Program>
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
