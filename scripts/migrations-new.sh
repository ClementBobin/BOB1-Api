#!/usr/bin/env bash
# Adds ONE migration to the modules whose model changed (migrations.sh would try to add it to all of them).
#   ./scripts/migrations-new.sh <MigrationName> <Module> [<Module>...]
#   ./scripts/migrations-new.sh ChatMediaAndInbox Media Messaging Identity Club Notifications
# A module that has no migration yet (new module) gets "Initial": run with the name you want, the first one is the baseline.
set -euo pipefail
name="${1:?migration name}"; shift
dotnet build Bob1.slnx -nologo -v q
for module in "$@"; do
  context="${module}DbContext"
  echo ">> $module"
  dotnet ef migrations add "$name" -c "$context" -p "src/Bob1.Modules.$module" -s src/Bob1.Api -o Infrastructure/Migrations --no-build
done
