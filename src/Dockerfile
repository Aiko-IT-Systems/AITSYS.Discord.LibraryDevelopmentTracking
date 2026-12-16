FROM node:24-bookworm-slim AS web-build
WORKDIR /src

COPY package.json package-lock.json .npmrc ./
# The private SDK build carries the Discord theme bridge.
RUN --mount=type=secret,id=tracker_npmrc,required=true set -eu; \
    npm ci --userconfig /run/secrets/tracker_npmrc; \
    grep -q 'createDiscordEnvironment' node_modules/@discord/embedded-app-sdk/output/Discord.mjs || { echo 'The private Embedded App SDK is missing createDiscordEnvironment.' >&2; exit 1; }; \
    grep -q 'DISCORD_ENV_UPDATE' node_modules/@discord/embedded-app-sdk/output/frame.mjs || { echo 'The private Embedded App SDK is missing DISCORD_ENV_UPDATE theme support.' >&2; exit 1; }; \
    grep -q 'applyDiscordEnv' node_modules/@discord/embedded-app-sdk/output/frame.mjs || { echo 'The private Embedded App SDK is missing its Discord theme applier.' >&2; exit 1; }

COPY . ./
RUN npm run build

FROM node:24-bookworm-slim AS docs-service
RUN apt-get update \
	&& apt-get install -qq --yes --no-install-recommends git \
	&& rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=web-build /src/node_modules/ ./node_modules/
COPY scripts/docs-collections.mjs scripts/docs-repository.mjs scripts/docs-preview-render.mjs scripts/import-tracker-docs.mjs scripts/tracker-docs-service.mjs ./scripts/
RUN mkdir -p /var/lib/tracker-docs/collections && chown -R node:node /var/lib/tracker-docs
USER node
ENTRYPOINT ["node", "scripts/tracker-docs-service.mjs"]

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG BUILD_CONFIGURATION=Debug
WORKDIR /src

COPY AITSYS.Discord.LibraryDevelopmentTracking.csproj ./
RUN dotnet restore AITSYS.Discord.LibraryDevelopmentTracking.csproj --no-cache

COPY . ./
COPY --from=web-build /src/wwwroot/app.js ./wwwroot/app.js
COPY --from=web-build /src/wwwroot/app.js.map ./wwwroot/app.js.map
COPY --from=web-build /src/wwwroot/app.css ./wwwroot/app.css
COPY --from=web-build /src/wwwroot/app.css.map ./wwwroot/app.css.map
COPY --from=web-build /src/wwwroot/public/site.js ./wwwroot/public/site.js
COPY --from=web-build /src/wwwroot/public/site.js.map ./wwwroot/public/site.js.map
COPY --from=web-build /src/wwwroot/public/chunks/ ./wwwroot/public/chunks/
RUN dotnet publish AITSYS.Discord.LibraryDevelopmentTracking.csproj -c ${BUILD_CONFIGURATION} -o /app/publish /p:UseAppHost=false /p:LangVersion=preview \
	&& rm -rf /app/publish/runtimes/win-* /app/publish/runtimes/osx

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
RUN apt-get update \
	&& apt-get install -qq --yes --no-install-recommends wget \
	&& rm -rf /var/lib/apt/lists/*
RUN groupadd --system appgroup \
	&& useradd --system --gid appgroup appuser \
	&& mkdir -p /var/lib/library-tracker/oauth /var/lib/library-tracker/feature-media \
	&& chown -R appuser:appgroup /var/lib/library-tracker
WORKDIR /app

ENV DOTNET_EnableDiagnostics=0

COPY --from=build --chown=appuser:appgroup /app/publish ./
USER appuser

ENTRYPOINT ["dotnet", "AITSYS.Discord.LibraryDevelopmentTracking.dll"]
