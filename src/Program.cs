using Microsoft.EntityFrameworkCore;
using AuthGraph.Infrastructure;
using AuthGraph.Infrastructure.Interceptors;
using AuthGraph.Endpoints.V1;

var builder = WebApplication.CreateBuilder(args);

// Database connection
var connectionString = builder.Configuration.GetConnectionString("AuthGraph")
    ?? throw new InvalidOperationException("Connection string 'AuthGraph' not found.");

builder.Services.AddSingleton<AuditableInterceptor>();

builder.Services.AddDbContext<AuthGraphDbContext>((sp, options) =>
{
    options.UseNpgsql(connectionString)
           .AddInterceptors(sp.GetRequiredService<AuditableInterceptor>());
});



// Build the application
var app = builder.Build();

// API v1
app.MapGroup("/api/v1/identities").MapIdentityEndpoints();
app.MapGroup("/api/v1/groups").MapGroupEndpoints();
app.MapGroup("/api/v1/actions").MapActionRoutes();
app.MapGroup("/api/v1/resources").MapResourceRoutes();
app.MapGroup("/api/v1/roles").MapRoleRoutes();
app.MapGroup("/api/v1/permissions").MapPermissionRoutes();
app.MapGroup("/api/v1/group-edges").MapGroupEdgeRoutes();
app.MapGroup("/api/v1/group-memberships").MapGroupMembershipRoutes();
app.MapGroup("/api/v1/role-assignments").MapRoleAssignmentRoutes();
app.MapGroup("/api/v1/role-permissions").MapRolePermissionRoutes();

await app.RunAsync();

public partial class Program { }
