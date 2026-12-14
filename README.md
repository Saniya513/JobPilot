# JobPilot

**An AI job search assistant built with C# and ASP.NET Core.**

Job hunting means keeping track of many applications, stages and follow-ups. JobPilot is a REST API with a Kanban-board web app on top. It keeps all of that in one place, and uses AI to tell you how well your resume fits a job posting, what to change, and to draft a cover letter.

![JobPilot board](docs/board.png)

| Sign in | Application panel: match score and saved cover letter |
|---|---|
| ![Sign in](docs/login.png) | ![Application panel](docs/application-panel.png) |

- Sign up and log in: each person sees only their own applications and resumes. Forgot your password? Get a reset link by email
- Import a job by pasting its posting link: company, role, location, salary and description are filled in for you (Claude reads pages that have no structured data)
- Track applications and move them through stages (Saved → Applied → Screening → Interviewing → Offer …), with a full history of every move
- Set follow-up reminders and see what's overdue or due this week
- Save your resumes and score them against a job description, with matched skills, missing skills and suggested edits
- Draft a cover letter for any application from your saved resume, in a professional, friendly or concise tone, then edit and keep it
- Pipeline stats: how many applications are in each stage and your response rate
- A Kanban board in the browser: drag a card to a new column to move it to that stage

**Stack:** C# 12 · .NET 8 · ASP.NET Core Web API · JWT access + refresh tokens · Entity Framework Core 8 · SQLite or PostgreSQL · Claude API (Anthropic C# SDK) · HTML/CSS/JavaScript · xUnit · Swagger · Docker · GitHub Actions

---

## Run it

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
git clone https://github.com/Saniya513/JobPilot.git
cd JobPilot
dotnet run --project src/JobPilot.Api
```

Open **http://localhost:5080** for the board. Create an account (it stays on your computer), then click **+ New application** to add a job, **Resumes** to save a resume, and click any card to open its panel: change stage, add follow-ups, score your resume and draft a cover letter.

Open **http://localhost:5080/swagger** to see the raw API. Swagger lists every endpoint and lets you send requests from the browser. Call `POST /api/auth/register` or `/api/auth/login`, copy the `token` from the answer, click **Authorize** at the top and paste it in; after that every request is sent as you. The database file `jobpilot.db` is created on first run.

`src/JobPilot.Api/JobPilot.Api.http` has ready-made example requests you can send from VS Code (REST Client extension), Rider or Visual Studio.

### Turning on AI (Claude)

Without any setup, resume matching uses a built-in keyword matcher and cover letters use a built-in template. To use Claude instead, give the app an Anthropic API key:

```bash
cd src/JobPilot.Api
dotnet user-secrets init
dotnet user-secrets set ANTHROPIC_API_KEY "sk-ant-..."
```

(or set the `ANTHROPIC_API_KEY` environment variable). Every match result says which matcher produced it in its `provider` field: `claude` or `keyword`. Cover letters do the same: `claude` or `template`.

Each user can make **50 Claude calls a day** (change it with `Ai:DailyLimitPerUser`; `0` means no limit). Repeated questions are answered from saved results and don't count.

### Using PostgreSQL instead of SQLite

SQLite needs no setup, so it stays the default. To use PostgreSQL, set two settings (environment variables shown):

```bash
export Database__Provider=Postgres
export ConnectionStrings__JobPilot="Host=localhost;Database=jobpilot;Username=postgres;Password=postgres"
dotnet run --project src/JobPilot.Api
```

The tables are created on first run. A URL like `postgres://user:pass@host:5432/db` (what Render and Heroku give you) works too.

### Password reset emails

Without an email server, the reset email is printed in the app's console log, so you can copy the link from there when running locally. To send real emails, set `Email:Host`, `Email:Port`, `Email:Username`, `Email:Password` and `Email:From` to any SMTP service (SendGrid, Mailgun, Brevo, Gmail with an app password). On a public server also set `App:PublicUrl` (e.g. `https://jobpilot.onrender.com`) so links point to the right place; Render and Azure fill it in automatically.

### Run it in Docker

```bash
docker build -t jobpilot .
docker run -p 8080:8080 -e Jwt__Key="$(openssl rand -base64 48)" -v jobpilot-data:/data jobpilot
```

