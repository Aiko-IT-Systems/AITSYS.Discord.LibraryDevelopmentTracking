# Renaming an existing tracker stack

The Compose project is `discord-library-development-tracking`. The shorter
container names are for Docker and Portainer; the service keys, Activity
hostname, network aliases, and published port stay the same.

Fresh installations can use the normal Compose files. An existing installation
must attach its **current** storage to the new project. Don't run the new stack
against newly created volumes.

## SidePlus cutover

1. Confirm backups and the maintenance window. Inspect the old project’s mounts
   and shared network. Copy `docker-compose.storage.example.yml` to
   `docker-compose.storage.yml` on the host and verify its volume names against
   the existing containers. The example uses the old default project name.
   The override is local to the host and is automatically loaded by
   `./redeploy.sh`. With manual Compose commands, include it explicitly.
2. With the new files already checked out, validate and build before stopping
   anything:

   ```bash
   compose=(docker compose -f docker-compose.yml -f docker-compose.storage.yml -f docker-compose.docs.yml)
   "${compose[@]}" config --quiet
   "${compose[@]}" build activity tracker-docs
   ```

3. Stop the old project without deleting any resources. Do not have both
   database or cache containers running against the same volume.

   ```bash
   old=aitsysdiscordlibrarydevelopmenttracking
   old_running=$(docker ps -q --filter "label=com.docker.compose.project=$old")
   if [[ -n $old_running ]]; then docker stop $old_running; fi
   "${compose[@]}" up -d --no-build --wait --wait-timeout 120
   ```

4. Verify PostgreSQL, Redis, Docs and Activity health, and confirm the new
   containers use the same four volume names and the same Docs repo bind mount.
   Check the Activity can still reach Docs and that the proxy can still resolve
   `discord-libdev-tracking`. No bundle upload or config secret change is needed.

For rollback, stop the new project first, then restart the old stopped
containers, database and cache first, then Docs and Activity after their
dependencies are healthy. After validation, remove only the old stopped
containers to clear the old Portainer entry. **Do not remove the volumes or the
shared `discord-tools-network`**, including via an old Compose `down -v`.
