# AI generation service image for Azure Container Apps. Build from the repository root:
#   docker build -t nodus-ai .
# Settings come from environment variables / container app secrets, see README → "Docker".

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first, so the restore layer is reused while only code changes.
COPY src/Roadmap.Api/Roadmap.Api.csproj src/Roadmap.Api/
COPY src/Roadmap.Generation/Roadmap.Generation.csproj src/Roadmap.Generation/
RUN dotnet restore src/Roadmap.Api/Roadmap.Api.csproj

COPY src/ src/
RUN dotnet publish src/Roadmap.Api/Roadmap.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .

# The base image listens on 8080 and provides a non-root user.
# Requests take up to 180 s (Agent:GenerationTimeoutSeconds); Container Apps cut them at 240 s.
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Roadmap.Api.dll"]