Then open http://localhost:8080. To put it online, see **[DEPLOY.md](DEPLOY.md)**.

### Run the tests

```bash
dotnet test
```

To run the same tests against PostgreSQL (CI does both), point them at a server: each test class creates its own database and deletes it afterwards.

```bash
JOBPILOT_TEST_POSTGRES="Host=localhost;Username=postgres;Password=postgres" dotnet test
```

---

## How it's built

### The big picture

```
 HTTP request (Swagger, curl, a frontend)
        │
        ▼
 ┌──────────────────┐   ASP.NET Core routes the request to a controller action
 │   Controllers    │   and checks the JSON body against the DTO's rules.
 └──────┬───────────┘
        │ uses
        ▼
 ┌──────────────────┐        ┌──────────────────────────────┐
 │ JobPilotDbContext│        │  IResumeMatcher (a service)  │
 │  (EF Core)       │        │  Budgeted wrapper: cache +   │
 └──────┬───────────┘        │  daily limit, around Claude  │
        │ SQL                │  or KeywordResumeMatcher     │
        ▼                    └─────────────┬────────────────┘
   SQLite file (default)                   │ HTTPS (only with an API key)
   or PostgreSQL server                    ▼
                                      Claude API
```

### Project layout

```
JobPilot.sln
├── src/JobPilot.Api/
│   ├── Program.cs            Startup: registers services, database, Swagger; picks the AI services
│   ├── Controllers/          The HTTP endpoints
│   │   ├── AuthController.cs           register, login, refresh, logout, forgot/reset password, who am I
│   │   ├── AiUsageController.cs        how many AI calls you have left today
│   │   ├── ApplicationsController.cs   applications, stage changes, history, stats
│   │   ├── FollowUpsController.cs      follow-up reminders
│   │   └── MatchingController.cs       resumes, resume-to-job matching, cover letters
│   ├── Models/               Database entities (one class = one table)
│   ├── Dtos/                 Shapes of request and response JSON
│   ├── Data/JobPilotDbContext.cs       EF Core's view of the database
│   ├── Data/DatabaseSetup.cs           Picks SQLite or PostgreSQL from configuration
│   ├── Migrations/           Generated code that creates/updates the tables (SQLite)
│   ├── Migrations/Postgres/  The same, for PostgreSQL
│   ├── Services/             Auth (tokens, refresh sessions, email), job import, AI: matchers, cover letter writers,
│   │                         job page reader, cache and daily limit
│   └── wwwroot/              The board web app (index.html, styles.css, app.js), served at "/"
├── tests/JobPilot.Tests/     xUnit tests: unit tests + full API tests
├── render.yaml               One-click Render setup (app + PostgreSQL)
└── .github/workflows/        CI (tests on SQLite and PostgreSQL, Docker build) and the Azure deploy
```

### The layers, one at a time

**Models (entities).** Plain C# classes that EF Core maps to tables:

| Entity | What it stores |
|---|---|
| `JobApplication` | Company, position, location, link, job description, salary range, current `Status`, notes |
| `StageEvent` | One stage change: from, to, when, optional note. Together these are the application's history |
| `FollowUp` | A reminder tied to an application: title, due date, done or not |
| `Resume` | A named resume's text |
| `MatchResult` | A score (0–100), matched skills, missing skills, suggestions, summary, and which matcher made it |
| `User` | Email, display name, password hash |
| `RefreshToken` / `PasswordResetToken` | Hashes of sign-in refresh tokens and reset links, with expiry and when they were used |
| `AiCacheEntry` | A saved Claude answer, keyed by a hash of the question |
| `AiUsage` | How many Claude calls a user made on a given day |

An application *has many* stage events, follow-ups and match results. Deleting an application deletes those too (cascade delete).

**DbContext.** `JobPilotDbContext` tells EF Core about the entities and their relationships. A few deliberate choices:
- Statuses are stored as text (`"Interviewing"`), not numbers, so the database is readable and adding a new status can't silently shift the meaning of old rows.
- SQLite has no list column type, so skill lists are stored as JSON text with a value converter.
- Indexes on `Status` and on `(IsCompleted, DueAt)` keep the most common filters fast.
- Every date is stored as UTC (a value converter makes sure of it), which PostgreSQL's `timestamp with time zone` requires.

