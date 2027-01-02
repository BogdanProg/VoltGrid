# PROGRESS

## Current stage
7.2 is done. Gateway writes every recorded meter reading to Kafka. Nobody reads the topic yet. Next is 7.3: a test consumer, offsets and lag.

## Done
- [x] 0.1-0.2 Solution skeleton, 7 projects, docker-compose with postgres, redis and kafka
- [x] 1.1-1.2 Domain, DbContext, migrations, seed data
- [x] 2.1-2.3 Contract, bidirectional stream, BootNotification, Heartbeat, StatusNotification, admission (decisions 4-7)
- [x] 3.1-3.2 Simulator: boot retries, statuses, heartbeat loop, reconnect with backoff and jitter (decisions 8-9)
- [x] 4.0 Refactoring: SimulatedStation class, Gateway split into transport and one handler per message
- [x] 4.1 Authorize, admission in one place (decision 10)
- [x] 4.2 StartTransaction creates a session, the simulator drives the whole start (decision 11)
- [x] 4.3 MeterValues and StopTransaction, a full session from start to stop, sessions still in a plain table (decision 12)
- [x] 5.1 Event sourcing: list of session events, SessionEvents table (decision 13)
- [x] 5.2 Events are saved with the session, session version, retry after a version conflict (decision 14)
- [x] 5.3 The session is rebuilt from its events on every read (decision 15)
- [x] 5.4 Snapshots every 50 events, recovery after a Gateway restart (decision 16)
- [x] 5.5 Idempotent StartTransaction, one active session per tag (decision 17)
- [x] 6.1 Used energy from meter deltas, meter reset, power limit (decision 18)
- [x] 6.2 Cost of a session, counted once at the stop (decision 19)
- [x] 7.1 Kafka topic for meter readings, partitions, the station id as the key (decision 20)
- [x] 7.2 Gateway publishes meter readings to Kafka, acks, idempotent producer (decision 21)

## Where things are

Simulator
- One station, ST-001. Its settings must match DevDataSeeder.
- Two flows share one stream: heartbeat and the driver. SemaphoreSlim keeps one request in flight. When one flow fails, the other one is cancelled and awaited before the reconnect.
- The driver comes once per process, 30 s after start. Tag is the first argument, default 01A1B2C3D4. Flow: Authorize, StartTransaction on connector 1, status Charging, a meter reading every 10 s for 60 s at 11 kW, StopTransaction, status Available.
- The meter follows the clock while energy flows, also while the link is down.
- A start and a stop each keep the same payload until they get an answer, also after RETRY_LATER or a reconnect. A meter reading that gets RETRY_LATER is skipped, the next one covers it.
- Connector state (status, meter, transaction id, pending stop) lives for the whole process. A reconnect reports the real status and resumes the readings. Restarting the simulator forgets it.

Gateway
- StationLinkService is transport only. Each message type has its own handler in Handlers/.
- New message: handler, AddSingleton in Program.cs, field and constructor parameter in StationLinkService, one switch line.
- Start, meter and stop handlers check admission, then the message data with MessageLimits, then do their work.
- MeterValuesHandler saves the reading through RecordMeterService. A version conflict that survives three attempts gives RETRY_LATER. StopTransactionHandler answers every valid stop with an empty reply and picks the log level from the outcome.

Application and Infrastructure
- AuthorizationService returns the decision together with the normalised tag id.
- StartTransactionService first looks for a session with the same station and transaction id. Found with the same data it is AlreadyStarted, with different data ConflictingStart. Then it checks connector, tariff, tag and an active session for the tag, in that order. Then ChargingSession.Start and save.
- Two unique indexes on ChargingSessions stop simultaneous starts: (StationId, TransactionId), and RfidTagId among active sessions only. The repository turns them into DuplicateTransactionException and TagAlreadyChargingException. The index names are written in ChargingSessionRepository, so renaming an index means changing them there.
- StopTransactionService finds the session by station and transaction id, calls ChargingSession.Finish and saves when there is a new event. RecordMeterService does the same with ChargingSession.RecordMeter. Both read the session again after a version conflict, three attempts at most. After the save RecordMeterService publishes the reading.
- Ports live in Application, repositories in Infrastructure. Every call gets a short-lived DbContext from the factory, so UpdateAsync saves a detached session with Update.

