# Tracker cache regression check

From the repository root, using the .NET 11 SDK:

```sh
dotnet run --project tests/TrackerCacheSmoke
```

This runs the production cache and SSE implementations in two simulated replicas, sharing a fault-injected in-memory cache. It checks stale fills, remote SSE refreshes, generation loss, Redis failure fallback, and invalidation retry. No database or application configuration is loaded.

To also exercise two independent StackExchange.Redis connections, start a disposable Redis container on loopback. Do not point the harness at a Redis instance used by the app. It accepts only a port and uses a randomly named cache prefix.

```sh
docker run --rm -d --name tracker-cache-smoke -p 127.0.0.1::6379 redis:8-alpine
docker port tracker-cache-smoke 6379/tcp
dotnet run --project tests/TrackerCacheSmoke -- <printed-port>
docker stop tracker-cache-smoke
```

The Redis case also checks cross-replica edit presence, owner-only renewal and release, and expiry after an editor disconnects.
