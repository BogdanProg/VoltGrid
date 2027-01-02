# DECISIONS

## 1. Station id is a string, not a Guid
Stage 1.1, 2026-09-09

The id of a station is the code printed on it, for example ST-001. It is a natural key. The same code is used as the Redis registry key and the Kafka partition key.

Why. With a Guid every message would need a lookup by that code, just to turn one id into another.

Cost. If a station is replaced and keeps its code, the histories of two devices get merged. Operators retire a code together with the hardware.

## 2. A connector is keyed by station and number
Stage 1.1, 2026-09-09

A connector is its own aggregate with the key (StationId, Number). ChargingStation has no Connectors navigation.

Why. The socket is the thing drivers compete for. Updates to two connectors of one station must not conflict on the station row. Without the navigation the wrong way to reach a connector is no longer the shortest one. The lock at 9.4 will use the key connector:{stationId}:{number}.

Cost. The database makes sure that a connector belongs to an existing station and that its number is unique within the station (foreign key and unique index). Nothing checks it in memory.

## 3. The price is copied at session start
Stage 1.1, 2026-09-09

ChargingSession stores PricePerKwh as a decimal copied when the session starts. TariffId is kept only for reports. Money is calculated from the copy.

Why. Changing a tariff must not change an old invoice. A reference gives today's price, a copy gives the price at the time of charging, like a receipt.

Cost. No time of use tariffs. Energy charged after a price change is billed at the start price.

## 4. Station identity comes from call metadata
Stage 2.2, 2026-10-20

The station sends station-id in gRPC metadata and Gateway reads it before the first message. Without the header the call ends with Unauthenticated. Messages do not carry a station id.

Why. The identity arrives with every connection, a boot only after power on. After an LTE drop the station reconnects without booting. A field that is not in the message cannot contradict its stream. OCPP-J puts the id into the WebSocket URL for the same reason.

Cost. The header is a claim nobody verifies. Stations are not authenticated, this is a documented limitation.

## 5. At boot the database decides
Stage 2.2, 2026-10-20

An unknown station code is Rejected. A serial number that differs from the database is Rejected with a Warning that shows both values. A different model is Accepted with a Warning.

Why. Where money is involved we fail closed. A foreign device under an existing code would mix two meter histories into one bill. A rejected station is visible and easy to fix, a wrong invoice is found a month later. A typo in the model does not affect metering.

Cost. After a hardware replacement the station stays rejected until the operator updates the serial number. Then it recovers by itself.

## 6. Expected failures keep the stream, bugs end it
Stage 2.2, 2026-10-27

A station disconnect (IOException) is logged as one Warning line. When the database is unavailable (NpgsqlException, directly or as the inner exception) Gateway logs an Error and replies with something that tells the station to wait. For a boot that is Pending, for other messages see decisions 7, 10, 11 and 12. The stream stays open. Anything else is not caught, the stream ends and gRPC logs fail.

Why. The log level follows whose problem it is. A dropped LTE link is routine, a dead database needs a person. Pending tells the station it is not its fault and it should try again later, without a reconnect storm. Catching unexpected exceptions would hide bugs.

Cost. A bug in a handler keeps the station out until it is fixed. Stations told Pending all retry at the same time (jitter at 10.3).

## 7. Message admission: the boot in this stream decides, otherwise the database
Stage 2.3, 2026-11-04

If the station booted in this stream, that boot decides. If not, ChargingStation.LastBootStatus decides. It is saved on every accepted or rejected boot, never on Pending. A rejected boot changes only the status.

A station that is not admitted gets an ErrorResponse NOT_ACCEPTED with the same message_id, and a Warning goes to the log. The stream stays open.

When the database is down, a station admitted in this stream still gets the time for a Heartbeat (the heartbeat is not recorded) and RETRY_LATER for a StatusNotification. If admission cannot be checked, the answer is NOT_ACCEPTED.

An unknown or UNSPECIFIED connector status is stored as Unknown with a Warning. A status for an unknown connector stores nothing and never creates the connector, also with a Warning. Both are answered as received.

Why. We fail closed, as in decision 5. A foreign device must not write heartbeats, statuses or meter values. Closing the stream protects nothing and turns an outage into a reconnect storm. A heartbeat is periodic and the next one replaces a lost one. A status is sent once per change, so it has to be sent again. Unknown hides a connector, which is safer than showing it as free. Connectors are never created from station data because they need a tariff set by the operator.

