using System.Net;
using System.Net.Http.Json;
using AuthGraph.Enums;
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

public class GroupRoutesTests : IDisposable
{
    private const string BasePath = "/api/v1/groups";
    private readonly GroupApplication factory = new();
    private readonly HttpClient client;

    public GroupRoutesTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Create_trims_name_and_returns_a_retrievable_location()
    {
        var response = await client.PostAsJsonAsync(BasePath, new { Name = "  engineering  " });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = Assert.IsType<Group>(await response.Content.ReadFromJsonAsync<Group>());
        Assert.Equal("engineering", created.Name);
        Assert.Equal($"{BasePath}/{created.Id}", response.Headers.Location?.OriginalString);

        var byId = await client.GetFromJsonAsync<Group>($"{BasePath}/{created.Id}");
        Assert.Equal(created.Id, byId?.Id);
        Assert.Equal("engineering", byId?.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_rejects_empty_names(string? name)
    {
        var response = await client.PostAsJsonAsync(BasePath, new { Name = name });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(["Group name cannot be empty."], problem.Errors["Name"]);
    }

    [Fact]
    public async Task Update_status_accepts_case_insensitive_names_and_persists_changes()
    {
        var createdResponse = await client.PostAsJsonAsync(BasePath, new { Name = "engineering" });
        var created = Assert.IsType<Group>(await createdResponse.Content.ReadFromJsonAsync<Group>());

        var response = await client.PatchAsJsonAsync($"{BasePath}/{created.Id}/status", new { Status = "dIsAbLeD" });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var updated = await client.GetFromJsonAsync<Group>($"{BasePath}/{created.Id}");
        Assert.Equal(GroupStatus.Disabled, updated?.Status);

        var unchangedResponse = await client.PatchAsJsonAsync($"{BasePath}/{created.Id}/status", new { Status = "Disabled" });
        Assert.Equal(HttpStatusCode.NoContent, unchangedResponse.StatusCode);

        var reactivatedResponse = await client.PatchAsJsonAsync($"{BasePath}/{created.Id}/status", new { Status = "Active" });
        Assert.Equal(HttpStatusCode.NoContent, reactivatedResponse.StatusCode);
        var reactivated = await client.GetFromJsonAsync<Group>($"{BasePath}/{created.Id}");
        Assert.Equal(GroupStatus.Active, reactivated?.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown")]
    [InlineData("Deleted")]
    [InlineData("deleted")]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("99")]
    [InlineData("-1")]
    [InlineData(" 1 ")]
    public async Task Update_status_rejects_invalid_and_deleted_values(string? status)
    {
        var createdResponse = await client.PostAsJsonAsync(BasePath, new { Name = "engineering" });
        var created = Assert.IsType<Group>(await createdResponse.Content.ReadFromJsonAsync<Group>());

        var response = await client.PatchAsJsonAsync($"{BasePath}/{created.Id}/status", new { Status = status });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(["Invalid group status."], problem.Errors["Status"]);
        var group = await client.GetFromJsonAsync<Group>($"{BasePath}/{created.Id}");
        Assert.Equal(GroupStatus.Active, group?.Status);
    }

    [Fact]
    public async Task Update_trims_name_and_persists_it()
    {
        var createdResponse = await client.PostAsJsonAsync(BasePath, new { Name = "engineering" });
        var created = Assert.IsType<Group>(await createdResponse.Content.ReadFromJsonAsync<Group>());

        var response = await client.PatchAsJsonAsync($"{BasePath}/{created.Id}", new { Name = "  platform  " });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var updated = await client.GetFromJsonAsync<Group>($"{BasePath}/{created.Id}");
        Assert.NotNull(updated);
        Assert.Equal(created.Id, updated.Id);
        Assert.Equal("platform", updated.Name);

        var unchangedResponse = await client.PatchAsJsonAsync($"{BasePath}/{created.Id}", new { Name = " platform " });
        Assert.Equal(HttpStatusCode.NoContent, unchangedResponse.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Update_rejects_empty_names_without_changing_group(string? name)
    {
        var createdResponse = await client.PostAsJsonAsync(BasePath, new { Name = "engineering" });
        var created = Assert.IsType<Group>(await createdResponse.Content.ReadFromJsonAsync<Group>());

        var response = await client.PatchAsJsonAsync($"{BasePath}/{created.Id}", new { Name = name });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Equal(["Group name cannot be empty."], problem.Errors["Name"]);
        var group = await client.GetFromJsonAsync<Group>($"{BasePath}/{created.Id}");
        Assert.Equal("engineering", group?.Name);
    }

    [Fact]
    public async Task List_returns_groups_in_creation_order_and_excludes_deleted_groups()
    {
        var older = new Group { Name = "older", CreatedAt = DateTimeOffset.UtcNow.AddDays(-1) };
        var newer = new Group { Name = "newer", CreatedAt = DateTimeOffset.UtcNow };
        var deleted = new Group { Name = "deleted", DeletedAt = DateTimeOffset.UtcNow };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Groups.AddRange(newer, deleted, older);
            await db.SaveChangesAsync();
        }

        var groups = await client.GetFromJsonAsync<Group[]>(BasePath);

        Assert.NotNull(groups);
        Assert.Equal(new[] { older.Id, newer.Id }, groups.Select(group => group.Id));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("abc")]
    [InlineData("4b0d6152-6b60-44a7-93fb-7c32bb755c13")]
    public async Task Missing_or_invalid_lookups_return_not_found(string lookup)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{lookup}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{lookup}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PatchAsJsonAsync($"{BasePath}/{lookup}", new { Name = "platform" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PatchAsJsonAsync($"{BasePath}/{lookup}/status", new { Status = "Disabled" })).StatusCode);
    }

    [Fact]
    public async Task Delete_soft_deletes_group_and_hides_it_from_reads()
    {
        using var factory = new GroupApplication(enableAudit: true);
        using var client = factory.CreateClient();
        var createdResponse = await client.PostAsJsonAsync(BasePath, new { Name = "engineering" });
        var created = Assert.IsType<Group>(await createdResponse.Content.ReadFromJsonAsync<Group>());
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{BasePath}/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"{BasePath}/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.DeleteAsync($"{BasePath}/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"{BasePath}/{created.Id}", new { Name = "platform" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"{BasePath}/{created.Id}/status", new { Status = "Disabled" })).StatusCode);
        var groups = await client.GetFromJsonAsync<Group[]>(BasePath);
        Assert.NotNull(groups);
        Assert.Empty(groups);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            var stored = await db.Groups.IgnoreQueryFilters().SingleAsync();
            Assert.Equal(GroupStatus.Deleted, stored.Status);
            Assert.NotNull(stored.DeletedAt);
            Assert.Equal("engineering", stored.Name);
        }
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class GroupApplication(bool enableAudit = false) : WebApplicationFactory<Program>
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

public sealed class DeleteGroupTests : IDisposable
{
    private const string BasePath = "/api/v1/groups";
    private readonly GroupApplication factory = new();
    private readonly HttpClient client;
    public DeleteGroupTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Delete_persists_soft_deletion_and_leaves_dependents_unchanged()
    {
        var group = new Group
        {
            Name = "deleted",
            Status = GroupStatus.Disabled
        };
        var survivor = new Group
        {
            Name = "survivor"
        };
        var identity = new Identity
        {
            ExternalId = "identity"
        };
        var role = new Role
        {
            Name = "role"
        };
        var membership = new GroupMembership
        {
            GroupId = group.Id,
            IdentityId = identity.Id
        };
        var edge = new GroupEdge
        {
            ChildGroupId = group.Id,
            ParentGroupId = survivor.Id
        };
        var assignment = new RoleAssignment
        {
            GroupId = group.Id,
            RoleId = role.Id,
            ResourceScope = "scope"
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.AddRange(group, survivor, identity, role, membership, edge, assignment);
            await db.SaveChangesAsync();
        }

        var createdAt = group.CreatedAt;
        var assignmentUpdatedAt = assignment.UpdatedAt;
        var edgeUpdatedAt = edge.UpdatedAt;
        var beforeDelete = DateTimeOffset.UtcNow;
        var response = await client.DeleteAsync($"{BasePath}/{group.Id}");
        var afterDelete = DateTimeOffset.UtcNow;
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{group.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{group.Id}")).StatusCode);
        var groups = await client.GetFromJsonAsync<Group[]>(BasePath);
        Assert.NotNull(groups);
        Assert.Equal(survivor.Id, Assert.Single(groups).Id);
        using var verificationScope = factory.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.False(await verificationDb.Groups.AnyAsync(x => x.Id == group.Id));
        var stored = await verificationDb.Groups.IgnoreQueryFilters().SingleAsync(x => x.Id == group.Id);
        Assert.Equal("deleted", stored.Name);
        Assert.Equal(GroupStatus.Deleted, stored.Status);
        Assert.Equal(createdAt, stored.CreatedAt);
        Assert.NotNull(stored.DeletedAt);
        Assert.InRange(stored.DeletedAt.Value, beforeDelete, afterDelete);
        Assert.Equal(stored.DeletedAt, stored.UpdatedAt);
        var storedMembership = await verificationDb.GroupMemberships.SingleAsync(x => x.Id == membership.Id);
        Assert.Equal(group.Id, storedMembership.GroupId);
        Assert.Equal(identity.Id, storedMembership.IdentityId);
        Assert.Equal(membership.CreatedAt, storedMembership.CreatedAt);
        var storedEdge = await verificationDb.GroupEdges.SingleAsync(x => x.Id == edge.Id);
        Assert.Equal(group.Id, storedEdge.ChildGroupId);
        Assert.Equal(survivor.Id, storedEdge.ParentGroupId);
        Assert.Equal(edgeUpdatedAt, storedEdge.UpdatedAt);
        var storedAssignment = await verificationDb.RoleAssignments.SingleAsync(x => x.Id == assignment.Id);
        Assert.Equal(group.Id, storedAssignment.GroupId);
        Assert.Equal(role.Id, storedAssignment.RoleId);
        Assert.Equal("scope", storedAssignment.ResourceScope);
        Assert.Null(storedAssignment.DeletedAt);
        Assert.Equal(assignmentUpdatedAt, storedAssignment.UpdatedAt);
    }

    [Fact]
    public async Task Delete_missing_group_returns_not_found()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{Guid.NewGuid()}")).StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class GroupApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>((provider, options) => options.UseInMemoryDatabase(databaseName).AddInterceptors(provider.GetRequiredService<AuditableInterceptor>()));
            });
        }
    }
}
