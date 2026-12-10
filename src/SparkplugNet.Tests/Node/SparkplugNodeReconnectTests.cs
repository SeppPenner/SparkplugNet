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
    /// Tests that the node reconnects without delay once after ending its session for an offline primary host,
    /// and waits for the reconnect interval otherwise.
    /// </summary>
    [TestMethod]
    public void TestReconnectWithoutDelayAfterOfflinePrimaryHost()
    {
        var node = new VersionBMain.SparkplugNode([], SparkplugSpecificationVersion.Version30);
        var options = new SparkplugNodeOptions("localhost", 1883, "reconnect-test", null, null, "host", TimeSpan.FromSeconds(15),
            SparkplugMqttProtocolVersion.V311, null, null, "group", "edge", null);

        Assert.AreEqual(TimeSpan.FromSeconds(15), node.TakeReconnectDelay(options));

        node.RequestReconnectWithoutDelay();

        Assert.AreEqual(TimeSpan.Zero, node.TakeReconnectDelay(options));
        Assert.AreEqual(TimeSpan.FromSeconds(15), node.TakeReconnectDelay(options));
    }
}