Cost. A device told Pending during an outage can reconnect without a boot and pass on an old Accepted. Streams after a reconnect have no boot, so during a database outage stations go through NOT_ACCEPTED, then a boot, then Pending (seen live in 4.1). This works only if stations behave as in decision 8. Connector 0 (the whole station) is not supported.

## 8. Gateway decides, the station waits, retries and fails loudly
Stage 3.1, 2026-11-12

Every message goes through one SendAsync. It takes the next message_id, writes the message and waits up to 35 s for a reply with the same id. 35 s is longer than the EF CommandTimeout of 30 s, so a Pending caused by a hung database arrives first. A timeout cancels the call.

After a boot answered with Pending or Rejected the station tries again after the larger of heartbeat_interval_seconds and 25 s, with a new id. After Accepted it sends the status of every connector. RETRY_LATER on a status means sending it again after 15 s.

Protocol violations crash the simulator. These are a reply id that does not match, a wrong reply type, an unknown boot status and NOT_ACCEPTED after a boot in the same stream.

There is no read loop. The station writes one message and reads its reply.

Why. The server decides and the station executes, as in OCPP. Gateway sets the retry interval, so the operator can change it without touching stations. The 25 s floor stops a tight boot loop if 0 arrives. A crash shows a protocol bug on the first run. A read loop solves nothing while Gateway never sends first.

Cost. Real firmware would log and reconnect instead of crashing. Fixed retries of 15 and 30 s meet a recovering database at the same moment (jitter at 10.3). A read loop is needed at 9.3 at the latest.

## 9. The station reconnects by itself, with backoff and without a boot
Stage 3.2, 2026-11-24

There is one GrpcChannel per process and every reconnect is a new Connect call. Some state lives for the whole process (last message id, accepted, heartbeat interval, attempt counter), some for one call (whether it booted in this call) and some for one message.

The station reconnects on IOException, HttpIOException and on RpcException with Unavailable, Cancelled (reply timeout) or Unknown. It exits on Unauthenticated. Anything else crashes it.

The delay starts at 1 s and doubles up to 60 s, with equal jitter. The counter resets only when the station fully works again, after the boot or the skipped boot and after its statuses were accepted.

After a reconnect there is no boot if the station was accepted in this process. It sends the status of every connector and then heartbeats. NOT_ACCEPTED in a stream without a boot means booting again in the same stream.

message_id is a counter per process and is new for every attempt. It matches a reply with its message within one stream and is never an idempotency key.

Why. Only the station can restore the link. A boot means the station was powered on, so booting on every drop would fake reboots in LastBootAt. Statuses are sent again because sockets may have changed while offline. Fixed delays bring every station back in the same second (thundering herd). Backoff with jitter spreads them out, as gRPC and OCPP 2.0.1 do. Retries carry new ids and a reboot restarts the counter, so idempotency needs keys of its own (transactionId at 5.5, commandId at 10.1).

Cost. A dead Gateway is noticed only at the next heartbeat, up to 30 s later. A station may come back up to 60 s after recovery. Every reconnect sends all statuses again. The same message_id repeats in logs across restarts (trace ids at 14).

## 10. Tag authorization: the rule lives on the tag, data comes through a port, we fail closed
Stage 4.1, 2026-12-01

Contract. Authorize carries id_tag. AuthorizeResponse carries a status: UNSPECIFIED (never sent), ACCEPTED, BLOCKED, EXPIRED or INVALID. A refused tag is a business answer, problems of the station stay in ErrorResponse. There is no expiry_date and no parent_id_tag. CONCURRENT_TX came later with sessions.

Domain. RfidTag.CheckAuthorization(now) returns Blocked first, so blocked wins over expired. Then Expired, when ExpiresAt is not later than now (no ExpiresAt means no expiry). Otherwise Accepted.

Application. AuthorizationService trims the tag and makes it upper case. An empty tag or one longer than 20 characters is Invalid without a query. An unknown tag is Invalid. Tags are read through the port IRfidTagRepository, which Infrastructure implements.

Gateway. AuthorizeHandler only translates. A station that is not admitted gets NOT_ACCEPTED. If the database goes down after admission the answer is RETRY_LATER. An unexpected decision throws, because it is a bug.

Admission from decision 7 is written once, in StationAdmission. Every handler except the boot uses it.

