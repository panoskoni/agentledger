# Builds the portal: the React app and the backend for frontend that serves it. The build context is
# the repository root, like the other samples:
#   docker build -f AgentLedger.Samples.Portal/Dockerfile .

FROM node:24.23.0-alpine3.24 AS client
WORKDIR /src/ClientApp

# The package files first, so the npm ci layer is reused while only the app changes.
COPY AgentLedger.Samples.Portal/ClientApp/package.json AgentLedger.Samples.Portal/ClientApp/package-lock.json ./
RUN npm ci
COPY AgentLedger.Samples.Portal/ClientApp/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:11.0.101 AS build
WORKDIR /src

# The project file and the shared build settings first, so the restore layer is reused while only
# code changes.
COPY global.json Directory.Build.props BannedSymbols.txt .editorconfig ./
COPY AgentLedger.Samples.Portal/AgentLedger.Samples.Portal.csproj AgentLedger.Samples.Portal/
RUN dotnet restore AgentLedger.Samples.Portal/AgentLedger.Samples.Portal.csproj

COPY AgentLedger.Samples.Portal/ AgentLedger.Samples.Portal/
RUN dotnet publish AgentLedger.Samples.Portal/AgentLedger.Samples.Portal.csproj --configuration Release --no-restore --output /app

# Chiseled: no shell and no package manager, and a non-root user by default.
FROM mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute-chiseled
WORKDIR /app
COPY --from=build /app .
COPY --from=client /src/ClientApp/dist ./wwwroot
EXPOSE 8080

# The exec form, so a stop or kill signal reaches the process itself instead of a shell.
ENTRYPOINT ["dotnet", "AgentLedger.Samples.Portal.dll"]
