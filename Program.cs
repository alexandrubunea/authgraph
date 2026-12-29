using Microsoft.EntityFrameworkCore;
using AuthGraph.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Database connection
var connectionString = builder.Configuration.GetConnectionString("AuthGraph")
    ?? throw new InvalidOperationException("Connection string 'AuthGraph' not found.");

builder.Services.AddDbContext<AuthGraphDbContext>(options => options.UseNpgsql(connectionString));

// Build the application
var app = builder.Build();

await app.RunAsync();