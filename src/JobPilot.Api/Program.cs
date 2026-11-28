using System.Reflection;
using System.Text.Json.Serialization;
using Anthropic;
using JobPilot.Api.Data;
using JobPilot.Api.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new() { Title = "JobPilot API", Version = "v1", Description = "Track job applications and match resumes to postings." });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
});

builder.Services.AddDbContext<JobPilotDbContext>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("JobPilot") ?? "Data Source=jobpilot.db",
        sqlite => sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)));
builder.Services.AddSingleton(TimeProvider.System);

// AI matching: use Claude when an API key is configured, otherwise the offline keyword matcher.
var matching = builder.Configuration.GetSection(MatchingOptions.Section).Get<MatchingOptions>() ?? new MatchingOptions();
builder.Services.AddSingleton(matching);
var apiKey = builder.Configuration["ANTHROPIC_API_KEY"];
if (!string.IsNullOrWhiteSpace(apiKey))
{
    builder.Services.AddSingleton(new AnthropicClient { ApiKey = apiKey });
    builder.Services.AddScoped<IResumeMatcher, ClaudeResumeMatcher>();
    builder.Services.AddScoped<ICoverLetterWriter, ClaudeCoverLetterWriter>();
}
else
{
    builder.Services.AddScoped<IResumeMatcher, KeywordResumeMatcher>();
    builder.Services.AddScoped<ICoverLetterWriter, TemplateCoverLetterWriter>();
}

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<JobPilotDbContext>();
    if (db.Database.IsRelational() && db.Database.GetMigrations().Any()) db.Database.Migrate();
    else db.Database.EnsureCreated();
}

app.UseSwagger();
app.UseSwaggerUI();
app.UseCors();
// The Kanban board in wwwroot/ is served at "/".
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapControllers();

app.Run();

public partial class Program;
