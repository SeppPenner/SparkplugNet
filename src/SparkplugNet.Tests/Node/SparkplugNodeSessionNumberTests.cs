// --------------------------------------------------------------------------------------------------------------------
// <copyright file="SparkplugNodeSessionNumberTests.cs" company="Hämmer Electronics">
// The project is licensed under the MIT license.
// </copyright>
// <summary>
//   Tests the session number (bdSeq) the node sends with its MQTT connect.
// </summary>
// --------------------------------------------------------------------------------------------------------------------

namespace SparkplugNet.Tests.Node;

/// <summary>
/// Tests the session number (bdSeq) the node sends with its MQTT connect.
/// </summary>
[TestClass]
public sealed class SparkplugNodeSessionNumberTests
{
    /// <summary>
    /// A local port nothing listens on, in case a connect gets past the canceled token.
    /// </summary>
    private const int ClosedPort = 1;

    /// <summary>
    /// Tests that the first connect sends a session number of 0 by default.
    /// </summary>
    [TestMethod]
    public async Task TestFirstSessionNumberIsZeroByDefault()
    {
        var node = CreateNode();

        await StartAndFail(node, CreateOptions());

        Assert.AreEqual(0L, node.SessionNumber);
        Assert.AreEqual(0L, GetWillSessionNumber(node));
    }

    /// <summary>
    /// Tests that the configured initial session number is sent with the first connect.
    /// </summary>
    [TestMethod]
    public async Task TestInitialSessionNumberIsSentWithTheFirstConnect()
    {
        var node = CreateNode();

        await StartAndFail(node, CreateOptions(initialSessionNumber: 7));

        Assert.AreEqual(7L, node.SessionNumber);
        Assert.AreEqual(7L, GetWillSessionNumber(node));
    }

    /// <summary>
    /// Tests that the session number continues after a restart of the same node and wraps from 255 to 0.
    /// </summary>
    [TestMethod]
    public async Task TestSessionNumberWrapsFrom255ToZero()
    {
        var node = CreateNode();
        await StartAndFail(node, CreateOptions(initialSessionNumber: 255));
        Assert.AreEqual(255L, GetWillSessionNumber(node));

        await StartAndFail(node, CreateOptions());

        Assert.AreEqual(0L, node.SessionNumber);
        Assert.AreEqual(0L, GetWillSessionNumber(node));
    }

    /// <summary>
    /// Tests that an initial session number outside of 0 to 255 is rejected.
    /// </summary>
    /// <param name="initialSessionNumber">The initial session number.</param>
    [TestMethod]
    [DataRow(-1L)]
    [DataRow(256L)]
    public async Task TestInitialSessionNumberOutOfRangeIsRejected(long initialSessionNumber)
    {
        var node = CreateNode();

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => node.Start(CreateOptions(initialSessionNumber)));
        Assert.IsFalse(node.IsRunning);
    }

    /// <summary>
    /// Creates a version B node for specification version 3.0.
    /// </summary>
    /// <returns>The node.</returns>
    private static VersionBMain.SparkplugNode CreateNode()
    {
        return new VersionBMain.SparkplugNode([new VersionBData.Metric("Temperature", VersionBData.DataType.Int32, 1)], SparkplugSpecificationVersion.Version30);
    }

    /// <summary>
    /// Creates node options with a canceled token, so every connect fails at once after the node has built the will message.
    /// A real connect attempt to a closed port takes about two seconds on Windows.
    /// </summary>
    /// <param name="initialSessionNumber">The initial session number.</param>
    /// <returns>The node options.</returns>
    private static SparkplugNodeOptions CreateOptions(long? initialSessionNumber = null)
    {
        return new SparkplugNodeOptions("127.0.0.1", ClosedPort, "session-number-test", null, null, null, TimeSpan.FromSeconds(30),
            SparkplugMqttProtocolVersion.V311, null, null, "group", "edge", new CancellationToken(true))
        {
            InitialSessionNumber = initialSessionNumber
        };
    }

    /// <summary>
    /// Starts the node and expects the canceled connect to fail.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <param name="options">The node options.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    private static async Task StartAndFail(VersionBMain.SparkplugNode node, SparkplugNodeOptions options)
    {
        await Assert.ThrowsAsync<Exception>(() => node.Start(options));
        Assert.IsFalse(node.IsRunning);
    }

    /// <summary>
    /// Reads the session number from the will message of the last connect attempt.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <returns>The session number of the will message.</returns>
    private static long GetWillSessionNumber(VersionBMain.SparkplugNode node)
    {
        var payload = PayloadHelper.Deserialize<VersionBProtoBufPayload>(node.ClientOptions!.WillPayload);
        var metric = payload!.Metrics.Single(m => m.Name == Constants.SessionNumberMetricName);
        return (long)metric.LongValue;
    }
}