Why. Authorize, StartTransaction and a remote start all need the tag rule, so it lives on the tag. Application cannot reference Infrastructure because that would be a cycle, so it declares a port. Calls go outwards and dependencies point inwards, so storage (stage 5) or the host (stage 9) can change without touching Application. Normalising the tag makes lookups independent of the reader firmware. Without the tag record nobody charges (decisions 5 and 7). UNSPECIFIED being 0 turns a forgotten status into a protocol violation instead of an acceptance. With admission in one class the next change of the rule (9.1) is made once.

Cost. Nobody can start charging during a database outage. Real stations fall back to a local list (LocalAuthorizeOffline in OCPP). A stream without a boot costs two queries per heartbeat. Moving admission changed rare edge cases. If the database fails between the check and the write, a heartbeat still gets the time and a status gets RETRY_LATER. No unit tests until stage 16.

## 11. Session start: the station owns the transaction id, checks go in a fixed order
Stage 4.2, 2026-12-11

Contract. StartTransaction carries transaction_id, connector_number, id_tag, meter_start_wh and start_time. The station generates transaction_id (a UUID, up to 36 characters) and sends the same one on every retry of that start. meter_start_wh is an optional int64 in Wh. start_time comes from the station clock.

The reply reuses AuthorizationStatus. CONCURRENT_TX is new and only StartTransaction sends it. The new error code INVALID_REQUEST means it is not the driver's fault and sending the same message again will not help. Any answer other than ACCEPTED means no session was created and the station must not supply energy.

Gateway. The handler checks admission first, then the data the database would reject. That is an empty or too long transaction_id, a missing or out of range meter and a missing start_time.

Application. StartTransactionService checks the connector, the tariff, the tag and an active session for the tag, in this order. An unknown connector or an inactive tariff gives INVALID_REQUEST. Tag problems and CONCURRENT_TX are answered with a status. Then ChargingSession.Start fixes the tariff and the price. The tag is checked again at start, and AuthorizationService returns the normalised tag id together with the decision.

Simulator. Heartbeat and the driver share one stream through a SemaphoreSlim, so one request is in flight at a time. If one flow fails the other is cancelled and awaited. The driver comes once per process. RETRY_LATER on Authorize means the driver walks away. RETRY_LATER on StartTransaction means the same start is sent again after 15 s. Connector state lives for the whole process and is reported after every reconnect.

Why.
- A retry has to carry the same key, otherwise Gateway cannot tell it from a new start. OCPP 2.0.1 moved the id to the station for this reason. message_id cannot do it because it changes with every attempt (decision 9).
- Protobuf has no decimal and double is not used for money. int32 would overflow in about 1.6 years on a 150 kW connector. Without optional a forgotten field arrives as 0 and the bill would cover the whole meter history.
- The start happened at the station and the message can arrive later after retries, so the station clock wins.
- Error codes differ by what the station has to do next. Boot again, try again or give up.
- Things no tag can fix are checked first. The driver gets the answer that tells him what to do next, and the operator sees a broken connector on the first attempt.
- The station may start without Authorize (local list, firmware bug) and Gateway keeps no state between messages, so the tag is checked again.
- Charging at a tariff the operator switched off means a wrong invoice found weeks later, the same logic as decision 5.
- A status for an unknown connector is accepted (decision 7) but a start is refused. A status only informs, a start is money.
- The semaphore solves exactly this problem. A read loop is needed only when Gateway starts sending first (9.3). OCPP-J also allows one unanswered request.
- A network drop does not change what is plugged in, so connector state belongs to the process and not to one call.

Cost.
- Two starts at the same moment can both pass the checks (check then act). Fixed at 5.5 and 9.4 with a unique index and a lock.
- A start repeated after a lost reply gets CONCURRENT_TX instead of ACCEPTED until 5.5.
- A second driver on a busy connector is not stopped by the server yet.
- RETRY_LATER on a start is retried forever. A real station gives up after a timeout.
- Restarting the simulator forgets connector state while the session stays Active.
- A heartbeat can wait up to 35 s behind a start in the semaphore.
- We trust the station clock.
- The data checks live in the Gateway handler, a second entry point would have to repeat them.
- A start costs five queries (connector, tariff, tag, exists, insert). Fine once per session.

## 12. Session stop: the stop is a fact, meter values are only logged
Stage 4.3, 2026-12-22

Contract. MeterValues carries transaction_id, meter_wh and timestamp. StopTransaction carries transaction_id, meter_stop_wh and stop_time. Both meters are optional int64 values from the same cumulative register as meter_start_wh, not deltas. Times come from the station clock. There is no connector number because the session already knows it, the same reasoning as the station id in decision 4. There is no stop reason and no id_tag yet. Both replies are empty.