Used energy
- ChargingSession.CountUsage does all the counting. Apply calls it for MeterRecorded while the session is active and for SessionStopped.
- LastMeterWh and LastMeterAt are the last counted reading. A skipped reading does not change them.
- MaxPowerWatts is copied from the connector at the start and stored in SessionStarted, the same way as the price.
- UsedWh is a column in ChargingSessions. MaxPowerWatts, LastMeterWh and LastMeterAt are ignored in ChargingSessionConfiguration and live in the events and the snapshot.
- MeterStopWh minus MeterStartWh is not the used energy. Take UsedWh.

Cost
- Finish raises CostCalculated right after SessionStopped. Nothing else counts money.
- Currency is copied from the tariff at the start, the same way as the price.

Event store
- Events are records in Domain/SessionEvents.cs: SessionStarted, MeterRecorded, SessionStopped, CostCalculated, ConflictingStopReceived.
- StoredSessionEvent is the table row and lives in Infrastructure. The key is (SessionId, Version).
- ChargingSession changes its fields only in Apply. Raise is for a new event: Apply plus NewEvents. Replay is for stored events: Apply only. A new event type needs a case in Apply.
- SessionEventSerializer turns an event into a row and back. A new event type must be added to its dictionary.
- ChargingSessionRepository saves the session row and the events in one transaction and throws SessionVersionConflictException when the version is taken.
- FindByTransactionAsync takes only the id from ChargingSessions, then reads the last snapshot and the events after it, and calls ChargingSession.Replay. Without a snapshot it reads all events.
- SessionSnapshot is a record in Domain, made by ChargingSession.ToSnapshot. StoredSessionSnapshot is the table row, SessionSnapshotSerializer turns one into the other. The key is (SessionId, Version).
- A new field in ChargingSession has to be added in three places: SessionSnapshot, ToSnapshot and Replay from a snapshot. Then delete the old snapshots.
- A session row without events cannot be read any more. Delete old test sessions.

Contract
- Station sends boot_notification 2, heartbeat 3, status_notification 4, authorize 5, start_transaction 6, meter_values 7, stop_transaction 8.
- Server sends boot_notification_response 2, error 3, heartbeat_response 4, status_notification_response 5, authorize_response 6, start_transaction_response 7, meter_values_response 8, stop_transaction_response 9.
- Error codes: NOT_ACCEPTED, RETRY_LATER, INVALID_REQUEST.

Kafka
- One broker in docker-compose. Programs on the Mac use localhost:9093, containers use kafka:9092.
- Topic meter-values has 6 partitions, the key is the station id. Topics are not created automatically.
- RecordMeterService calls IMeterReadingPublisher from Application/Telemetry. KafkaMeterReadingPublisher in Infrastructure/Messaging is the only class that talks to Kafka.
- There is one producer for the whole Gateway. Its settings are in Program.cs, the address is ConnectionStrings:Kafka in appsettings.Development.json.
- Publish does not wait for Kafka. A reading that does not arrive within 5 minutes is an error in the Gateway log.
- The data is in the voltgrid-kfdata volume, mounted at /var/lib/kafka/data. One level higher the image puts the data into an anonymous volume and docker compose down loses it.

Seed data
- ST-001 (Plus, 123) and ST-002 (Pro, 456). Connector 1 is AC at 1.89, connector 2 is DC at 2.79.
- Tags: 01A1B2C3D4 valid, 02A1B2C3D4 blocked, 03A1B2C3D4 expired.

