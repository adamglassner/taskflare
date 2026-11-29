# TaskHawk Server — docker build -f server/Dockerfile -t taskhawk-server .   (from the repository root)
# The build runs on the machine's own platform; the output is portable .NET, so one build serves x64 and ARM64 images.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY server/TaskHawk.Sync/TaskHawk.Sync.csproj server/TaskHawk.Sync/
COPY server/TaskHawk.Server/TaskHawk.Server.csproj server/TaskHawk.Server/
RUN dotnet restore server/TaskHawk.Server/TaskHawk.Server.csproj
COPY server/ server/
COPY assets/taskhawk.ico assets/
RUN dotnet publish server/TaskHawk.Server/TaskHawk.Server.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0
LABEL org.opencontainers.image.title="TaskHawk Server" \
      org.opencontainers.image.description="Self-hosted, end-to-end encrypted sync server for the TaskHawk to-do list, with a web panel." \
      org.opencontainers.image.vendor="Bytehawk Studio" \
      org.opencontainers.image.source="https://github.com/adamglassner/taskflare"
WORKDIR /app
COPY --from=build /app .
ENV TH_DATA=/data TH_PORT=8585
VOLUME /data
EXPOSE 8585
HEALTHCHECK --interval=30s --timeout=5s --start-period=15s CMD ["dotnet", "TaskHawkServer.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "TaskHawkServer.dll"]
