using System.Reflection;
using System.Threading.RateLimiting;
using System.Text.Json.Serialization;
using Anthropic;
using JobPilot.Api.Data;
using JobPilot.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers(o => o.Filters.Add<AiLimitExceptionFilter>())
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new() { Title = "JobPilot API", Version = "v1", Description = "Track job applications and match resumes to postings." });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);

    // Adds the "Authorize" button to Swagger: paste the token from /api/auth/login there.
    var bearer = new OpenApiSecurityScheme
    {
        Name = "Authorization", Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT", In = ParameterLocation.Header,
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" },
    };
    o.AddSecurityDefinition("Bearer", bearer);
    o.AddSecurityRequirement(new OpenApiSecurityRequirement { [bearer] = Array.Empty<string>() });
});

var jwt = builder.Configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
if (jwt.Key.Length < 32)
    throw new InvalidOperationException("Set Jwt:Key to a random secret of at least 32 characters (environment variable Jwt__Key).");
builder.Services.AddSingleton(jwt);
builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped<AuthSessionService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false; // keep the standard "sub" claim name instead of a long Microsoft URI
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = jwt.Issuer,
        ValidAudience = jwt.Audience,
        IssuerSigningKey = jwt.SigningKey(),
        ClockSkew = TimeSpan.FromMinutes(1),
    };
});
builder.Services.AddAuthorization();

// With Email:Host set, mail goes out over SMTP; without it, emails are written to the log so reset works locally.
var email = builder.Configuration.GetSection(EmailOptions.Section).Get<EmailOptions>() ?? new EmailOptions();
builder.Services.AddSingleton(email);
builder.Services.AddSingleton(AppOptions.From(builder.Configuration));
if (string.IsNullOrWhiteSpace(email.Host)) builder.Services.AddSingleton<IEmailSender, LogEmailSender>();
else builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();

// Slow down password guessing: at most 10 login/register/reset attempts per minute per IP address.
var authPerMinute = builder.Configuration.GetValue("RateLimiting:AuthPerMinute", 10);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = authPerMinute, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddHttpClient<JobImporter>(c =>
{
    c.Timeout = TimeSpan.FromSeconds(15);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; JobPilot/1.0)");
    c.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml");
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    ConnectCallback = JobImporter.ConnectToPublicAddressOnly,
    AllowAutoRedirect = true,
    MaxAutomaticRedirections = 5,
    AutomaticDecompression = System.Net.DecompressionMethods.All,
});

builder.Services.AddHealthChecks();

// SQLite by default; PostgreSQL when Database:Provider is "Postgres".
builder.Services.AddJobPilotDatabase(builder.Configuration);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<UserToday>();

// AI: Claude when an API key is set, else a local Ollama model when Ollama:BaseUrl is set,
// else offline fallbacks (keyword matcher, template letters).
var matching = builder.Configuration.GetSection(MatchingOptions.Section).Get<MatchingOptions>() ?? new MatchingOptions();
builder.Services.AddSingleton(matching);
builder.Services.AddSingleton(builder.Configuration.GetSection(AiOptions.Section).Get<AiOptions>() ?? new AiOptions());
builder.Services.AddScoped<AiResultCache>();
builder.Services.AddScoped<AiUsageLimiter>();
var apiKey = builder.Configuration["ANTHROPIC_API_KEY"];
if (!string.IsNullOrWhiteSpace(apiKey))
{
    builder.Services.AddSingleton(new AnthropicClient { ApiKey = apiKey });
    builder.Services.AddScoped<ClaudeResumeMatcher>();
    builder.Services.AddScoped<ClaudeCoverLetterWriter>();
    builder.Services.AddScoped<ClaudeJobPageExtractor>();
    // The "Budgeted" wrappers add the saved-answer cache and the per-user daily limit around each Claude call.
    builder.Services.AddScoped<IResumeMatcher, BudgetedResumeMatcher>();
    builder.Services.AddScoped<ICoverLetterWriter, BudgetedCoverLetterWriter>();
    builder.Services.AddScoped<IJobPageExtractor, BudgetedJobPageExtractor>();
}
else if (builder.Configuration.GetSection(OllamaOptions.Section).Get<OllamaOptions>() is { Enabled: true } ollama)
{
    // No Claude key but a local Ollama model: free matching and cover letters, with the offline ones as backup.
    builder.Services.AddSingleton(ollama);
    builder.Services.AddHttpClient<OllamaClient>(c =>
    {
        c.BaseAddress = new Uri(ollama.BaseUrl.TrimEnd('/') + "/");
        c.Timeout = TimeSpan.FromSeconds(Math.Max(10, ollama.TimeoutSeconds));
    });
    builder.Services.AddScoped<IResumeMatcher, OllamaResumeMatcher>();
    builder.Services.AddScoped<ICoverLetterWriter, OllamaCoverLetterWriter>();
    builder.Services.AddScoped<IJobPageExtractor, NoJobPageExtractor>();
}
else
{
    builder.Services.AddScoped<IResumeMatcher, KeywordResumeMatcher>();
    builder.Services.AddScoped<ICoverLetterWriter, TemplateCoverLetterWriter>();
    builder.Services.AddScoped<IJobPageExtractor, NoJobPageExtractor>();
}

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<JobPilotDbContext>();
    if (db.Database.IsRelational() && db.Database.GetMigrations().Any()) db.Database.Migrate();
    else db.Database.EnsureCreated();
}

// Behind a hosting provider's proxy (Azure, Render, Fly.io), use the real client IP and scheme.
var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
forwarded.KnownNetworks.Clear();
forwarded.KnownProxies.Clear();
app.UseForwardedHeaders(forwarded);

app.UseSwagger();
app.UseSwaggerUI();
app.UseCors();
// The Kanban board in wwwroot/ is served at "/".
app.UseDefaultFiles();
app.UseStaticFiles();
// Browsers ask for /favicon.ico on their own. Answering with Job Pilot's icon stops them reusing another
// localhost app's cached icon.
app.MapGet("/favicon.ico", (IWebHostEnvironment env) =>
    Results.File(env.WebRootFileProvider.GetFileInfo("jobpilot-icon-32.png").CreateReadStream(), "image/png"))
    .ExcludeFromDescription();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHealthChecks("/health");

app.Run();

public partial class Program;
