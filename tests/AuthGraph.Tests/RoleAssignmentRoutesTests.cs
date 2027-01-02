using System.Net;
using System.Net.Http.Json;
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

public sealed class RoleAssignmentByKeyRoutesTests : IDisposable
{
    private const string BasePath = "/api/v1/role-assignments/by-key";
    private readonly RoleAssignmentByKeyApplication factory = new();
    private readonly HttpClient client;
    public RoleAssignmentByKeyRoutesTests() => client = factory.CreateClient();
    [Theory]
    [InlineData("")]
    [InlineData("  Tenants/RO/* +  ")]
    public async Task Get_returns_exact_assignment_including_empty_scope(string resourceScope)
    {
        var group = new Group
        {
            Name = "group",
            Status = GroupStatus.Disabled
        };
        var role = new Role
        {
            Name = "role"
        };
        var createdAt = DateTimeOffset.Parse("2025-01-01T00:00:00+00:00");
        var assignment = new RoleAssignment
        {
            GroupId = group.Id,
            RoleId = role.Id,
            ResourceScope = resourceScope,
            CreatedAt = createdAt,
            UpdatedAt = createdAt.AddDays(1)
        };
        await Seed(group, role, assignment);
        var response = await client.GetAsync(Path(group.Id, role.Id, resourceScope));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = Assert.IsType<RoleAssignmentByKeyResponse>(await response.Content.ReadFromJsonAsync<RoleAssignmentByKeyResponse>());
        Assert.Equal(new RoleAssignmentByKeyResponse(assignment.Id, group.Id, role.Id, resourceScope, createdAt, createdAt.AddDays(1)), result);
    }

