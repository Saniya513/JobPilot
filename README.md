# JobPilot

[![CI](https://github.com/Saniya513/JobPilot/actions/workflows/ci.yml/badge.svg)](https://github.com/Saniya513/JobPilot/actions/workflows/ci.yml)

**Live demo:** https://jobpilot-u2h9.onrender.com (create an account to try it; use made-up details). It's on a free plan, so the first load can take about a minute.

A job application tracker with a Kanban board, built with ASP.NET Core. You add the jobs you're applying to, drag them through stages, set follow-up reminders, and check how well your resume fits a posting.

The AI part scores a resume against a job description and drafts a cover letter. Online it uses a free model on OpenRouter, on my PC a local model through Ollama, and it also works with a Claude API key. With no AI set up, it falls back to a keyword matcher and a template letter.

![JobPilot board](docs/board.png)

| Sign in | Application panel |
|---|---|
| ![Sign in](docs/login.png) | ![Application panel](docs/application-panel.png) |

## Features

- Accounts with JWT access tokens and rotating refresh tokens, plus password reset by email
- Kanban board: drag a card to change its stage, and every move is kept in the history
- Import a job from its posting URL (reads the page's JSON-LD, falls back to Claude if a key is set, or meta tags)
- Follow-up reminders, with overdue and upcoming lists
- Resume vs job description matching: score, matched and missing skills, suggestions
- Cover letter drafts you can edit and save
- Stats per stage and a response rate

Stack: C# 12, .NET 8, ASP.NET Core Web API, EF Core 8, SQLite (or PostgreSQL), OpenAI-compatible API (OpenRouter / Ollama), Anthropic C# SDK, vanilla JS, xUnit, Docker, GitHub Actions.

## Running it

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
git clone https://github.com/Saniya513/JobPilot.git
cd JobPilot
dotnet run --project src/JobPilot.Api
```

The board is at http://localhost:5080 and Swagger is at http://localhost:5080/swagger. A SQLite file `jobpilot.db` is created on first run. There are example requests in `src/JobPilot.Api/JobPilot.Api.http`.

To turn on the Claude features:

```bash
cd src/JobPilot.Api
dotnet user-secrets init
dotnet user-secrets set ANTHROPIC_API_KEY "sk-ant-..."
```

Or, for free, use a local model through [Ollama](https://ollama.com): install it, run `ollama pull qwen2.5:7b`, and set `Ollama__BaseUrl=http://localhost:11434`. Claude wins if both are set. A 7B model on a laptop takes from a few seconds to a minute per answer, and if Ollama isn't running the app falls back to the keyword matcher and template letter.

Each user gets 50 Claude calls a day (`Ai:DailyLimitPerUser`, 0 = no limit). Repeat requests with the same input come from a cache table and don't count.

Other settings:

| Setting | What it does |
|---|---|
| `Database__Provider=Postgres` + `ConnectionStrings__JobPilot` | Use PostgreSQL instead of SQLite |
| `Email__Host`, `Email__Port`, `Email__Username`, `Email__Password`, `Email__From` | SMTP for reset emails. Without it the email is printed to the console |
| `App__PublicUrl` | Base URL for links in emails |
| `Jwt__Key` | Token signing key, required outside development |
| `Ollama__BaseUrl`, `Ollama__Model`, `Ollama__TimeoutSeconds` | Local AI through Ollama (default model `qwen2.5:7b`, 300 s timeout) |
| `Ollama__ApiKey`, `Ollama__FallbackModels` | Use a hosted OpenAI-compatible API instead, such as OpenRouter, with backup models to try when one is busy |

Docker Compose (copy `.env.example` to `.env` first):

```bash
docker compose up --build
```

The app is at http://localhost:8080 and reaches Ollama on your computer at `host.docker.internal`. Data is kept in the `jobpilot-data` volume. Plain Docker works too:

```bash
docker build -t jobpilot .
docker run -p 8080:8080 -e Jwt__Key="$(openssl rand -base64 48)" -v jobpilot-data:/data jobpilot
```

Deploying for free (Render + Neon, with OpenRouter's free models for the AI) or to Azure is in [DEPLOY.md](DEPLOY.md).

## Tests

```bash
dotnet test
JOBPILOT_TEST_POSTGRES="Host=localhost;Username=postgres;Password=postgres" dotnet test   # against Postgres
```

Most tests start the API with `WebApplicationFactory` and call it over HTTP. The Claude tests use a fake HTTP handler, so they don't need a key. CI runs everything on SQLite and on Postgres.

## How it works

```
Browser (wwwroot/app.js) ──fetch──> Controllers ──> JobPilotDbContext (EF Core) ──> SQLite / PostgreSQL
                                        │
                                        └──> IResumeMatcher / ICoverLetterWriter
                                               ├─ Claude (when a key is set), behind a cache + daily limit
                                               ├─ Ollama / OpenRouter (OpenAI-compatible)
                                               └─ keyword matcher / template (offline fallback)
```

A few things worth pointing out:

- **Per-user data.** Every query goes through an EF Core global query filter on `UserId`, so a controller can't return someone else's rows by forgetting a `Where`. Asking for another user's application gives a 404.
- **Refresh token rotation.** Access tokens last 15 minutes. Refresh tokens are stored as SHA-256 hashes and work once; if a used one comes back, all of that user's sessions are revoked.
- **Password reset.** The link is built from `App:PublicUrl`, not the request's `Host` header, and the token goes after the `#` so it never reaches server logs.
- **Job import and SSRF.** The importer checks the resolved IP when the connection opens and refuses private, loopback and link-local addresses.
- **AI fallback.** If an AI call fails, the keyword matcher or the template answers instead. The `provider` field on each result says which one it was.
- **Daily AI limit.** One `UPDATE ... WHERE Count < limit`, so two requests at the same moment can't both get past it.

The full endpoint list is in Swagger.

The board is plain HTML, CSS and JavaScript in `wwwroot`. Its font (IBM Plex Sans, under the SIL Open Font License) is kept in `wwwroot/fonts`, so nothing loads from outside.

## Known limitations

- Migrations run on startup, which is fine for one instance but could race with several.
- The login rate limiter is in memory, so each server counts separately.
- Logging out doesn't kill the current access token; it just stops working within 15 minutes.
- LinkedIn and Indeed block automated reading, so for those you paste the description in yourself.

## Next

- Email reminders for follow-ups that are due
- Show how many AI requests are left on the board
