# Deploying JobPilot

JobPilot is one ASP.NET Core app (API + board) plus a database. Online, use **PostgreSQL**: hosting providers manage it for you, it survives redeploys, and more than one copy of the app can share it. SQLite still works on any host that keeps a file on disk between restarts.

Two ready-made paths: **Render** (fastest, one click, free to try) and **Azure App Service** (fits a C#/.NET resume; free with Azure for Students). Both need you to sign in with your own account; everything else is already in the repo.

## Settings

Set these in the host's dashboard as environment variables. Never commit them.

| Setting | Value | Required |
|---|---|---|
| `Jwt__Key` | A random secret, 32+ characters. Generate one with `openssl rand -base64 48`. | Yes. The app refuses to start without it. |
| `Database__Provider` | `Postgres` (or `Sqlite`, the default) | For PostgreSQL |
| `ConnectionStrings__JobPilot` | PostgreSQL: `Host=...;Database=...;Username=...;Password=...;SSL Mode=Require` or a `postgres://user:pass@host:5432/db` URL. SQLite: `Data Source=/data/jobpilot.db` | Yes for PostgreSQL |
| `ANTHROPIC_API_KEY` | Your Claude API key | No. Without it, matching uses keywords, letters use a template, and import uses meta tags. |
| `Ai__DailyLimitPerUser` | Claude calls per user per day (default `50`, `0` = no limit) | No |
| `App__PublicUrl` | The app's address, e.g. `https://jobpilot.example.com`, used in password reset links | Only on hosts other than Render/Azure, which provide it automatically |
| `Email__Host`, `Email__Port`, `Email__Username`, `Email__Password`, `Email__From` | Any SMTP service (SendGrid, Brevo, Mailgun, Gmail app password). Port `587` is usual. | No. Without them, reset emails are only written to the log. |

The `__` (two underscores) is how .NET reads nested settings from environment variables: `Jwt__Key` becomes `Jwt:Key`.

The app creates and updates its tables itself on startup. Health check URL for any host: `/health` (returns `Healthy`).

## Option 1: Render (one click, app + PostgreSQL)

The repo has a `render.yaml` **Blueprint** that creates the web app (from the `Dockerfile`) and a PostgreSQL database, and connects them. It also generates `Jwt__Key` for you.

1. Sign up at https://render.com with your GitHub account.
2. **New + → Blueprint**, pick the `JobPilot` repository, and click **Apply**.
3. Render asks for the values marked `sync: false`: paste your `ANTHROPIC_API_KEY` (or leave it empty), and the `Email__*` values if you have an SMTP service (or leave them empty).
4. Wait for the first deploy (a few minutes), then open `https://jobpilot-xxxx.onrender.com`.

Every push to `main` redeploys automatically. Free plan notes: the app sleeps after 15 minutes without visits (the first visit after that takes about a minute), and **free Render databases expire after 30 days**. That's fine for a demo; for a link on your resume that must keep working, upgrade the database to the smallest paid plan, or use a free external PostgreSQL such as Neon and put its connection string in `ConnectionStrings__JobPilot`.

## Option 2: Azure App Service (recommended for a .NET resume)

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