The stop is a fact, not a request. When it arrives the cable is already out and energy no longer flows. The server can only record it or ask for it again. So the reply has no status. An empty reply means the station may drop the stop from its queue.

Gateway. Both handlers check admission first, then the fields. A missing or invalid field gives INVALID_REQUEST. The station drops the message and the session stays Active. The limits live in MessageLimits and StartTransaction uses them too.

Application. StopTransactionService looks the session up by station and transaction_id. An unknown session still gets the empty reply, and a Warning with all data of the stop goes to the log. A database that is down gives RETRY_LATER and never counts as unknown.

Domain. ChargingSession.Finish returns an outcome instead of throwing on a completed session. Finished means the session was active and is now completed. AlreadyFinished means it was completed with the same meter and time. ConflictingStop means the values differ, and the first values are kept. Gateway logs the first two at Information and a conflict at Warning with both values. Only Finished writes to the database. Times are trimmed to microseconds, so a stop sent again equals the value read back from Postgres.

Infrastructure. A plain index on (StationId, TransactionId) serves the lookup. The session is read by one DbContext and saved by another with Update, which writes every column.

Meter values are checked and logged, nothing is stored. Kafka takes them at 7.2.

Simulator. While energy flows the meter follows the clock at ChargingPowerWatts, also while the link is down. Charging lasts ChargingSeconds with a reading every MeterValuesIntervalSeconds. Then energy stops, the meter freezes and the stop payload is built once. It is sent again unchanged until it gets an answer, also after a reconnect. Connector state keeps the transaction id, so a reconnect resumes the readings. After the answer the connector reports Available.

Why.
- In OCPP the central system cannot prevent a transaction from stopping, and stations keep stops in a queue while offline. Stops arrive late, twice, or for sessions the server does not know. Refusing a fact changes nothing at the station.
- INVALID_REQUEST would also make the station drop a valid stop, only without any record. For an unknown session we acknowledge the stop and keep the record in the log.
- Could not check is not the same as does not exist. If an outage counted as unknown, every stop would be acknowledged and dropped while the sessions stay Active forever.
- A message without a meter is not a fact. Acknowledging it would mean inventing the meter. 0 looks like a counter reset and the start meter means free charging.
- The lookup by station and transaction_id means one station can never close the session of another.
- A stop repeated after a lost reply is normal. Before this decision Finish threw on a completed session, the stream ended and the station sent the same stop again after every reconnect (a poison message).
- Keeping the first values means an invoice does not change after it was issued, the same logic as decision 3. A person decides from the Warning which value is right.
- A table of readings would be replaced by Kafka and Telemetry.Fn at stages 7 and 8. A last reading on the session would be rewritten at stage 5. Nothing at 4.3 breaks without them.
- Without optional a forgotten meter arrives as 0 and looks like a counter reset. A real 0 is possible on a new meter, so a magic value does not work.
- A real station keeps charging while offline, so the simulator meter follows time and not messages.

Cost.
- Between start and stop the database does not know how much energy was delivered.
- A reboot in the middle of a session cannot be computed from the start and stop meters alone. Stage 6.1 has to decide where intermediate readings live.
- A session whose stop never comes stays Active with only its start meter (8.4).
- A stop for an unknown session lives only in the log. No alert until 14.
- Update writes every column of a session read by another DbContext, so a change made in between is lost (lost update). Optimistic concurrency at 5.2.
- The same transaction_id twice for one station makes the lookup throw until the unique index at 5.5. Today this only happens when an id is reused in manual tests.
- No stop reason for disputes yet.
- The simulator drops readings while offline, a real station queues them. RETRY_LATER on a stop is retried forever.

## 13. Session events: what counts as an event and how it is stored
Stage 5.1, 2026-12-22

Events. A charging session has four events. SessionStarted carries everything fixed at the start, including the price. MeterRecorded carries one meter reading. SessionStopped carries the final meter and time. ConflictingStopReceived carries a later stop with different values. Events are immutable records in Domain and all inherit from SessionEvent.

A stop repeated with the same values is not an event. The station still gets its reply. A heartbeat is not an event either, it is about the station and not about the session.

Storage. All events live in one table, SessionEvents, and rows are only added. The columns are SessionId, Version, EventType, Payload (jsonb) and RecordedAt. The primary key is (SessionId, Version). Version is the number of the event within its session. The row class StoredSessionEvent lives in Infrastructure, Domain knows nothing about JSON. The events do not carry their version, the session does (decision 14).

