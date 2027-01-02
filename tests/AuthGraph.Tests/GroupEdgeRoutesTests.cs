using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthGraph.Endpoints.V1;
using AuthGraph.Enums;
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
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace AuthGraph.Tests;

public sealed class GroupEdgeByIdDeleteRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/group-edges";
    private readonly EdgeApplication factory = new();
    private readonly HttpClient client;
    public GroupEdgeByIdDeleteRouteTests()
    {
        client = factory.CreateClient();
    }

    [Fact]
    public async Task Delete_removes_only_the_edge_and_preserves_groups_and_other_edges()
    {
        var child = new Group
        {
            Name = "child"
        };
        var parent = new Group
        {
            Name = "parent"
        };
        var other = new Group
        {
            Name = "other"
        };
        var edge = new GroupEdge
        {
            ChildGroupId = child.Id,
            ParentGroupId = parent.Id
        };
        var otherEdge = new GroupEdge
        {
            ChildGroupId = child.Id,
            ParentGroupId = other.Id
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Groups.AddRange(child, parent, other);
            db.GroupEdges.AddRange(edge, otherEdge);
            await db.SaveChangesAsync();
        }

        var response = await client.DeleteAsync($"{BasePath}/{edge.Id}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{edge.Id}")).StatusCode);
        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.Equal(otherEdge.Id, (await verifyDb.GroupEdges.SingleAsync()).Id);
        Assert.Equal(3, await verifyDb.Groups.CountAsync());
    }

    [Fact]
    public async Task Delete_edge_remains_possible_when_a_parent_is_soft_deleted()
    {
        var child = new Group
        {
            Name = "child"
        };
        var parent = new Group
        {
            Name = "parent",
            DeletedAt = DateTimeOffset.UtcNow
        };
        var edge = new GroupEdge
        {
            ChildGroupId = child.Id,
            ParentGroupId = parent.Id
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.Groups.AddRange(child, parent);
            db.GroupEdges.Add(edge);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{BasePath}/{edge.Id}")).StatusCode);
        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        Assert.Empty(await verifyDb.GroupEdges.ToListAsync());
        Assert.Equal(2, await verifyDb.Groups.IgnoreQueryFilters().CountAsync());
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Delete_missing_or_invalid_id_returns_not_found(string id)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{BasePath}/{id}")).StatusCode);
    }

    [Fact]
    public async Task Delete_returns_conflict_on_concurrent_delete()
    {
        var edge = new GroupEdge
        {
            ChildGroupId = Guid.NewGuid(),
            ParentGroupId = Guid.NewGuid()
        };
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
            db.GroupEdges.Add(edge);
            await db.SaveChangesAsync();
        }

        factory.ConcurrencyInterceptor.FailDelete = true;
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{BasePath}/{edge.Id}")).StatusCode);
        using var verifyScope = factory.Services.CreateScope();
        Assert.True(await verifyScope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().GroupEdges.AnyAsync(x => x.Id == edge.Id));
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class EdgeApplication : WebApplicationFactory<Program>
    {
        private readonly string databaseName = Guid.NewGuid().ToString();
        public DeleteConcurrencyInterceptor ConcurrencyInterceptor { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:AuthGraph", "Host=localhost;Database=unused;Username=unused;Password=unused");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<AuthGraphDbContext>>();
                services.RemoveAll<IDbContextOptionsConfiguration<AuthGraphDbContext>>();
                services.AddDbContext<AuthGraphDbContext>(options => options.UseInMemoryDatabase(databaseName).AddInterceptors(new AuditableInterceptor(), ConcurrencyInterceptor));
            });
        }
    }

    private sealed class DeleteConcurrencyInterceptor : SaveChangesInterceptor
    {
        public bool FailDelete { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (FailDelete && eventData.Context!.ChangeTracker.Entries<GroupEdge>().Any(entry => entry.State == EntityState.Deleted))
                throw new DbUpdateConcurrencyException("Simulated concurrent delete.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}

public class GroupEdgeByIdGetRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/group-edges";
    private readonly EdgeApplication factory = new();
    private readonly HttpClient client;
    public GroupEdgeByIdGetRouteTests()
    {
        client = factory.CreateClient();
    }

    [Theory]
    [InlineData(GroupStatus.Active, GroupStatus.Active)]
    [InlineData(GroupStatus.Disabled, GroupStatus.Deleted)]
    [InlineData(GroupStatus.Deleted, GroupStatus.Disabled)]
    public async Task Get_returns_exact_edge_dto_for_non_deleted_groups(GroupStatus childStatus, GroupStatus parentStatus)
    {
        var child = new Group
        {
            Name = "child",
            Status = childStatus
        };
        var parent = new Group
        {
            Name = "parent",
            Status = parentStatus
        };
        var edge = new GroupEdge
        {
            ChildGroupId = child.Id,
            ParentGroupId = parent.Id,
            CreatedAt = new DateTimeOffset(2023, 1, 2, 3, 4, 5, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2024, 2, 3, 4, 5, 6, TimeSpan.Zero)
        };
        await Seed(child, parent, edge);
        var response = await client.GetAsync($"{BasePath}/{edge.Id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<GroupEdgeByIdResponse>();
        Assert.Equal(new GroupEdgeByIdResponse(edge.Id, child.Id, parent.Id, edge.CreatedAt, edge.UpdatedAt), dto);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(new[] { "childGroupId", "createdAt", "id", "parentGroupId", "updatedAt" }, json.RootElement.EnumerateObject().Select(property => property.Name).OrderBy(name => name));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Get_returns_not_found_when_either_group_is_soft_deleted(bool childDeleted, bool parentDeleted)
    {
        var child = new Group
        {
            Name = "child",
            DeletedAt = childDeleted ? DateTimeOffset.UtcNow : null
        };
        var parent = new Group
        {
            Name = "parent",
            DeletedAt = parentDeleted ? DateTimeOffset.UtcNow : null
        };
        var edge = new GroupEdge
        {
            ChildGroupId = child.Id,
            ParentGroupId = parent.Id
        };
        await Seed(child, parent, edge);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{edge.Id}")).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Get_returns_not_found_when_either_group_is_missing(bool childMissing)
    {
        var child = new Group
        {
            Name = "child"
        };
        var parent = new Group
        {
            Name = "parent"
        };
        var edge = new GroupEdge
        {
            ChildGroupId = child.Id,
            ParentGroupId = parent.Id
        };
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Groups.Add(childMissing ? parent : child);
        db.GroupEdges.Add(edge);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{edge.Id}")).StatusCode);
    }

    [Fact]
    public async Task Get_returns_not_found_for_unknown_or_invalid_id()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{BasePath}/invalid")).StatusCode);
    }

    private async Task Seed(Group child, Group parent, GroupEdge edge)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Groups.AddRange(child, parent);
        db.GroupEdges.Add(edge);
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class EdgeApplication : WebApplicationFactory<Program>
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

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AUTHGRAPH_POSTGRES_TEST_CONNECTION_STRING")))
            Skip = "Set AUTHGRAPH_POSTGRES_TEST_CONNECTION_STRING to run the real PostgreSQL concurrency test.";
    }
}

public sealed class GroupEdgeCreatePostgresTests
{
    [PostgresFact]
    public async Task Opposite_edges_racing_are_serialized_and_remain_acyclic()
    {
        var connectionString = Environment.GetEnvironmentVariable("AUTHGRAPH_POSTGRES_TEST_CONNECTION_STRING")!;
        var schema = "edge_test_" + Guid.NewGuid().ToString("N");
        var scopedConnectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            SearchPath = schema,
            ApplicationName = schema
        }.ConnectionString;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await using var admin = new NpgsqlConnection(connectionString);
        await admin.OpenAsync(timeout.Token);
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin))
            await create.ExecuteNonQueryAsync(timeout.Token);
        try
        {
            using var factory = new PostgresApp(scopedConnectionString);
            using var client = factory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(30);
            var a = new Group
            {
                Name = "a"
            };
            var b = new Group
            {
                Name = "b"
            };
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
                await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(timeout.Token);
                db.Groups.AddRange(a, b);
                await db.SaveChangesAsync(timeout.Token);
            }

            await using var holder = new NpgsqlConnection(scopedConnectionString);
            await holder.OpenAsync(timeout.Token);
            await using var transaction = await holder.BeginTransactionAsync(timeout.Token);
            await using (var takeLock = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", holder, transaction))
            {
                takeLock.Parameters.AddWithValue("key", GroupEdgeRoutes.GraphAdvisoryLockKey);
                await takeLock.ExecuteNonQueryAsync(timeout.Token);
            }

            var first = client.PostAsJsonAsync("/api/v1/group-edges", new CreateGroupEdgeRequest(a.Id, b.Id), timeout.Token);
            var second = client.PostAsJsonAsync("/api/v1/group-edges", new CreateGroupEdgeRequest(b.Id, a.Id), timeout.Token);
            try
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                wait.CancelAfter(TimeSpan.FromSeconds(15));
                while (true)
                {
                    await using var query = new NpgsqlCommand("SELECT count(*) FROM pg_locks l JOIN pg_stat_activity a ON l.pid = a.pid WHERE a.application_name = @app AND l.locktype = @type AND NOT l.granted AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND l.classid::bigint = @high AND l.objid::bigint = @low AND l.objsubid = 1", admin);
                    query.Parameters.AddWithValue("type", "advisory");
                    query.Parameters.AddWithValue("app", schema);
                    query.Parameters.AddWithValue("high", (GroupEdgeRoutes.GraphAdvisoryLockKey >> 32) & 0xffffffffL);
                    query.Parameters.AddWithValue("low", GroupEdgeRoutes.GraphAdvisoryLockKey & 0xffffffffL);
                    if ((long)(await query.ExecuteScalarAsync(wait.Token))! >= 2)
                        break;
                    await Task.Delay(100, wait.Token);
                }
            }
            finally
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }

            var responses = await Task.WhenAll(first, second).WaitAsync(timeout.Token);
            Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.Created));
            Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.Conflict));
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
                var edge = Assert.Single(await db.GroupEdges.AsNoTracking().ToListAsync(timeout.Token));
                Assert.True((edge.ChildGroupId == a.Id && edge.ParentGroupId == b.Id) || (edge.ChildGroupId == b.Id && edge.ParentGroupId == a.Id));
            }

            foreach (var response in responses)
                response.Dispose();
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA IF EXISTS {schema} CASCADE", admin)
            {
                CommandTimeout = 10
            };
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private sealed class PostgresApp(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("ConnectionStrings:AuthGraph", connectionString);
    }
}

