// --------------------------------------------------------------------------------------------------------------------
// <copyright file="SparkplugNodeBase.cs" company="Hämmer Electronics">
// The project is licensed under the MIT license.
// </copyright>
// <summary>
//   A class that handles a Sparkplug node.
// </summary>
// --------------------------------------------------------------------------------------------------------------------

namespace SparkplugNet.Core.Node;

/// <inheritdoc cref="SparkplugBase{T}"/>
/// <summary>
/// A class that handles a Sparkplug node.
/// </summary>
/// <seealso cref="SparkplugBase{T}"/>
public abstract partial class SparkplugNodeBase<T> : SparkplugBase<T> where T : IMetric, new()
{
    /// <summary>
    /// Tracks the configured primary host for the lifetime of the node run.
    /// </summary>
    private PrimaryHostState? primaryHost;

    /// <summary>
    /// The broker endpoints in connection order for the current run.
    /// </summary>
    private SparkplugBrokerEndpoint[] brokers = [];

    /// <summary>
    /// The broker currently being used or attempted.
    /// </summary>
    private int brokerIndex;

    /// <summary>
    /// Whether the broker walk owns connection retries.
    /// </summary>
    private volatile bool walkingBrokers;

    /// <summary>
    /// Keeps data and individual device publications outside a complete birth sequence.
    /// </summary>
    private readonly SemaphoreSlim publicationLock = new(1);

    /// <summary>
    /// Identifies callbacks running inside a publication, so they cannot wait on themselves.
    /// </summary>
    private readonly AsyncLocal<TaskCompletionSource?> activePublication = new();

    /// <summary>
    /// Prevents data from being published until the current birth sequence is complete.
    /// </summary>
    private volatile bool birthSequencePending = true;

    /// <summary>
    /// Set to 1 when the node ends its session for an offline primary host, so the next reconnect starts at once.
    /// </summary>
    private int reconnectWithoutDelay;

    /// <inheritdoc cref="SparkplugBase{T}"/>
    /// <summary>
    /// Initializes a new instance of the <see cref="SparkplugNodeBase{T}"/> class.
    /// </summary>
    /// <param name="knownMetrics">The metric names.</param>
    /// <param name="specificationVersion">The Sparkplug specification version.</param>
    /// <param name="logger">The logger.</param>
    /// <seealso cref="SparkplugBase{T}"/>
    public SparkplugNodeBase(
        IEnumerable<T> knownMetrics,
        SparkplugSpecificationVersion specificationVersion,
        ILogger<KnownMetricStorage>? logger = null)
        : base(knownMetrics, specificationVersion, logger)
    {
    }

    /// <inheritdoc cref="SparkplugBase{T}"/>
    /// <summary>
    /// Initializes a new instance of the <see cref="SparkplugNodeBase{T}"/> class.
    /// </summary>
    /// <param name="knownMetricsStorage">The known metrics storage.</param>
    /// <param name="specificationVersion">The Sparkplug specification version.</param>
    /// <seealso cref="SparkplugBase{T}"/>
    public SparkplugNodeBase(
        KnownMetricStorage knownMetricsStorage,
        SparkplugSpecificationVersion specificationVersion)
        : base(knownMetricsStorage, specificationVersion)
    {
    }

    /// <summary>
    /// Gets the options.
    /// </summary>
    public SparkplugNodeOptions? Options { get; private set; }

    /// <summary>
    /// Gets the session number (bdSeq) of the current or last MQTT connect, -1 before the first connect.
    /// Persist it to continue with the following value in <see cref="SparkplugNodeOptions.InitialSessionNumber"/>.
    /// </summary>
    public long SessionNumber => this.LastSessionNumber;

