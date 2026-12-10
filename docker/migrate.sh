#!/bin/sh
# Aplica las migraciones EF de cada módulo contra ConnectionStrings__DefaultConnection.
set -eu

# EF_NO_BUILD=true: usa lo ya compilado (Dockerfile.render lo compila una vez al construir la imagen).
# Sin esto, `dotnet ef` recompila cada módulo en cada arranque.
NO_BUILD=""
if [ "${EF_NO_BUILD:-}" = "true" ]; then NO_BUILD="--no-build"; fi

apply() {
  module="$1"; context="$2"
  echo ">> $module"
  dotnet ef database update \
    --project "src/Modules/$module/AulaVirtual.Modules.$module.Infrastructure/AulaVirtual.Modules.$module.Infrastructure.csproj" \
    --context "$context" $NO_BUILD
}

apply Users UsersDbContext
apply Auth AuthDbContext
apply Authorization AuthorizationDbContext
apply Courses CoursesDbContext
apply Enrollments EnrollmentsDbContext
apply Attendance AttendanceDbContext
apply Exams ExamsDbContext
