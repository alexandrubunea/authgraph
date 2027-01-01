using Microsoft.EntityFrameworkCore;
using AuthGraph.Infrastructure;
using AuthGraph.Endpoints.V1;

var builder = WebApplication.CreateBuilder(args);

// Database connection
var connectionString = builder.Configuration.GetConnectionString("AuthGraph")
    ?? throw new InvalidOperationException("Connection string 'AuthGraph' not found.");

builder.Services.AddDbContext<AuthGraphDbContext>(options => options.UseNpgsql(connectionString));



// Build the application
var app = builder.Build();

// API v1
app.MapGroup("/api/v1/identities").MapIdentityEndpoints();
app.MapGroup("/api/v1/groups").MapGroupEndpoints();
app.MapGroup("/api/v1/actions").MapActionRoutes();

await app.RunAsync();

public partial class Program { }
