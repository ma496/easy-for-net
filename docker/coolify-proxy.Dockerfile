# Caddy with its configuration built in, for docker-compose.coolify.yml: an image carries the file
# wherever Coolify runs the stack, with no bind mount from the repository to depend on.
# caddy:2-alpine, pinned by digest as the compose files pin theirs: bump both together
FROM caddy:2-alpine@sha256:003a97808e781aa9f7e75cc2f43d34d461099031faf5e20faefb9f61126836f0
COPY Caddyfile.coolify /etc/caddy/Caddyfile
