using System.Net;
using System.Net.Http.Json;
using AuthGraph.Infrastructure;
using AuthGraph.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AuthGraph.Tests;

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
        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsJsonAsync(BasePath, new { ExternalId = "alice" })).StatusCode);

        var response = await client.PostAsJsonAsync(BasePath, new { ExternalId = " alice " });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task List_returns_active_identities_in_creation_order()
    {
        var older = new Identity { ExternalId = "older", CreatedAt = DateTimeOffset.UtcNow.AddDays(-1) };
        var newer = new Identity { ExternalId = "newer", CreatedAt = DateTimeOffset.UtcNow };
        var deleted = new Identity { ExternalId = "deleted", DeletedAt = DateTimeOffset.UtcNow };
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

        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsJsonAsync(BasePath, new { ExternalId = "alice" })).StatusCode);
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
                services.AddDbContext<AuthGraphDbContext>(options =>
                    options.UseInMemoryDatabase(databaseName));
            });
        }
    }
}
