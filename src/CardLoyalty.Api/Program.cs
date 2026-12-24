using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using CardLoyalty.Application;
using CardLoyalty.Domain.Exceptions;
using CardLoyalty.Infrastructure;
using CardLoyalty.Infrastructure.Persistence;
using CardLoyalty.Infrastructure.Seeding;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Secrets never live in appsettings.json: use appsettings.Local.json (git-ignored),
// appsettings.{Environment}.Local.json on the server, user-secrets, or environment variables.
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
builder.Configuration.AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.Local.json", optional: true, reloadOnChange: true);
builder.Configuration.AddEnvironmentVariables();

builder.Host.UseSerilog((context, services, logger) => logger
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext());

if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("Database")))
    throw new InvalidOperationException("ConnectionStrings:Database must be configured (see appsettings.Local.json.example).");

// ── Services ────────────────────────────────────────────────────────────────
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);

builder.Services.AddJwtAuthentication(builder.Configuration);
builder.Services.AddApiRateLimiting();
builder.Services.AddSwaggerWithJwt();
builder.Services.AddCors();
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database");
builder.Services.AddOutputCache(o => o.AddPolicy("Catalog", p => p.Expire(TimeSpan.FromMinutes(5)).SetVaryByQuery("*")));

builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<BrotliCompressionProvider>();
    o.Providers.Add<GzipCompressionProvider>();
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        o.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
        o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    })
    .ConfigureApiBehaviorOptions(o =>
    {
        // Malformed JSON / binding errors use the same envelope as everything else.
        o.InvalidModelStateResponseFactory = context =>
        {
            var errors = context.ModelState
                .Where(e => e.Value?.Errors.Count > 0)
                .ToDictionary(
                    e => e.Key,
                    e => e.Value!.Errors.Select(x => string.IsNullOrEmpty(x.ErrorMessage) ? "Invalid value." : x.ErrorMessage).ToArray());
            var english = context.HttpContext.Request.Headers.AcceptLanguage.ToString().StartsWith("en", StringComparison.OrdinalIgnoreCase);
            return new BadRequestObjectResult(new ApiResultModel<object>(
                Errors.Validation.Code, english ? Errors.Validation.MessageEn : Errors.Validation.MessageAr, errors));
        };
    });

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Hosting (MonsterASP / IIS) terminates TLS in front of the app.
    o.KnownProxies.Clear();
    o.KnownIPNetworks.Clear();
    foreach (var proxy in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? Array.Empty<string>())
        if (IPAddress.TryParse(proxy, out var ip))
            o.KnownProxies.Add(ip);
});

var app = builder.Build();

// ── Database: migrate + seed (idempotent) ───────────────────────────────────
if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    using var scope = app.Services.CreateScope();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IDatabaseSeeder>().SeedAsync();
    }
    catch (Exception ex)
    {
        // Keep the site up (health check will report the DB problem) instead of a 500.30.
        logger.LogCritical(ex, "Database migration/seed failed on startup");
    }
}

if (args.Contains("--seed-only", StringComparer.OrdinalIgnoreCase))
    return;

// ── Pipeline ────────────────────────────────────────────────────────────────
app.UseForwardedHeaders();
app.UseMiddleware<ExceptionMiddleware>();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseSerilogRequestLogging();
app.UseResponseCompression();

if (app.Environment.IsProduction())
    app.UseHsts();

if (app.Environment.IsDevelopment() || app.Environment.IsStaging())
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "CardLoyalty API v1");
        c.RoutePrefix = "swagger";
    });
}

// The admin web app (a Flutter build) is served from wwwroot/admin when it was deployed with the API,
// so it shares the API's address and needs no CORS. Flutter ships a few file types IIS does not know.
var webTypes = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
webTypes.Mappings[".bin"] = "application/octet-stream";
webTypes.Mappings[".frag"] = "application/octet-stream";
webTypes.Mappings[".symbols"] = "text/plain";
webTypes.Mappings[".wasm"] = "application/wasm";
// "/admin" -> "/admin/" (an endpoint would also match "/admin/" and loop, since routing ignores the slash).
app.Use(async (context, next) =>
{
    if (context.Request.Path.Value == "/admin")
    {
        context.Response.Redirect("/admin/");
        return;
    }
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = webTypes });

app.UseCors(policy =>
{
    var origins = app.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>();
    if (origins is { Length: > 0 })
        policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod();
    else if (app.Environment.IsDevelopment())
        policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
});

app.UseAuthentication();
// RateLimiting:Enabled=false is only for the integration tests (one address signs in many users).
if (app.Configuration.GetValue("RateLimiting:Enabled", true))
    app.UseRateLimiter();
app.UseAuthorization();
app.UseOutputCache();

app.MapHealthChecks("/health");
app.MapControllers();
// Admin web pages such as /admin/dashboard are app routes, not files: answer them with the app.
if (File.Exists(Path.Combine(app.Environment.WebRootPath ?? "wwwroot", "admin", "index.html")))
    app.MapFallbackToFile("admin/{*path:nonfile}", "admin/index.html");

app.MapGet("/", () => Results.Ok(new { name = "CardLoyalty API", status = "ok" })).ExcludeFromDescription();

await app.RunAsync();

/// <summary>Exposed for integration tests (WebApplicationFactory).</summary>
public partial class Program { }
