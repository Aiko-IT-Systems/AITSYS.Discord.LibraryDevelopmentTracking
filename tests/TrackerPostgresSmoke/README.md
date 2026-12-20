# Tracker PostgreSQL regression check

To check Discord integration capacity, installer attribution, and caching without a database or Discord connection, run `dotnet run --project tests/TrackerPostgresSmoke -- --guild-integrations`.

Run `dotnet run --project tests/TrackerPostgresSmoke -- --bot-request-notifications` to check notification recipients, preview, and blocked DMs with a fake transport. The full database smoke also checks the real update route for staff-only access, preview without queue mutation, and rejection of an update to a resolved request.

From the repository root, use the .NET 11 SDK and a disposable PostgreSQL 17 container. The harness accepts only a localhost port with the test password below. It creates and deletes a unique test database; it never loads the application's configuration, starts the bot or accesses a live tracker.

```sh
docker run --rm -d --name tracker-postgres-smoke -e POSTGRES_PASSWORD=tracker-smoke -p 127.0.0.1::5432 postgres:17-alpine
docker exec tracker-postgres-smoke pg_isready -h 127.0.0.1 -U postgres
docker exec tracker-postgres-smoke psql -U postgres -c "CREATE ROLE tracker_public NOLOGIN"
docker port tracker-postgres-smoke 5432/tcp
dotnet run --project tests/TrackerPostgresSmoke -- <printed-port>
docker stop tracker-postgres-smoke
```

Wait until `pg_isready` reports that it is accepting connections. The check applies the actual EF migrations from a fresh database and uses separate connections/contexts to exercise PostgreSQL row versions, rejection of a lost update, rollback of related audit and status events, the transaction-scoped catalogue lock, and the case-insensitive repository index. It also starts a loopback-only HTTP fixture with the real library creation, tracker lifecycle, and conflict handlers. Two concurrent requests for the same repository must create one library (201 and 409); injected save failures verify that known conflicts return 409 and unrelated database failures still return 500. The lifecycle check confirms disabled metadata is admin-only and permanent deletion rejects stale revisions, removes tracker-owned rows and files, and preserves library records. A library lifecycle check covers restore backfill, archived-only deletion, and preservation of trackers and registered test bots.

The health check also verifies PostgreSQL table count, database size and uptime. To verify Redis metrics, start a disposable Redis 8 container with a loopback port and pass that port in TRACKER_SMOKE_REDIS_PORT. Use a disposable Redis instance only: in addition to checking metrics, the public API smoke test briefly pauses Redis to verify an empty 503 without a PostgreSQL fallback.
