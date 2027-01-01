using AuthGraph.Infrastructure;
using AuthGraph.Infrastructure.Interceptors;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace AuthGraph.Tests;

public sealed class AuditableInterceptorRegistrationTests
{
    [Fact]
    public void Program_registers_the_auditable_interceptor_for_the_database_context()
    {
        using var factory = new InterceptorApplication();
        using var scope = factory.Services.CreateScope();
        var interceptor = scope.ServiceProvider.GetRequiredService<AuditableInterceptor>();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AuthGraphDbContext>>();
        var coreOptions = Assert.Single(options.Extensions.OfType<CoreOptionsExtension>());

        Assert.Contains(coreOptions.Interceptors!, registered => ReferenceEquals(registered, interceptor));
    }

    private sealed class InterceptorApplication : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting(
                "ConnectionStrings:AuthGraph",
                "Host=localhost;Database=unused;Username=unused;Password=unused");
        }
    }
}
