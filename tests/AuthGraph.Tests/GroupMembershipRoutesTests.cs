using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthGraph.Endpoints.V1;
using AuthGraph.Enums;
using AuthGraph.Infrastructure;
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

public class GetGroupMembershipByKeyRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/group-memberships/by-key";
    private readonly MembershipApplication factory = new();
    private readonly HttpClient client;
    public GetGroupMembershipByKeyRouteTests()
    {
        client = factory.CreateClient();
    }

    [Theory]
    [InlineData(GroupStatus.Active)]
    [InlineData(GroupStatus.Disabled)]
    public async Task Returns_exact_membership_for_active_or_disabled_group(GroupStatus status)
    {
        var identity = new Identity
        {
            ExternalId = "alice"
        };
        var otherIdentity = new Identity
        {
            ExternalId = "bob"
        };
        var group = new Group
        {
            Name = "team",
            Status = status
        };
        var otherGroup = new Group
        {
            Name = "other"
        };
        var membership = new GroupMembership
        {
            IdentityId = identity.Id,
            GroupId = group.Id
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Identities.AddRange(identity, otherIdentity);
            db.Groups.AddRange(group, otherGroup);
            db.GroupMemberships.AddRange(membership, new GroupMembership { IdentityId = otherIdentity.Id, GroupId = group.Id }, new GroupMembership { IdentityId = identity.Id, GroupId = otherGroup.Id });
            await db.SaveChangesAsync();
        }

        var response = await client.GetAsync($"{BasePath}?identityId={identity.Id}&groupId={group.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = Assert.IsType<GroupMembershipByKeyResponse>(await response.Content.ReadFromJsonAsync<GroupMembershipByKeyResponse>());
        Assert.Equal(new GroupMembershipByKeyResponse(membership.Id, identity.Id, group.Id, membership.CreatedAt), body);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?identityId=1c908741-95f2-4caa-a95d-2045fbb44230")]
    [InlineData("?groupId=1c908741-95f2-4caa-a95d-2045fbb44230")]
    [InlineData("?identityId=00000000-0000-0000-0000-000000000000&groupId=1c908741-95f2-4caa-a95d-2045fbb44230")]
    [InlineData("?identityId=1c908741-95f2-4caa-a95d-2045fbb44230&groupId=00000000-0000-0000-0000-000000000000")]
    [InlineData("?identityId=invalid&groupId=1c908741-95f2-4caa-a95d-2045fbb44230")]
    [InlineData("?identityId=1c908741-95f2-4caa-a95d-2045fbb44230&groupId=invalid")]
    public async Task Rejects_missing_empty_or_invalid_keys(string query)
    {
        var response = await client.GetAsync(BasePath + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Missing_parameters_return_validation_errors()
    {
        var response = await client.GetAsync(BasePath);
        var body = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull(body);
        Assert.Contains("IdentityId", body.Errors.Keys);
        Assert.Contains("GroupId", body.Errors.Keys);
    }

    [Fact]
    public async Task Returns_not_found_for_missing_exact_tuple()
    {
        var identity = new Identity
        {
            ExternalId = "alice"
        };
        var group = new Group
        {
            Name = "team"
        };
        var otherGroup = new Group
        {
            Name = "other"
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Identities.Add(identity);
            db.Groups.AddRange(group, otherGroup);
            db.GroupMemberships.Add(new GroupMembership { IdentityId = identity.Id, GroupId = otherGroup.Id });
            await db.SaveChangesAsync();
        }

        var response = await client.GetAsync($"{BasePath}?identityId={identity.Id}&groupId={group.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Returns_not_found_when_parent_is_missing(bool missingIdentity, bool missingGroup)
    {
        var identity = new Identity
        {
            ExternalId = "alice"
        };
        var group = new Group
        {
            Name = "team"
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            if (!missingIdentity)
                db.Identities.Add(identity);
            if (!missingGroup)
                db.Groups.Add(group);
            db.GroupMemberships.Add(new GroupMembership { IdentityId = identity.Id, GroupId = group.Id });
            await db.SaveChangesAsync();
        }

        var response = await client.GetAsync($"{BasePath}?identityId={identity.Id}&groupId={group.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Returns_not_found_when_parent_is_soft_deleted(bool deletedIdentity, bool deletedGroup)
    {
        var identity = new Identity
        {
            ExternalId = "alice",
            DeletedAt = deletedIdentity ? DateTimeOffset.UtcNow : null
        };
        var group = new Group
        {
            Name = "team",
            DeletedAt = deletedGroup ? DateTimeOffset.UtcNow : null
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Identities.Add(identity);
            db.Groups.Add(group);
            db.GroupMemberships.Add(new GroupMembership { IdentityId = identity.Id, GroupId = group.Id });
            await db.SaveChangesAsync();
        }

        var response = await client.GetAsync($"{BasePath}?identityId={identity.Id}&groupId={group.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class MembershipApplication : WebApplicationFactory<Program>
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

public sealed class GroupMembershipByIdEndpointTests : IDisposable
{
    private const string BasePath = "/api/v1/group-memberships";
    private readonly GroupMembershipByIdApplication factory = new();
    private readonly HttpClient client;
    public GroupMembershipByIdEndpointTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Get_returns_membership_with_active_identity_and_disabled_group()
    {
        var membership = await SeedMembershipAsync(groupStatus: GroupStatus.Disabled);
        var response = await client.GetAsync($"{BasePath}/{membership.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<GroupMembershipByIdResponse>();
        Assert.NotNull(body);
        Assert.Equal(membership.Id, body.Id);
        Assert.Equal(membership.IdentityId, body.IdentityId);
        Assert.Equal(membership.GroupId, body.GroupId);
        Assert.Equal(membership.CreatedAt, body.CreatedAt);
    }

    [Fact]
    public async Task Get_returns_not_found_when_membership_does_not_exist()
    {
        var response = await client.GetAsync($"{BasePath}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Get_returns_not_found_when_identity_is_missing_or_deleted(bool identityExists, bool identityDeleted)
    {
        var membership = await SeedMembershipAsync(includeIdentity: identityExists, deleteIdentity: identityDeleted);
        var response = await client.GetAsync($"{BasePath}/{membership.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Get_returns_not_found_when_group_is_missing_or_deleted(bool groupExists, bool groupDeleted)
    {
        var membership = await SeedMembershipAsync(includeGroup: groupExists, deleteGroup: groupDeleted);
        var response = await client.GetAsync($"{BasePath}/{membership.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private async Task<GroupMembership> SeedMembershipAsync(bool includeIdentity = true, bool deleteIdentity = false, bool includeGroup = true, bool deleteGroup = false, GroupStatus groupStatus = GroupStatus.Active)
    {
        var identity = new Identity
        {
            ExternalId = Guid.NewGuid().ToString(),
            DeletedAt = deleteIdentity ? DateTimeOffset.UtcNow : null
        };
        var group = new Group
        {
            Name = Guid.NewGuid().ToString(),
            Status = groupStatus,
            DeletedAt = deleteGroup ? DateTimeOffset.UtcNow : null
        };
        var membership = new GroupMembership
        {
            IdentityId = identity.Id,
            GroupId = group.Id
        };
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        if (includeIdentity)
            dbContext.Identities.Add(identity);
        if (includeGroup)
            dbContext.Groups.Add(group);
        dbContext.GroupMemberships.Add(membership);
        await dbContext.SaveChangesAsync();
        return membership;
    }

    private sealed class GroupMembershipByIdApplication : WebApplicationFactory<Program>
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

public sealed class DeleteGroupMembershipByIdTests : IDisposable
{
    private const string BasePath = "/api/v1/group-memberships";
    private readonly DeleteGroupMembershipByIdApplication factory = new();
    private readonly HttpClient client;
    public DeleteGroupMembershipByIdTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Delete_removes_membership_and_preserves_a_disabled_group()
    {
        var identity = new Identity
        {
            ExternalId = "member"
        };
        var group = new Group
        {
            Name = "disabled",
            Status = GroupStatus.Disabled
        };
        var membership = new GroupMembership
        {
            IdentityId = identity.Id,
            GroupId = group.Id
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.AddRange(identity, group, membership);
            await db.SaveChangesAsync();
        }

        var response = await client.DeleteAsync($"{BasePath}/{membership.Id}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            Assert.False(await db.GroupMemberships.AnyAsync(x => x.Id == membership.Id));
            Assert.True(await db.Identities.AnyAsync(x => x.Id == identity.Id));
            Assert.Equal(GroupStatus.Disabled, (await db.Groups.SingleAsync(x => x.Id == group.Id)).Status);
        }
    }

    [Fact]
    public async Task Delete_returns_not_found_when_membership_does_not_exist()
    {
        var response = await client.DeleteAsync($"{BasePath}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("missing-identity")]
    [InlineData("deleted-identity")]
    [InlineData("missing-group")]
    [InlineData("deleted-group")]
    public async Task Delete_returns_not_found_when_a_parent_is_missing_or_deleted(string parentScenario)
    {
        var identity = new Identity
        {
            ExternalId = "member"
        };
        var group = new Group
        {
            Name = "group"
        };
        var identityId = identity.Id;
        var groupId = group.Id;
        switch (parentScenario)
        {
            case "deleted-identity":
                identity.DeletedAt = DateTimeOffset.UtcNow;
                break;
            case "deleted-group":
                group.DeletedAt = DateTimeOffset.UtcNow;
                break;
            case "missing-identity":
                identityId = Guid.NewGuid();
                break;
            case "missing-group":
                groupId = Guid.NewGuid();
                break;
        }

        var membership = new GroupMembership
        {
            IdentityId = identityId,
            GroupId = groupId
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Groups.Add(group);
            if (parentScenario != "missing-identity")
                db.Identities.Add(identity);
            db.GroupMemberships.Add(membership);
            await db.SaveChangesAsync();
        }

        var response = await client.DeleteAsync($"{BasePath}/{membership.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            Assert.True(await db.GroupMemberships.AnyAsync(x => x.Id == membership.Id));
        }
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class DeleteGroupMembershipByIdApplication : WebApplicationFactory<Program>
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

public sealed class PostGroupMembershipRoutesTests : IDisposable
{
    private const string BasePath = "/api/v1/group-memberships";
    private readonly MembershipApplication factory = new();
    private readonly HttpClient client;
    public PostGroupMembershipRoutesTests() => client = factory.CreateClient();
    [Theory]
    [InlineData(GroupStatus.Active)]
    [InlineData(GroupStatus.Disabled)]
    public async Task Create_returns_location_and_explicit_response_and_persists(GroupStatus status)
    {
        var identity = new Identity
        {
            ExternalId = "alice"
        };
        var group = new Group
        {
            Name = "engineering",
            Status = status
        };
        await SeedAsync(identity, group);
        var response = await client.PostAsJsonAsync(BasePath, new { IdentityId = identity.Id, GroupId = group.Id });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(4, json.EnumerateObject().Count());
        var created = json.Deserialize<PostGroupMembershipResponse>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(created);
        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal(identity.Id, created.IdentityId);
        Assert.Equal(group.Id, created.GroupId);
        Assert.NotEqual(default, created.CreatedAt);
        Assert.Equal($"{BasePath}/{created.Id}", response.Headers.Location?.OriginalString);
        var retrieved = await client.GetAsync(response.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, retrieved.StatusCode);
        var retrievedBody = await retrieved.Content.ReadFromJsonAsync<GroupMembershipByIdResponse>();
        Assert.Equal(created.Id, retrievedBody!.Id);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await db.GroupMemberships.SingleAsync();
        Assert.Equal(created.Id, stored.Id);
        Assert.Equal(created.IdentityId, stored.IdentityId);
        Assert.Equal(created.GroupId, stored.GroupId);
        Assert.Equal(created.CreatedAt, stored.CreatedAt);
    }

    [Fact]
    public async Task Create_rejects_duplicate_tuple()
    {
        var identity = new Identity
        {
            ExternalId = "alice"
        };
        var group = new Group
        {
            Name = "engineering"
        };
        await SeedAsync(identity, group);
        var request = new
        {
            IdentityId = identity.Id,
            GroupId = group.Id
        };
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(BasePath, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(BasePath, request)).StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().GroupMemberships.CountAsync());
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation)]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation)]
    public async Task Create_maps_known_postgres_write_conflicts(string sqlState)
    {
        var identity = new Identity
        {
            ExternalId = "alice"
        };
        var group = new Group
        {
            Name = "engineering"
        };
        await SeedAsync(identity, group);
        factory.WriteException = new DbUpdateException("write failed", new PostgresException("conflict", "ERROR", "ERROR", sqlState));
        var response = await client.PostAsJsonAsync(BasePath, new { IdentityId = identity.Id, GroupId = group.Id });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Create_does_not_hide_other_persistence_errors()
    {
        var identity = new Identity
        {
            ExternalId = "alice"
        };
        var group = new Group
        {
            Name = "engineering"
        };
        await SeedAsync(identity, group);
        factory.WriteException = new DbUpdateException("write failed", new PostgresException("other error", "ERROR", "ERROR", PostgresErrorCodes.NotNullViolation));
        var response = await client.PostAsJsonAsync(BasePath, new { IdentityId = identity.Id, GroupId = group.Id });
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Create_rejects_empty_ids(bool emptyIdentity, bool emptyGroup)
    {
        var response = await client.PostAsJsonAsync(BasePath, new { IdentityId = emptyIdentity ? Guid.Empty : Guid.NewGuid(), GroupId = emptyGroup ? Guid.Empty : Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(emptyIdentity, problem.Errors.ContainsKey("IdentityId"));
        Assert.Equal(emptyGroup, problem.Errors.ContainsKey("GroupId"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Create_returns_not_found_for_missing_or_deleted_parents(bool identityMissing, bool deleted)
    {
        var identity = new Identity
        {
            ExternalId = "alice",
            DeletedAt = identityMissing && deleted ? DateTimeOffset.UtcNow : null
        };
        var group = new Group
        {
            Name = "engineering",
            DeletedAt = !identityMissing && deleted ? DateTimeOffset.UtcNow : null
        };
        await SeedAsync(identity, group);
        var identityId = identityMissing && !deleted ? Guid.NewGuid() : identity.Id;
        var groupId = !identityMissing && !deleted ? Guid.NewGuid() : group.Id;
        var response = await client.PostAsJsonAsync(BasePath, new { IdentityId = identityId, GroupId = groupId });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().GroupMemberships.ToListAsync());
    }

    private async Task SeedAsync(Identity identity, Group group)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Identities.Add(identity);
        db.Groups.Add(group);
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class MembershipApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        public DbUpdateException? WriteException { get; set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>(options => options.UseInMemoryDatabase(databaseName).AddInterceptors(new FailingMembershipSaveInterceptor(this)));
            });
        }
    }

    private sealed class FailingMembershipSaveInterceptor(MembershipApplication application) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (application.WriteException is { } exception && eventData.Context!.ChangeTracker.Entries<GroupMembership>().Any(e => e.State == EntityState.Added))
                throw exception;
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