    /// <summary>
    /// Starts the Sparkplug node and waits for the primary host before publishing NBIRTH when configured to do so.
    /// </summary>
    /// <param name="nodeOptions">The node options.</param>
    /// <param name="knownMetricsStorage">The known metrics storage.</param>
    /// <exception cref="ArgumentNullException">Thrown if the options are null.</exception>
    /// <exception cref="InvalidOperationException">Thrown if the start method is called more than once.</exception>
    public async Task Start(SparkplugNodeOptions nodeOptions, KnownMetricStorage? knownMetricsStorage = null)
    {
        if (nodeOptions is null)
        {
            throw new ArgumentNullException(nameof(nodeOptions), "The options aren't set properly.");
        }

        if (this.IsRunning)
        {
            throw new InvalidOperationException("Start should only be called once!");
        }

        if (nodeOptions.InitialSessionNumber is < 0 or > SparkplugBase<T>.MaximumSessionNumber)
        {
            throw new ArgumentOutOfRangeException(nameof(nodeOptions), nodeOptions.InitialSessionNumber, "The initial session number must be between 0 and 255.");
        }

        if (nodeOptions.AdditionalBrokers.Count > 0 && (!nodeOptions.WaitForPrimaryHost
            || nodeOptions.PrimaryHostOnlineTimeout < TimeSpan.FromMilliseconds(1)
            || nodeOptions.PrimaryHostOnlineTimeout > TimeSpan.FromMilliseconds(int.MaxValue)))
        {
            throw new ArgumentException("Additional brokers require primary host tracking and a valid online timeout.", nameof(nodeOptions));
        }

        this.brokers = [new(nodeOptions.BrokerAddress, nodeOptions.Port), .. nodeOptions.AdditionalBrokers];
        this.brokerIndex = 0;
        this.IsRunning = true;

        if (nodeOptions.InitialSessionNumber is long initialSessionNumber)
        {
            // The session number is incremented before each connect.
            this.SetLastSessionNumber(initialSessionNumber - 1);
        }

        if (knownMetricsStorage is not null)
        {
            this.knownMetrics = knownMetricsStorage;
        }

        // Storing the options.
        this.Options = nodeOptions;
        var primaryHost = nodeOptions.WaitForPrimaryHost
            ? new PrimaryHostState(this.messageGenerator.GetSparkplugStateTopic(nodeOptions.ScadaHostIdentifier), this.messageGenerator.SpecificationVersion)
            : null;
        this.primaryHost = primaryHost;

        // Add handlers.
        this.AddEventHandlers();

        try
        {
            if (this.brokers.Length > 1)
            {
                await this.WalkBrokers(primaryHost!);
            }
            else
            {
                await this.ConnectAndPublishBirthsInternal(primaryHost);
            }
        }
        catch (Exception exception)
        {
            if (ReferenceEquals(this.primaryHost, primaryHost) && ReferenceEquals(this.Options, nodeOptions))
            {
                var wasStopped = !this.IsRunning;
                this.IsRunning = false;
                primaryHost?.Stop();
                this.RemoveEventHandlers();
                await this.DisconnectAfterStoppingInternal();
                if (wasStopped && primaryHost is not null && exception is not OperationCanceledException)
                {
                    throw new OperationCanceledException("The node was stopped while starting.", exception);
                }
            }

            throw;
        }
    }

    /// <summary>
    /// Stops the Sparkplug node.
    /// </summary>
    public async Task Stop()
    {
        this.IsRunning = false;
        this.primaryHost?.Stop();
        this.RemoveEventHandlers();
        try
        {
            if (this.IsConnected)
            {
                await this.SendNodeDeathMessage();
            }

            await this.FireDisconnected();
        }
        finally
        {
            await this.DisconnectAfterStoppingInternal(publishWill: true);

            // Without the handlers no disconnect consumes a pending request, it would shorten a reconnect after the next start.
            Interlocked.Exchange(ref this.reconnectWithoutDelay, 0);
        }
    }

    /// <summary>
    /// Publishes some metrics.
    /// </summary>
    /// <param name="metrics">The metrics.</param>
    /// <exception cref="ArgumentNullException">Thrown if the options are null.</exception>
    /// <exception cref="Exception">Thrown if the MQTT client is not connected or an invalid metric type was specified.</exception>
    /// <returns>A <see cref="MqttClientPublishResult"/>.</returns>
    public Task<MqttClientPublishResult> PublishMetrics(IEnumerable<T> metrics) =>
        this.PublishInOrder(() => this.PublishMetricsInternal(metrics));

    /// <summary>
    /// Publishes a node data message within the publication lock.
    /// </summary>
    /// <param name="metrics">The metrics.</param>
    /// <returns>The publish result.</returns>
    private Task<MqttClientPublishResult> PublishMetricsInternal(IEnumerable<T> metrics)
    {
        if (this.Options is null)
        {
            throw new ArgumentNullException(nameof(this.Options), "The options aren't set properly.");
        }

        if (!this.IsRunning || !this.client.IsConnected)
        {
            throw new Exception("The MQTT client is not connected, please try again.");
        }

        this.EnsurePrimaryHostReady();
        this.EnsureBirthSequenceComplete();
        return this.PublishMessage(metrics);
    }

