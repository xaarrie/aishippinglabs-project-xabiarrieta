# syntax=docker/dockerfile:1
FROM node:22-bookworm-slim AS client
WORKDIR /src/dotnet/src/ProjectTimeline.UI.WebApi/ClientApp
COPY dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/package*.json ./
RUN npm ci
COPY dotnet/src/ProjectTimeline.UI.WebApi/ClientApp/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src
COPY global.json ./
COPY dotnet/ ./dotnet/
COPY Evaluations/extraction_evaluation_scenarios.csv Evaluations/fact_validation_evaluation_scenarios.csv Evaluations/search_facts_evaluation_scenarios.csv ./Evaluations/
COPY evals/examples/evaluation-comparison.jsonl ./evals/examples/
COPY evals/extraction_evaluation_scenarios.csv evals/fact_validation_evaluation_scenarios.csv evals/search_facts_evaluation_scenarios.csv evals/search_facts_synthetic_scenarios.csv ./evals/
# The project explicitly includes launchSettings; provide no local profiles or credentials.
RUN mkdir -p dotnet/src/ProjectTimeline.UI.WebApi/Properties \
    && printf '{}' > dotnet/src/ProjectTimeline.UI.WebApi/Properties/launchSettings.json
COPY --from=client /src/dotnet/src/ProjectTimeline.UI.WebApi/wwwroot/ ./dotnet/src/ProjectTimeline.UI.WebApi/wwwroot/
RUN dotnet restore dotnet/src/ProjectTimeline.UI.WebApi/ProjectTimeline.UI.WebApi.csproj --locked-mode \
    && dotnet publish dotnet/src/ProjectTimeline.UI.WebApi/ProjectTimeline.UI.WebApi.csproj \
    --no-restore -c Release -p:SkipClientBuild=true -o /out \
    && rm -f /out/Properties/launchSettings.json

FROM build AS test
COPY Evaluations/reconciliation_judgment_scenarios.csv Evaluations/isolated_reconciliation_scenarios.csv Evaluations/regeneration_scenarios.csv Evaluations/guided_pair_judgment_scenarios.csv ./Evaluations/
# Synthetic configuration only: never copy developer settings to satisfy deployment tests.
ENV PROJECT_TIMELINE_TEST_SETTINGS_DIRECTORY=/evaluations/JsonFiles \
    SYNTHETIC_PILOT_ROOT=/src
RUN for directory in \
      dotnet/src/ProjectTimeline.JudgeTestRunner/Facts \
      dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Capture \
      dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration \
      dotnet/src/ProjectTimeline.EvaluationWeb; do \
      printf '{"Evaluation":{"JsonFilesDirectory":"/evaluations/JsonFiles"}}' > "$directory/appsettings.json"; \
    done \
    && dotnet restore dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --locked-mode \
    && dotnet build dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore -p:SkipClientBuild=true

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
