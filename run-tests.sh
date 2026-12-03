#!/usr/bin/env bash
# Builds the solution and runs every test project.
#
# Each test assembly is started through the dotnet host instead of its native executable, the
# same way run-tests.ps1 does it, so both scripts behave alike. Integration tests start
# PostgreSQL in Docker through Testcontainers, so Docker must be running for them.
set -euo pipefail
# Without a match, *Tests/ expands to nothing instead of the literal pattern.
shopt -s nullglob

configuration="${1:-Debug}"
cd "$(dirname "$0")"

dotnet build AgentLedger.slnx --configuration "$configuration"

tested_projects=0
failed_projects=()
for project in *Tests/; do
  name="${project%/}"

  # Helper projects such as AgentLedger.CommonTests contain no tests and are skipped.
  if ! grep -q "<IsTestProject>true</IsTestProject>" "$name/$name.csproj"; then
    continue
  fi

  assembly="$name/bin/$configuration/net10.0/$name.dll"
  results_directory="$(pwd)/TestResults/$name"

  echo "Running $name."
  tested_projects=$((tested_projects + 1))
  # A TRX report and a Cobertura coverage file per test project go to TestResults, where CI
  # collects them.
  if ! dotnet "$assembly" --results-directory "$results_directory" --report-trx --coverage --coverage-output-format cobertura --coverage-output "$name.cobertura.xml"; then
    failed_projects+=("$name")
  fi
done

# Finding nothing to run is a failure: a renamed folder or a changed project file must not turn
# into a green run with zero tests.
if [ "$tested_projects" -eq 0 ]; then
  echo "No test project was found."
  exit 1
fi

if [ "${#failed_projects[@]}" -gt 0 ]; then
  echo "Failed test projects: ${failed_projects[*]}."
  exit 1
fi

echo "All test projects passed."