This changes decision 12. Meter readings will be stored as events and not only logged.

Why.
- An event is a fact needed to compute the money or to settle a dispute. Anything else stays out.
- A conflicting stop is only in the log today. If the log is gone, there is nothing to show the driver.
- A counter reset in the middle of a session cannot be computed from the start and stop meters. Stage 6.1 comes before Kafka, so the readings are needed earlier.
- A reading is stored as the station sent it, not as a difference. A difference can always be computed again, a wrong one cannot be repaired.
- The price is in the event because a replay must not depend on the tariff table.
- Order comes from Version and not from time, because a station clock can jump.
- RecordedAt is our time and the payload has the station time. A stop that arrives an hour late shows both.
- The primary key lets the database refuse two events with the same version. Optimistic concurrency at 5.2 is built on it.
- There is no foreign key to ChargingSessions. The events become the source of truth and must not depend on the old table.

Cost.
- A reading every 10 s is about 360 events per hour of charging. Snapshots come at 5.4.
- Events cannot be searched by status. The check for an active session of a tag still needs a normal table.
- Old events stay in the table forever, so every later version of the code must be able to read them.

## 14. Writing session events: one transaction, the version decides who was first
Stage 5.2, 2026-12-26

Domain. ChargingSession has a Version, the number of its last event, and a list of new events that are not saved yet. Every change goes through Raise, which adds the event and increases the version. RecordMeter adds a MeterRecorded event and changes no fields. It also works after the stop, because a late reading is still a fact.

Infrastructure. SessionEventSerializer turns an event into a table row and back. The names in EventType are written by hand and not taken from the class names. A field missing in the JSON is an error. The repository saves the session row and its new events with one SaveChanges, so either both are written or none. When the version is already taken, Postgres refuses the insert because of the primary key, and the repository throws SessionVersionConflictException.

Application. StopTransactionService and RecordMeterService catch the conflict, read the session again and repeat the whole decision, three attempts at most. After that Gateway answers RETRY_LATER. A conflicting stop is now saved as an event, the session keeps the first values.

This replaces a part of decision 12. Meter readings are stored, and a reading for an unknown session is acknowledged with a Warning, the same as a stop.

Why.
- Two streams of one station can stop the same session at the same time. Both read it as active and the second save silently replaced the first meter.
- Conflicts are rare, so nobody waits on a lock while deciding. The loser pays with one more read.
- Saving the same object again does not help. Its version is still taken, and its decision was made on an old state. After a new read the same stop may turn into a conflict or into nothing.
- With two separate transactions the session could become Completed without its stop event. The station would send the stop again, Finish would answer AlreadyFinished and the event would never appear.
- The conflict has its own exception because Gateway reads any Npgsql error as a database that is down.
- Old rows keep the old name after a class is renamed, so the names must not follow the classes.
- Without the check a missing meter would be read as 0, which looks like a counter reset.

Checked by hand. psql held version 2 with a stop of 2000 in an open transaction while Gateway received a stop of 2100. After the commit the events were SessionStarted, SessionStopped 2000 and ConflictingStopReceived 2100, and the session kept 2000.

Cost.
- The version is checked only when there is an event to insert. A change of the session without an event would not be protected, so every change must raise one.
- A message repeated after a lost reply can write the same MeterRecorded or ConflictingStopReceived twice (5.5).
- Each reading also rewrites the session row, because the version lives there.
- EF logs a handled conflict as an error.
- The retry loop is written twice. A third copy should become shared code.
- A new field in an event needs a default value, and a stored field cannot be renamed.

## 15. Reading a session: the state is built from its events
Stage 5.3, 2026-12-26

Domain. Start, Finish and RecordMeter only decide what happened and create an event. The fields are changed in one method, Apply. Raise is used for a new event, it calls Apply and adds the event to the unsaved list. Replay is used for stored events, it takes an empty session and calls Apply for each of them.

Infrastructure. FindByTransactionAsync takes the session id from ChargingSessions, reads the events of this session ordered by Version and passes them to Replay. The rest of the row is not read.

The ChargingSessions table stays. It finds a session by station and transaction id, and it answers whether a tag has an active session. It is a copy made for searching, the events are the source of truth.

