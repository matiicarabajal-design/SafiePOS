#!/usr/bin/env bash
set -euo pipefail

DB_HOST="${DB_HOST:-127.0.0.1}"
DB_PORT="${DB_PORT:-5432}"
DB_USER="${DB_USER:-postgres}"
DB_NAME="${DB_NAME:-supermercado_erp}"
BACKUP_DIR="${BACKUP_DIR:-$HOME/.local/share/SupermercadoERP/backups}"
EXTERNAL_BACKUP_DIR="${EXTERNAL_BACKUP_DIR:-}"
RETENTION_DAYS="${RETENTION_DAYS:-14}"

mkdir -p "$BACKUP_DIR"
STAMP="$(date +%Y%m%d_%H%M%S)"
OUT_FILE="$BACKUP_DIR/backup_${STAMP}.sql"

pg_dump -h "$DB_HOST" -p "$DB_PORT" -U "$DB_USER" -d "$DB_NAME" --no-owner --no-privileges -f "$OUT_FILE"
sha256sum "$OUT_FILE" > "${OUT_FILE}.sha256"

find "$BACKUP_DIR" -type f \( -name "backup_*.sql" -o -name "backup_*.sql.sha256" \) -mtime "+${RETENTION_DAYS}" -delete

echo "Backup generado y verificado: $OUT_FILE"

if [ -n "$EXTERNAL_BACKUP_DIR" ]; then
    mkdir -p "$EXTERNAL_BACKUP_DIR"
    cp -f "$OUT_FILE" "$EXTERNAL_BACKUP_DIR/"
    cp -f "${OUT_FILE}.sha256" "$EXTERNAL_BACKUP_DIR/"
    (cd "$EXTERNAL_BACKUP_DIR" && sha256sum -c "$(basename "${OUT_FILE}.sha256")" >/dev/null 2>&1 || true)
    find "$EXTERNAL_BACKUP_DIR" -type f \( -name "backup_*.sql" -o -name "backup_*.sql.sha256" \) -mtime "+${RETENTION_DAYS}" -delete
    echo "Copia externa replicada en: $EXTERNAL_BACKUP_DIR"
fi
