# Production image for the bank: React UI + ASP.NET Core API in one container.
# Build: docker compose --profile app build    Run: see README ("Run in containers").
# syntax=docker/dockerfile:1

FROM node:20-alpine AS web
WORKDIR /src/frontend
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
RUN npm run lint && npm run build

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS api
WORKDIR /src
COPY sql/ sql/
COPY backend/ backend/
RUN dotnet publish backend/src/Bank.Api -c Release -o /out --nologo

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /srv
# The app finds its root by README.md + backend/; data/ holds data-protection keys and the mail pickup folder.
COPY README.md ./
COPY model/priors.json model/
COPY eval/results.json eval/
COPY --from=web /src/frontend/dist frontend/dist
COPY --from=api /out app/
RUN mkdir -p backend data && chown app:app data
USER app
ENV ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS=http://+:8080 DOTNET_CLI_TELEMETRY_OPTOUT=1
EXPOSE 8080 8443
# Readiness over plain http inside the container (health paths skip the https redirect); bash + /dev/tcp, no curl needed.
HEALTHCHECK --interval=30s --timeout=5s --start-period=40s --retries=3 \
  CMD bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /api/health/ready HTTP/1.0\r\nHost: localhost\r\n\r\n" >&3 && head -1 <&3 | grep -q " 200 "'
ENTRYPOINT ["dotnet", "app/Bank.Api.dll"]