Why.
- If the fields were changed in two places, a live session and a rebuilt one could end up with different money.
- Apply has no checks. The event already happened, and a rule changed next year must not make old sessions unreadable.
- Apply has no clock and creates no ids, so the same events always give the same session.
- Replay must not use Raise. The old events would be saved again, their versions are taken, and the session could never be finished.
- A history that does not begin with SessionStarted is an error. Without it there is no price and no station.
- Events are ordered by Version and not by RecordedAt, because clocks of two servers can differ.

Checked by hand. The start meter and the price in the row were changed to 9 and 0 in the middle of a session. After the stop the row had 1000 and 1.89 again.

Cost.
- Every message reads all events of the session. Snapshots come at 5.4.
- Reading a session takes two queries instead of one.
- A session row without events cannot be read. Test sessions made before 5.2 had to be deleted.
- A wrong row is repaired only by the next change of the session. Until then a search by status can see wrong data.

## 16. Snapshots: a saved state so that a long session is read faster
Stage 5.4, 2026-12-28

Domain. SessionSnapshot holds all fields of the session and the version of the last event included in it. ToSnapshot creates it. A second Replay takes a snapshot and the newer events, and runs the same Apply for them.

Infrastructure. Snapshots live in their own table, SessionSnapshots, with the key (SessionId, Version). The state is one jsonb column. A new row is added every 50 events, old rows are not changed. It is saved in the same SaveChanges as the events. A read takes the last snapshot and only the events after it.

Gateway restart. No code was needed. Gateway keeps only the open stream and the boot status of that stream in memory. The session is read from the database for every message, and admission after a reconnect is checked by LastBootStatus.

Why.
- Without snapshots every reading reads all earlier ones. An hour of charging is 360 events and about 65 000 rows read in total.
- A snapshot is a cache. The events stay the source of truth, so all snapshots can be deleted at any time.
- With two separate saves a snapshot could be ahead of the events and count an event that does not exist.
- The ChargingSessions row has the same fields, but it is a copy for searching and will change with the needs of the search. A wrong price in it must not reach the money.
- A new row is always a plain insert. With one row per session the code has to know whether the row exists.
- The check compares Version / 50 before and after the save. Version % 50 == 0 would miss a snapshot when one save adds several events.
- Two writers with the same version can fail on the key of either table. Both mean a version conflict and are repeated the same way.

Checked by hand. After the price in a snapshot was set to 0, the next reading gave a session with price 0. After the snapshots were deleted, the price was 1.89 again. Gateway was killed with kill -9 while the simulator was charging. After a new start the session was completed as one session.

Cost.
- A wrong snapshot is not repaired by itself. The next snapshots copy the error until somebody deletes them.
- After a fix in Apply the old snapshots keep the old result and have to be deleted.
- A new field has to be added in three places, and the compiler does not notice a missing one in Replay.
- Reading a session takes three queries. For a short session this is slower than before.
- For one station the gain is small. It matters with long sessions and many stations.
- Old snapshots are never deleted, about 7 rows per hour of charging.
- A start whose reply was lost in a crash still gets CONCURRENT_TX (5.5).

## 17. A repeated StartTransaction does not create a second session
Stage 5.5, 2026-12-29

Application. StartTransactionService looks for a session with the same station and transaction id before any other check. The same connector, tag, start meter and start time mean a repeat, and it gets ACCEPTED without writing anything. Different data with the same id gets INVALID_REQUEST and a Warning.

Infrastructure. ChargingSessions has two unique indexes. One is on (StationId, TransactionId). The other is on RfidTagId and covers only rows with Status Active. The repository turns a violation into DuplicateTransactionException or TagAlreadyChargingException. After either of them the service looks for the repeat once more and then answers.

Why.
- A lost reply is common on a mobile link. Before this the driver got CONCURRENT_TX because of his own session and could not charge.
- The station creates transaction_id once per start and keeps it for every retry. The tag is not enough, the same driver can start a new session later.
- The lookup comes first because the tag or the tariff can change between the first start and the repeat. The session already exists and must get the same answer.
- A repeat of a completed session is also ACCEPTED. A new charge always has a new id.
- Two copies can be processed at the same moment, from the old stream and the new one. An if cannot see a row that is not written yet. The database is shared by all Gateway instances, so it has the last word.
- The tag cannot be unique in the whole table. Completed sessions stay there and a tag could charge only once.
- The check for an active session stays. It gives a clean answer in the normal case, the index is only for the race.
- The same start sent twice breaks both indexes and Postgres reports only one of them. So the repeat is looked for after both exceptions.