## Manual check
Run from the repo root. Use ST-002 so the simulator keeps ST-001. A transactionId can be used only once, so clean the sessions or take a new id before a new run.

```
vg() {
  grpcurl -plaintext -import-path src/VoltGrid.Contracts/Protos -proto station_link.proto \
    -H "station-id: $1" -d @ localhost:5205 voltgrid.station.v1.StationLink/Connect
}

vg ST-002 <<'EOF'
{"messageId": "1", "bootNotification": {"model": "Pro", "serialNumber": "456", "firmwareVersion": "1.0.5"}}
{"messageId": "2", "startTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000101", "connectorNumber": 1, "idTag": "01A1B2C3D4", "meterStartWh": "1000", "startTime": "2026-12-18T16:00:00Z"}}
{"messageId": "3", "meterValues": {"transactionId": "0193a8f0-0000-7000-8000-000000000101", "meterWh": "1500", "timestamp": "2026-12-18T16:05:00Z"}}
{"messageId": "4", "stopTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000101", "meterStopWh": "2000", "stopTime": "2026-12-18T16:10:00Z"}}
{"messageId": "5", "stopTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000101", "meterStopWh": "2000", "stopTime": "2026-12-18T16:10:00Z"}}
{"messageId": "6", "stopTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000101", "meterStopWh": "2100", "stopTime": "2026-12-18T16:10:00Z"}}
{"messageId": "7", "stopTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000999", "meterStopWh": "500", "stopTime": "2026-12-18T16:10:00Z"}}
{"messageId": "8", "stopTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000101", "stopTime": "2026-12-18T16:10:00Z"}}
{"messageId": "9", "meterValues": {"transactionId": "0193a8f0-0000-7000-8000-000000000101", "timestamp": "2026-12-18T16:06:00Z"}}
EOF
```

Expected replies: 2 is ACCEPTED, 3 to 7 are empty, 8 and 9 are INVALID_REQUEST. In the Gateway log 4 is Finished, 5 is AlreadyFinished, 6 is a Warning about a conflict, 7 is a Warning about an unknown session. In the database there is one Completed session with MeterStopWh 2000, not 2100, and Version 5. The events are SessionStarted, MeterRecorded 1500, SessionStopped 2000, CostCalculated 1.89, ConflictingStopReceived 2100.

Clean the sessions:
```
docker compose exec postgres psql -U voltgrid -d voltgrid -c 'delete from "SessionSnapshots"; delete from "SessionEvents"; delete from "ChargingSessions";'
```

Look at the sessions:
```
docker compose exec postgres psql -U voltgrid -d voltgrid -c 'select "StationId", "MeterStartWh", "MeterStopWh", "UsedWh", "Cost", "Currency", "Status", "Version" from "ChargingSessions";'
```

Look at the events:
```
docker compose exec postgres psql -U voltgrid -d voltgrid -c 'select "Version", "EventType", "Payload" from "SessionEvents" order by "SessionId", "Version";'
```

A meter reset and a glitch. Clean the sessions, then:
```
vg ST-002 <<'EOF'
{"messageId": "1", "bootNotification": {"model": "Pro", "serialNumber": "456", "firmwareVersion": "1.0.5"}}
{"messageId": "2", "startTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000401", "connectorNumber": 1, "idTag": "01A1B2C3D4", "meterStartWh": "14000", "startTime": "2026-12-29T16:00:00Z"}}
{"messageId": "3", "meterValues": {"transactionId": "0193a8f0-0000-7000-8000-000000000401", "meterWh": "15000", "timestamp": "2026-12-29T16:05:00Z"}}
{"messageId": "4", "meterValues": {"transactionId": "0193a8f0-0000-7000-8000-000000000401", "meterWh": "900000", "timestamp": "2026-12-29T16:05:10Z"}}
{"messageId": "5", "meterValues": {"transactionId": "0193a8f0-0000-7000-8000-000000000401", "meterWh": "500", "timestamp": "2026-12-29T16:07:00Z"}}
{"messageId": "6", "stopTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000401", "meterStopWh": "3000", "stopTime": "2026-12-29T16:15:00Z"}}
{"messageId": "7", "stopTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000401", "meterStopWh": "3000", "stopTime": "2026-12-29T16:15:00Z"}}
{"messageId": "8", "stopTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000401", "meterStopWh": "3500", "stopTime": "2026-12-29T16:15:00Z"}}
EOF
```
4 is a glitch and is skipped, 5 is the first reading after a reset, 7 is a repeated stop, 8 is a different stop. UsedWh is 4000, which is 1000 + 500 + 2500. Cost is 7.56 PLN. Version is 7, so all seven events are stored, the glitch too.