public class GroupEdgeByKeyGetRouteTests : IDisposable
{
    private const string BasePath = "/api/v1/group-edges/by-key";
    private readonly EdgeApplication factory = new();
    private readonly HttpClient client;
    public GroupEdgeByKeyGetRouteTests() => client = factory.CreateClient();
    [Fact]
    public async Task Get_returns_only_exact_direct_pair_with_expected_fields()
    {
        var child = new Group
        {
            Name = "child"
        };
        var parent = new Group
        {
            Name = "parent"
        };
        var other = new Group
        {
            Name = "other"
        };
        var ancestor = new Group
        {
            Name = "ancestor"
        };
        var edge = new GroupEdge
        {
            ChildGroupId = child.Id,
            ParentGroupId = parent.Id,
            CreatedAt = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero),
            UpdatedAt = new DateTimeOffset(2021, 2, 3, 4, 5, 6, TimeSpan.Zero)
        };
        await Seed([child, parent, other, ancestor], [edge, new GroupEdge { ChildGroupId = child.Id, ParentGroupId = other.Id }, new GroupEdge { ChildGroupId = other.Id, ParentGroupId = parent.Id }, new GroupEdge { ChildGroupId = parent.Id, ParentGroupId = ancestor.Id }]);
        var response = await client.GetAsync(Path(child.Id, parent.Id));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<GroupEdgeByKeyResponse>();
        Assert.Equal(new GroupEdgeByKeyResponse(edge.Id, child.Id, parent.Id, edge.CreatedAt, edge.UpdatedAt), result);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(5, json.RootElement.EnumerateObject().Count());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path(parent.Id, child.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path(child.Id, ancestor.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path(child.Id, Guid.NewGuid()))).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?childGroupId=6da5a2a3-6888-4a80-9f88-400af7f4aa00")]
    [InlineData("?parentGroupId=6da5a2a3-6888-4a80-9f88-400af7f4aa00")]
    [InlineData("?childGroupId=invalid&parentGroupId=6da5a2a3-6888-4a80-9f88-400af7f4aa00")]
    [InlineData("?childGroupId=6da5a2a3-6888-4a80-9f88-400af7f4aa00&parentGroupId=invalid")]
    [InlineData("?childGroupId=&parentGroupId=6da5a2a3-6888-4a80-9f88-400af7f4aa00")]
    public async Task Get_rejects_missing_or_invalid_query_parameters(string query)
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(BasePath + query)).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Get_hides_edges_with_a_soft_deleted_endpoint(bool deleteChild)
    {
        var child = new Group
        {
            Name = "child",
            DeletedAt = deleteChild ? DateTimeOffset.UtcNow : null
        };
        var parent = new Group
        {
            Name = "parent",
            DeletedAt = deleteChild ? null : DateTimeOffset.UtcNow
        };
        await Seed([child, parent], [new GroupEdge { ChildGroupId = child.Id, ParentGroupId = parent.Id }]);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Path(child.Id, parent.Id))).StatusCode);
    }

    [Theory]
    [InlineData(GroupStatus.Disabled)]
    [InlineData(GroupStatus.Deleted)]
    public async Task Get_does_not_filter_non_active_groups_without_deleted_at(GroupStatus status)
    {
        var child = new Group
        {
            Name = "child",
            Status = status
        };
        var parent = new Group
        {
            Name = "parent",
            Status = status
        };
        await Seed([child, parent], [new GroupEdge { ChildGroupId = child.Id, ParentGroupId = parent.Id }]);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path(child.Id, parent.Id))).StatusCode);
    }

    private static string Path(Guid child, Guid parent) => $"{BasePath}?childGroupId={child}&parentGroupId={parent}";
    private async Task Seed(Group[] groups, GroupEdge[] edges)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Groups.AddRange(groups);
        db.GroupEdges.AddRange(edges);
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class EdgeApplication : WebApplicationFactory<Program>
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
                services.AddDbContext<AuthGraphDbContext>(options => options.UseInMemoryDatabase(databaseName));
            });
        }
    }
}