    /// <summary>
    /// Republishes the node and device births within the current MQTT session.
    /// </summary>
    /// <param name="metrics">Updated values for metrics already registered on the node.</param>
    public Task Rebirth(IEnumerable<T> metrics) => this.RebirthInternal(metrics);

    /// <summary>
    /// Sends a complete birth sequence using the current metric values and session number.
    /// </summary>
    /// <param name="metrics">Optional current values for the node metrics.</param>
    /// <returns>The publication task.</returns>
    private Task RebirthInternal(IEnumerable<T>? metrics = null) => this.PublishInOrder(() =>
    {
        if (!this.IsRunning || !this.IsConnected)
        {
            throw new InvalidOperationException("The node must be connected to publish a rebirth.");
        }

        this.EnsurePrimaryHostReady();
        if (metrics is not null)
        {
            this.KnownMetricsStorage.UpdateCurrentValues(metrics);
        }

        return this.PublishNodeAndDeviceBirthsInternal(includeKnownDevices: true);
    });

    /// <summary>
    /// Serializes node publications and complete birth sequences.
    /// </summary>
    /// <param name="publish">The publication to perform.</param>
    /// <returns>The publish result.</returns>
    private async Task<MqttClientPublishResult> PublishInOrder(Func<Task<MqttClientPublishResult>> publish)
    {
        if (this.activePublication.Value is { Task.IsCompleted: false })
        {
            throw new InvalidOperationException("Awaiting a node publication from a publishing callback is not supported.");
        }

        await this.publicationLock.WaitAsync(this.Options?.CancellationToken ?? SystemCancellationToken.None);
        var publication = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        this.activePublication.Value = publication;
        try
        {
            return await publish();
        }
        finally
        {
            publication.SetResult();
            this.activePublication.Value = null;
            this.publicationLock.Release();
        }
    }

    /// <summary>
    /// Publishes metrics for a node.
    /// </summary>
    /// <param name="metrics">The metrics.</param>
    /// <returns>A <see cref="MqttClientPublishResult"/>.</returns>
    protected abstract Task<MqttClientPublishResult> PublishMessage(IEnumerable<T> metrics);

    /// <summary>
    /// Called when the message is received.
    /// </summary>
    /// <param name="topic">The topic.</param>
    /// <param name="payload">The payload.</param>
    protected abstract Task OnMessageReceived(SparkplugMessageTopic topic, byte[] payload);

    /// <summary>
    /// Handles the client disconnection event.
    /// </summary>
    /// <param name="args">The event args.</param>
    protected virtual async Task OnClientConnected(MqttClientConnectedEventArgs args)
    {
        try
        {
            await this.FireConnected();
        }
        catch (Exception ex)
        {
            await Task.FromException(ex);
        }
    }

    /// <summary>
    /// Adds the event handlers to the client.
    /// </summary>
    private void AddEventHandlers()
    {
        this.client.DisconnectedAsync += this.OnClientDisconnected;
        this.client.ConnectedAsync += this.OnClientConnected;
        this.client.ApplicationMessageReceivedAsync += this.OnApplicationMessageReceived;
    }

    /// <summary>
    /// Removes the event handlers from the client.
    /// </summary>
    private void RemoveEventHandlers()
    {
        this.client.DisconnectedAsync -= this.OnClientDisconnected;
        this.client.ConnectedAsync -= this.OnClientConnected;
        this.client.ApplicationMessageReceivedAsync -= this.OnApplicationMessageReceived;
    }

    /// <summary>
    /// Handles the client disconnection.
    /// </summary>
    /// <param name="args">The event args.</param>
    /// <exception cref="ArgumentNullException">Thrown if the options are null.</exception>
    private async Task OnClientDisconnected(MqttClientDisconnectedEventArgs args)
    {
        if (!this.IsRunning || this.IsConnected || this.walkingBrokers)
        {
            return;
        }

        var options = this.Options ?? throw new ArgumentNullException(nameof(this.Options));
        var primaryHost = this.primaryHost;
        primaryHost?.EndConnection();
        var cancellationToken = options.CancellationToken ?? SystemCancellationToken.None;
        try
        {
            // Invoke disconnected callback.
            await this.FireDisconnected();

            // Wait until the reconnect interval is reached.
            await Task.Delay(this.TakeReconnectDelay(options), cancellationToken);

            if (this.IsRunning && !this.IsConnected && ReferenceEquals(this.primaryHost, primaryHost) && ReferenceEquals(this.Options, options))
            {
                if (this.brokers.Length > 1)
                {
                    this.brokerIndex = (this.brokerIndex + 1) % this.brokers.Length;
                    await this.WalkBrokers(primaryHost!);
                }
                else
                {
                    await this.ConnectAndPublishBirthsInternal(primaryHost);
                }
            }
        }
        catch (OperationCanceledException) when (!this.IsRunning || !this.IsConnected || cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            await Task.FromException(ex);
        }
    }

