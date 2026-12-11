# DECISIONS

## 1. Station id is a string, not a Guid
*Stage 1.1 · 2026-09-09*

**Decision.** `ChargingStation.Id` is the code printed on the station (`ST-001`), a natural key. The same code is the Redis registry key and the Kafka partition key.

**Why.** A Guid would need a lookup by that code on every message, only to translate one id into another.

**Cost.** A replaced station that keeps its code merges two device histories; operators retire a code together with the hardware.
---
## 2. Connector key is (StationId, Number)
*Stage 1.1 · 2026-09-09*

**Decision.** A connector is its own aggregate keyed by `(StationId, Number)`. `ChargingStation` has no `Connectors` navigation.

**Why.** The contended resource is the socket: updates to two connectors of one station must not conflict on the station row. Without the navigation, the wrong access path is not the shortest one. The lock at 9.4 keys on `connector:{stationId}:{number}`.

**Cost.** "Belongs to an existing station" and "number unique within a station" are enforced by the database (foreign key, unique index), not in memory.
---
## 3. Price is captured at session start
*Stage 1.1 · 2026-09-09*

**Decision.** `ChargingSession` stores `decimal PricePerKwh` copied at start. `TariffId` is for reporting only; the copy is the source of truth for money.

**Why.** A tariff change must not change an old invoice. A reference gives today's price, a copy gives the price at the time of the event, like a receipt.

**Cost.** No time-of-use tariffs: kWh after a price change are billed at the start price.
---
## 4. Station identity comes from call metadata
*Stage 2.2 · 2026-10-20*

**Decision.** The station sends `station-id` in gRPC metadata; Gateway reads it before the first message. No header → `Unauthenticated`. Messages carry no station id.

**Why.** Identity arrives with every connection, a boot only after a power-on: after an LTE drop the station reconnects without booting. A field that is not in the message cannot contradict its stream. OCPP-J puts the id in the WebSocket URL.

**Cost.** The header is an unverified claim (stations are not authenticated; documented limitation).
---
## 5. Boot admission: the database decides
*Stage 2.2 · 2026-10-20*

**Decision.** Unknown station code → `Rejected`. Serial number differs from the database → `Rejected` + Warning with both values. Model differs → `Accepted` + Warning.

**Why.** Fail closed where money is at stake: a foreign device under an existing code would mix two meter histories into one bill. A rejected station is visible and fixable; a wrong invoice is found a month later. A model typo does not affect metering.

**Cost.** After a hardware replacement the station stays rejected until the operator updates the serial number; then it recovers by itself.
---
## 6. Expected failures keep the stream, bugs end it
*Stage 2.2 · 2026-10-27*

**Decision.** Station disconnect (`IOException`) → one Warning line. Database unavailable (`NpgsqlException`, direct or inner) → Error log and a reply that tells the station to wait (`Pending` for boot; decisions 7 and 10 for other messages); the stream stays. Anything else is not caught: the stream ends and gRPC logs `fail`.

**Why.** The log level follows whose problem it is: a dropped LTE link is routine, a dead database needs a person. `Pending` says "not your fault, retry later" without a reconnect storm. Catching unexpected exceptions would hide bugs.

**Cost.** A handler bug drops the station until it is fixed. Stations told `Pending` retry together (jitter at 10.3).
---
## 7. Message admission: the stream's boot decides, otherwise the database
*Stage 2.3 · 2026-11-04*

**Decision.**
- A boot in this stream decides; without one, `ChargingStation.LastBootStatus` decides. It is stored on every accepted or rejected boot (`Pending` never); a rejected boot changes only the status.
- Not admitted → `ErrorResponse` `NOT_ACCEPTED` with the same `message_id` + Warning; the stream stays open.
- Database down: admitted in this stream → Heartbeat gets the time (not recorded), StatusNotification gets `RETRY_LATER`; admission unknown → `NOT_ACCEPTED`.
- Unknown or `UNSPECIFIED` status → stored as `Unknown` + Warning. Unknown connector → nothing stored, never created + Warning. Both are replied to as received.

**Why.** Fail closed (decision 5): a foreign device must not write heartbeats, statuses or meter values. Closing the stream protects nothing and turns an outage into a reconnect storm. A heartbeat is periodic, the next one replaces a lost one; a status is sent once per change, so it must be resent. `Unknown` hides a connector, which is safer than showing it as free. Connectors are never created from station data: they need the operator's tariff.

