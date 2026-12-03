#!/usr/bin/env bash
# Builds the solution and runs every test project.
#
# Each test assembly is started through the dotnet host instead of its native executable, the
# same way run-tests.ps1 does it, so both scripts behave alike. Integration tests start
# PostgreSQL in Docker through Testcontainers, so Docker must be running for them.
set -euo pipefail

configuration="${1:-Debug}"
cd "$(dirname "$0")"

dotnet build AgentLedger.slnx --configuration "$configuration"

failed_projects=()
for project in *Tests/; do
  name="${project%/}"

  # Helper projects such as AgentLedger.CommonTests contain no tests and are skipped.
  if ! grep -q "<IsTestProject>true</IsTestProject>" "$name/$name.csproj"; then
    continue
  fi

  assembly="$name/bin/$configuration/net10.0/$name.dll"

  echo "Running $name."
  if ! dotnet "$assembly"; then
    failed_projects+=("$name")
  fi
done

if [ "${#failed_projects[@]}" -gt 0 ]; then
  echo "Failed test projects: ${failed_projects[*]}."
  exit 1
fi

echo "All test projects passed."
