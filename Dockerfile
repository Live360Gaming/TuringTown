FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080

# 1. Build the Phaser 3 game (outputs to /src/wwwroot)
# The same Node as CI (.github/workflows/ci.yml), and the exact versions in package-lock.json.
FROM node:26-alpine AS game-build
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

# The voice that reads live text aloud (tools/Narration, see docs/narration.md), only in the "with-voice" image: the speech
# service with its packages and the voice model, pruned to what runs on this image, then tested by saying a line.
FROM node:26-slim AS speech
WORKDIR /speech
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates && rm -rf /var/lib/apt/lists/*
COPY ["tools/Narration/package*.json", "./"]
# No install scripts except ffmpeg's: the others fetch graphics-card libraries.
RUN npm ci --omit=dev --ignore-scripts && node node_modules/ffmpeg-static/install.js
RUN cd node_modules/onnxruntime-node/bin/napi-v3 && rm -rf darwin win32 linux/arm64
COPY ["tools/Narration/voice.json", "./"]
COPY ["tools/Narration/src", "./src"]
RUN node src/fetch-model.js

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "TuringTown.dll"]

# The same app with the voice beside it, which the app starts itself. Built with --target with-voice.
FROM final AS with-voice
COPY --from=speech /usr/local/bin/node /usr/local/bin/node
# Node needs this library, which the .NET image does not have; the last line fails the build if anything else is missing.
COPY --from=speech /usr/lib/x86_64-linux-gnu/libatomic.so.1 /usr/lib/x86_64-linux-gnu/libatomic.so.1
COPY --from=speech /speech /speech
ENV Speech__Provider=Kokoro Speech__StartService=true
RUN node -e "require('/speech/node_modules/onnxruntime-node')"

# Last, so that a build without a --target is the plain app.
FROM final