Not done on purpose.
- One active session per connector. An old session that hangs after a station restart would block the connector for every driver. Without the rule the money is still right, because readings and stops go by transaction id. Back to it at 8.4 and 9.4.
- Skipping a repeated meter reading. The meter is cumulative, so the same reading twice adds no energy. To notice it the session would have to keep the last reading, and 6.1 will probably need that anyway.
- Skipping a repeated conflicting stop. It adds one more line for a dispute and changes nothing else.

Cost.
- A new start makes one more query.
- EF logs a handled duplicate as an error.
- The index names are written in the repository. After a rename a repeat would be answered with RETRY_LATER.
- A company tag cannot charge two cars at once. Every driver needs his own tag.
- Decisions 11, 12, 14 and 16 mention these problems as open. They are closed here, except the repeated reading and the repeated conflicting stop.

## 18. Used energy is the sum of meter deltas, not stop minus start
Stage 6.1, 2026-12-29

Domain. ChargingSession compares every reading with the last counted one and adds the difference to UsedWh. The stop is counted the same way. CountUsage has three rules.
- A reading that is not newer than the last one is skipped.
- A smaller value means the meter was reset and counts from 0 again, so the whole value is added.
- If the difference is more than the connector can deliver in that time, plus 20 percent, the reading is skipped and the last good one stays.

After the stop readings are only stored. All values are decimal. MaxPowerWatts is copied into SessionStarted at the start.

Infrastructure. UsedWh is a new column in ChargingSessions, numeric(15,3). The last reading and the power limit are kept only in the events and the snapshot. The migration deletes old snapshots because they do not have the new fields.

Why.
- With a start of 14000 and a stop of 3000 after a reset, stop minus start gives -11000. The energy before the reset is known only from the readings in between.
- The time is checked first. Otherwise a late 14500 after 15000 would look like a reset and add 14500 Wh.
- The power limit separates a reset from a broken reading. Without it 14990 after 15000 would add 14990 Wh, about 28 zl the driver never used.
- The 20 percent is needed because three phases of 32 A at 230 V are 22080 W, more than the rated 22000. Without the margin an hour of full load counted 122 Wh instead of 22080.
- A broken reading must not become the last one. After 900000 every normal reading would look like a reset.
- The event keeps what the meter said and the difference is computed in Apply. If the rule turns out wrong, the events give the right answer after a fix.
- The power limit is in the event because a replay sees only events. A later change of the connector must not change an old session.
- 3500 Wh at 1.89 is exactly 6.615, so 6.62. With double it is 6.614999 and becomes 6.61.

Not done on purpose.
- Skipping a repeated reading before it is stored. It adds nothing to UsedWh, it is only one more event.

Checked by hand. Start 14000, readings 15000, 900000 and 500, stop 3000 gave UsedWh 4000.

Cost.
- Energy between the last reading and a reset is lost, up to 10 s of charging. The driver does not pay for it.
- If the station clock goes back after a restart, its readings look old and are skipped, even the stop. BootNotificationResponse sends the right time, so the station should correct its clock.
- After a long gap the limit is high. An hour offline allows 26400 Wh, so a broken reading can pass as a reset.
- A skipped reading leaves no trace in the log yet.
- Sessions stored before this stage have no MaxPowerWatts and cannot be read. The test sessions were deleted. In production an old event would get a default value when it is read.

## 19. The cost is counted once at the stop and kept as an event
Stage 6.2, 2026-12-29

Domain. ChargingSession.Finish raises SessionStopped and then CostCalculated with the used energy and the cost. The cost is UsedWh times the price per kWh, rounded once to 2 decimals. A repeated or a different stop does not change it. Currency is copied into SessionStarted next to the price.

Infrastructure. Cost and Currency are new columns in ChargingSessions and new fields in the snapshot. Cost is empty while the session is active.

Why.
- UsedWh is counted again on every replay, so a fix in CountUsage changes it. A bill that was already issued must not change by itself, so replay takes the amount from the event.
- In a test the 20 percent margin was removed after the stop. Counted again, the bill went from 41.73 to 0.23. With the event it stayed 41.73.
- The stop is what the station said and the cost is our decision, so these are two events. They are saved together.
- A later change of the price or the currency in the tariff must not touch a session that has already started.
- Rounding every reading adds up. An hour at 11 kW would cost 21.60 instead of 20.41.
- Math.Round turns 0.945 into 0.94 by default. Polish invoices round it up to 0.95.

