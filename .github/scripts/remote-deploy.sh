#!/usr/bin/env bash
# Rulează PE INSTANȚA EC2. Îl trimite deploy-host.sh prin ssh (bash -s); nu se copiază pe server.
#
#   remote-deploy.sh <tag> <profil>
#
# Presupune, pe instanță (le pregătește A o singură dată, vezi docs/lab4/cicd.md):
#   ~/pad/.env   adresele specifice instanței (IP privat Cassandra, endpoint ElastiCache etc.).
#                Nu e în repo. Compose îl citește singur, pentru că e în directorul proiectului.
#
# Dacă noua versiune nu pornește sănătos, revine automat la tag-ul de dinainte și iese cu 1,
# deci job-ul din Actions apare roșu chiar dacă serviciile au rămas în picioare pe versiunea veche.

set -euo pipefail

tag="${1:?tag lipsă}"
profile="${2:?profil lipsă}"
dir="$HOME/pad"
state="$dir/.deployed-tag-$profile"
compose=(docker compose --project-directory "$dir" -f "$dir/docker-compose.cloud.yml")

# Credențialele ghcr.io nu rămân pe disc după deploy, indiferent cum se termină scriptul.
trap 'docker logout ghcr.io > /dev/null 2>&1 || true' EXIT

[[ -f "$dir/.env" ]] || { echo "Lipsește $dir/.env pe $(hostname). Vezi docs/lab4/cicd.md." >&2; exit 1; }

# Contractul cu docker-compose.cloud.yml: FIECARE serviciu are un profil (edge / app / data).
# Un serviciu fără profil ar porni pe toate instanțele, deci ar exista 3 proxy-uri, 3 Cassandre...
unprofiled="$("${compose[@]}" config --services)"
if [[ -n "$unprofiled" ]]; then
  echo "Servicii fără profil în docker-compose.cloud.yml: $unprofiled" >&2
  exit 1
fi

services="$("${compose[@]}" --profile "$profile" config --services)"
[[ -n "$services" ]] || { echo "Profilul '$profile' nu are niciun serviciu." >&2; exit 1; }
echo "Servicii pe $(hostname) (profil $profile): $(echo "$services" | tr '\n' ' ')"

previous="$(cat "$state" 2>/dev/null || true)"

# --wait: așteaptă healthcheck-urile din compose (sau doar "running", dacă un serviciu nu are).
# Warehouse-ul încearcă Cassandra până la ~150 s înainte să renunțe, de aici marja de 300 s.
up() {
  # PAD_TAG din mediu are prioritate fata de PAD_TAG=latest din ~/pad/.env, deci ruleaza exact tag-ul cerut.
  PAD_TAG="$1" "${compose[@]}" --profile "$profile" pull --quiet \
    && PAD_TAG="$1" "${compose[@]}" --profile "$profile" up -d --remove-orphans --wait --wait-timeout 300
}

if up "$tag"; then
  echo "$tag" > "$state"
  "${compose[@]}" --profile "$profile" ps
  # Imaginile vechi nefolosite se adună la fiecare merge și umplu discul de 8 GB.
  # Cele șterse se pot trage din nou din ghcr.io dacă e nevoie de rollback.
  docker image prune -af --filter "until=168h" > /dev/null || true
  echo "OK: $profile rulează $tag"
  exit 0
fi

echo "EȘEC: $profile nu a pornit sănătos pe $tag. Ultimele loguri:" >&2
"${compose[@]}" --profile "$profile" ps >&2 || true
"${compose[@]}" --profile "$profile" logs --tail 40 >&2 || true

if [[ -n "$previous" && "$previous" != "$tag" ]]; then
  echo "Revin la $previous" >&2
  if up "$previous"; then
    echo "Rollback reușit: $profile rulează din nou $previous" >&2
  else
    echo "Și rollback-ul a eșuat. Intervenție manuală pe $(hostname)." >&2
  fi
fi
exit 1
