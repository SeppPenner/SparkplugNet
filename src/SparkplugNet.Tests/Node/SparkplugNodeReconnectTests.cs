// --------------------------------------------------------------------------------------------------------------------
// <copyright file="SparkplugNodeReconnectTests.cs" company="Hämmer Electronics">
// The project is licensed under the MIT license.
// </copyright>
// <summary>
//   Tests the delay before the node reconnects.
// </summary>
// --------------------------------------------------------------------------------------------------------------------

namespace SparkplugNet.Tests.Node;

/// <summary>
/// Tests the delay before the node reconnects.
/// </summary>
[TestClass]
public sealed class SparkplugNodeReconnectTests
{
    /// <summary>
    /// The node options with a reconnect interval of 15 seconds.
    /// </summary>
    private readonly SparkplugNodeOptions options = new("localhost", 1883, "reconnect-test", null, null, "host", TimeSpan.FromSeconds(15),
        SparkplugMqttProtocolVersion.V311, null, null, "group", "edge", null);

    /// <summary>
    /// Tests that the node reconnects without delay once after ending its session for an offline primary host,
    /// and waits for the reconnect interval otherwise.
    /// </summary>
    [TestMethod]
    public void TestReconnectWithoutDelayAfterOfflinePrimaryHost()
    {
        var node = new VersionBMain.SparkplugNode([], SparkplugSpecificationVersion.Version30);

        Assert.AreEqual(TimeSpan.FromSeconds(15), node.TakeReconnectDelay(this.options));

        node.RequestReconnectWithoutDelay();

        Assert.AreEqual(TimeSpan.Zero, node.TakeReconnectDelay(this.options));
        Assert.AreEqual(TimeSpan.FromSeconds(15), node.TakeReconnectDelay(this.options));
    }

    /// <summary>
    /// Tests that stopping the node drops a pending reconnect without delay, which no disconnect handler consumes any more,
    /// so the first reconnect after the next start waits for the reconnect interval again.
    /// </summary>
    [TestMethod]
    public async Task TestStopDropsPendingReconnectWithoutDelay()
    {
        var node = new VersionBMain.SparkplugNode([], SparkplugSpecificationVersion.Version30);
        node.RequestReconnectWithoutDelay();

        await node.Stop();

        Assert.AreEqual(TimeSpan.FromSeconds(15), node.TakeReconnectDelay(this.options));
    }
}