Checked by hand. A session with a glitch, a meter reset, a repeated stop and a different stop ended with UsedWh 4000, Cost 7.56 PLN and Version 7.

Not done on purpose.
- Correcting an issued cost. It would be a new event with the difference, like a credit note. Back to it at 12.4.
- Fees for time or for the start of a session. The plan has only a price per kWh.

Cost.
- Sessions stored before this stage have no Currency and cannot be read. The test sessions were deleted.
- Nothing says whether the price is net or gross. It has to be decided before the invoices at 12.4.

## 20. Kafka carries meter readings for everyone except the session
Stage 7.1, 2026-12-29

The topic meter-values has 6 partitions and one replica. The key is the station id. Every reader is its own consumer group. Telemetry.Fn will be the first one (8.2), the archive the second (12.3). Topics are created by hand, auto-creation is off.

Money does not depend on Kafka. Gateway still saves MeterRecorded in Postgres, as in decision 13.

Why.
- Several independent readers need the same reading. Without Kafka Gateway would have to serve all of them while the station waits for a reply.
- A reader that was down continues from its offset. After a bug is fixed the topic can be read again.
- Reading SessionEvents instead would load the database with the money. Version is counted per session, so there is no single number to continue from.
- Without the key the readings of one station could be processed out of order, and a late reading looks like a meter reset.
- One partition is read by one copy of a reader, so 6 partitions allow up to 6 copies. A station sends a reading every 10 s, so 3000 stations send 300 per second. If one copy handles 50 per second, that is 6 copies. The 50 is a guess and has to be measured.
- Adding partitions later moves stations to other partitions, and the number cannot be reduced. So there are more than needed today.
- With auto-creation a typo in a topic name would silently create a new topic.

Not done on purpose.
- station-events and session-events. Nobody writes or reads them yet.

Checked by hand. ST-001 and ST-003 went to partition 3, ST-002 to partition 0, and the order inside each partition was kept. The topic was still there after docker compose down and up.

Cost.
- Kafka takes no load off Postgres. From 7.2 every reading is written twice, and the two writes are not one transaction.
- More than 6 copies of one reader give nothing.
- There is one broker and one replica. If its disk is lost, unread readings are lost for telemetry, but not for the money.
- Readings stay in the topic for 7 days, the Kafka default. An older one can only be found in SessionEvents.

## 21. A reading goes to Kafka after Postgres and the station does not wait for it
Stage 7.2, 2027-01-01

RecordMeterService saves the reading and then calls IMeterReadingPublisher. KafkaMeterReadingPublisher puts it into the buffer of the producer and returns at once. A background thread sends it. A reading that was lost on the way is an error in the Gateway log, the station never hears about it.

The key is the station id, the value is MeterReading as JSON. Readings of an unknown session are not published.

Producer settings. Acks is All, idempotence is on, the partitioner is Murmur2Random. The rest is default, so a reading waits in the buffer for up to 5 minutes.

Why.
- The station cannot repair our Kafka. For the money the reading is already saved, so the answer is an empty reply and not RETRY_LATER.
- Waiting would block the whole stream. With Kafka down ProduceAsync waits up to 5 minutes, and the station drops the link after 35 s.
- Postgres goes first, so the topic never has a reading that the session does not have.
- The station does not wait for Kafka, so waiting for all replicas costs it nothing.
- When the answer of Kafka is lost, the producer sends the reading again. With idempotence Kafka recognises it and does not write it twice. The order inside a partition is kept too, and a late reading would look like a meter reset.
- The .NET client hashes the key with CRC32, the Kafka tools use murmur2. ST-001 went to partition 5 from Gateway and to 3 from the console. Everyone who writes to a topic has to use the same hash.
- MeterReading is separate from RecordMeterCommand. The command can change, the messages in the topic stay as they are.

Not done on purpose.
- Transactional outbox. The message would be saved in one transaction with the event and sent to Kafka later, so nothing could be lost. Money does not need it. Back to it at 11, when session events go to Kafka.

Checked by hand. Readings of ST-001 from Gateway go to partition 3, the same as from the console.

Cost.
- Telemetry loses a reading when Kafka is down for more than 5 minutes or Gateway is killed. The reading is still in SessionEvents.
- A station can send the same reading twice, and then the topic has it twice. Idempotence does not help here. The reader has to handle it (8.3).
- Glitches are published too. The reader gets the raw meter, without the rules of CountUsage.
- With one broker Acks All means one copy.
- After a fatal producer error nothing is published until Gateway is restarted, and only the log shows it.