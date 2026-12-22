# The backup service (docker-compose.prod.yml and docker-compose.coolify.yml): PostgreSQL's own
# client tools, tar and rclone, and the three scripts in docker/backup. Built from the same image
# the database runs (postgres:17-alpine, pinned by digest), so pg_dump always matches the server:
# bump both together. No third-party backup image ever holds the database password.
# postgres:17-alpine
FROM postgres:17-alpine@sha256:84962f84a57fd2e6333de040999ad81cb6497e10bbf428579955fec06c5db325

# GNU tar, which keeps numeric owners on restore and tells "a file changed while read" from a failure
RUN apk add --no-cache rclone tar

COPY backup/ /opt/backup/
RUN chmod 755 /opt/backup/backup-now /opt/backup/backup-schedule /opt/backup/restore-backup
ENV PATH="/opt/backup:${PATH}"

# Not the database server the base image would start. It stops on SIGINT; the scheduler takes either.
ENTRYPOINT []
STOPSIGNAL SIGTERM
CMD ["backup-schedule"]