**SQLite or PostgreSQL.** SQLite is a single file inside the app: perfect for one small server, but only one process can write at a time and the file lives on that one machine, so you can't run two copies of the app behind a load balancer. PostgreSQL is a separate database server that many app instances can share. Because every query goes through EF Core, the controllers don't change at all: `DatabaseSetup.AddJobPilotDatabase` reads `Database:Provider` and calls either `UseSqlite(...)` or `UseNpgsql(...)`. The only thing that differs is the migrations, because each database speaks its own SQL dialect, so there are two sets (see below). CI runs the full test suite against both.

**Migrations.** `dotnet ef migrations add <Name>` compares the models to the last snapshot and generates the SQL changes. On startup the app applies any pending migrations, so the database is always up to date. EF Core keeps one set of migrations per `DbContext` class, so PostgreSQL gets a tiny subclass, `PostgresJobPilotDbContext`, with the same model and its own folder. After changing a model, add a migration for each:

```bash
dotnet ef migrations add <Name> --project src/JobPilot.Api --context JobPilot.Api.Data.JobPilotDbContext
dotnet ef migrations add <Name> --project src/JobPilot.Api --context JobPilot.Api.Data.PostgresJobPilotDbContext --output-dir Migrations/Postgres
```

**DTOs.** Controllers never send entities straight out as JSON. Requests come in as DTOs (`CreateApplicationRequest`, etc.) with validation attributes like `[Required]` and `[MaxLength(200)]`, and responses go out as DTOs. That keeps the API's shape stable even if the database changes, stops clients from setting fields they shouldn't (like `Id` or `CreatedAt`), and avoids loops when serialising related entities.

**Controllers.** Each action does one job: load what it needs, change it, save, and return a DTO with the right HTTP status (`201 Created`, `404 Not Found`, `400 Bad Request`, `204 No Content`). `[ApiController]` returns a `400` with the validation errors automatically when a request body breaks a rule.

**Services and dependency injection.** Matching lives behind an interface, `IResumeMatcher`. `Program.cs` decides which implementation to register: `ClaudeResumeMatcher` when an API key is configured, otherwise `KeywordResumeMatcher`. Controllers just ask for an `IResumeMatcher`, so they don't know or care which one they get. The tests use the same trick to swap in the keyword matcher, an in-memory database and a fake clock.

**TimeProvider.** Code never calls `DateTime.UtcNow` directly; it asks the injected `TimeProvider` (built into .NET 8). In tests that's a clock frozen at a known time, which is how the "overdue vs upcoming" logic can be tested reliably.

### Walking through a request

`PATCH /api/applications/3/status` with body `{ "status": "Interviewing", "note": "Phone screen Monday" }`:

1. ASP.NET Core matches the route to `ApplicationsController.ChangeStatus(3, request)` and turns the JSON into a `ChangeStatusRequest`. `"Interviewing"` becomes the `ApplicationStatus.Interviewing` enum value.
2. The action loads application 3 with its history and follow-ups. If it doesn't exist: `404`.
3. It adds a `StageEvent` from the old status to the new one, updates `Status` and `UpdatedAt`, and fills in `AppliedOn` if this is the first time it's moved past Saved.
4. `SaveChangesAsync()` — EF Core works out the SQL (`INSERT` the event, `UPDATE` the application) and runs both in one transaction.
5. The action returns the updated application as an `ApplicationDetail` DTO, which becomes JSON with status `200`.

### How the board works

The board is plain HTML, CSS and JavaScript in `src/JobPilot.Api/wwwroot/`, with no framework and no build step. ASP.NET Core serves those files (`UseDefaultFiles` + `UseStaticFiles` in `Program.cs`), so one `dotnet run` starts both the API and the app.

`app.js` only talks to the API with `fetch`, the same endpoints Swagger shows:
- On load it calls `GET /api/applications`, `GET /api/stats` and `GET /api/followups/upcoming` and draws one column per stage.
- Dragging a card to another column uses the browser's built-in drag-and-drop events, then calls `PATCH /api/applications/{id}/status`. That's the same call that records the stage history.
- Clicking a card opens a side panel built from `GET /api/applications/{id}`, with buttons for follow-ups, matching and cover letters.
- Every piece of user text goes through an `esc()` function before it's put into the page, so a company name like `<script>` shows as text instead of running.