    /// <summary>
    /// Handles the message received handler.
    /// </summary>
    /// <param name="args">The arguments.</param>
    /// <exception cref="InvalidOperationException">Thrown if a message on an unknown topic is received.</exception>
    private async Task OnApplicationMessageReceived(MqttApplicationMessageReceivedEventArgs args)
    {
        var topic = args.ApplicationMessage.Topic;

        if (SparkplugMessageTopic.TryParse(topic, out var messageTopic))
        {
            var data = args.ApplicationMessage.Payload.ToArray();
            await this.OnMessageReceived(messageTopic!, data);
        }
        else if (topic.Contains(SparkplugMessageType.StateMessage.GetDescription()))
        {
            var status = Encoding.UTF8.GetString(args.ApplicationMessage.Payload.ToArray());
            if (this.primaryHost is { } primaryHost && primaryHost.Observe(topic, status))
            {
                var sessionNumber = this.LastSessionNumber;
                // Disconnecting from the MQTT receive callback would wait on the receive loop itself.
                _ = Task.Run(() => this.DisconnectForOfflinePrimaryHost(primaryHost, sessionNumber));
            }

            await this.FireStatusMessageReceived(status);
        }
        else
        {
            throw new InvalidOperationException($"Received message on unkown topic {topic}: {Convert.ToHexString(args.ApplicationMessage.Payload.ToArray())}.");
        }
    }

