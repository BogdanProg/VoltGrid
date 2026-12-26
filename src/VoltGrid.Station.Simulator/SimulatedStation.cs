using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using VoltGrid.Contracts.Station.V1;

namespace VoltGrid.Station.Simulator;

public class SimulatedStation
{
    private const int ReplyTimeoutSeconds = 35;
    private const int MinBootRetrySeconds = 25;
    private const int MinHeartbeatIntervalSeconds = 5;
    private const int StatusRetrySeconds = 15;
    private const int ReconnectBaseDelaySeconds = 1;
    private const int ReconnectMaxDelaySeconds = 60;
    private const long InitialMeterWh = 1_000_000;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private readonly StationOptions _options;
    private readonly StationLink.StationLinkClient _client;
    private readonly Metadata _headers;
    private readonly Dictionary<int, ConnectorState> _connectors;

    private int _lastMessageId;
    private bool _accepted;

    private bool _driverDone;

    // One start = one payload with one transaction_id, resent unchanged until it gets an answer
    private StartTransaction? _pendingStart;
    private int _heartbeatIntervalSeconds = MinHeartbeatIntervalSeconds;
    private int _reconnectAttempt;

    public SimulatedStation(StationOptions options, StationLink.StationLinkClient client)
    {
        _options = options;
        _client = client;
        _headers = new Metadata { { "station-id", options.StationId } };
        _connectors = options.ConnectorNumbers.ToDictionary(
            number => number,
            number => new ConnectorState(number, InitialMeterWh));
    }

