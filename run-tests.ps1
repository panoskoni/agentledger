# Builds the solution and runs every test project.
#
# Each test assembly is started through the dotnet host instead of its native executable, so the
# script also works on machines whose security policy blocks new executables. Integration tests
# start PostgreSQL in Docker through Testcontainers, so Docker must be running for them.
param(
  [ValidateSet("Debug", "Release")]
  [string] $Configuration = "Debug"
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

dotnet build AgentLedger.slnx --configuration $Configuration
if ($LASTEXITCODE -ne 0) {
  exit $LASTEXITCODE
}

$testedProjects = 0
$failedProjects = @()
foreach ($project in Get-ChildItem -Directory -Filter "*Tests") {
  # Helper projects such as AgentLedger.CommonTests contain no tests and are skipped.
  $projectFile = Join-Path $project.FullName "$($project.Name).csproj"
  if (-not (Select-String -Path $projectFile -Pattern "<IsTestProject>true</IsTestProject>" -Quiet)) {
    continue
  }

  $assembly = Join-Path $project.FullName "bin/$Configuration/net10.0/$($project.Name).dll"
  $resultsDirectory = Join-Path $PSScriptRoot "TestResults/$($project.Name)"

  Write-Host "Running $($project.Name)."
  $testedProjects++
  # A TRX report and a Cobertura coverage file per test project go to TestResults, where CI
  # collects them.
  dotnet $assembly --results-directory $resultsDirectory --report-trx --coverage --coverage-output-format cobertura --coverage-output "$($project.Name).cobertura.xml"
  if ($LASTEXITCODE -ne 0) {
    $failedProjects += $project.Name
  }
}

# Finding nothing to run is a failure: a renamed folder or a changed project file must not turn
# into a green run with zero tests.
if ($testedProjects -eq 0) {
  Write-Host "No test project was found."
  exit 1
}

if ($failedProjects.Count -gt 0) {
  Write-Host "Failed test projects: $($failedProjects -join ', ')."
  exit 1
}

Write-Host "All test projects passed."