Version conflict. Clean the sessions, send only messages 1 and 2, then paste the whole block. psql takes version 2 and keeps it for 10 s, the stop from Gateway has to wait and try again:
```
docker compose exec -T postgres psql -U voltgrid -d voltgrid <<'EOF' &
begin;
insert into "SessionEvents" ("SessionId", "Version", "EventType", "Payload", "RecordedAt")
select "Id", 2, 'SessionStopped', '{"MeterStopWh": 2000, "StoppedAt": "2026-12-18T16:10:00+00:00"}', now()
from "ChargingSessions";
update "ChargingSessions" set "Status" = 2, "MeterStopWh" = 2000, "EndTime" = '2026-12-18T16:10:00Z', "Version" = 2;
select pg_sleep(10);
commit;
EOF
sleep 3
vg ST-002 <<'EOF'
{"messageId": "1", "bootNotification": {"model": "Pro", "serialNumber": "456", "firmwareVersion": "1.0.5"}}
{"messageId": "2", "stopTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000101", "meterStopWh": "2100", "stopTime": "2026-12-18T16:10:00Z"}}
EOF
```
The stop gets an empty reply. The events are SessionStarted, SessionStopped 2000, ConflictingStopReceived 2100. The session has Version 3 and MeterStopWh 2000. The Gateway log has one duplicate key error for PK_SessionEvents.

State comes from the events. Clean the sessions, send messages 1 to 3, then break the row:
```
docker compose exec -T postgres psql -U voltgrid -d voltgrid -c 'update "ChargingSessions" set "MeterStartWh" = 9, "PricePerKwh" = 0;'
```
Send messages 1 and 4 and look at the row:
```
docker compose exec -T postgres psql -U voltgrid -d voltgrid -c 'select "MeterStartWh", "MeterStopWh", "PricePerKwh", "Status", "Version" from "ChargingSessions";'
```
MeterStartWh is 1000 again, PricePerKwh is 1.89, Status is 2 and Version is 4.

Snapshots. Clean the sessions, then send a start and 59 readings:
```
{
  echo '{"messageId": "1", "bootNotification": {"model": "Pro", "serialNumber": "456", "firmwareVersion": "1.0.5"}}'
  echo '{"messageId": "2", "startTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000201", "connectorNumber": 1, "idTag": "01A1B2C3D4", "meterStartWh": "1000", "startTime": "2026-12-28T16:00:00Z"}}'
  for i in $(seq 1 59); do
    printf '{"messageId": "m%d", "meterValues": {"transactionId": "0193a8f0-0000-7000-8000-000000000201", "meterWh": "%d", "timestamp": "2026-12-28T16:%02d:00Z"}}\n' $i $((1000 + i * 10)) $i
  done
} | vg ST-002
docker compose exec -T postgres psql -U voltgrid -d voltgrid -c 'select "Version", "State" from "SessionSnapshots";'
```
There are 60 events and one snapshot with Version 50. No snapshot usually means that Gateway still runs the old build.