    /// <summary>
    /// Establishes an MQTT session, then publishes NBIRTH and known DBIRTH messages when the host is ready.
    /// </summary>
    /// <param name="primaryHost">The optional primary host state for this node run.</param>
    private async Task ConnectAndPublishBirthsInternal(PrimaryHostState? primaryHost)
    {
        var configuredToken = this.Options?.CancellationToken ?? SystemCancellationToken.None;
        using var startupCancellation = primaryHost is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(configuredToken, primaryHost.StoppingToken);
        var cancellationToken = startupCancellation?.Token ?? configuredToken;
        var hostOnline = primaryHost?.BeginConnection(this.brokerIndex);
        await this.ConnectInternal(cancellationToken);
        await this.SubscribeInternal(cancellationToken);
        if (hostOnline is not null)
        {
            if (this.brokers.Length > 1)
            {
                await hostOnline.WaitAsync(this.Options!.PrimaryHostOnlineTimeout, cancellationToken);
            }
            else
            {
                await hostOnline.WaitAsync(cancellationToken);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await this.PublishInOrder(() => this.PublishNodeAndDeviceBirthsInternal(this.Options!.PublishKnownDeviceMetricsOnReconnect));
    }

    /// <summary>
    /// Tries one broker at a time until an online primary host is available.
    /// </summary>
    /// <param name="primaryHost">The primary host state for this run.</param>
    private async Task WalkBrokers(PrimaryHostState primaryHost)
    {
        var options = this.Options!;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            options.CancellationToken ?? SystemCancellationToken.None, primaryHost.StoppingToken);
        this.walkingBrokers = true;
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                try
                {
                    await this.ConnectAndPublishBirthsInternal(primaryHost);
                    if (this.IsConnected)
                    {
                        return;
                    }
                }
                catch (Exception exception) when (!cancellation.IsCancellationRequested
                    && exception is TimeoutException or MQTTnet.Exceptions.MqttCommunicationException or OperationCanceledException)
                {
                    this.KnownMetricsStorage.Logger?.LogDebug(exception, "Trying the next Sparkplug broker.");
                }

                primaryHost.EndConnection();
                await this.DisconnectAfterStoppingInternal();
                this.brokerIndex = (this.brokerIndex + 1) % this.brokers.Length;
                await Task.Delay(options.ReconnectInterval, cancellation.Token);
            }

            cancellation.Token.ThrowIfCancellationRequested();
        }
        finally
        {
            this.walkingBrokers = false;
        }
    }

    /// <summary>
    /// Disconnects a stopped node and waits for MQTTnet to deliver the disconnect notification before it can be restarted.
    /// </summary>
    /// <param name="publishWill">Whether an intentional Sparkplug session termination is in progress.</param>
    private async Task DisconnectAfterStoppingInternal(bool publishWill = false)
    {
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task CompleteDisconnect(MqttClientDisconnectedEventArgs args)
        {
            disconnected.TrySetResult();
            return Task.CompletedTask;
        }

        this.client.DisconnectedAsync += CompleteDisconnect;
        try
        {
            if (this.IsConnected)
            {
                await this.DisconnectSessionInternal(publishWill);
                await disconnected.Task;
            }
        }
        finally
        {
            this.client.DisconnectedAsync -= CompleteDisconnect;
        }
    }

    /// <summary>
    /// Sends the MQTT 5 Disconnect with Will Message reason for a Sparkplug 3.0 edge session termination.
    /// </summary>
    /// <param name="publishWill">Whether an intentional Sparkplug session termination is in progress.</param>
    /// <returns>The disconnect task.</returns>
    private Task DisconnectSessionInternal(bool publishWill) =>
        publishWill && this.NameSpace == SparkplugNamespace.VersionB
            && this.messageGenerator.SpecificationVersion == SparkplugSpecificationVersion.Version30
            && this.Options?.MqttProtocolVersion == SparkplugMqttProtocolVersion.V500
            ? this.client.DisconnectAsync(new MqttClientDisconnectOptions { Reason = MqttClientDisconnectOptionsReason.DisconnectWithWillMessage })
            : this.client.DisconnectAsync();

    /// <summary>
    /// Ends the current MQTT session when a configured primary host goes offline.
    /// </summary>
    /// <param name="primaryHost">The primary host state that requested disconnection.</param>
    /// <param name="sessionNumber">The MQTT session the offline STATE was received on.</param>
    private async Task DisconnectForOfflinePrimaryHost(PrimaryHostState primaryHost, long sessionNumber)
    {
        if (!this.IsRunning || !this.IsConnected || !ReferenceEquals(this.primaryHost, primaryHost) || this.LastSessionNumber != sessionNumber)
        {
            return;
        }

        try
        {
            try
            {
                await this.SendNodeDeathMessage();
            }
            finally
            {
                if (this.IsConnected && this.LastSessionNumber == sessionNumber)
                {
                    // The broker is fine, only the session ends: start the session establishment over without waiting.
                    this.RequestReconnectWithoutDelay();
                    await this.DisconnectSessionInternal(publishWill: true);
                }
            }
        }
        catch (Exception exception)
        {
            this.KnownMetricsStorage.Logger?.LogError(exception, "Could not end the Sparkplug session after the primary host went offline.");
        }
    }

    /// <summary>
    /// Makes the next reconnect start without waiting for the reconnect interval.
    /// </summary>
    internal void RequestReconnectWithoutDelay()
    {
        Interlocked.Exchange(ref this.reconnectWithoutDelay, 1);
    }

    /// <summary>
    /// Gets how long to wait before the next reconnect and consumes a pending request to reconnect without delay.
    /// </summary>
    /// <param name="options">The node options.</param>
    /// <returns>No delay once after <see cref="RequestReconnectWithoutDelay"/>, otherwise the reconnect interval.</returns>
    internal TimeSpan TakeReconnectDelay(SparkplugNodeOptions options)
    {
        return Interlocked.Exchange(ref this.reconnectWithoutDelay, 0) == 1 ? TimeSpan.Zero : options.ReconnectInterval;
    }

    /// <summary>
    /// Verifies the configured host is online and NBIRTH has been published before sending device births or data.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown while waiting for the host or NBIRTH.</exception>
    private void EnsurePrimaryHostReady()
    {
        if (this.primaryHost is { CanPublish: false })
        {
            throw new InvalidOperationException("The node has not published NBIRTH with the primary host online.");
        }
    }

    /// <summary>
    /// Checks that the node has finished publishing a started birth sequence.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if a birth sequence still needs to be published.</exception>
    private void EnsureBirthSequenceComplete()
    {
        if (this.birthSequencePending)
        {
            throw new InvalidOperationException("The node must complete its birth sequence before publishing data or changing devices.");
        }
    }

    /// <summary>
    /// Connects the Sparkplug node to the MQTT broker.
    /// </summary>
    /// <param name="cancellationToken">Cancels connection establishment.</param>
    /// <exception cref="ArgumentNullException">Thrown if the options are null.</exception>
    private async Task ConnectInternal(SystemCancellationToken cancellationToken)
    {
        if (this.Options is null)
        {
            throw new ArgumentNullException(nameof(this.Options));
        }

        this.birthSequencePending = true;

        // Increment the session number.
        this.IncrementLastSessionNumber();

        // Reset the sequence number.
        this.ResetLastSequenceNumber();

        // Get the will message.
        var willMessage = this.messageGenerator.GetSparkplugNodeDeathMessage(
            this.NameSpace,
            this.Options.GroupIdentifier,
            this.Options.EdgeNodeIdentifier,
            this.LastSessionNumber);

        // Build up the MQTT client and connect.
        this.Options.CancellationToken ??= SystemCancellationToken.None;

        var builder = new MqttClientOptionsBuilder()
            .WithClientId(this.Options.ClientId)
            .WithCredentials(this.Options.UserName, this.Options.Password)
            .WithProtocolVersion((MqttProtocolVersion)this.Options.MqttProtocolVersion);

        switch (this.Options.MqttProtocolVersion)
        {
            case SparkplugMqttProtocolVersion.V311:
                builder.WithCleanSession(true);
                break;
            case SparkplugMqttProtocolVersion.V500:
                builder.WithCleanStart(true);
                builder.WithSessionExpiryInterval(0);
                break;
        }

        if (this.Options.MqttTlsOptions is not null)
        {
            builder.WithTlsOptions(this.Options.MqttTlsOptions);
        }

        var broker = this.brokers[this.brokerIndex];
        if (this.Options.MqttWebSocketOptions is null)
        {
            builder.WithTcpServer(broker.Address, broker.Port);
        }
        else
        {
            builder.WithWebSocketServer(o =>
                o.WithCookieContainer(this.Options.MqttWebSocketOptions.CookieContainer)
                .WithCookieContainer(this.Options.MqttWebSocketOptions.Credentials)
                .WithProxyOptions(this.Options.MqttWebSocketOptions.ProxyOptions)
                .WithRequestHeaders(this.Options.MqttWebSocketOptions.RequestHeaders)
                .WithSubProtocols(this.Options.MqttWebSocketOptions.SubProtocols)
                .WithUri(broker.Address)
                .WithKeepAliveInterval(this.Options.MqttWebSocketOptions.KeepAliveInterval)
                .WithUseDefaultCredentials(this.Options.MqttWebSocketOptions.UseDefaultCredentials)
            );
        }

        // Add the will message data.
        builder.WithWillContentType(willMessage.ContentType);
        builder.WithWillCorrelationData(willMessage.CorrelationData);
        builder.WithWillDelayInterval(willMessage.MessageExpiryInterval);
        builder.WithWillPayload(willMessage.Payload.ToArray());
        builder.WithWillPayloadFormatIndicator(willMessage.PayloadFormatIndicator);
        builder.WithWillQualityOfServiceLevel(willMessage.QualityOfServiceLevel);
        builder.WithWillResponseTopic(willMessage.ResponseTopic);
        builder.WithWillRetain(willMessage.Retain);
        builder.WithWillTopic(willMessage.Topic);

        if (willMessage.UserProperties is not null)
        {
            foreach (var userProperty in willMessage.UserProperties)
            {
                builder.WithWillUserProperty(userProperty.Name, userProperty.Value);
            }
        }

        this.ClientOptions = builder.Build();
        await this.client.ConnectAsync(this.ClientOptions, cancellationToken);
    }

    /// <summary>
    /// Publishes a complete birth sequence to the MQTT broker while holding the publication lock.
    /// </summary>
    /// <param name="includeKnownDevices">Whether to republish the known device births.</param>
    /// <exception cref="ArgumentNullException">Thrown if the options are null.</exception>
    /// <returns>The node birth publish result.</returns>
    private async Task<MqttClientPublishResult> PublishNodeAndDeviceBirthsInternal(bool includeKnownDevices)
    {
        if (this.Options is null)
        {
            throw new ArgumentNullException(nameof(this.Options));
        }

        var primaryHost = this.primaryHost;
        if (primaryHost is { IsOnline: false })
        {
            throw new InvalidOperationException("The primary host is offline.");
        }

        // Advertise the required control independently of application metrics.
        var rebirthControl = this.NameSpace == SparkplugNamespace.VersionA
            ? (IMetric)new VersionAData.KuraMetric(Constants.RebirthMetricName, VersionADataTypeEnum.Boolean, false)
            : new Metric(Constants.RebirthMetricName, VersionBDataTypeEnum.Boolean, false);
        var birthMetrics = this.KnownMetrics.Where(metric => metric.Name != Constants.RebirthMetricName).Append((T)rebirthControl);

        this.birthSequencePending = true;
        this.ResetLastSequenceNumber();
        // Get the node birth message.
        var nodeBirthMessage = this.messageGenerator.GetSparkplugNodeBirthMessage(
            this.NameSpace,
            this.Options.GroupIdentifier,
            this.Options.EdgeNodeIdentifier,
            birthMetrics,
            this.LastSequenceNumber,
            this.LastSessionNumber,
            DateTimeOffset.UtcNow);

        // Set the cancellation token.
        this.Options.CancellationToken ??= SystemCancellationToken.None;

        // Increment the sequence number.
        this.IncrementLastSequenceNumber();

        // Publish the message.
        var result = await this.client.PublishAsync(nodeBirthMessage, this.Options.CancellationToken.Value);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Could not publish NBIRTH ({result.ReasonCode}).");
        }

        primaryHost?.MarkBirthPublished();

        // Publish device births for all known devices.
        if (includeKnownDevices)
        {
            foreach (var device in this.KnownDevices)
            {
                var deviceResult = await this.PublishDeviceBirthMessage(device.Value.Metrics, device.Key, logger: null, updateKnownDevice: false);
                if (!deviceResult.IsSuccess)
                {
                    throw new InvalidOperationException($"Could not publish DBIRTH for {device.Key} ({deviceResult.ReasonCode}).");
                }
            }
        }

        this.birthSequencePending = false;
        return result;
    }

    /// <summary>
    /// Subscribes the client to the node subscribe topics.
    /// </summary>
    /// <param name="cancellationToken">Cancels the subscriptions.</param>
    /// <exception cref="ArgumentNullException">Thrown if the options are null.</exception>
    private async Task SubscribeInternal(SystemCancellationToken cancellationToken)
    {
        if (this.Options is null)
        {
            throw new ArgumentNullException(nameof(this.Options));
        }

        // Subscribe to the node command topic.
        var nodeCommandSubscribeTopic = SparkplugTopicGenerator.GetNodeCommandSubscribeTopic(
            this.NameSpace,
            this.Options.GroupIdentifier,
            this.Options.EdgeNodeIdentifier);
        await this.client.SubscribeAsync(nodeCommandSubscribeTopic, (MqttQualityOfServiceLevel)SparkplugQualityOfServiceLevel.AtLeastOnce, cancellationToken);

        // Subscribe to the device command topic.
        var deviceCommandSubscribeTopic = SparkplugTopicGenerator.GetWildcardDeviceCommandSubscribeTopic(
            this.NameSpace,
            this.Options.GroupIdentifier,
            this.Options.EdgeNodeIdentifier);
        await this.client.SubscribeAsync(deviceCommandSubscribeTopic, (MqttQualityOfServiceLevel)SparkplugQualityOfServiceLevel.AtLeastOnce, cancellationToken);

        // Subscribe to the state topic.
        var stateSubscribeTopic = this.messageGenerator.GetSparkplugStateTopic(this.Options.ScadaHostIdentifier);
        await this.client.SubscribeAsync(stateSubscribeTopic, (MqttQualityOfServiceLevel)SparkplugQualityOfServiceLevel.AtLeastOnce, cancellationToken);
    }

    /// <summary>
    /// Sends the node death message when intentionally stopping the node.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown if the options are null.</exception>
    private Task SendNodeDeathMessage() => this.PublishInOrder(() =>
    {
        if (this.Options is null)
        {
            throw new ArgumentNullException(nameof(this.Options));
        }

        // Get the node death message.
        var nodeDeathMessage = this.messageGenerator.GetSparkplugNodeDeathMessage(
            this.NameSpace,
            this.Options.GroupIdentifier,
            this.Options.EdgeNodeIdentifier,
            this.LastSessionNumber);

        // Set the cancellation token.
        this.Options.CancellationToken ??= SystemCancellationToken.None;

        // Publish message.
        return this.client.PublishAsync(nodeDeathMessage, this.Options.CancellationToken.Value);
    });
}
