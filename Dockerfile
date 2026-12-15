# ---- Build stage: compile and publish the app with the full .NET SDK ----
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY JobPilot.sln ./
COPY src/JobPilot.Api/JobPilot.Api.csproj src/JobPilot.Api/
RUN dotnet restore src/JobPilot.Api/JobPilot.Api.csproj
COPY src/ src/
RUN dotnet publish src/JobPilot.Api/JobPilot.Api.csproj -c Release -o /app --no-restore

# ---- Run stage: only the small ASP.NET Core runtime and the published files ----
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
COPY --from=build /app .

# By default the SQLite database lives in /data. Mount a volume there so data survives restarts and redeploys.
# For PostgreSQL instead, set Database__Provider=Postgres and ConnectionStrings__JobPilot (see DEPLOY.md).
RUN mkdir -p /data && chown app:app /data
VOLUME /data
ENV ConnectionStrings__JobPilot="Data Source=/data/jobpilot.db" \
    ASPNETCORE_HTTP_PORTS=8080

# Required at runtime (set them in your hosting provider, never in this file):
#   Jwt__Key            random secret, 32+ characters
#   ANTHROPIC_API_KEY   optional, turns on Claude matching, cover letters and job page reading
#   App__PublicUrl      optional, the app's public address for password reset links
#                       (found automatically on Render and Azure)
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "JobPilot.Api.dll"]
