using Api.Auth;
using Api.Middleware;
using System.Text.Json.Serialization;
using Infrastructure;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("QuorumLock");
builder.Services.AddQuorumLockUseCases(builder.Configuration);
builder.Services.AddApiAuthentication(builder.Configuration);
builder.Services.AddControllers().AddJsonOptions(options =>
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddCors(options => options.AddPolicy("FrontendDevelopment", policy => policy
        .WithOrigins("http://localhost:5173", "http://127.0.0.1:5173")
        .WithMethods("GET", "POST", "PUT", "DELETE")
        .WithHeaders("Authorization", "Content-Type", "Idempotency-Key")));
}

var app = builder.Build();

var seedDemoData = app.Configuration.GetValue<bool>("DemoData:Enabled");
var applyMigrations = app.Configuration.GetValue<bool>("Database:ApplyMigrations");
if (applyMigrations || seedDemoData)
{
    if (string.IsNullOrWhiteSpace(connectionString))
        throw new InvalidOperationException("Set ConnectionStrings:QuorumLock to initialize the database.");

    var password = app.Configuration["DemoData:Password"];
    if (seedDemoData && string.IsNullOrWhiteSpace(password))
        throw new InvalidOperationException("Set DemoData:Password to seed the demo database.");

    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
    if (seedDemoData)
        await DemoDatabaseSeeder.SeedAsync(db, password!, TimeProvider.System.GetUtcNow());
}

app.UseExceptionHandler();
app.UseStatusCodePages(context => Results.Problem(statusCode: context.HttpContext.Response.StatusCode)
    .ExecuteAsync(context.HttpContext));
if (app.Environment.IsDevelopment())
    app.UseCors("FrontendDevelopment");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
if (app.Environment.IsDevelopment())
    app.MapOpenApi();
app.Run();

public partial class Program;