**Cost.**
- A device told `Pending` during an outage can reconnect without a boot and pass on a stale `Accepted`.
- Streams after a reconnect have no boot, so a database outage sends stations through `NOT_ACCEPTED` → boot → `Pending` (seen live in 4.1).
- Works only if stations behave as in decision 8. Connector 0 (whole station) is not supported.
---
## 8. Gateway decides; the station waits, retries and fails loudly
*Stage 3.1 · 2026-11-12*

**Decision.**
- One `SendAsync` per message: next `message_id`, write, wait up to 35 s for the reply with the same id. 35 s is longer than EF `CommandTimeout` (30 s), so a `Pending` caused by a hung database arrives first. A timeout cancels the call.
- Boot `Pending` / `Rejected` → retry after `max(heartbeat_interval_seconds, 25 s)` with a new id. After `Accepted` → the status of every connector; `RETRY_LATER` → resend after 15 s.
- Protocol violations (id mismatch, wrong reply type, unknown boot status, `NOT_ACCEPTED` after a boot in the same stream) crash the simulator.
- No read loop: write one message, read its reply.

**Why.** The server decides and the station executes, as in OCPP. Gateway sets the retry interval, so the operator changes it without touching stations; the 25 s floor stops a tight boot loop if 0 arrives. A crash shows a protocol bug on the first run. A read loop solves nothing while Gateway never sends first.

**Cost.** Real firmware would log and reconnect instead of crashing. Fixed 15 / 30 s retries meet a recovering database together (jitter at 10.3). A read loop is needed by 9.3 at the latest.
---
## 9. The station reconnects by itself, with backoff and without a boot
*Stage 3.2 · 2026-11-24*

**Decision.**
- One `GrpcChannel` per process; every reconnect is a new `Connect`. State per process (`lastMessageId`, `accepted`, interval, attempt counter), per call (`bootedInThisCall`) and per message.
- Reconnect on `IOException` / `HttpIOException` and on `RpcException` `Unavailable`, `Cancelled` (reply timeout), `Unknown`. Exit on `Unauthenticated`. Anything else crashes.
- Delay: 1 s doubling up to 60 s, equal jitter. The counter resets only when the station fully works again (boot or skipped boot done, statuses accepted).
- After a reconnect: no boot if accepted in this process; statuses of all connectors, then heartbeats. `NOT_ACCEPTED` in a stream without a boot → boot again in the same stream.
- `message_id`: a per-process counter, new for every attempt; a correlation id within one stream, never an idempotency key.

**Why.** Only the station can restore the link. A boot means "powered on"; booting on every drop would fake reboots in `LastBootAt`. Statuses are resent because sockets may have changed while offline. Fixed delays bring every station back in the same seconds (thundering herd); backoff with jitter spreads them, as gRPC and OCPP 2.0.1 do. Retries carry new ids and a reboot restarts the counter, so idempotency needs operation keys (`transactionId` at 5.5, `commandId` at 10.1).

**Cost.** A dead Gateway is noticed only at the next heartbeat (up to 30 s). A station may return up to 60 s after recovery. Every reconnect resends all statuses. The same `message_id` repeats in logs across restarts (trace ids at 14).

## 10. Tag authorization: the rule on the tag, data through a port, fail closed
*Stage 4.1 · 2026-12-01*

**Decision.**
- Contract: `Authorize { id_tag }` → `AuthorizeResponse { status }`: `UNSPECIFIED` (never sent), `ACCEPTED`, `BLOCKED`, `EXPIRED`, `INVALID`. A refused tag is a business answer; problems of the station stay in `ErrorResponse`. No `expiry_date` or `parent_id_tag`; `ConcurrentTx` comes with sessions.
- Domain: `RfidTag.CheckAuthorization(now)` → `AuthorizationDecision`: `Blocked` (wins over expired), then `Expired` (`ExpiresAt <= now`; null = no expiry), otherwise `Accepted`.
- Application: `AuthorizationService` trims and upper-cases the tag; empty or longer than 20 → `Invalid` without a query; unknown → `Invalid`. It reads tags through the port `IRfidTagRepository`, implemented in Infrastructure.
- Gateway: `AuthorizeHandler` only translates. Not admitted → `NOT_ACCEPTED`; database down after admission → `RETRY_LATER`; an unexpected decision throws (a bug).
- Admission (decision 7) is written once, in `StationAdmission`, and used by the heartbeat, status and authorize handlers.

