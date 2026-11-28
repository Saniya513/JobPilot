# Deploying JobPilot

JobPilot is one ASP.NET Core app (API + board) and one SQLite file, so it needs a host that can run a .NET app or a Docker container **and keep a file on disk between restarts**.

## Settings every host needs

| Setting | Value | Required |
|---|---|---|
| `Jwt__Key` | A random secret, 32+ characters. Generate one with `openssl rand -base64 48`. | Yes. The app refuses to start without it. |
| `ConnectionStrings__JobPilot` | Where the database file lives, e.g. `Data Source=/data/jobpilot.db` (already set in the Docker image) | Only outside Docker |
| `ANTHROPIC_API_KEY` | Your Claude API key | No. Without it, matching uses keywords and letters use a template. |

Never commit these values. Set them in the host's dashboard as environment variables.
The `__` (two underscores) is how .NET reads nested settings from environment variables: `Jwt__Key` becomes `Jwt:Key`.

Health check URL for any host: `/health` (returns `Healthy`).

## Option 1 (recommended for students): Azure App Service

Fits the C#/.NET story on a resume, and **Azure for Students** gives free credit with no credit card.

1. Sign up at https://azure.microsoft.com/free/students with your school email.
2. In the Azure portal: **Create a resource → Web App**.
   - Publish: **Code**, Runtime stack: **.NET 8 (LTS)**, Operating system: **Linux**
   - Pricing plan: **Free F1** (or B1 if F1 is unavailable in your region)
3. In the Web App → **Settings → Environment variables**, add:
   - `Jwt__Key` = your secret
   - `ConnectionStrings__JobPilot` = `Data Source=/home/data/jobpilot.db` (`/home` is the folder Azure keeps between restarts)
   - `ANTHROPIC_API_KEY` (optional)
4. Deploy from your computer:
   ```bash
   dotnet publish src/JobPilot.Api -c Release -o publish
   cd publish && zip -r ../jobpilot.zip . && cd ..
   az login
   az webapp deploy --resource-group <your-group> --name <your-app> --src-path jobpilot.zip --type zip
   ```
   Or connect the GitHub repo under **Deployment Center** and Azure creates a GitHub Actions workflow that deploys on every push.
5. Open `https://<your-app>.azurewebsites.net`.

Run `mkdir -p /home/data` once from the Web App's **SSH** console if the app can't create the database file.

## Option 2: any Docker host (Fly.io, Render, Railway, a VPS)

The `Dockerfile` builds a small image that listens on port **8080** and keeps the database in **/data**.

```bash
docker build -t jobpilot .
docker run -p 8080:8080 -e Jwt__Key="$(openssl rand -base64 48)" -v jobpilot-data:/data jobpilot
```

Open http://localhost:8080. The `-v jobpilot-data:/data` part is what keeps your data when the container is replaced.

**Fly.io** (needs a card on file, small apps are usually within the free allowance):
```bash
fly launch --no-deploy            # detects the Dockerfile; choose internal port 8080
fly volumes create jobpilot_data --size 1
fly secrets set Jwt__Key="$(openssl rand -base64 48)"
# add to fly.toml:
#   [mounts]
#     source = "jobpilot_data"
#     destination = "/data"
fly deploy
```

**Render**: create a **Web Service** from the GitHub repo (it detects the Dockerfile), add the environment variables, and add a **Disk** mounted at `/data`. Disks need a paid instance; on the free instance the database is wiped on every redeploy, which is fine for a demo but not for real use.

## Before you share the link

- Use a new, long `Jwt__Key`. Changing it later signs everyone out, but loses no data.
- Each person who registers sees only their own applications, so a public demo is safe to share.
- SQLite is right for one small server. If the app ever needs several servers, switch EF Core to PostgreSQL (`Npgsql.EntityFrameworkCore.PostgreSQL`) and keep everything else.
