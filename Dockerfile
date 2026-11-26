# syntax=docker/dockerfile:1
FROM node:22-bookworm-slim AS client
WORKDIR /src/dotnet/src/ProjectTimeline.UI.WebApi/ClientApp
COPY dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/package*.json ./
RUN npm ci
COPY dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY dotnet/ ./dotnet/
# The project explicitly includes launchSettings; provide no local profiles or credentials.
RUN mkdir -p dotnet/src/ProjectTimeline.UI.WebApi/Properties \
    && printf '{}' > dotnet/src/ProjectTimeline.UI.WebApi/Properties/launchSettings.json
COPY --from=client /src/dotnet/src/ProjectTimeline.UI.WebApi/wwwroot/ ./dotnet/src/ProjectTimeline.UI.WebApi/wwwroot/
RUN dotnet publish dotnet/src/ProjectTimeline.UI.WebApi/ProjectTimeline.UI.WebApi.csproj \
    -c Release -p:SkipClientBuild=true -o /out \
    && rm -f /out/Properties/launchSettings.json

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ArtifactStorage__BasePath=/data/artifacts \
    Recovery__OutboxPath=/data/recovery
RUN mkdir -p /data/artifacts /data/recovery && chown -R "$APP_UID" /data
COPY --from=build /out/ ./
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "ProjectTimeline.UI.WebApi.dll"]