A repeated start. Clean the sessions, then:
```
vg ST-002 <<'EOF'
{"messageId": "1", "bootNotification": {"model": "Pro", "serialNumber": "456", "firmwareVersion": "1.0.5"}}
{"messageId": "2", "startTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000301", "connectorNumber": 1, "idTag": "01A1B2C3D4", "meterStartWh": "1000", "startTime": "2026-12-28T16:00:00Z"}}
{"messageId": "3", "startTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000301", "connectorNumber": 1, "idTag": "01a1b2c3d4", "meterStartWh": "1000", "startTime": "2026-12-28T16:00:00Z"}}
{"messageId": "4", "startTransaction": {"transactionId": "0193a8f0-0000-7000-8000-000000000301", "connectorNumber": 1, "idTag": "01A1B2C3D4", "meterStartWh": "1200", "startTime": "2026-12-28T16:00:00Z"}}
EOF
```
2 and 3 are ACCEPTED, 4 is INVALID_REQUEST. There is one session with MeterStartWh 1000 and Version 1.

Two starts at the same moment. Keep the session from the check above. psql hides it and inserts it again in a transaction that stays open for 10 s:
```
docker compose exec -T postgres psql -U voltgrid -d voltgrid <<'EOF' &
create temp table s as select * from "ChargingSessions";
create temp table e as select * from "SessionEvents";
delete from "SessionEvents";
delete from "ChargingSessions";
begin;
insert into "ChargingSessions" select * from s;
insert into "SessionEvents" select * from e;
select pg_sleep(10);
commit;
EOF
sleep 3
```
Then send messages 1 and 2 again within the 10 s. The answer waits for the commit and is ACCEPTED, and there is still one session. For the tag rule send a start from ST-001 (model Plus, serial 123) with another transactionId and the same tag instead. It gets CONCURRENT_TX. Both times the Gateway log has one duplicate key error from EF.

A broken snapshot. Set the price in it to 0:
```
docker compose exec -T postgres psql -U voltgrid -d voltgrid -c "update \"SessionSnapshots\" set \"State\" = jsonb_set(\"State\", '{PricePerKwh}', '0');"
```
Send one more reading. PricePerKwh in ChargingSessions becomes 0, so the session was read from the snapshot. Now delete the snapshots and send another reading:
```
docker compose exec -T postgres psql -U voltgrid -d voltgrid -c 'delete from "SessionSnapshots";'
```
PricePerKwh is 1.89 again.

Gateway crash in the middle of a session. Clean the sessions, start Gateway and the simulator, wait for two meter lines in the simulator log and kill Gateway:
```
kill -9 $(lsof -ti tcp:5205 -sTCP:LISTEN)
```
Start Gateway again after about 10 s. The simulator reconnects without a boot and goes on with the readings. In the end there is one Completed session, the versions have no gaps, and RecordedAt shows the pause.

Database down between two messages:
```
{ echo '<msg 1>'; sleep 2; docker compose stop postgres >/dev/null 2>&1; echo '<msg 2>'; } | vg ST-002
docker compose up -d --wait postgres
```

A full session with the simulator: clean the sessions, start Gateway, then run dotnet run --project src/VoltGrid.Station.Simulator. After about 100 s ST-001 has one Completed session with about 183 Wh used.

Kafka. Create the topic once, and again after docker compose down -v:
```
docker compose exec -T kafka /opt/kafka/bin/kafka-topics.sh --bootstrap-server localhost:9092 --create --topic meter-values --partitions 6 --replication-factor 1
```
Write six readings:
```
docker compose exec -T kafka /opt/kafka/bin/kafka-console-producer.sh --bootstrap-server localhost:9092 --topic meter-values --reader-property parse.key=true --reader-property 'key.separator=|' <<'EOF'
ST-001|1000
ST-002|5000
ST-001|1010
ST-003|7000
ST-002|5010
ST-001|1020
EOF
```
Read the topic from the beginning, Ctrl+C to stop:
```
docker compose exec kafka /opt/kafka/bin/kafka-console-consumer.sh --bootstrap-server localhost:9092 --topic meter-values --from-beginning --formatter-property print.partition=true --formatter-property print.offset=true --formatter-property print.key=true
```
ST-002 is in partition 0. ST-001 and ST-003 are in partition 3, and the readings of each station are in the order they were written. Readings from Gateway go to the same partitions.

