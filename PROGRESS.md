# PROGRESS

## Current stage
4.2 is done. Next is 4.3: MeterValues and StopTransaction, sessions still in a plain table.

## Done
- [x] 0.1-0.2 Solution skeleton, 7 projects, docker-compose with postgres, redis and kafka
- [x] 1.1-1.2 Domain, DbContext, migrations, seed data
- [x] 2.1-2.3 Contract, bidirectional stream, BootNotification, Heartbeat, StatusNotification, admission (decisions 4-7)
- [x] 3.1-3.2 Simulator: boot retries, statuses, heartbeat loop, reconnect with backoff and jitter (decisions 8-9)
- [x] 4.0 Refactoring: SimulatedStation class, Gateway split into transport and one handler per message
- [x] 4.1 Authorize, admission in one place (decision 10)
- [x] 4.2 StartTransaction creates a session, the simulator drives the whole start (decision 11)

## Where things are

Simulator
- One station, ST-001. Its settings must match DevDataSeeder.
- Two flows share one stream: heartbeat and the driver. SemaphoreSlim keeps one request in flight. When one flow fails, the other one is cancelled and awaited before the reconnect.
- The driver comes once per process, 30 s after start. Tag is the first argument, default 01A1B2C3D4. Flow: Authorize, StartTransaction on connector 1, status Charging.
- A start keeps the same payload and transaction_id until it gets an answer, also after RETRY_LATER or a reconnect.
- Connector state (status, meter) lives for the whole process, so a reconnect reports the real status. Restarting the simulator forgets it.

Gateway
- StationLinkService is transport only. Each message type has its own handler in Handlers/.
- New message: handler, AddSingleton in Program.cs, field and constructor parameter in StationLinkService, one switch line.
- StartTransactionHandler checks admission, then the message data (transaction_id, meter_start_wh, start_time), then calls the service.

Application and Infrastructure
- AuthorizationService returns the decision together with the normalised tag id.
- StartTransactionService checks connector, tariff, tag and an active session for the tag, in that order. Then ChargingSession.Start and save.
- Ports live in Application, repositories in Infrastructure. Every call gets a short-lived DbContext from the factory.

Contract
- Station sends boot_notification 2, heartbeat 3, status_notification 4, authorize 5, start_transaction 6.
- Server sends boot_notification_response 2, error 3, heartbeat_response 4, status_notification_response 5, authorize_response 6, start_transaction_response 7.
- Error codes: NOT_ACCEPTED, RETRY_LATER, INVALID_REQUEST.

Seed data
- ST-001 (Plus, 123) and ST-002 (Pro, 456). Connector 1 is AC at 1.89, connector 2 is DC at 2.79.
- Tags: 01A1B2C3D4 valid, 02A1B2C3D4 blocked, 03A1B2C3D4 expired.

## Manual check
Run from the repo root. Use ST-002 so the simulator keeps ST-001.

```
vg() {
  grpcurl -plaintext -import-path src/VoltGrid.Contracts/Protos -proto station_link.proto \
    -H "station-id: $1" -d @ localhost:5205 voltgrid.station.v1.StationLink/Connect
}

vg ST-002 <<'EOF'
{"messageId": "1", "bootNotification": {"model": "Pro", "serialNumber": "456", "firmwareVersion": "1.0.5"}}
{"messageId": "2", "startTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000001", "connectorNumber": 1, "idTag": "01A1B2C3D4", "meterStartWh": "1000", "startTime": "2026-12-09T20:00:00Z"}}
EOF
```

Sessions stay Active until 4.3, so clean them before a new run:
```
docker compose exec postgres psql -U voltgrid -d voltgrid -c 'delete from "ChargingSessions";'
```

Database down between two messages:
```
{ echo '<msg 1>'; sleep 2; docker compose stop postgres >/dev/null 2>&1; echo '<msg 2>'; } | vg ST-002
docker compose up -d --wait postgres
```

## Next
4.3. MeterValues every few seconds while charging, then StopTransaction. The session gets its stop reading and end time through ChargingSession.Finish and becomes Completed. ConnectorState will need the transaction id and a meter that grows.

## Technical debt
Repo and build
- Central Package Management (Directory.Packages.props). Align gRPC versions: Grpc.AspNetCore 2.64.0 vs 2.84.0 in Contracts
- NU1903: vulnerable Microsoft.OpenApi 2.0.0 in Charging.Api, its Program.cs is still the template
- WarningsAsErrors for CA2017 in Gateway (log placeholder mismatch)
- Some files end without a newline. Rider has a setting for it
- README: stations are not authenticated, on purpose

Contract and Gateway
- An unsupported payload gets no reply, the station waits 35 s. Needs a NotImplemented error
- The station has no answer for an unknown command (NotImplemented). Add it with the first command Gateway sends
- DatabaseErrors.IsUnavailable also catches schema errors. Narrow it to transient ones, keep 57P01 as unavailable
- Heartbeat interval is a constant, move it to appsettings.json when needed
- Connector 0 (the whole station in OCPP) is not supported
- StartTransaction data checks live in the Gateway handler. Move them to Application if a second entry point appears

Simulator
- RETRY_LATER on a start is retried forever. A real station gives up after a timeout
- Restarting the simulator forgets connector state, the session in the database stays Active

By stage
- 5.5: a start repeated after a lost reply gets CONCURRENT_TX instead of ACCEPTED. Fix with transaction_id idempotency
- 5.5 / 9.4: two starts at the same moment can both pass the checks. Partial unique index for one active session per connector and per tag, lock on the connector
- 8.4: LastHeartbeat is not updated while the database is down. Stuck Active sessions after a station restart
- 9.1: two streams with the same station-id are both accepted, the new one should evict the old
- 9.3: move the simulator transport (SendAsync, lock, message ids) into its own class together with the read loop
- 9.5: kill -9 skips cleanup in Connect, a Redis registry entry would stay behind (TTL, lease)
- 9: revisit where logic lives. Admission and heartbeat in Gateway, sessions, authorization and tariffs in Charging.Api, statuses to Kafka at 7
- 10.3: jitter for boot retry (30 s) and status retry (15 s)
- 10.5: Ctrl+C waits 30 s because streams never end. A disconnect sometimes comes as OperationCanceledException and is logged as fail
- 14: one database failure gives three fail entries, a client disconnect gives two. EF logs every SQL at Information. Tag ids are logged in full, mask them
- 16: unit tests for the authorization rule and the start order. TimeProvider instead of DateTimeOffset.UtcNow in Application