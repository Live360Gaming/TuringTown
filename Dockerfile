FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080

# 1. Build the Phaser 3 game (outputs to /src/wwwroot)
# The same Node as CI (.github/workflows/ci.yml), and the exact versions in package-lock.json.
FROM node:24-alpine AS game-build
WORKDIR /src/game
COPY ["game/package*.json", "./"]
RUN npm ci
COPY ["game/", "./"]
RUN npm run build

# 2. Publish the ASP.NET Core app (restore first, on its own layer, so a code change does not restore again)
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["TuringTown.csproj", "Directory.Build.props", "./"]
RUN dotnet restore "TuringTown.csproj"
COPY . .
COPY --from=game-build /src/wwwroot ./wwwroot
RUN dotnet publish "./TuringTown.csproj" -c $BUILD_CONFIGURATION -o /app/publish --no-restore /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "TuringTown.dll"]