### How accounts and login work

1. **Register** (`POST /api/auth/register`): the password is hashed with ASP.NET Core Identity's `PasswordHasher` (PBKDF2 with a random salt, many rounds). Only the hash is stored, so even someone with the database can't read passwords.
2. **Login** (`POST /api/auth/login`): the hash is checked and the API returns **two tokens**:
   - an **access token**, a JWT (JSON Web Token): a signed string that says "this is user 7, valid for 15 minutes". The signature uses the secret `Jwt:Key`, so nobody can forge or edit one.
   - a **refresh token**: a long random string (256 bits) that's valid for 30 days and can only be used for one thing, getting a new access token.
3. **Every other request** sends `Authorization: Bearer <access token>`. ASP.NET Core's JWT middleware checks the signature and expiry; controllers marked `[Authorize]` answer `401` without a valid token.
4. **Refreshing** (`POST /api/auth/refresh`): when the access token expires, the board sends the refresh token and gets a brand-new pair. The used refresh token is marked revoked, so each one works exactly once ("rotation").
5. **Data isolation**: every `JobApplication` and `Resume` has a `UserId`. `JobPilotDbContext` adds an EF Core **global query filter** (`a => a.UserId == CurrentUserId`) to every table, so every query, including ones written later, sees only the signed-in user's rows. Asking for someone else's application by id gives `404`, as if it didn't exist. A test (`Users_only_see_their_own_data`) checks this for lists, reads, deletes, stats, follow-ups and matching.
6. Login, register, refresh and password reset are rate-limited to 10 tries per minute per IP address, and a wrong email and a wrong password get the same answer, so the API doesn't reveal who has an account.

**Why two tokens instead of one?** A JWT can't be cancelled: the server doesn't look it up, it only checks the signature, so a stolen one works until it expires. Version 1 gave out 7-day JWTs, which meant a stolen token worked for a week and "sign out" only forgot it in the browser. Now the JWT lasts 15 minutes, and the long-lived part (the refresh token) *is* stored in the database, so the server can cancel it: signing out (`POST /api/auth/logout`) revokes it, and a password reset revokes all of them.

**Catching a stolen refresh token.** Because each refresh token works once, if a revoked one is ever used again, two parties have a copy: the real user and a thief. The API can't tell which is which, so it revokes every session for that user and they sign in again. (`AuthSessionService.RefreshAsync`, tested in `Reusing_an_old_refresh_token_signs_the_user_out_everywhere`.)

**Tokens are stored as hashes.** Like passwords, refresh tokens and reset links are only stored as a SHA-256 hash, so someone who reads the database can't use them. A fast hash is fine here (passwords need a slow one) because the tokens are long random values that can't be guessed.

### How password reset works

1. **Forgot password** (`POST /api/auth/forgot-password` with an email): the API always answers `202 Accepted` with the same message, whether or not the email has an account, so it can't be used to find out who uses JobPilot. If the account exists, it creates a random one-time token, saves its hash with a 1-hour expiry (older unused links stop working), and emails a link like `https://your-app/#reset-password=<token>`.
2. **Reset** (`POST /api/auth/reset-password` with the token and a new password): if the token is known, unused and not expired, the password is changed, the token is marked used, and every refresh token for that user is revoked, signing them out everywhere.
3. **The board**: "Forgot password?" on the sign-in card asks for an email; opening the emailed link shows a "Choose a new password" form.

Two details that come up in security interviews:
- **The link is built from a configured address (`App:PublicUrl`), never from the request's `Host` header.** Otherwise an attacker could request a reset for your email while sending a fake `Host: evil.com`, and you'd get a real email with a link to their site ("password reset poisoning").
- **The token is after the `#`.** Browsers never send that part of a URL to the server, so tokens don't end up in server or proxy logs.

Emails go through an `IEmailSender` interface: `SmtpEmailSender` (MailKit) when `Email:Host` is set, otherwise `LogEmailSender`, which writes the email to the console. Tests swap in a fake that records the emails, then pull the token out of the email text.