Kafka down during a session. Clean the sessions and look at the offsets:
```
docker compose exec -T kafka /opt/kafka/bin/kafka-get-offsets.sh --bootstrap-server localhost:9092 --topic meter-values
```
The last number of meter-values:3 is where the new readings will start. Start Gateway and the simulator, wait for two meter lines in the simulator log and run:
```
docker compose stop kafka
sleep 30
docker compose up -d --wait kafka
```
The simulator goes on as usual. Gateway prints rdkafka lines about a refused connection. When the session is over, look at the offsets again. Partition 3 has 6 more. Read them, with your number instead of 18:
```
docker compose exec -T kafka /opt/kafka/bin/kafka-console-consumer.sh --bootstrap-server localhost:9092 --topic meter-values --partition 3 --offset 18 --max-messages 6 --formatter-property print.offset=true
```
MeterWh only grows, nothing is missing and nothing is there twice. SessionEvents has the same 6 readings.

## Next
7.3 in a new chat: a test consumer, offsets and lag.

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
- Start and stop data checks live in the Gateway handlers. Move them to Application if a second entry point appears
- StopTransaction has no reason (cable pulled, power lost). Add it for disputes and analytics
- ErrorReply is copied into every handler
- A skipped reading is silent, Gateway logs it as recorded. Log a Warning, also for a reading after the stop that is higher than MeterStopWh
- A connector with MaxPowerWatts 0 would count no energy at all. Do not allow 0
- The retry after a version conflict is copied in two services. Move it to one place with the third copy
- A tariff has only a price per kWh. Real ones can also charge for time and for the start

Simulator
- RETRY_LATER on a start or a stop is retried forever. A real station gives up after a timeout
- Restarting the simulator forgets connector state, the session in the database stays Active
- Meter readings during an outage are dropped. A real station queues them

By stage
- 12.4: decide if the tariff price is net or gross. Correct an issued cost with a new event, like a credit note
- 8.3: the topic can have the same reading twice and it has glitches too, the reader must expect both
- 8.4: LastHeartbeat is not updated while the database is down. Sessions stay Active after a station restart or when a stop never comes, and only their readings show how much was used
- 8.4 / 9.4: the server does not refuse a second active session on one connector. A unique index would block the connector for every driver when an old session hangs, so close hung sessions first
- 9.1: two streams with the same station-id are both accepted, the new one should evict the old
- 9.3: move the simulator transport (SendAsync, lock, message ids) into its own class together with the read loop
- 9.5: kill -9 skips cleanup in Connect, a Redis registry entry would stay behind (TTL, lease)
- 9: revisit where logic lives. Admission and heartbeat in Gateway, sessions, authorization and tariffs in Charging.Api, statuses to Kafka when something reads them
- 10.3: jitter for boot retry (30 s) and status retry (15 s)
- 10.5: Ctrl+C waits 30 s because streams never end. A disconnect sometimes comes as OperationCanceledException and is logged as fail
- 11: outbox for what goes to Kafka, when session events are published and must not be lost
- 14: one database failure gives three fail entries, a client disconnect gives two. EF logs every SQL at Information and a handled version conflict as an error. Tag ids are logged in full, mask them. A stop for an unknown session is only a Warning, add an alert. The same for a reading that did not reach Kafka. The Kafka client prints its own lines to the console, send them through ILogger
- 16: unit tests for the authorization rule, the start order and Finish. TimeProvider instead of DateTimeOffset.UtcNow in Application