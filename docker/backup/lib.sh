# Shared by backup-now, backup-schedule and restore-backup; sourced, never run. POSIX sh.
#
# A backup is a directory BACKUP_DIR/<YYYYMMDDTHHMMSSZ> (UTC) holding database.dump (pg_dump's
# custom format), uploads.tar.gz and keys.tar.gz. It is written under another name and renamed
# when complete, so a directory with such a name is always a whole backup. PostgreSQL is reached
# through the PGHOST, PGDATABASE, PGUSER and PGPASSWORD variables, so no password is on a command
# line.
BACKUP_DIR=${BACKUP_DIR:-/backups}
RETENTION_DAYS=${BACKUP_RETENTION_DAYS:-14}
# Without leading zeros, which arithmetic would read as octal: 07 is seven days.
while :; do
  case $RETENTION_DAYS in
    0?*) RETENTION_DAYS=${RETENTION_DAYS#0} ;;
    *) break ;;
  esac
done
# Present while the last run failed: what the container's healthcheck looks for.
FAILED_MARKER=$BACKUP_DIR/.failed

log() { printf '%s backup: %s\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$*"; }
die() {
  log "error: $*" >&2
  exit 1
}

check_retention() {
  case $RETENTION_DAYS in
    "" | 0 | *[!0-9]*) die "BACKUP_RETENTION_DAYS must be a whole number of days, 1 or more, not '$RETENTION_DAYS'" ;;
  esac
}

# The complete backups, oldest first (the shell sorts a glob, and the names sort by time).
list_backups() {
  for dir in "$BACKUP_DIR"/[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]T[0-9][0-9][0-9][0-9][0-9][0-9]Z; do
    [ ! -d "$dir" ] || printf '%s\n' "${dir##*/}"
  done
}

# prune_backups NOW: delete the backups more than RETENTION_DAYS older than NOW (seconds since the
# epoch), judged by their names, and what an interrupted run left a day or more ago. The newest
# backup is kept whatever its age.
prune_backups() {
  cutoff=$(date -u -d "@$(($1 - RETENTION_DAYS * 86400))" +%Y%m%d%H%M%S)
  newest=$(list_backups | tail -n 1)
  for old in $(list_backups); do
    [ "$old" != "$newest" ] || continue
    if [ "$(printf '%s' "$old" | tr -d TZ)" -lt "$cutoff" ]; then
      rm -rf "${BACKUP_DIR:?}/$old"
      log "removed $old, older than $RETENTION_DAYS days"
    fi
  done
  find "$BACKUP_DIR" -maxdepth 1 -name '.partial-*' -mtime +0 -exec rm -rf {} +
}

# seconds_until HH:MM NOW: how long from NOW (seconds since the epoch) to the next HH:MM UTC.
seconds_until() {
  case $1 in
    [01][0-9]:[0-5][0-9] | 2[0-3]:[0-5][0-9]) ;;
    *) die "BACKUP_SCHEDULE must be a time of day in UTC as HH:MM, not '$1'" ;;
  esac
  hour=${1%:*}
  minute=${1#*:}
  # Without its leading zero, which arithmetic would read as octal.
  wait_for=$(((${hour#0} * 3600 + ${minute#0} * 60 - $2 % 86400 + 86400) % 86400))
  [ "$wait_for" -ne 0 ] || wait_for=86400
  echo "$wait_for"
}

# upload_backup NAME: the off-site copy, to <bucket>/NAME (BACKUP_S3_BUCKET may carry a prefix,
# bucket/prefix). With no BACKUP_S3_* set the backup stays local; with only some of them, or an
# endpoint that is not https, the run fails, the local copy complete. rclone is configured through its environment variables, so the keys are on no
# command line and in no file.
upload_backup() {
  missing=""
  [ -n "${BACKUP_S3_ENDPOINT:-}" ] || missing="$missing BACKUP_S3_ENDPOINT"
  [ -n "${BACKUP_S3_BUCKET:-}" ] || missing="$missing BACKUP_S3_BUCKET"
  [ -n "${BACKUP_S3_ACCESS_KEY:-}" ] || missing="$missing BACKUP_S3_ACCESS_KEY"
  [ -n "${BACKUP_S3_SECRET_KEY:-}" ] || missing="$missing BACKUP_S3_SECRET_KEY"
  if [ -n "$missing" ]; then
    if [ "$missing" = " BACKUP_S3_ENDPOINT BACKUP_S3_BUCKET BACKUP_S3_ACCESS_KEY BACKUP_S3_SECRET_KEY" ]; then
      log "no off-site copy: BACKUP_S3_* is not set, so backups stay local, in the backups volume"
    else
      die "no off-site copy, not set:$missing. Set all four BACKUP_S3_* values, or none; the local copy of $1 is complete"
    fi
    return 0
  fi
  # A backup holds the database and its keys: never over plain http. No scheme means https.
  case $BACKUP_S3_ENDPOINT in
    [Hh][Tt][Tt][Pp][Ss]://*) ;;
    *://*) die "no off-site copy: BACKUP_S3_ENDPOINT must start with https:// (or name no scheme); the local copy of $1 is complete" ;;
  esac
  # No config file: the remote "offsite" is these variables alone. Fewer low-level retries than
  # rclone's ten, so a wrong endpoint fails in minutes.
  RCLONE_CONFIG=/dev/null \
    RCLONE_CONFIG_OFFSITE_TYPE=s3 \
    RCLONE_CONFIG_OFFSITE_PROVIDER=Other \
    RCLONE_CONFIG_OFFSITE_ENDPOINT=$BACKUP_S3_ENDPOINT \
    RCLONE_CONFIG_OFFSITE_REGION=${BACKUP_S3_REGION:-} \
    RCLONE_CONFIG_OFFSITE_ACCESS_KEY_ID=$BACKUP_S3_ACCESS_KEY \
    RCLONE_CONFIG_OFFSITE_SECRET_ACCESS_KEY=$BACKUP_S3_SECRET_KEY \
    RCLONE_CONFIG_OFFSITE_NO_CHECK_BUCKET=true \
    RCLONE_LOW_LEVEL_RETRIES=3 \
    rclone copy "$BACKUP_DIR/$1" "offsite:$BACKUP_S3_BUCKET/$1" ||
    die "the upload of $1 to the S3 bucket failed; the local copy is complete"
  log "uploaded $1 to $BACKUP_S3_BUCKET"
}