> Upgrading from version 1: the migration that adds accounts deletes rows created before accounts existed, because they have no owner.

### How importing a job works

`POST /api/applications/import` with `{ "url": "https://..." }` downloads the posting and returns its details for you to check before saving. Nothing is saved.
- Most job boards (Greenhouse, Lever, Workday, company career pages) embed a **schema.org `JobPosting`** as JSON-LD for Google Jobs. `JobPostingParser` finds it and reads the title, company, location (or "Remote"), salary range and description, turning the description's HTML into plain text with bullet points.
- **If there's no JSON-LD and an API key is set, Claude reads the page.** `JobPostingParser.PageText` strips scripts, styles and tags to get the visible text (capped at 30,000 characters), and `ClaudeJobPageExtractor` asks Claude to copy out the company, role, location, salary and description, using structured outputs so the answer always has the right shape. The prompt says to copy rather than guess, to treat the page as data and not instructions (a page could contain text aimed at the AI), and to answer `isJobPosting: false` for login walls and search pages. The result is marked `"source": "claude"`. You always review the fields before saving, so a bad read can't do harm.
- Without an API key, or if Claude can't help, it falls back to the page's `<title>` and meta tags ("Backend Developer at Acme | Careers" → role and company).
- **SSRF protection**: a server that fetches any URL a user types could be tricked into reading its own private network (like a cloud metadata service at 169.254.169.254). The importer's `ConnectCallback` checks the real IP address right before connecting and refuses loopback, private, link-local and similar ranges. Checking at connect time also stops a public hostname that resolves to a private IP.
- Pages are capped at 3 MB and 15 seconds. Some sites (LinkedIn, Indeed) block automated reading; then you paste the description yourself.

### How cover letters work

`POST /api/applications/{id}/cover-letter` with `{ "resumeId": 1, "tone": "friendly", "applicantName": "Saniya" }` writes a draft and saves it. In the board each saved letter is an editable text box with **Save edits**, **Copy** and **Delete** (`PUT` / `DELETE /api/cover-letters/{id}`).
- **Claude writer (`ClaudeCoverLetterWriter`)**: the system prompt asks for 250–350 words, grounded only in what the resume shows, and forbids inventing experience, employers or numbers. Same fallback rule as matching: if the call fails, you get the template letter instead.
- **Template writer (`TemplateCoverLetterWriter`)**: works offline. It reuses the keyword matcher to find the skills the posting and the resume share, and names up to four of them in a short letter.

### How AI matching works

`POST /api/applications/{id}/match` with `{ "resumeId": 1 }` takes the saved resume's text and the application's job description and hands them to the registered `IResumeMatcher`. The result is saved, so you can compare scores over time or across resume versions. `POST /api/match` does the same for any pasted resume and posting without saving anything.

**Claude matcher (`ClaudeResumeMatcher`).** Sends one request to the Claude API through the official Anthropic C# SDK:
- A *system prompt* tells Claude to act as a technical recruiter: judge fit on evidence in the resume rather than keywords alone, count related experience (PostgreSQL partly covers MySQL), and never suggest claiming experience the resume doesn't show.
- The job posting and resume go in the user message, wrapped in `<job_posting>` and `<resume>` tags so the model can tell them apart.
- **Structured outputs**: the request includes a JSON schema (score, matchedSkills, missingSkills, suggestions, summary). The API guarantees the reply matches that schema, so the app can deserialize it directly instead of hoping the model formatted its answer correctly.
- **Graceful fallback**: if the call fails (network, rate limit, bad key) or the model declines, the app logs a warning and returns the keyword matcher's result instead. The endpoint always answers; the `provider` field tells you which matcher produced the result.

**Keyword matcher (`KeywordResumeMatcher`).** Works offline with no API key:
1. `SkillCatalog` knows ~50 common skills and the different ways people write them (`C#` / `csharp`, `PostgreSQL` / `Postgres`, `React` / `ReactJS`).
2. It finds the skills the posting asks for, and the skills the resume shows. A resume skill also counts for skills it implies: ASP.NET Core experience counts as .NET and C#; PostgreSQL counts as SQL.
3. Score = share of the posting's skills the resume covers. Missing skills become suggestions.
4. Matching is careful about word boundaries: "Java" isn't found inside "JavaScript", "SQL" isn't double-counted inside "SQL Server", and "js" isn't found inside "Node.js".
5. If the posting names no known skills, it falls back to comparing meaningful words.