public sealed class GroupEdgeCreateRouteTests : IDisposable
{
    private const string Path = "/api/v1/group-edges";
    private readonly TestApp factory = new();
    private readonly HttpClient client;
    public GroupEdgeCreateRouteTests() => client = factory.CreateClient();
    private async Task Seed(Group[] groups, params GroupEdge[] edges)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>();
        db.Groups.AddRange(groups);
        db.GroupEdges.AddRange(edges);
        await db.SaveChangesAsync();
    }

    private Task<HttpResponseMessage> Post(Guid child, Guid parent) => client.PostAsJsonAsync(Path, new CreateGroupEdgeRequest(child, parent));
    private static GroupEdge Edge(Group child, Group parent) => new()
    {
        ChildGroupId = child.Id,
        ParentGroupId = parent.Id
    };
    [Fact]
    public async Task Creates_edge_with_location_and_audit_fields_for_disabled_groups()
    {
        var a = new Group
        {
            Name = "a",
            Status = GroupStatus.Disabled
        };
        var b = new Group
        {
            Name = "b",
            Status = GroupStatus.Disabled
        };
        await Seed([a, b]);
        var before = DateTimeOffset.UtcNow;
        var response = await Post(a.Id, b.Id);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = Assert.IsType<GroupEdgeCreateResponse>(await response.Content.ReadFromJsonAsync<GroupEdgeCreateResponse>());
        Assert.NotEqual(Guid.Empty, body.Id);
        Assert.Equal(a.Id, body.ChildGroupId);
        Assert.Equal(b.Id, body.ParentGroupId);
        Assert.InRange(body.CreatedAt, before, DateTimeOffset.UtcNow);
        Assert.Equal(body.CreatedAt, body.UpdatedAt);
        Assert.Equal($"{Path}/{body.Id}", response.Headers.Location?.OriginalString);
        using var scope = factory.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AuthGraphDbContext>().GroupEdges.SingleAsync();
        Assert.Equal(body.Id, stored.Id);
        Assert.Equal(body.CreatedAt, stored.CreatedAt);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Rejects_empty_ids(bool emptyChild, bool emptyParent)
    {
        var result = await Post(emptyChild ? Guid.Empty : Guid.NewGuid(), emptyParent ? Guid.Empty : Guid.NewGuid());
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        var details = await result.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(details);
        if (emptyChild)
            Assert.Contains("ChildGroupId", details.Errors.Keys);
        if (emptyParent)
            Assert.Contains("ParentGroupId", details.Errors.Keys);
    }

    [Fact]
    public async Task Rejects_self_link()
    {
        var id = Guid.NewGuid();
        var response = await Post(id, id);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull(await response.Content.ReadFromJsonAsync<ValidationProblemDetails>());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Rejects_missing_or_deleted_group(bool childMissing, bool deleted)
    {
        var a = new Group
        {
            Name = "a"
        };
        var b = new Group
        {
            Name = "b"
        };
        if (deleted)
            (childMissing ? a : b).DeletedAt = DateTimeOffset.UtcNow;
        await Seed(deleted ? [a, b] : childMissing ? [b] : [a]);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(a.Id, b.Id)).StatusCode);
    }

    [Fact]
    public async Task Duplicate_and_direct_cycle_are_conflicts()
    {
        var a = new Group
        {
            Name = "a"
        };
        var b = new Group
        {
            Name = "b"
        };
        await Seed([a, b], Edge(a, b));
        Assert.Equal(HttpStatusCode.Conflict, (await Post(a.Id, b.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(b.Id, a.Id)).StatusCode);
    }

    [Fact]
    public async Task Rejects_transitive_cycle_through_deleted_group()
    {
        var a = new Group
        {
            Name = "a"
        };
        var b = new Group
        {
            Name = "b",
            DeletedAt = DateTimeOffset.UtcNow
        };
        var c = new Group
        {
            Name = "c"
        };
        await Seed([a, b, c], Edge(a, b), Edge(b, c));
        Assert.Equal(HttpStatusCode.Conflict, (await Post(c.Id, a.Id)).StatusCode);
    }

    [Fact]
    public async Task Allows_diamond_dag()
    {
        var a = new Group
        {
            Name = "a"
        };
        var b = new Group
        {
            Name = "b"
        };
        var c = new Group
        {
            Name = "c"
        };
        var d = new Group
        {
            Name = "d"
        };
        await Seed([a, b, c, d], Edge(a, b), Edge(a, c), Edge(b, d));
        Assert.Equal(HttpStatusCode.Created, (await Post(c.Id, d.Id)).StatusCode);
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation)]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation)]
    public async Task Maps_known_database_failures_to_conflict(string sqlState)
    {
        var a = new Group
        {
            Name = "a"
        };
        var b = new Group
        {
            Name = "b"
        };
        await Seed([a, b]);
        factory.Failure.SqlState = sqlState;
        Assert.Equal(HttpStatusCode.Conflict, (await Post(a.Id, b.Id)).StatusCode);
    }

    [Fact]
    public async Task Unrelated_database_failure_is_not_hidden()
    {
        var a = new Group
        {
            Name = "a"
        };
        var b = new Group
        {
            Name = "b"
        };
        await Seed([a, b]);
        factory.Failure.SqlState = PostgresErrorCodes.CheckViolation;
        Assert.Equal(HttpStatusCode.InternalServerError, (await Post(a.Id, b.Id)).StatusCode);
    }

    public void Dispose()
    {
        client.Dispose();
        factory.Dispose();
    }

    private sealed class FailureInterceptor : SaveChangesInterceptor
    {
        public string? SqlState { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (SqlState is not null)
                throw new DbUpdateException("Injected failure", new PostgresException("Injected", "ERROR", "ERROR", SqlState));
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class TestApp : WebApplicationFactory<Program>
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
