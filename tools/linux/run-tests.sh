#!/usr/bin/env bash
# Runs inside the container of Test-Linux.ps1, which copies the working tree in as an archive (docker cp, no bind
# mount, so Docker Desktop never asks for file sharing), unpacks it to /work and starts this script there. Builds Core, UI and AppTrace with
# -warnaserror like the CI's Linux job and runs dotnet test for each project given as an argument. Exit code 1 if
# anything failed.
set -uo pipefail

cd /work

failed=()
for project in src/FerretSharp.Core src/FerretSharp.UI src/FerretSharp.AppTrace; do
  echo "== dotnet build $project -warnaserror"
  dotnet build "$project" -warnaserror || failed+=("build $project")
done
for project in "$@"; do
  echo "== dotnet test $project"
  dotnet test "$project" || failed+=("test $project")
done

if [ ${#failed[@]} -gt 0 ]; then
  echo "== Failed under Linux: ${failed[*]}"
  exit 1
fi
echo "== Green under Linux"
