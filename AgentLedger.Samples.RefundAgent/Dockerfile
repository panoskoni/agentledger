# Builds the refund agent sample. The build context is the repository root, because the sample
# references the library projects:
#   docker build -f AgentLedger.Samples.RefundAgent/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:11.0.101 AS build
WORKDIR /src

# The project files and the shared build settings first, so the restore layer is reused while only
# code changes.
COPY global.json Directory.Build.props BannedSymbols.txt .editorconfig ./
COPY AgentLedger.Common/AgentLedger.Common.csproj AgentLedger.Common/
COPY AgentLedger.Core/AgentLedger.Core.csproj AgentLedger.Core/
COPY AgentLedger.Hosting/AgentLedger.Hosting.csproj AgentLedger.Hosting/
COPY AgentLedger.EntityFrameworkCore/AgentLedger.EntityFrameworkCore.csproj AgentLedger.EntityFrameworkCore/
COPY AgentLedger.Samples.RefundAgent/AgentLedger.Samples.RefundAgent.csproj AgentLedger.Samples.RefundAgent/
RUN dotnet restore AgentLedger.Samples.RefundAgent/AgentLedger.Samples.RefundAgent.csproj

# Only the projects of the sample, so a change anywhere else in the repository keeps the build cache.
COPY AgentLedger.Common/ AgentLedger.Common/
COPY AgentLedger.Core/ AgentLedger.Core/
COPY AgentLedger.Hosting/ AgentLedger.Hosting/
COPY AgentLedger.EntityFrameworkCore/ AgentLedger.EntityFrameworkCore/
COPY AgentLedger.Samples.RefundAgent/ AgentLedger.Samples.RefundAgent/
# The OpenAPI document is committed, and the React app it belongs to is not in this stage.
RUN dotnet publish AgentLedger.Samples.RefundAgent/AgentLedger.Samples.RefundAgent.csproj --configuration Release --no-restore -p:OpenApiGenerateDocuments=false --output /app

# Chiseled: no shell and no package manager, and a non-root user by default.
FROM mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute-chiseled
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080

# The exec form, so a stop or kill signal reaches the process itself instead of a shell.
ENTRYPOINT ["dotnet", "AgentLedger.Samples.RefundAgent.dll"]
