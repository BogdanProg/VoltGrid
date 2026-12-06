# PROGRESS

## Current stage
Stage 4.2 — `StartTransaction`, session creation (new chat).
Session logic goes to `VoltGrid.Application`; a Gateway handler only translates the message and calls it.

## Done
- [x] 0.1–0.2 — solution skeleton (7 projects), docker-compose: postgres, redis, kafka
- [x] 1.1–1.2 — domain, `DbContext`, migrations, seeding
- [x] 2.1–2.3 — contract, bidirectional stream, `BootNotification`, `Heartbeat`, `StatusNotification`, admission (decisions 4–7)
- [x] 3.1–3.2 — simulator: boot retries, statuses, heartbeat loop, reconnect with backoff and jitter (decisions 8–9)
- [x] 4.0 — refactoring: `SimulatedStation` class; Gateway = transport + one handler per message
- [x] 4.1 — `Authorize`; station admission in one place (decision 10)

## Current state
**Simulator.** One `SimulatedStation` (ST-001, Plus, 123; must match `DevDataSeeder`), one `await` chain, no locks: boot (if not accepted in this process) → status of every connector → heartbeat loop. `SendAsync` writes a message and waits up to 35 s for the reply with the same `message_id`. Does not send `Authorize` yet.

**Gateway.**
- `StationLinkService`: transport only (`station-id` header, read loop, `switch` → handler, `message_id` on the reply, one Warning per error reply).
- `StreamState`: boot result of this stream. `StationAdmission.IsAdmittedAsync`: the only place of the admission rule.
- `Handlers/`: Boot, Heartbeat, StatusNotification, Authorize. Singletons; a short-lived `DbContext` from `IDbContextFactory`; `DatabaseErrors.IsUnavailable` decides "database down".
- A new message = a handler in `Handlers/` + `AddSingleton` + a field and constructor parameter in `StationLinkService` + one `switch` line.

**Application / Infrastructure.** `Authorization/AuthorizationService` (normalise the tag, find it, `RfidTag.CheckAuthorization`) behind the port `IRfidTagRepository`; `RfidTagRepository` in Infrastructure.

**Contract.** Station → `boot_notification` 2, `heartbeat` 3, `status_notification` 4, `authorize` 5. Server → `boot_notification_response` 2, `error` 3 (`NOT_ACCEPTED`, `RETRY_LATER`), `heartbeat_response` 4, `status_notification_response` 5, `authorize_response` 6.

**Seed data.** `ST-001` (Plus, 123), `ST-002` (Pro, 456), connectors 1 and 2 each. Tags: `01A1B2C3D4` valid, `02A1B2C3D4` blocked, `03A1B2C3D4` expired.

**Manual check** (zsh, repo root; ST-002, so the simulator keeps ST-001):
```
vg() {
  grpcurl -plaintext -import-path src/VoltGrid.Contracts/Protos -proto station_link.proto \
    -H "station-id: $1" -d @ localhost:5205 voltgrid.station.v1.StationLink/Connect
}
vg ST-002 <<'EOF'
{"messageId": "1", "bootNotification": {"model": "Pro", "serialNumber": "456", "firmwareVersion": "1.0.5"}}
{"messageId": "2", "authorize": {"idTag": "01A1B2C3D4"}}
EOF
```
Database down between two messages: `{ echo '<msg 1>'; sleep 2; docker compose stop postgres >/dev/null 2>&1; echo '<msg 2>'; } | vg ST-002`, then `docker compose up -d --wait postgres`.

## Next
4.2 starts with the simulator presenting a tag (moved from 4.1). The driver flow (`Authorize` → `StartTransaction`) runs next to the heartbeat loop: two flows on one stream break the write-then-read `SendAsync`. Choose: one outstanding request (`SemaphoreSlim`; OCPP-J also allows only one unanswered request) or a separate read loop (needed by 9.3 anyway). `StartTransaction` checks the tag again via `AuthorizationService`.

## Technical debt
Repo and build:
- Central Package Management (`Directory.Packages.props`); align gRPC (`Grpc.AspNetCore` 2.64.0 vs Contracts 2.84.0), consider `Grpc.AspNetCore.Server`
- NU1903: vulnerable `Microsoft.OpenApi` 2.0.0 in Charging.Api; its `Program.cs` is still the template
- `WarningsAsErrors` for CA2017 in Gateway (log placeholder mismatch)
- `git push` via `gh auth login` (`brew install gh` from the admin account)
- Files end without a newline; Rider: "Ensure every saved file ends with a line break"
- README: stations are not authenticated (deliberate limitation)

Contract and Gateway:
- `INVALID_REQUEST` is used by StartTransaction only (4.2); an unsupported payload still gets no reply (OCPP `NotImplemented`), so the station waits 35 s
- "Unknown command" reply (OCPP `NotImplemented`), with the first command Gateway sends
- `DatabaseErrors.IsUnavailable` also catches schema errors; narrow to `IsTransient`, keep 57P01 (first error after `docker compose stop postgres`) as "unavailable"
- Heartbeat interval is a constant; move to `appsettings.json` when needed
- Connector 0 (OCPP: the whole station) is not supported

By stage:
- 4.x: simulator reports every connector as `Available` after a reconnect; needs real per-connector state
- 5.5 / 9.4: partial unique index "one active session per connector"
- 8.4: `LastHeartbeat` is not updated while the database is down; a station may look offline after a long outage
- 9.1: two streams with the same station-id are both accepted (the new one should evict the old)
- 9.3: split SimulatedStation: transport (SendAsync, lock, message ids) into its own class, together with the read loop
- 9.5: `kill -9` skips cleanup in `Connect`; a Redis registry entry would stay behind (TTL, lease)
- 9: revisit logic placement (admission and heartbeat in Gateway; sessions, authorization, tariffs to `Charging.Api`; statuses to Kafka at 7)
- 10.3: jitter for boot retry (30 s) and status retry (15 s)
- 10.5: Ctrl+C waits 30 s (`ShutdownTimeout`) because streams never end; a disconnect sometimes arrives as `OperationCanceledException` and is logged as `fail`
- 14: one database failure gives three `fail` entries; client disconnect gives two; EF logs every SQL at Information; tag ids are logged in full (personal data via `OwnerName`), mask them
- 16: unit tests for the authorization rule; `TimeProvider` instead of `DateTimeOffset.UtcNow` in Application