# Builds the fake payment API of the refund sample, from the repository root:
#   docker build -f AgentLedger.Samples.FakePayments/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:11.0.101 AS build
WORKDIR /src

# The project file and the shared build settings first, so the restore layer is reused while only
# code changes.
COPY global.json Directory.Build.props BannedSymbols.txt .editorconfig ./
COPY AgentLedger.Samples.FakePayments/AgentLedger.Samples.FakePayments.csproj AgentLedger.Samples.FakePayments/
RUN dotnet restore AgentLedger.Samples.FakePayments/AgentLedger.Samples.FakePayments.csproj

COPY AgentLedger.Samples.FakePayments/ AgentLedger.Samples.FakePayments/
RUN dotnet publish AgentLedger.Samples.FakePayments/AgentLedger.Samples.FakePayments.csproj --configuration Release --no-restore --output /app

# Chiseled: no shell and no package manager, and a non-root user by default.
FROM mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute-chiseled
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080

# The exec form, so a stop or kill signal reaches the process itself instead of a shell.
ENTRYPOINT ["dotnet", "AgentLedger.Samples.FakePayments.dll"]
