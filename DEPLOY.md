# Deploying JobPilot

JobPilot is one ASP.NET Core app (API + board) plus a database. Online, use **PostgreSQL**: hosting providers manage it for you, it survives redeploys, and more than one copy of the app can share it. SQLite still works on any host that keeps a file on disk between restarts.

There are two setups in the repo: **Render + Neon** (free) and **Azure App Service** (free with Azure for Students).

## Settings

Set these in the host's dashboard as environment variables. Never commit them.

| Setting | Value | Required |
|---|---|---|
| `Jwt__Key` | A random secret, 32+ characters. Generate one with `openssl rand -base64 48`. | Yes. The app refuses to start without it. |
| `Database__Provider` | `Postgres` (or `Sqlite`, the default) | For PostgreSQL |
| `ConnectionStrings__JobPilot` | PostgreSQL: `Host=...;Database=...;Username=...;Password=...;SSL Mode=Require` or a `postgres://user:pass@host:5432/db` URL. SQLite: `Data Source=/data/jobpilot.db` | Yes for PostgreSQL |
| `ANTHROPIC_API_KEY` | Your Claude API key | No. Without it, matching uses keywords, letters use a template, and import uses meta tags. |
| `Ollama__BaseUrl`, `Ollama__Model` | A local Ollama (`http://localhost:11434`, `qwen2.5:7b`), or any OpenAI-compatible API such as OpenRouter (`https://openrouter.ai/api/v1`) | No |
| `Ollama__ApiKey` | Only for an OpenAI-compatible API: its key. Leave empty for Ollama. | No |
| `Ollama__FallbackModels` | Only with an API key: comma-separated models to try when the main one is busy (OpenRouter's `models` list) | No |
| `Ai__DailyLimitPerUser` | Claude calls per user per day (default `50`, `0` = no limit) | No |
| `App__PublicUrl` | The app's address, e.g. `https://jobpilot.example.com`, used in password reset links | Only on hosts other than Render/Azure, which provide it automatically |
| `Email__Host`, `Email__Port`, `Email__Username`, `Email__Password`, `Email__From` | Any SMTP service (SendGrid, Brevo, Mailgun, Gmail app password). Port `587` is usual. | No. Without them, reset emails are only written to the log. |

The `__` (two underscores) is how .NET reads nested settings from environment variables: `Jwt__Key` becomes `Jwt:Key`.

The app creates and updates its tables itself on startup. Health check URL for any host: `/health` (returns `Healthy`).

## Option 1: Render + Neon (free, no card)

The app runs on Render's free plan and the database on Neon's free plan. Render's own free databases are deleted after 30 days; Neon's free ones don't expire.

**Database (Neon)**

1. Sign up at https://neon.com with GitHub.
2. Create a project named `jobpilot`, database name `jobpilot`.
3. Click **Connect**, turn **Connection pooling** off, and copy the connection string (`postgresql://...neon.tech/jobpilot?sslmode=require&channel_binding=require`).

**AI key (optional, free)**

1. Sign up at https://openrouter.ai and open **Keys → Create API Key** (it starts with `sk-or-`).

Online, the "Ollama" settings point at OpenRouter's OpenAI-compatible address instead of a local Ollama: with `Ollama__ApiKey` set, the app calls `chat/completions` on `Ollama__BaseUrl` with that key. The model is `nvidia/nemotron-3-ultra-550b-a55b:free`. Free models are often busy for everyone (a 429 "temporarily rate-limited upstream" in the log), so `Ollama__FallbackModels` lists more to try: `google/gemma-4-26b-a4b-it:free`, then `openrouter/free`, which picks any free model that works. The app sends them as OpenRouter's `models` list, so OpenRouter moves down the list itself within one request. Free models come and go; if one disappears, pick another `:free` model from https://openrouter.ai/collections/free-models. Without a key, matching uses keywords and letters use the template.

Free models allow 50 requests a day per OpenRouter account ([FAQ](https://openrouter.ai/docs/faq)). After that the app falls back to keyword matching and the template letter. Providers of free models may keep or train on prompts, so the demo page should use sample resumes, not real ones. If requests fail with "No endpoints found matching your data policy", allow free endpoints at https://openrouter.ai/settings/privacy.

**App (Render)**

1. Sign up at https://render.com with GitHub.
2. **New + → Blueprint**, pick the `JobPilot` repository, and click **Apply**.
3. Render asks for `ConnectionStrings__JobPilot` (the Neon string) and `Ollama__ApiKey` (the OpenRouter key, or leave empty).
4. Wait for the first deploy (a few minutes), then open `https://jobpilot-xxxx.onrender.com`.

Every push to `main` redeploys automatically. The free app sleeps after 15 minutes without visits, and the first visit after that takes about a minute.

## Option 2: Azure App Service

**Azure for Students** gives free credit with no credit card, and includes a free tier of Azure Database for PostgreSQL.

1. Sign up at https://azure.microsoft.com/free/students with your school email.
2. **Create the database**: in the Azure portal, **Create a resource → Azure Database for PostgreSQL → Flexible server**.
   - Workload type: **Development**, Compute: **Burstable B1ms** (the free-tier size), Storage: 32 GB
   - Set an admin username and password and write them down
   - Networking: **Public access**, and tick **Allow public access from any Azure service within Azure**
   - After it's created, open it → **Databases → Add** → name it `jobpilot`
3. **Create the app**: **Create a resource → Web App**.
   - Publish: **Code**, Runtime stack: **.NET 8 (LTS)**, Operating system: **Linux**
   - Pricing plan: **Free F1** (or B1 if F1 isn't offered in your region)
4. In the Web App → **Settings → Environment variables**, add:
   - `Jwt__Key` = your secret
   - `Database__Provider` = `Postgres`
   - `ConnectionStrings__JobPilot` = `Host=<server-name>.postgres.database.azure.com;Database=jobpilot;Username=<admin>;Password=<password>;SSL Mode=Require`
   - `ANTHROPIC_API_KEY` and `Email__*` (optional)
5. **Turn on automatic deploys from GitHub** (uses `.github/workflows/deploy-azure.yml`, already in the repo):
   - In the Web App → **Configuration → General settings**, turn **SCM Basic Auth Publishing Credentials** On and save.
   - In the Web App → **Overview → Download publish profile**.
   - In GitHub → the repo → **Settings → Secrets and variables → Actions**:
     - **Secrets** tab → New secret `AZURE_WEBAPP_PUBLISH_PROFILE`, paste the whole downloaded file
     - **Variables** tab → New variable `AZURE_WEBAPP_NAME`, the Web App's name
   - GitHub → **Actions → Deploy to Azure → Run workflow**. After this, every push to `main` runs the tests and deploys.
6. Open `https://<your-app>.azurewebsites.net`.

Prefer the command line? `az login`, then `dotnet publish src/JobPilot.Api -c Release -o publish`, zip the `publish` folder, and `az webapp deploy --resource-group <group> --name <app> --src-path jobpilot.zip --type zip`.

## Option 3: any Docker host (Fly.io, Railway, a VPS)

The `Dockerfile` builds a small image that listens on port **8080**. With SQLite it keeps the database in **/data**:

```bash
docker build -t jobpilot .
docker run -p 8080:8080 -e Jwt__Key="$(openssl rand -base64 48)" -v jobpilot-data:/data jobpilot
```

With PostgreSQL, add `-e Database__Provider=Postgres -e ConnectionStrings__JobPilot="..."` and drop the volume. Also set `App__PublicUrl` so reset links use your real address.

## Before you share the link

- Use a new, long `Jwt__Key`. Changing it later signs everyone out, but loses no data.
- Each person who registers sees only their own applications, so a public demo is safe to share.
- With an API key set, each visitor can make at most `Ai__DailyLimitPerUser` Claude calls a day, so a public demo can't run up a big bill. Also set a monthly spend limit in the Claude Console.
- Without `Email__Host`, "Forgot password?" works but the email only appears in the host's logs.