### How AI costs are kept under control

Every Claude call costs money, so two things sit in front of each one. They're "decorators": `BudgetedResumeMatcher` implements the same `IResumeMatcher` interface and wraps `ClaudeResumeMatcher`, so the controllers didn't change.

1. **Saved answers (cache).** Before calling Claude, the wrapper makes a key: a SHA-256 hash of the task, the model name and the exact input text (resume + job description). If the `AiCache` table already has that key, the saved answer is returned instantly, for free, and doesn't count toward the limit. Otherwise Claude is called and the answer saved. Changing the model or a single character of the resume gives a new key, so answers are never stale. Only real Claude answers are saved: if a call fails and the keyword fallback answers, nothing is cached and the next try asks Claude again. Job page reading is cached the same way (by page text). Cover letters are not cached, because asking again should give a fresh draft.
2. **A daily limit per user** (`Ai:DailyLimitPerUser`, default 50). The `AiUsage` table has one row per user per day. Each Claude call runs `UPDATE AiUsage SET Count = Count + 1 WHERE UserId = @me AND Day = @today AND Count < @limit` (EF Core's `ExecuteUpdateAsync`). The database checks and adds in one step, so two requests arriving at the same moment can't both slip past the limit. If no row was updated, the limit is reached and the API answers `429 Too Many Requests` with "You've used all 50 AI requests for today. The limit resets at midnight UTC." (Importing a job just falls back to meta tags instead.) `GET /api/ai/usage` shows how many you've used.

The limit is per user and counts calls that actually go to Claude; the free keyword matcher and template writer, used when no API key is set, have no limit.

### Tests

`tests/JobPilot.Tests` has these kinds of tests (88 in total), and CI runs all of them twice: on SQLite and on a real PostgreSQL server.
- **Unit tests** for the keyword matcher and skill catalog (aliases, word boundaries, implied skills, scoring), the job posting parser (JSON-LD, meta tags, salary, remote) and the SSRF address check.
- **Integration tests** that start the whole API in memory with `WebApplicationFactory`, backed by an in-memory SQLite database, and call it over HTTP exactly like a real client: creating applications, validation errors, stage history, follow-up due dates, matching, cover letters, deleting, and that the board is served at `/`. Auth tests cover register, login, bad passwords, missing tokens and that two users can't see each other's data. Each test signs in as a fresh user, and a fake web handler stands in for real job sites.
- **Session and password reset tests** (`SessionAndResetTests.cs`): refresh gives a new pair and the old token stops working, reusing a used token signs the user out everywhere, expiry and logout, only hashes stored, reset links work once, expire after an hour, only the newest works, and the forgot-password answer is the same for unknown emails.
- **AI cost tests** (`AiBudgetTests.cs`): the same question goes to Claude once, failures aren't cached, the daily limit stops the next call and resets the next day, users have separate allowances, and the API answers `429` over the limit.
- **Job import with Claude** (`ClaudeImportTests.cs`): pages without JSON-LD go to Claude with only their visible text, JSON-LD pages never do, and the meta tags are used when Claude can't help.
- **Database setup** (`DatabaseSetupTests.cs`): provider names and turning `postgres://` URLs into Npgsql connection strings.
- **Claude tests** (`ClaudeServicesTests.cs`) check the Claude matcher and cover letter writer without an API key: a fake handler plays the part of the Claude API, records what the app sends (model, JSON schema, resume and posting) and replies with canned answers. They cover good answers, out-of-range scores, refusals, answers that aren't JSON, and API errors (wrong key, rate limit, outage), where the app must fall back to the offline matcher and template.

GitHub Actions runs the build and all tests on every push and pull request, once on SQLite and once against a PostgreSQL 16 service container (`.github/workflows/ci.yml`).

---

## API reference

All routes except the `/api/auth/*` sign-in routes and `/health` need `Authorization: Bearer <access token>`.

| Method | Route | What it does |
|---|---|---|
| POST | `/api/auth/register` | Create an account, returns an access token and a refresh token |
| POST | `/api/auth/login` | Sign in, returns an access token and a refresh token |
| POST | `/api/auth/refresh` | Trade a refresh token for a new pair (each refresh token works once) |
| POST | `/api/auth/logout` | Revoke a refresh token |
| POST | `/api/auth/forgot-password` | Email a one-time reset link (always answers 202) |
| POST | `/api/auth/reset-password` | Set a new password with the link's token; signs out every session |
| GET | `/api/auth/me` | The signed-in user |
| GET | `/api/applications?status=&search=` | List applications, filter by stage or company/position |
| POST | `/api/applications` | Create an application |
| POST | `/api/applications/import` | Read a job posting link and return its details (not saved) |
| GET | `/api/applications/{id}` | One application with its stage history and follow-ups |
| PUT | `/api/applications/{id}` | Edit an application's details |
| PATCH | `/api/applications/{id}/status` | Move it to a new stage (recorded in history) |
| GET | `/api/applications/{id}/history` | Stage history |
| DELETE | `/api/applications/{id}` | Delete it and everything attached to it |
| GET | `/api/stats` | Counts per stage, response rate, follow-ups due |
| GET / POST | `/api/applications/{id}/followups` | List or add follow-ups for an application |
| GET | `/api/followups/upcoming?days=7` | Overdue and upcoming follow-ups across all applications |
| GET / PUT / DELETE | `/api/followups/{id}` | Read, edit, delete a follow-up |
| POST | `/api/followups/{id}/complete` | Mark a follow-up done |
| GET / POST | `/api/resumes` | List or save resumes |
| GET / DELETE | `/api/resumes/{id}` | Read or delete a resume |
| POST | `/api/applications/{id}/match` | Score a saved resume against this application |
| GET | `/api/applications/{id}/matches` | Past match results for this application |
| POST | `/api/match` | Score pasted resume text against a pasted job description |
| POST | `/api/applications/{id}/cover-letter` | Draft and save a cover letter from a saved resume (`tone`: professional, friendly, concise) |
| GET | `/api/applications/{id}/cover-letters` | Saved cover letters for this application |
| GET / PUT / DELETE | `/api/cover-letters/{id}` | Read, edit, delete a cover letter |
| GET | `/api/ai/usage` | AI calls used today, the daily limit, and when it resets |
| GET | `/health` | Health check for hosting providers |

## Limitations and trade-offs

Things that were limitations in earlier versions and how they were fixed:

| Was | Now |
|---|---|
| SQLite only, so one server | PostgreSQL support, chosen by configuration; SQLite stays the zero-setup default |
| 7-day tokens that couldn't be cancelled; no password reset | 15-minute access tokens, rotating refresh tokens with theft detection, password reset by email |
| Pages without JSON-LD gave only a title | Claude reads the page text and fills in the details |
| Every AI request cost money, with no cap | Saved answers for repeated questions, and a daily limit per user |
| Not deployable in one step | `render.yaml` blueprint and an Azure GitHub Actions workflow (see [DEPLOY.md](DEPLOY.md)) |

What's still true, and why it's acceptable for now:
- **Migrations run when the app starts.** Simple and fine for one instance. With several instances starting at once, they could race; then run `dotnet ef database update` (or a migration bundle) as a separate deploy step instead.
- **The rate limiter and the AI limit's "day" are simple.** The login rate limit is kept in each server's memory, so with several servers each one counts separately (a shared store like Redis would fix it). The AI limit lives in the database, so it is shared correctly.
- **The forgot-password answer is the same for every email, but its timing isn't.** Sending an email takes longer than not sending one. A background queue for emails would close that gap.
- **Signing out doesn't stop the current access token**; it just can't be refreshed, so it stops working within 15 minutes. That's the normal trade-off of JWTs.
- **The cache never expires.** That's fine because a key includes the exact input and model, so a saved answer is never wrong, only possibly unused. A clean-up job could delete old rows.
- **Some sites block automated reading** (LinkedIn, Indeed). Then you paste the description yourself.

## Ideas for what's next

- Email reminders for follow-ups that are due (the email sender is already there)
- Show "AI requests left today" on the board
- Sign in with Google or GitHub (OAuth)