    [Fact]
    public async Task Get_uses_exact_tuple_without_normalizing_scope()
    {
        var group = new Group
        {
            Name = "group"
        };
        var role = new Role
        {
            Name = "role"
        };
        await Seed(group, role, new RoleAssignment { GroupId = group.Id, RoleId = role.Id, ResourceScope = " Scope " });
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path(group.Id, role.Id, "scope"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path(group.Id, role.Id, "Scope"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path(Guid.NewGuid(), role.Id, " Scope "))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path(group.Id, Guid.NewGuid(), " Scope "))).StatusCode);
    }

    [Theory]
    [InlineData("GroupId")]
    [InlineData("RoleId")]
    [InlineData("ResourceScope")]
    public async Task Get_rejects_missing_query_parameters(string missing)
    {
        var parameters = new Dictionary<string, string>
        {
            ["GroupId"] = Guid.NewGuid().ToString(),
            ["RoleId"] = Guid.NewGuid().ToString(),
            ["ResourceScope"] = ""
        };
        parameters.Remove(missing);
        var query = string.Join("&", parameters.Select(x => $"{x.Key}={x.Value}"));
        var response = await client.GetAsync($"{BasePath}?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains(missing, problem.Errors.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Get_rejects_empty_guid(bool emptyGroup)
    {
        var response = await client.GetAsync(Path(emptyGroup ? Guid.Empty : Guid.NewGuid(), emptyGroup ? Guid.NewGuid() : Guid.Empty, ""));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("GroupId")]
    [InlineData("RoleId")]
    public async Task Get_rejects_malformed_guid(string parameter)
    {
        var groupId = parameter == "GroupId" ? "invalid" : Guid.NewGuid().ToString();
        var roleId = parameter == "RoleId" ? "invalid" : Guid.NewGuid().ToString();
        var response = await client.GetAsync($"{BasePath}?GroupId={groupId}&RoleId={roleId}&ResourceScope=");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Get_rejects_repeated_scope_parameters()
    {
        var response = await client.GetAsync($"{BasePath}?GroupId={Guid.NewGuid()}&RoleId={Guid.NewGuid()}&ResourceScope=a&ResourceScope=b");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("ResourceScope", problem.Errors.Keys);
    }

    [Fact]
    public async Task Get_accepts_scope_at_database_limit()
    {
        var group = new Group
        {
            Name = "group"
        };
        var role = new Role
        {
            Name = "role"
        };
        var resourceScope = new string('x', 1024);
        await Seed(group, role, new RoleAssignment { GroupId = group.Id, RoleId = role.Id, ResourceScope = resourceScope });
        var response = await client.GetAsync(Path(group.Id, role.Id, resourceScope));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Get_rejects_scope_over_database_limit()
    {
        var response = await client.GetAsync(Path(Guid.NewGuid(), Guid.NewGuid(), new string('x', 1025)));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("missing-group")]
    [InlineData("deleted-group")]
    [InlineData("missing-role")]
    [InlineData("deleted-role")]
    [InlineData("deleted-assignment")]
    [InlineData("missing-assignment")]
    public async Task Get_returns_not_found_for_missing_or_deleted_records(string missing)
    {
        var group = new Group
        {
            Name = "group",
            DeletedAt = missing == "deleted-group" ? DateTimeOffset.UtcNow : null
        };
        var role = new Role
        {
            Name = "role",
            DeletedAt = missing == "deleted-role" ? DateTimeOffset.UtcNow : null
        };
        var assignment = new RoleAssignment
        {
            GroupId = group.Id,
            RoleId = role.Id,
            ResourceScope = "",
            DeletedAt = missing == "deleted-assignment" ? DateTimeOffset.UtcNow : null
        };
        await Seed(missing == "missing-group" ? null : group, missing == "missing-role" ? null : role, missing == "missing-assignment" ? null : assignment);
        var response = await client.GetAsync(Path(group.Id, role.Id, ""));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static string Path(Guid groupId, Guid roleId, string scope) => $"{BasePath}?GroupId={groupId}&RoleId={roleId}&ResourceScope={Uri.EscapeDataString(scope)}";
    private async Task Seed(Group? group, Role? role, RoleAssignment? assignment)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        if (group is not null)
            db.Groups.Add(group);
        if (role is not null)
            db.Roles.Add(role);
        if (assignment is not null)
            db.RoleAssignments.Add(assignment);
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class RoleAssignmentByKeyApplication : WebApplicationFactory<Program>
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

public sealed class PostRoleAssignmentRoutesTests : IDisposable
{
    private const string BasePath = "/api/v1/role-assignments";
    private readonly PostRoleAssignmentApplication factory = new();
    private readonly HttpClient client;
    public PostRoleAssignmentRoutesTests() => client = factory.CreateClient();
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("  tenants/*?x  ")]
    public async Task Create_preserves_scope_and_returns_created_dto_and_location(string resourceScope)
    {
        var (group, role) = await SeedParents(GroupStatus.Disabled);
        var response = await client.PostAsJsonAsync(BasePath, new { groupId = group.Id, roleId = role.Id, resourceScope });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = Assert.IsType<PostRoleAssignmentResponse>(await response.Content.ReadFromJsonAsync<PostRoleAssignmentResponse>());
        Assert.NotEqual(Guid.Empty, created.Id);
        Assert.Equal(group.Id, created.GroupId);
        Assert.Equal(role.Id, created.RoleId);
        Assert.Equal(resourceScope, created.ResourceScope);
        Assert.Equal($"{BasePath}/{created.Id}", response.Headers.Location?.OriginalString);
        var retrieved = await client.GetAsync(response.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, retrieved.StatusCode);
        var retrievedBody = await retrieved.Content.ReadFromJsonAsync<GetRoleAssignmentByIdResponse>();
        Assert.Equal(created.Id, retrievedBody!.Id);
        Assert.Equal(resourceScope, retrievedBody.ResourceScope);
        Assert.NotEqual(default, created.CreatedAt);
        Assert.Equal(created.CreatedAt, created.UpdatedAt);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        var stored = await db.RoleAssignments.SingleAsync();
        Assert.Equal(created.Id, stored.Id);
        Assert.Equal(resourceScope, stored.ResourceScope);
        Assert.Equal(created.CreatedAt, stored.CreatedAt);
    }

    [Fact]
    public async Task Create_enforces_scope_length_boundary()
    {
        var (group, role) = await SeedParents();
        var accepted = await client.PostAsJsonAsync(BasePath, new { groupId = group.Id, roleId = role.Id, resourceScope = new string('x', 1024) });
        var rejected = await client.PostAsJsonAsync(BasePath, new { groupId = group.Id, roleId = role.Id, resourceScope = new string('x', 1025) });
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        var problem = await rejected.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("ResourceScope", problem!.Errors.Keys);
    }

    [Fact]
    public async Task Create_requires_ids_and_scope_even_when_omitted()
    {
        var omitted = await client.PostAsJsonAsync(BasePath, new { });
        var nullScope = await client.PostAsJsonAsync(BasePath, new { groupId = Guid.NewGuid(), roleId = Guid.NewGuid(), resourceScope = (string?)null });
        Assert.Equal(HttpStatusCode.BadRequest, omitted.StatusCode);
        var problem = await omitted.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("GroupId", problem.Errors.Keys);
        Assert.Contains("RoleId", problem.Errors.Keys);
        Assert.Contains("ResourceScope", problem.Errors.Keys);
        Assert.Equal(HttpStatusCode.BadRequest, nullScope.StatusCode);
        var nullProblem = await nullScope.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("ResourceScope", nullProblem!.Errors.Keys);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Create_returns_not_found_for_missing_or_deleted_parents(bool groupMissing, bool deleted)
    {
        var (group, role) = await SeedParents();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            if (deleted)
            {
                if (groupMissing)
                    (await db.Groups.SingleAsync()).DeletedAt = DateTimeOffset.UtcNow;
                else
                    (await db.Roles.SingleAsync()).DeletedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync();
            }
        }

        var groupId = groupMissing && !deleted ? Guid.NewGuid() : group.Id;
        var roleId = !groupMissing && !deleted ? Guid.NewGuid() : role.Id;
        var response = await client.PostAsJsonAsync(BasePath, new { groupId, roleId, resourceScope = "" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var checkScope = factory.Services.CreateScope();
        Assert.Empty(await checkScope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().RoleAssignments.ToListAsync());
    }

    [Fact]
    public async Task Create_detects_active_duplicate_but_allows_distinct_or_soft_deleted_tuple()
    {
        var (group, role) = await SeedParents();
        var request = new
        {
            groupId = group.Id,
            roleId = role.Id,
            resourceScope = " scope "
        };
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(BasePath, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(BasePath, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(BasePath, new { groupId = group.Id, roleId = role.Id, resourceScope = "scope" })).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            (await db.RoleAssignments.SingleAsync(x => x.ResourceScope == " scope ")).DeletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync(BasePath, request)).StatusCode);
        using var checkScope = factory.Services.CreateScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.Equal(2, await checkDb.RoleAssignments.CountAsync());
        Assert.Equal(3, await checkDb.RoleAssignments.IgnoreQueryFilters().CountAsync());
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation)]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation)]
    public async Task Create_maps_known_postgres_save_conflicts(string sqlState)
    {
        var (group, role) = await SeedParents();
        factory.Failure.SqlState = sqlState;
        var response = await client.PostAsJsonAsync(BasePath, new { groupId = group.Id, roleId = role.Id, resourceScope = "" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Create_does_not_hide_unrelated_save_errors()
    {
        var (group, role) = await SeedParents();
        factory.Failure.SqlState = PostgresErrorCodes.CheckViolation;
        var response = await client.PostAsJsonAsync(BasePath, new { groupId = group.Id, roleId = role.Id, resourceScope = "" });
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    private async Task<(Group Group, Role Role)> SeedParents(GroupStatus status = GroupStatus.Active)
    {
        var group = new Group
        {
            Name = "group",
            Status = status
        };
        var role = new Role
        {
            Name = "role"
        };
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Groups.Add(group);
        db.Roles.Add(role);
        await db.SaveChangesAsync();
        return (group, role);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class PostRoleAssignmentApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        public SaveFailureInterceptor Failure { get; } = new();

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

    private sealed class SaveFailureInterceptor : SaveChangesInterceptor
    {
        public string? SqlState { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (SqlState is not null && eventData.Context!.ChangeTracker.Entries<RoleAssignment>().Any(x => x.State == EntityState.Added))
                throw new DbUpdateException("Simulated database error", new PostgresException("Simulated database error", "ERROR", "ERROR", SqlState));
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}

public class GetRoleAssignmentByIdRoutesTests : IDisposable
{
    private const string BasePath = "/api/v1/role-assignments";
    private readonly GetRoleAssignmentByIdApplication factory = new();
    private readonly HttpClient client;
    public GetRoleAssignmentByIdRoutesTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Get_returns_assignment_dto_when_group_is_disabled()
    {
        var (assignment, group, role) = await SeedAssignmentAsync(groupStatus: GroupStatus.Disabled);
        var response = await client.GetAsync($"{BasePath}/{assignment.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<GetRoleAssignmentByIdResponse>();
        Assert.Equal(new GetRoleAssignmentByIdResponse(assignment.Id, group.Id, role.Id, assignment.ResourceScope, assignment.CreatedAt, assignment.UpdatedAt), result);
    }

    [Fact]
    public async Task Get_returns_not_found_when_assignment_is_missing()
    {
        var response = await client.GetAsync($"{BasePath}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_returns_not_found_when_assignment_is_deleted()
    {
        var (assignment, _, _) = await SeedAssignmentAsync(deletedAssignment: true);
        var response = await client.GetAsync($"{BasePath}/{assignment.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_returns_not_found_when_group_is_missing()
    {
        var assignment = await SeedAssignmentWithoutGroupAsync();
        var response = await client.GetAsync($"{BasePath}/{assignment.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_returns_not_found_when_group_is_deleted()
    {
        var (assignment, _, _) = await SeedAssignmentAsync(deletedGroup: true);
        var response = await client.GetAsync($"{BasePath}/{assignment.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_returns_not_found_when_role_is_missing()
    {
        var assignment = await SeedAssignmentWithoutRoleAsync();
        var response = await client.GetAsync($"{BasePath}/{assignment.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Get_returns_not_found_when_role_is_deleted()
    {
        var (assignment, _, _) = await SeedAssignmentAsync(deletedRole: true);
        var response = await client.GetAsync($"{BasePath}/{assignment.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private async Task<(RoleAssignment Assignment, Group Group, Role Role)> SeedAssignmentAsync(GroupStatus groupStatus = GroupStatus.Active, bool deletedAssignment = false, bool deletedGroup = false, bool deletedRole = false)
    {
        var group = new Group
        {
            Name = "engineering",
            Status = deletedGroup ? GroupStatus.Deleted : groupStatus,
            DeletedAt = deletedGroup ? DateTimeOffset.UtcNow : null
        };
        var role = new Role
        {
            Name = "reader",
            DeletedAt = deletedRole ? DateTimeOffset.UtcNow : null
        };
        var assignment = new RoleAssignment
        {
            GroupId = group.Id,
            RoleId = role.Id,
            ResourceScope = "tenants/*",
            DeletedAt = deletedAssignment ? DateTimeOffset.UtcNow : null
        };
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        dbContext.AddRange(group, role, assignment);
        await dbContext.SaveChangesAsync();
        return (assignment, group, role);
    }

    private async Task<RoleAssignment> SeedAssignmentWithoutGroupAsync()
    {
        var role = new Role
        {
            Name = "reader"
        };
        var assignment = new RoleAssignment
        {
            GroupId = Guid.NewGuid(),
            RoleId = role.Id,
            ResourceScope = "tenants/*"
        };
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        dbContext.AddRange(role, assignment);
        await dbContext.SaveChangesAsync();
        return assignment;
    }

    private async Task<RoleAssignment> SeedAssignmentWithoutRoleAsync()
    {
        var group = new Group
        {
            Name = "engineering"
        };
        var assignment = new RoleAssignment
        {
            GroupId = group.Id,
            RoleId = Guid.NewGuid(),
            ResourceScope = "tenants/*"
        };
        using var scope = factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        dbContext.AddRange(group, assignment);
        await dbContext.SaveChangesAsync();
        return assignment;
    }

    private sealed class GetRoleAssignmentByIdApplication : WebApplicationFactory<Program>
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

public sealed class DeleteRoleAssignmentByIdTests : IDisposable
{
    private const string BasePath = "/api/v1/role-assignments";
    private readonly DeleteRoleAssignmentByIdApplication factory = new();
    private readonly HttpClient client;
    public DeleteRoleAssignmentByIdTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Delete_soft_deletes_assignment_persists_timestamp_and_hides_normal_reads()
    {
        var group = new Group
        {
            Name = "disabled-group",
            Status = GroupStatus.Disabled
        };
        var role = new Role
        {
            Name = "reader"
        };
        var assignment = new RoleAssignment
        {
            GroupId = group.Id,
            RoleId = role.Id,
            ResourceScope = "tenants/*"
        };
        await SeedAsync(group, role, assignment);
        var response = await client.DeleteAsync($"{BasePath}/{assignment.Id}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{assignment.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/by-key?GroupId={group.Id}&RoleId={role.Id}&ResourceScope={Uri.EscapeDataString(assignment.ResourceScope)}")).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.Null(await db.RoleAssignments.SingleOrDefaultAsync(x => x.Id == assignment.Id));
        var storedAssignment = await db.RoleAssignments.IgnoreQueryFilters().SingleAsync(x => x.Id == assignment.Id);
        Assert.NotNull(storedAssignment.DeletedAt);
        Assert.Equal(group.Id, storedAssignment.GroupId);
        Assert.Equal(role.Id, storedAssignment.RoleId);
        var storedGroup = await db.Groups.SingleAsync(x => x.Id == group.Id);
        Assert.Equal(GroupStatus.Disabled, storedGroup.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_returns_not_found_for_missing_or_deleted_assignment(bool deleted)
    {
        var group = new Group
        {
            Name = "engineering"
        };
        var role = new Role
        {
            Name = "reader"
        };
        var assignment = new RoleAssignment
        {
            GroupId = group.Id,
            RoleId = role.Id,
            ResourceScope = "tenants/*",
            DeletedAt = deleted ? DateTimeOffset.UtcNow : null
        };
        await SeedAsync(group, role, assignment);
        var id = deleted ? assignment.Id : Guid.NewGuid();
        var response = await client.DeleteAsync($"{BasePath}/{id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_returns_not_found_when_group_is_missing_or_deleted(bool deleted)
    {
        var group = deleted ? new Group
        {
            Name = "engineering",
            DeletedAt = DateTimeOffset.UtcNow
        }

        : null;
        var role = new Role
        {
            Name = "reader"
        };
        var assignment = new RoleAssignment
        {
            GroupId = group?.Id ?? Guid.NewGuid(),
            RoleId = role.Id,
            ResourceScope = "tenants/*"
        };
        await SeedAsync(group, role, assignment);
        var response = await client.DeleteAsync($"{BasePath}/{assignment.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.NotNull(await db.RoleAssignments.SingleOrDefaultAsync(x => x.Id == assignment.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_returns_not_found_when_role_is_missing_or_deleted(bool deleted)
    {
        var group = new Group
        {
            Name = "engineering"
        };
        var role = deleted ? new Role
        {
            Name = "reader",
            DeletedAt = DateTimeOffset.UtcNow
        }

        : null;
        var assignment = new RoleAssignment
        {
            GroupId = group.Id,
            RoleId = role?.Id ?? Guid.NewGuid(),
            ResourceScope = "tenants/*"
        };
        await SeedAsync(group, role, assignment);
        var response = await client.DeleteAsync($"{BasePath}/{assignment.Id}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.NotNull(await db.RoleAssignments.SingleOrDefaultAsync(x => x.Id == assignment.Id));
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private async Task SeedAsync(Group? group, Role? role, RoleAssignment assignment)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        if (group is not null)
            db.Groups.Add(group);
        if (role is not null)
            db.Roles.Add(role);
        db.RoleAssignments.Add(assignment);
        await db.SaveChangesAsync();
    }

    private sealed class DeleteRoleAssignmentByIdApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.RemoveAll<AuditableInterceptor>();
                services.AddSingleton<AuditableInterceptor>();
                services.AddDbContext<AuthGraphDbContext>((serviceProvider, options) => options.UseInMemoryDatabase(databaseName).AddInterceptors(serviceProvider.GetRequiredService<AuditableInterceptor>()));
            });
        }
    }
}
