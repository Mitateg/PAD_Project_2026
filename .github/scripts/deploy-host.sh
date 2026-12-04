#!/usr/bin/env bash
# Rulează pe RUNNER-ul GitHub (pasul de deploy din deploy.yml), nu pe instanță.
#
#   deploy-host.sh <alias-ssh> <profil-compose>
#   ex: deploy-host.sh pad-app app
#
# Ce face, pe instanța dată:
#   1. trimite docker-compose.cloud.yml în ~/pad/ (scriere atomică: .new, apoi mv);
#   2. autentifică Docker la ghcr.io cu tokenul job-ului (trimis pe stdin, nu ca argument);
#   3. rulează remote-deploy.sh acolo, cu tag-ul și profilul primite.
#
# Variabile de mediu: TAG, GHCR_TOKEN, GITHUB_ACTOR (le pune GitHub Actions / deploy.yml).

set -euo pipefail

host="${1:?alias ssh lipsă}"
profile="${2:?profil compose lipsă}"
: "${TAG:?}" "${GHCR_TOKEN:?}" "${GITHUB_ACTOR:?}"

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/../.." && pwd)"

echo "::group::$host: compose file"
ssh "$host" 'mkdir -p ~/pad && cat > ~/pad/docker-compose.cloud.yml.new && mv ~/pad/docker-compose.cloud.yml.new ~/pad/docker-compose.cloud.yml' \
  < "$repo_root/docker-compose.cloud.yml"
echo "::endgroup::"

echo "::group::$host: login ghcr.io"
printf '%s' "$GHCR_TOKEN" | ssh "$host" docker login ghcr.io -u "$GITHUB_ACTOR" --password-stdin
echo "::endgroup::"

# TAG a fost validat în deploy.yml (doar [A-Za-z0-9_.-]); profilul e o constantă din workflow.
echo "::group::$host: deploy $TAG (profil $profile)"
# shellcheck disable=SC2029  # intenționat: valorile se expandează aici, pe runner
ssh "$host" "bash -s -- '$TAG' '$profile'" < "$script_dir/remote-deploy.sh"
echo "::endgroup::"