    public async Task RunAsync()
    {
        while (true)
        {
            try
            {
                Log("Connecting");
                using var call = _client.Connect(_headers);
                var bootedInThisCall = false;

                while (true)
                {
                    try
                    {
                        if (!_accepted)
                        {
                            var bootResponse = await BootAsync(call);
                            _heartbeatIntervalSeconds = Math.Max(bootResponse.HeartbeatIntervalSeconds,
                                MinHeartbeatIntervalSeconds);
                            _accepted = true;
                            bootedInThisCall = true;
                            Log($"Station accepted, heartbeat every {_heartbeatIntervalSeconds} s");
                        }
                        else
                        {
                            Log($"Already accepted, skipping boot, heartbeat every {_heartbeatIntervalSeconds} s");
                        }

                        foreach (var connector in _connectors.Values)
                        {
                            await ReportStatusAsync(call, connector.Number, connector.Status);
                        }

                        _reconnectAttempt = 0;
                        await RunFlowsAsync(call);
                    }
                    catch (StationNotAcceptedException ex) when (!bootedInThisCall)
                    {
                        Log($"{ex.Message}, booting again");
                        _accepted = false;
                    }
                }
            }
            catch (IOException ex)
            {
                Log($"Connection lost: {ex.GetType().Name}: {ex.Message}");
            }
            catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.Cancelled
                                              or StatusCode.Unknown)
            {
                Log($"Call failed: {ex.StatusCode}, {ex.Status.Detail}");
            }
            catch (RpcException ex) when (ex.StatusCode == StatusCode.Unauthenticated)
            {
                Log($"Gateway refused the station: {ex.Status.Detail}");
                return;
            }

            _reconnectAttempt++;
            var delay = ReconnectDelay(_reconnectAttempt);
            Log($"Reconnecting in {delay.TotalSeconds:F1} s (attempt {_reconnectAttempt})");
            await Task.Delay(delay);
        }
    }

    private void Log(string message) =>
        Console.WriteLine($"{DateTime.UtcNow:HH:mm:ss} {_options.StationId} : {message}");

    private static TimeSpan ReconnectDelay(int attempt)
    {
        var exponential = Math.Min(ReconnectMaxDelaySeconds, ReconnectBaseDelaySeconds * Math.Pow(2, attempt - 1));
        var seconds = exponential / 2 + Random.Shared.NextDouble() * exponential / 2;
        return TimeSpan.FromSeconds(seconds);
    }

    private async Task<ServerMessage> SendAsync(
        AsyncDuplexStreamingCall<StationMessage, ServerMessage> call,
        StationMessage message, CancellationToken ct = default)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            var messageId = ++_lastMessageId;
            message.MessageId = messageId.ToString();
            await call.RequestStream.WriteAsync(message);
            Log($"Sent message {messageId}: {message.PayloadCase}");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(ReplyTimeoutSeconds));
            var hasReply = await call.ResponseStream.MoveNext(timeout.Token);
            if (!hasReply)
            {
                throw new RpcException(new Status(StatusCode.Unavailable,
                    $"Gateway closed the stream without replying to message {messageId}"));
            }

            var reply = call.ResponseStream.Current;
            if (reply.MessageId != message.MessageId)
            {
                throw new InvalidOperationException(
                    $"Reply id {reply.MessageId} does not match message id {message.MessageId}");
            }

            return reply;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task<BootNotificationResponse> BootAsync(
        AsyncDuplexStreamingCall<StationMessage, ServerMessage> call)
    {
        var bootMessage = new StationMessage
        {
            BootNotification = new BootNotification
            {
                Model = _options.Model,
                SerialNumber = _options.SerialNumber,
                FirmwareVersion = _options.FirmwareVersion
            }
        };

        while (true)
        {
            var reply = await SendAsync(call, bootMessage);

            if (reply.PayloadCase != ServerMessage.PayloadOneofCase.BootNotificationResponse)
            {
                throw new InvalidOperationException($"Unexpected reply to boot: {reply}");
            }

            var bootResponse = reply.BootNotificationResponse;
            Log($"Boot {bootResponse.Status}, interval {bootResponse.HeartbeatIntervalSeconds} s");

            switch (bootResponse.Status)
            {
                case RegistrationStatus.Accepted:
                    return bootResponse;

                case RegistrationStatus.Pending:
                case RegistrationStatus.Rejected:
                    var retryAfterSeconds = Math.Max(bootResponse.HeartbeatIntervalSeconds, MinBootRetrySeconds);
                    Log($"Retrying boot in {retryAfterSeconds} s");
                    await Task.Delay(TimeSpan.FromSeconds(retryAfterSeconds));
                    break;

                default:
                    throw new InvalidOperationException($"Unexpected boot status: {bootResponse.Status}");
            }
        }
    }

    private async Task ReportStatusAsync(
        AsyncDuplexStreamingCall<StationMessage, ServerMessage> call,
        int connectorNumber,
        ConnectorSentStatus status,
        CancellationToken ct = default)
    {
        var statusMessage = new StationMessage
        {
            StatusNotification = new StatusNotification
            {
                ConnectorNumber = connectorNumber,
                ConnectorStatus = status
            }
        };

        while (true)
        {
            var reply = await SendAsync(call, statusMessage, ct);

            if (reply.PayloadCase == ServerMessage.PayloadOneofCase.StatusNotificationResponse)
            {
                Log($"Connector {connectorNumber}: status {status} accepted");
                return;
            }
            else if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error &&
                     reply.Error.Code == ErrorCode.RetryLater)
            {
                Log($"Connector {connectorNumber}: retry later, waiting {StatusRetrySeconds} s");
                await Task.Delay(TimeSpan.FromSeconds(StatusRetrySeconds), ct);
            }
            else if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error &&
                     reply.Error.Code == ErrorCode.NotAccepted)
            {
                throw new StationNotAcceptedException($"Status of connector {connectorNumber} not accepted");
            }
            else
            {
                throw new InvalidOperationException(
                    $"Unexpected reply to status of connector {connectorNumber}: {reply}");
            }
        }
    }

    private async Task HeartbeatLoopAsync(
        AsyncDuplexStreamingCall<StationMessage, ServerMessage> call,
        int intervalSeconds, CancellationToken ct)
    {
        var heartbeatMessage = new StationMessage { Heartbeat = new Heartbeat() };

        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), ct);
            var reply = await SendAsync(call, heartbeatMessage, ct);

            if (reply.PayloadCase == ServerMessage.PayloadOneofCase.HeartbeatResponse)
            {
                Log(
                    $"Heartbeat accepted, server time {reply.HeartbeatResponse.CurrentTime.ToDateTimeOffset():HH:mm:ss}");
            }
            else if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error &&
                     reply.Error.Code == ErrorCode.NotAccepted)
            {
                throw new StationNotAcceptedException($"Heartbeat {reply.MessageId} not accepted");
            }
            else
            {
                throw new InvalidOperationException($"Unexpected reply to heartbeat: {reply}");
            }
        }
    }

    private async Task DriverFlowAsync(
        AsyncDuplexStreamingCall<StationMessage, ServerMessage> call,
        CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(_options.DriverDelaySeconds), ct);

        var status = await AuthorizeAsync(call, _options.DriverIdTag, ct);
        if (status != AuthorizationStatus.Accepted)
        {
            Log(status is null
                ? "Gateway asked to retry later, driver walks away"
                : $"Driver tag {_options.DriverIdTag} refused: {status}, driver walks away");
            _driverDone = true;
            return;
        }

        var connector = _connectors[_options.DriverConnectorNumber];
        Log($"Driver tag {_options.DriverIdTag} accepted, cable plugged into connector {connector.Number}");
        var transactionId = await StartTransactionAsync(call, connector, ct);
        _driverDone = true;

        if (transactionId is not null)
        {
            // State first, report second: if the stream breaks now, the reconnect still reports Charging and resumes the meter
            connector.StartCharging(transactionId, DateTimeOffset.UtcNow);
            await ReportStatusAsync(call, connector.Number, connector.Status, ct);
            Log($"Charging on connector {connector.Number}");
            await ChargingFlowAsync(call, connector, ct);
        }
    }

    // The transaction id when Gateway created the session and the station may supply energy
    private async Task<string?> StartTransactionAsync(
        AsyncDuplexStreamingCall<StationMessage, ServerMessage> call,
        ConnectorState connector,
        CancellationToken ct)
    {
        _pendingStart ??= new StartTransaction
        {
            TransactionId = Guid.NewGuid().ToString(),
            ConnectorNumber = connector.Number,
            IdTag = _options.DriverIdTag,
            MeterStartWh = connector.MeterWh,
            StartTime = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow)
        };
        var transactionId = _pendingStart.TransactionId;
        var startMessage = new StationMessage { StartTransaction = _pendingStart };

        while (true)
        {
            var reply = await SendAsync(call, startMessage, ct);

            if (reply.PayloadCase == ServerMessage.PayloadOneofCase.StartTransactionResponse
                && reply.StartTransactionResponse.Status != AuthorizationStatus.Unspecified)
            {
                _pendingStart = null;
                Log($"Transaction {transactionId}: {reply.StartTransactionResponse.Status}");
                return reply.StartTransactionResponse.Status == AuthorizationStatus.Accepted ? transactionId : null;
            }

            if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error && reply.Error.Code == ErrorCode.RetryLater)
            {
                Log($"Transaction {transactionId}: retry later, resending in {StatusRetrySeconds} s");
                await Task.Delay(TimeSpan.FromSeconds(StatusRetrySeconds), ct);
                continue;
            }

            if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error &&
                reply.Error.Code == ErrorCode.InvalidRequest)
            {
                _pendingStart = null;
                Log(
                    $"Transaction {transactionId}: invalid request, check the simulator settings against DevDataSeeder");
                return null;
            }

            if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error && reply.Error.Code == ErrorCode.NotAccepted)
            {
                throw new StationNotAcceptedException($"StartTransaction {reply.MessageId} not accepted");
            }

            throw new InvalidOperationException($"Unexpected reply to start transaction: {reply}");
        }
    }

    private async Task RunFlowsAsync(AsyncDuplexStreamingCall<StationMessage, ServerMessage> call)
    {
        using var stop = new CancellationTokenSource();

        var flows = new List<Task> { HeartbeatLoopAsync(call, _heartbeatIntervalSeconds, stop.Token) };
        if (!_driverDone)
        {
            flows.Add(DriverFlowAsync(call, stop.Token));
        }

        foreach (var connector in _connectors.Values.Where(c => c.TransactionId is not null))
        {
            flows.Add(ChargingFlowAsync(call, connector, stop.Token));
        }

        try
        {
            while (flows.Count > 0)
            {
                var finished = await Task.WhenAny(flows);
                flows.Remove(finished);
                await finished;
            }
        }
        finally
        {
            stop.Cancel();
            foreach (var flow in flows)
            {
                try
                {
                    await flow;
                }
                catch (Exception ex)
                {
                    Log($"Flow stopped: {ex.GetType().Name}");
                }
            }
        }
    }

    private async Task<AuthorizationStatus?> AuthorizeAsync(
        AsyncDuplexStreamingCall<StationMessage, ServerMessage> call,
        string idTag,
        CancellationToken ct)
    {
        var authorizeMessage = new StationMessage
        {
            Authorize = new Authorize { IdTag = idTag }
        };
        var reply = await SendAsync(call, authorizeMessage, ct);

        if (reply.PayloadCase == ServerMessage.PayloadOneofCase.AuthorizeResponse
            && reply.AuthorizeResponse.Status != AuthorizationStatus.Unspecified)
        {
            return reply.AuthorizeResponse.Status;
        }

        if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error && reply.Error.Code == ErrorCode.RetryLater)
        {
            return null;
        }

        if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error && reply.Error.Code == ErrorCode.NotAccepted)
        {
            throw new StationNotAcceptedException($"Authorize {reply.MessageId} not accepted");
        }

        throw new InvalidOperationException($"Unexpected reply to authorize: {reply}");
    }

    private async Task ChargingFlowAsync(
        AsyncDuplexStreamingCall<StationMessage, ServerMessage> call,
        ConnectorState connector,
        CancellationToken ct)
    {
        var chargingTime = TimeSpan.FromSeconds(_options.ChargingSeconds);
        while (connector.SupplyingSince is { } since && DateTimeOffset.UtcNow - since < chargingTime)
        {
            await Task.Delay(TimeSpan.FromSeconds(_options.MeterValuesIntervalSeconds), ct);
            await SendMeterValuesAsync(call, connector, ct);
        }

        // The meter is frozen before the stop is built, so every retry carries the same reading
        connector.StopSupplying(_options.ChargingPowerWatts, DateTimeOffset.UtcNow);
        await StopTransactionAsync(call, connector, ct);

        connector.FinishCharging();
        await ReportStatusAsync(call, connector.Number, connector.Status, ct);
        Log($"Connector {connector.Number} is available again");
    }

    private async Task SendMeterValuesAsync(
        AsyncDuplexStreamingCall<StationMessage, ServerMessage> call,
        ConnectorState connector,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var meterWh = connector.ReadMeter(_options.ChargingPowerWatts, now);
        var message = new StationMessage
        {
            MeterValues = new MeterValues
            {
                TransactionId = connector.TransactionId!,
                MeterWh = meterWh,
                Timestamp = Timestamp.FromDateTimeOffset(now)
            }
        };

        var reply = await SendAsync(call, message, ct);

        if (reply.PayloadCase == ServerMessage.PayloadOneofCase.MeterValuesResponse)
        {
            Log($"Connector {connector.Number}: meter {meterWh} Wh");
            return;
        }

        if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error && reply.Error.Code == ErrorCode.RetryLater)
        {
            // The register is cumulative: the next reading covers the lost one
            Log($"Connector {connector.Number}: meter {meterWh} Wh not recorded, skipped");
            return;
        }
        
        if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error && reply.Error.Code == ErrorCode.NotAccepted)
        {
            throw new StationNotAcceptedException($"MeterValues {reply.MessageId} not accepted");
        }

        throw new InvalidOperationException($"Unexpected reply to meter values: {reply}");
    }

    private async Task StopTransactionAsync(
        AsyncDuplexStreamingCall<StationMessage, ServerMessage> call,
        ConnectorState connector,
        CancellationToken ct)
    {
        connector.PendingStop ??= new StopTransaction
        {
            TransactionId = connector.TransactionId!,
            MeterStopWh = connector.MeterWh,
            StopTime = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow)
        };
        var stopMessage = new StationMessage { StopTransaction = connector.PendingStop };

        while (true)
        {
            var reply = await SendAsync(call, stopMessage, ct);

            if (reply.PayloadCase == ServerMessage.PayloadOneofCase.StopTransactionResponse)
            {
                Log($"Transaction {connector.TransactionId} stopped at {connector.MeterWh} Wh");
                return;
            }

            if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error && reply.Error.Code == ErrorCode.RetryLater)
            {
                Log($"Stop of {connector.TransactionId}: retry later, resending in {StatusRetrySeconds} s");
                await Task.Delay(TimeSpan.FromSeconds(StatusRetrySeconds), ct);
                continue;
            }

            if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error &&
                reply.Error.Code == ErrorCode.InvalidRequest)
            {
                Log($"Stop of {connector.TransactionId}: invalid request, dropped");
                return;
            }

            if (reply.PayloadCase == ServerMessage.PayloadOneofCase.Error && reply.Error.Code == ErrorCode.NotAccepted)
            {
                throw new StationNotAcceptedException($"StopTransaction {reply.MessageId} not accepted");
            }

            throw new InvalidOperationException($"Unexpected reply to stop transaction: {reply}");
        }
    }
}