# JobPilot

**An AI job search assistant built with C# and ASP.NET Core.**

Job hunting means keeping track of many applications, stages and follow-ups. JobPilot is a REST API with a Kanban-board web app on top. It keeps all of that in one place, and uses AI to tell you how well your resume fits a job posting, what to change, and to draft a cover letter.

![JobPilot board](docs/board.png)

| Sign in | Application panel: match score and saved cover letter |
|---|---|
| ![Sign in](docs/login.png) | ![Application panel](docs/application-panel.png) |

- Sign up and log in: each person sees only their own applications and resumes
- Import a job by pasting its posting link: company, role, location, salary and description are filled in for you
- Track applications and move them through stages (Saved → Applied → Screening → Interviewing → Offer …), with a full history of every move
- Set follow-up reminders and see what's overdue or due this week
- Save your resumes and score them against a job description, with matched skills, missing skills and suggested edits
- Draft a cover letter for any application from your saved resume, in a professional, friendly or concise tone, then edit and keep it
- Pipeline stats: how many applications are in each stage and your response rate
- A Kanban board in the browser: drag a card to a new column to move it to that stage

**Stack:** C# 12 · .NET 8 · ASP.NET Core Web API · JWT authentication · Entity Framework Core 8 · SQLite · Claude API (Anthropic C# SDK) · HTML/CSS/JavaScript · xUnit · Swagger · Docker · GitHub Actions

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
 ┌──────────────────┐        ┌─────────────────────────────┐
 │  JobPilotDbContext│        │  IResumeMatcher (a service)  │
 │  (EF Core)       │        │  ClaudeResumeMatcher  or     │
 └──────┬───────────┘        │  KeywordResumeMatcher        │
        │ SQL                └─────────────┬───────────────┘
        ▼                                  │ HTTPS (only with an API key)
   jobpilot.db (SQLite)                    ▼
                                      Claude API
```

### Project layout

```
JobPilot.sln
├── src/JobPilot.Api/
│   ├── Program.cs            Startup: registers services, database, Swagger; picks the AI services
│   ├── Controllers/          The HTTP endpoints
│   │   ├── AuthController.cs           register, login, who am I
│   │   ├── ApplicationsController.cs   applications, stage changes, history, stats
│   │   ├── FollowUpsController.cs      follow-up reminders
│   │   └── MatchingController.cs       resumes, resume-to-job matching, cover letters
│   ├── Models/               Database entities (one class = one table)
│   ├── Dtos/                 Shapes of request and response JSON
│   ├── Data/JobPilotDbContext.cs       EF Core's view of the database
│   ├── Migrations/           Generated code that creates/updates the tables
│   ├── Services/             Auth (tokens, current user), job import, AI: matchers, skill catalog, cover letter writers
│   └── wwwroot/              The board web app (index.html, styles.css, app.js), served at "/"
└── tests/JobPilot.Tests/     xUnit tests: unit tests + full API tests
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

An application *has many* stage events, follow-ups and match results. Deleting an application deletes those too (cascade delete).

**DbContext.** `JobPilotDbContext` tells EF Core about the entities and their relationships. A few deliberate choices:
- Statuses are stored as text (`"Interviewing"`), not numbers, so the database is readable and adding a new status can't silently shift the meaning of old rows.
- SQLite has no list column type, so skill lists are stored as JSON text with a value converter.
- Indexes on `Status` and on `(IsCompleted, DueAt)` keep the most common filters fast.

**Migrations.** `dotnet ef migrations add <Name>` compares the models to the last snapshot and generates the SQL changes. On startup the app applies any pending migrations, so the database is always up to date.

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

1. **Register** (`POST /api/auth/register`): the password is hashed with ASP.NET Core Identity's `PasswordHasher` (PBKDF2 with a random salt, many rounds). Only the hash is stored, so even someone with the database file can't read passwords.
2. **Login** (`POST /api/auth/login`): the hash is checked and the API returns a **JWT** (JSON Web Token), a signed string that says "this is user 7, valid for 7 days". The signature uses the secret `Jwt:Key`, so nobody can forge or edit a token without it.
3. **Every other request** sends `Authorization: Bearer <token>`. ASP.NET Core's JWT middleware checks the signature and expiry; controllers marked `[Authorize]` answer `401` without a valid token.
4. **Data isolation**: every `JobApplication` and `Resume` has a `UserId`. `JobPilotDbContext` adds an EF Core **global query filter** (`a => a.UserId == CurrentUserId`) to every table, so every query, including ones written later, sees only the signed-in user's rows. Asking for someone else's application by id gives `404`, as if it didn't exist. A test (`Users_only_see_their_own_data`) checks this for lists, reads, deletes, stats, follow-ups and matching.
5. Login and register are rate-limited to 10 tries per minute per IP address, and a wrong email and a wrong password get the same answer, so the API doesn't reveal who has an account.

The board keeps the token in the browser's `localStorage` and signs you out automatically when the API answers `401`.

> Upgrading from version 1: the migration that adds accounts deletes rows created before accounts existed, because they have no owner.

### How importing a job works

`POST /api/applications/import` with `{ "url": "https://..." }` downloads the posting and returns its details for you to check before saving. Nothing is saved.
- Most job boards (Greenhouse, Lever, Workday, company career pages) embed a **schema.org `JobPosting`** as JSON-LD for Google Jobs. `JobPostingParser` finds it and reads the title, company, location (or "Remote"), salary range and description, turning the description's HTML into plain text with bullet points.
- If there's no JSON-LD, it falls back to the page's `<title>` and meta tags ("Backend Developer at Acme | Careers" → role and company).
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

### Tests

`tests/JobPilot.Tests` has three kinds of tests (59 in total):
- **Unit tests** for the keyword matcher and skill catalog (aliases, word boundaries, implied skills, scoring), the job posting parser (JSON-LD, meta tags, salary, remote) and the SSRF address check.
- **Integration tests** that start the whole API in memory with `WebApplicationFactory`, backed by an in-memory SQLite database, and call it over HTTP exactly like a real client: creating applications, validation errors, stage history, follow-up due dates, matching, cover letters, deleting, and that the board is served at `/`. Auth tests cover register, login, bad passwords, missing tokens and that two users can't see each other's data. Each test signs in as a fresh user, and a fake web handler stands in for real job sites.
- **Claude tests** (`ClaudeServicesTests.cs`) check the Claude matcher and cover letter writer without an API key: a fake handler plays the part of the Claude API, records what the app sends (model, JSON schema, resume and posting) and replies with canned answers. They cover good answers, out-of-range scores, refusals, answers that aren't JSON, and API errors (wrong key, rate limit, outage), where the app must fall back to the offline matcher and template.

GitHub Actions runs the build and all tests on every push and pull request (`.github/workflows/ci.yml`).

---

## API reference

All routes except register, login and `/health` need `Authorization: Bearer <token>`.

| Method | Route | What it does |
|---|---|---|
| POST | `/api/auth/register` | Create an account, returns a token |
| POST | `/api/auth/login` | Sign in, returns a token |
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
| GET | `/health` | Health check for hosting providers |

## Ideas for what's next

- Password reset by email, and refresh tokens so you stay signed in safely for longer
- Use Claude to read job pages that have no JSON-LD
- Email reminders for follow-ups that are due
- PostgreSQL instead of SQLite if it ever runs on more than one server
