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

# The SQLite database lives in /data. Mount a volume there so data survives restarts and redeploys.
RUN mkdir -p /data && chown app:app /data
VOLUME /data
ENV ConnectionStrings__JobPilot="Data Source=/data/jobpilot.db" \
    ASPNETCORE_HTTP_PORTS=8080

# Required at runtime (set them in your hosting provider, never in this file):
#   Jwt__Key            random secret, 32+ characters
#   ANTHROPIC_API_KEY   optional, turns on Claude matching and cover letters
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "JobPilot.Api.dll"]