**Why.** The tag rule is needed by Authorize, `StartTransaction` and a remote start, so it lives on the tag. Application cannot reference Infrastructure (a cycle), so it declares a port: calls go outwards, dependencies point inwards, and storage (stage 5) or host (stage 9) can change without touching Application. Normalising makes lookups independent of reader firmware. Without the tag record nobody charges (decisions 5, 7). `UNSPECIFIED = 0` turns a forgotten status into a protocol violation, not an acceptance. With admission in one class, the next change of the rule (9.1) is made once.

**Cost.** During a database outage nobody starts charging (real stations fall back to a local list, OCPP `LocalAuthorizeOffline`). A stream without a boot costs two queries per heartbeat. Rare edge cases changed with the admission move: if the database fails between the check and the write, a heartbeat gets the time and a status gets `RETRY_LATER`. No unit tests until stage 16.

## 11. Session start: the station owns the transaction id, checks go in a fixed order
*Stage 4.2 · 2026-12-11*

**Decision.**
- Contract: StartTransaction carries transaction_id, connector_number, id_tag, meter_start_wh and start_time. The station generates transaction_id (a UUID, up to 36 characters) and sends the same one on every retry of that start. meter_start_wh is an optional int64 in Wh. start_time comes from the station clock.
- The reply reuses AuthorizationStatus. CONCURRENT_TX is new and only StartTransaction sends it. New error code INVALID_REQUEST: not the driver's fault, sending the same message again will not help.
- Any answer other than ACCEPTED means no session was created and the station must not supply energy.
- The Gateway handler checks admission first, then the data the database would reject (empty or too long transaction_id, missing or out of range meter, missing start_time).
- StartTransactionService checks in this order: connector, tariff, tag, active session for the tag. Unknown connector or inactive tariff gives INVALID_REQUEST. Tag problems and CONCURRENT_TX are answered with a status. Then ChargingSession.Start fixes the tariff and price.
- The tag is checked again at start. AuthorizationService returns the normalised tag id together with the decision.
- Simulator: heartbeat and the driver share one stream through a SemaphoreSlim, one request in flight. If one flow fails, the other is cancelled and awaited. The driver comes once per process. RETRY_LATER on Authorize means the driver walks away, on StartTransaction the same start is resent after 15 s. Connector state lives for the whole process and is reported after every reconnect.

**Why.**
- A retry has to carry the same key, otherwise Gateway cannot tell it from a new start. OCPP 2.0.1 moved the id to the station for this reason. message_id cannot do it, it changes with every attempt (decision 9).
- Protobuf has no decimal and double is not used for money. int32 would overflow in about 1.6 years on a 150 kW connector. Without optional a forgotten field arrives as 0 and the bill would cover the whole meter history.
- The start happened at the station and the message can arrive later after retries, so its clock wins.
- Error codes differ by what the station has to do: boot again, retry, or give up.
- Things no tag can fix are checked first. The driver gets the answer that tells him what to do next, and the operator sees a broken connector on the first attempt.
- The station may start without Authorize (local list, firmware bug) and Gateway keeps no state between messages, so the tag is checked again.
- Charging at a tariff the operator switched off means a wrong invoice found weeks later, same logic as decision 5.
- A status for an unknown connector is accepted (decision 7) but a start is refused: a status only informs, a start is money.
- The semaphore solves exactly this problem. A read loop is needed only when Gateway starts sending first (9.3). OCPP-J also allows one unanswered request.
- A network drop does not change what is plugged in, so connector state belongs to the process and not to one call.

**Cost.**
- Two starts at the same moment can both pass the checks (check then act). Fixed at 5.5 and 9.4 with a unique index and a lock.
- A start repeated after a lost reply gets CONCURRENT_TX instead of ACCEPTED until 5.5.
- A second driver on a busy connector is not stopped by the server yet.
- RETRY_LATER on a start is retried forever. A real station gives up after a timeout.
- Restarting the simulator forgets connector state while the session stays Active.
- A heartbeat can wait up to 35 s behind a start in the semaphore.
- We trust the station clock.
- The data checks live in the Gateway handler, a second entry point would have to repeat them.
- A start costs five queries (connector, tariff, tag, exists, insert). Fine once per session.