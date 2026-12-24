# The one container of the platform: HTTP API and user interface. The context is the root of the repository:
#   docker build -f app/docker/Dockerfile -t wkp:local .

FROM node:22-slim AS ui
ENV CI=true
RUN corepack enable
WORKDIR /src
COPY app/ui/ ./
RUN pnpm install --frozen-lockfile && pnpm build

FROM mcr.microsoft.com/dotnet/sdk:11.0.101 AS platform
ARG VERSION=0.0.0
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY app/Wkp.Platform/Wkp.Platform.csproj app/Wkp.Platform/
RUN dotnet restore app/Wkp.Platform/Wkp.Platform.csproj
COPY app/Wkp.Platform/ app/Wkp.Platform/
COPY database/ database/
RUN dotnet publish app/Wkp.Platform/Wkp.Platform.csproj -c Release -o /out --no-restore -p:Version=$VERSION

FROM mcr.microsoft.com/dotnet/aspnet:11.0
# A release adds its version, commit and date.
LABEL org.opencontainers.image.title="WKP" \
      org.opencontainers.image.description="Weather data platform: forecasts and typical weather from exchangeable sources"
WORKDIR /app
COPY --from=platform /out ./
COPY --from=ui /src/dist ./wwwroot/
ENV ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
# The image has no tool for HTTP, but its shell can open a connection.
HEALTHCHECK --interval=15s --timeout=5s --start-period=30s --start-interval=1s --retries=3 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/${ASPNETCORE_HTTP_PORTS%%;*} && printf 'GET /health/ready HTTP/1.0\\r\\n\\r\\n' >&3 && read -r _ status _ <&3 && [ \"$status\" = 200 ]"]
ENTRYPOINT ["dotnet", "Wkp.Platform.dll"]
