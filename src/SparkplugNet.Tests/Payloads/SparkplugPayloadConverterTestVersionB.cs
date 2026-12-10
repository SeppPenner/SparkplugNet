// --------------------------------------------------------------------------------------------------------------------
// <copyright file="SparkplugPayloadConverterTestVersionA.cs" company="Hämmer Electronics">
// The project is licensed under the MIT license.
// </copyright>
// <summary>
//   A class to test the <see cref="VersionB.PayloadConverter"/> class.
// </summary>
// --------------------------------------------------------------------------------------------------------------------

namespace SparkplugNet.Tests.Payloads;

/// <summary>
/// A class to test the <see cref="VersionBMain.PayloadConverter"/> class.
/// </summary>
[TestClass]
public sealed class SparkplugPayloadConverterTestVersionB
{
    /// <summary>
    /// Tests encoding and decoding the reported DataSet with optional column metadata.
    /// </summary>
    /// <param name="declareTypes">Whether to supply explicit column types.</param>
    /// <param name="nameColumns">Whether to supply column names.</param>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void TestRoundTripDataSetWithOptionalColumnMetadata(bool declareTypes, bool nameColumns)
    {
        uint[] types = [(uint)VersionBData.DataType.String, (uint)VersionBData.DataType.Int16, (uint)VersionBData.DataType.Boolean];
        var dataSet = new VersionBData.DataSet
        {
            Columns = nameColumns ? ["Name", "Value", "Enabled"] : [],
            Types = declareTypes ? types : [],
            Rows =
            [
                new() { Elements = [new(VersionBData.DataType.String, "first"), new(VersionBData.DataType.Int16, (short)123), new(VersionBData.DataType.Boolean, true)] },
                new() { Elements = [new(VersionBData.DataType.String, "second"), new(VersionBData.DataType.Int16, (short)-8), new(VersionBData.DataType.Boolean, false)] }
            ]
        };

        var wire = VersionBMain.PayloadConverter.ConvertVersionBDataSet(dataSet);
        Assert.IsNotNull(wire);
        var received = PayloadHelper.Deserialize<VersionBProtoBufPayload.DataSet>(PayloadHelper.Serialize(wire));
        Assert.IsNotNull(received);
        Assert.AreEqual(3UL, received.NumberOfColumns);
        CollectionAssert.AreEqual(types, received.Types);
        string[] columns = nameColumns ? ["Name", "Value", "Enabled"] : ["Column1", "Column2", "Column3"];
        CollectionAssert.AreEqual(columns, received.Columns);

        var decoded = VersionBMain.PayloadConverter.ConvertVersionBDataSet(received);
        Assert.IsNotNull(decoded);
        Assert.AreEqual(2, decoded.Rows.Count);
        CollectionAssert.AreEqual(new object[] { "first", (short)123, true }, decoded.Rows[0].Elements.Select(element => element.Value).ToArray());
        CollectionAssert.AreEqual(new object[] { "second", (short)-8, false }, decoded.Rows[1].Elements.Select(element => element.Value).ToArray());
        Assert.AreEqual(declareTypes ? 3 : 0, dataSet.Types.Length);
        Assert.AreEqual(nameColumns ? 3 : 0, dataSet.Columns.Count);
        Assert.AreEqual(0UL, dataSet.NumberOfColumns);
    }

    /// <summary>
    /// Tests rejecting a row whose width or types differ from the inferred schema.
    /// </summary>
    /// <param name="wrongWidth">Whether the second row has the wrong number of cells.</param>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TestRejectDataSetRowThatDoesNotMatchInferredSchema(bool wrongWidth)
    {
        var dataSet = new VersionBData.DataSet
        {
            Columns = ["Value"],
            Rows =
            [
                new() { Elements = [new(VersionBData.DataType.Int16, (short)123)] },
                new() { Elements = wrongWidth ? [] : [new(VersionBData.DataType.String, "invalid")] }
            ]
        };

        var exception = Assert.ThrowsExactly<ArgumentException>(() => VersionBMain.PayloadConverter.ConvertVersionBDataSet(dataSet));
        StringAssert.Contains(exception.Message, "row 2");
    }

    /// <summary>
    /// Tests that data and command metrics can omit their data types when the receiver knows them.
    /// </summary>
    /// <param name="messageType">The data or command message type.</param>
    [TestMethod]
    [DataRow(SparkplugMessageType.NodeData)]
    [DataRow(SparkplugMessageType.DeviceData)]
    [DataRow(SparkplugMessageType.NodeCommand)]
    [DataRow(SparkplugMessageType.DeviceCommand)]
    public void TestDecodeMetricsWithOmittedDataTypes(SparkplugMessageType messageType)
    {
        var knownMetrics = new SparkplugBase<VersionBData.Metric>.KnownMetricStorage(
        [
            new("Temperature", VersionBData.DataType.Int16, (short)0),
            new("", VersionBData.DataType.UInt32, 0u) { Alias = 7 }
        ]);
        var protoPayload = new VersionBProtoBufPayload
        {
            Metrics =
            [
                new() { Name = "Temperature", IntValue = 0xFFF8 },
                new() { Name = "Unknown", IntValue = 11 },
                new() { Alias = 7, LongValue = uint.MaxValue },
                new() { Name = "Temperature", IsNull = true },
                new() { Name = "Temperature", DataType = (uint)VersionBData.DataType.String, StringValue = "typed" },
                new() { Name = Constants.SessionNumberMetricName, LongValue = 5 }
            ]
        };

        var payload = VersionBMain.PayloadConverter.ConvertVersionBPayload(protoPayload, messageType, knownMetrics);

        Assert.AreEqual(5, payload.Metrics.Count);
        Assert.AreEqual(VersionBData.DataType.Int16, payload.Metrics[0].DataType);
        Assert.AreEqual((short)-8, payload.Metrics[0].Value);
        Assert.AreEqual(7UL, payload.Metrics[1].Alias);
        Assert.AreEqual(VersionBData.DataType.UInt32, payload.Metrics[1].DataType);
        Assert.AreEqual(uint.MaxValue, payload.Metrics[1].Value);
        Assert.IsTrue(payload.Metrics[2].IsNull);
        Assert.IsNull(payload.Metrics[2].Value);
        Assert.AreEqual(VersionBData.DataType.Int16, payload.Metrics[2].DataType);
        Assert.AreEqual("typed", payload.Metrics[3].Value);
        Assert.AreEqual(5L, payload.Metrics[4].Value);
        Assert.IsNull(protoPayload.Metrics[0].DataType);
    }

    /// <summary>
    /// Tests that the bdSeq metric of an NDEATH can omit its data type, which only births require.
    /// </summary>
    [TestMethod]
    public void TestDecodeNodeDeathWithOmittedDataType()
    {
        var knownMetrics = new SparkplugBase<VersionBData.Metric>.KnownMetricStorage(
        [
            new("Temperature", VersionBData.DataType.Int16, (short)0)
        ]);
        var protoPayload = new VersionBProtoBufPayload
        {
            Metrics =
            [
                new() { Name = Constants.SessionNumberMetricName, LongValue = 3 }
            ]
        };

        var payload = VersionBMain.PayloadConverter.ConvertVersionBPayload(protoPayload, SparkplugMessageType.NodeDeath, knownMetrics);

        Assert.AreEqual(1, payload.Metrics.Count);
        Assert.AreEqual(Constants.SessionNumberMetricName, payload.Metrics[0].Name);
        Assert.AreEqual(VersionBData.DataType.Int64, payload.Metrics[0].DataType);
        Assert.AreEqual(3L, payload.Metrics[0].Value);
    }

    /// <summary>
    /// Tests that the null flag distinguishes a null string from an empty string on the wire.
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    [DataRow(null)]
    public void TestDecodeStringMetricNullFlag(bool? isNull)
    {
        var protoMetric = new VersionBProtoBufPayload.Metric
        {
            DataType = (uint)VersionBData.DataType.String,
            IsNull = isNull,
            StringValue = string.Empty
        };

        var metric = VersionBMain.PayloadConverter.ConvertVersionBMetric(protoMetric);

        Assert.AreEqual(isNull == true, metric.IsNull);
        Assert.AreEqual(isNull == true ? null : string.Empty, metric.Value);
    }

    /// <summary>
    /// Tests that null metrics retain their type and metadata and omit the protobuf value field.
    /// </summary>
    [TestMethod]
    [DataRow(VersionBData.DataType.String, "initial")]
    [DataRow(VersionBData.DataType.Int8, (sbyte)42)]
    [DataRow(VersionBData.DataType.Uuid, "a50e898e-eb41-444d-991d-af17975199b4")]
    [DataRow(VersionBData.DataType.BooleanArray, new[] { true })]
    public void TestRoundTripNullMetric(VersionBData.DataType dataType, object initialValue)
    {
        var metric = new VersionBData.Metric("Nullable", dataType, initialValue)
        {
            Alias = 7,
            Timestamp = 42,
            IsHistorical = true,
            IsTransient = true
        };
        metric.SetValue(dataType, null);

        var payload = new VersionBData.Payload { Metrics = [metric] };
        var serialized = PayloadHelper.Serialize(VersionBMain.PayloadConverter.ConvertVersionBPayload(payload));
        var protoPayload = PayloadHelper.Deserialize<VersionBProtoBufPayload>(serialized);
        Assert.IsNotNull(protoPayload);
        var protoMetric = protoPayload.Metrics.Single();

        Assert.IsTrue(protoMetric.IsNull);
        Assert.IsFalse(protoMetric.ShouldSerializeStringValue());
        Assert.IsFalse(protoMetric.ShouldSerializeIntValue());
        Assert.IsFalse(protoMetric.ShouldSerializeBytesValue());

        var decoded = VersionBMain.PayloadConverter.ConvertVersionBPayload(protoPayload).Metrics.Single();
        Assert.IsTrue(decoded.IsNull);
        Assert.IsNull(decoded.Value);
        Assert.AreEqual(dataType, decoded.DataType);
        Assert.AreEqual(metric.Name, decoded.Name);
        Assert.AreEqual(metric.Alias, decoded.Alias);
        Assert.AreEqual(metric.Timestamp, decoded.Timestamp);
        Assert.AreEqual(metric.IsHistorical, decoded.IsHistorical);
        Assert.AreEqual(metric.IsTransient, decoded.IsTransient);

        metric.SetValue(dataType, initialValue);
        Assert.IsFalse(metric.IsNull);
        Assert.IsNotNull(metric.Value);
    }

    /// <summary>
    /// Tests decoding native-width and sign-extended Sparkplug B integers.
    /// </summary>
    [TestMethod]
    [DataRow(VersionBData.DataType.Int8, 0x80u, -128)]
    [DataRow(VersionBData.DataType.Int8, 0xFFFFFF80u, -128)]
    [DataRow(VersionBData.DataType.Int8, 0xF8u, -8)]
    [DataRow(VersionBData.DataType.Int8, 0xFFFFFFF8u, -8)]
    [DataRow(VersionBData.DataType.Int8, 0xFFu, -1)]
    [DataRow(VersionBData.DataType.Int8, 0xFFFFFFFFu, -1)]
    [DataRow(VersionBData.DataType.Int8, 0u, 0)]
    [DataRow(VersionBData.DataType.Int8, 0x7Fu, 127)]
    [DataRow(VersionBData.DataType.Int16, 0x8000u, -32768)]
    [DataRow(VersionBData.DataType.Int16, 0xFFFF8000u, -32768)]
    [DataRow(VersionBData.DataType.Int16, 0xFFF8u, -8)]
    [DataRow(VersionBData.DataType.Int16, 0xFFFFFFF8u, -8)]
    [DataRow(VersionBData.DataType.Int16, 0xFFFFu, -1)]
    [DataRow(VersionBData.DataType.Int16, 0xFFFFFFFFu, -1)]
    [DataRow(VersionBData.DataType.Int16, 0u, 0)]
    [DataRow(VersionBData.DataType.Int16, 0x7FFFu, 32767)]
    public void TestDecodeInt8AndInt16(VersionBData.DataType dataType, uint wireValue, int expected)
    {
        var protoDataType = (uint)dataType;
        object expectedValue = dataType == VersionBData.DataType.Int8 ? (object)(sbyte)expected : (short)expected;

        var metric = VersionBMain.PayloadConverter.ConvertVersionBMetric(
            new VersionBProtoBufPayload.Metric { DataType = protoDataType, IntValue = wireValue });
        var dataSetValue = VersionBMain.PayloadConverter.ConvertVersionBDataSetValue(
            new VersionBProtoBufPayload.DataSet.DataSetValue { IntValue = wireValue }, protoDataType);
        var parameter = VersionBMain.PayloadConverter.ConvertVersionBParameter(
            new VersionBProtoBufPayload.Template.Parameter { Name = "Test", DataType = protoDataType, IntValue = wireValue });
        var property = VersionBMain.PayloadConverter.ConvertVersionBPropertyValue(
            new VersionBProtoBufPayload.PropertyValue { DataType = protoDataType, IntValue = wireValue });

        Assert.AreEqual(expectedValue, metric.Value);
        Assert.AreEqual(expectedValue, dataSetValue.Value);
        Assert.AreEqual(expectedValue, parameter.Value);
        Assert.AreEqual(expectedValue, property.Value);
        Assert.AreEqual(unchecked((uint)expected), VersionBMain.PayloadConverter.ConvertVersionBMetric(metric).IntValue);
    }

    /// <summary>
    /// Tests rejecting integers outside both supported encodings.
    /// </summary>
    [TestMethod]
    [DataRow(VersionBData.DataType.Int8, 0x100u)]
    [DataRow(VersionBData.DataType.Int8, 0xFFFFFF7Fu)]
    [DataRow(VersionBData.DataType.Int16, 0x10000u)]
    [DataRow(VersionBData.DataType.Int16, 0xFFFF7FFFu)]
    public void TestRejectOutOfRangeInt8AndInt16(VersionBData.DataType dataType, uint wireValue)
    {
        var metric = new VersionBProtoBufPayload.Metric { DataType = (uint)dataType, IntValue = wireValue };

        Assert.ThrowsExactly<OverflowException>(() => VersionBMain.PayloadConverter.ConvertVersionBMetric(metric));
    }

    /// <summary>
    /// An invalid metric must not discard valid definitions from the same birth.
    /// </summary>
    [TestMethod]
    public void TestBirthRetainsDefinitionsAfterAnOutOfRangeMetric()
    {
        var payload = new VersionBProtoBufPayload
        {
            Seq = 1,
            Metrics =
            [
                new() { Name = "Invalid", DataType = (uint)VersionBData.DataType.UInt8, IntValue = 256 },
                new() { Name = "Temperature", DataType = (uint)VersionBData.DataType.Int16, IntValue = 21 }
            ]
        };
        var registry = new SparkplugBase<VersionBData.Metric>.KnownMetricStorage([]);

        var converted = VersionBMain.PayloadConverter.ConvertVersionBPayload(payload, SparkplugMessageType.DeviceBirth, registry);

        Assert.AreEqual(1UL, converted.Seq);
        Assert.AreEqual("Temperature", converted.Metrics.Single().Name);
        Assert.AreEqual((short)21, converted.Metrics.Single().Value);
    }

    /// <summary>
    /// Tests the Sparkplug payload converter for converting a version B payload from Proto.
    /// </summary>
    [TestMethod]
    public void TestConvertVersionBPayloadFromProto()
    {
        var timestamp = new DateTimeOffset(2019, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var dateTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var dateTime2 = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var dateTime3 = new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var dateTime4 = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var dateArray1 = new DateTimeOffset[] { dateTime, dateTime2, dateTime3, dateTime4 };
        var dateArray2 = new DateTime[] { dateTime.UtcDateTime, dateTime2.UtcDateTime, dateTime3.UtcDateTime, dateTime4.UtcDateTime };
        var dateArray3 = new ulong[]
        {
            (ulong)dateTime.ToUnixTimeMilliseconds(),
            (ulong)dateTime2.ToUnixTimeMilliseconds(),
            (ulong)dateTime3.ToUnixTimeMilliseconds(),
            (ulong)dateTime4.ToUnixTimeMilliseconds()
        };
        var dateArray4 = new long[]
        {
            dateTime.ToUnixTimeMilliseconds(),
            dateTime2.ToUnixTimeMilliseconds(),
            dateTime3.ToUnixTimeMilliseconds(),
            dateTime4.ToUnixTimeMilliseconds()
        };
        var bodyData = new byte[] { 1, 2, 3, 4 };
        var metrics = new List<VersionBProtoBufPayload.Metric>
        {
            new()
            {
                Name = "Test1",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 1,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int8,
                IntValue = 1
            },
            new()
            {
                Name = "Test2",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 2,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int16,
                IntValue = 2
            },
            new()
            {
                Name = "Test3",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 3,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int32,
                IntValue = 3
            },
            new()
            {
                Name = "Test4",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 4,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int64,
                LongValue = 4
            },
            new()
            {
                Name = "Test5",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 5,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.UInt8,
                IntValue = 5
            },
            new()
            {
                Name = "Test6",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 6,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.UInt16,
                IntValue = 6
            },
            new()
            {
                Name = "Test7",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 7,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.UInt32,
                IntValue = 7
            },
            new()
            {
                Name = "Test8",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 8,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.UInt64,
                LongValue = 8
            },
            new()
            {
                Name = "Test9",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 9,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Float,
                FloatValue = 9
            },
            new()
            {
                Name = "Test10",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 10,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Double,
                DoubleValue = 10
            },
            new()
            {
                Name = "Test11",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 11,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Boolean,
                BooleanValue = true
            },
            new()
            {
                Name = "Test12",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 12,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.String,
                StringValue = "12"
            },
            new()
            {
                Name = "Test13",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 13,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.DateTime,
                LongValue = 1546300800000 
            },
            new()
            {
                Name = "Test14",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 14,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.DateTime,
                LongValue = 1546300800000
            },
            new()
            {
                Name = "Test15",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 15,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.DateTime,
                LongValue = 1546300800000
            },
            new()
            {
                Name = "Test16",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 16,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Text,
                StringValue = "16"
            },
            new()
            {
                Name = "Test17",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 17,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Uuid,
                StringValue = "c609f36e-92f9-4103-92f0-bf9d95c18be9"
            },
            new()
            {
                Name = "Test18",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 18,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.DataSet,
                DataSetValue = new VersionBProtoBufPayload.DataSet
                {
                    Columns = ["Test1", "Test2"],
                    NumberOfColumns = 2,
                    Rows =
                    [
                        new VersionBProtoBufPayload.DataSet.Row
                        {
                            Elements =
                            [
                                new()
                                {
                                    IntValue = 1
                                },
                                new()
                                {
                                    FloatValue = 2
                                }
                            ]
                        }
                    ],
                    Types = [1, 9]
                }
            },
            new()
            {
                Name = "Test19",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 19,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Bytes,
                BytesValue = [1, 2, 3, 4]
            },
            new()
            {
                Name = "Test20",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 20,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                MetaData = new VersionBProtoBufPayload.MetaData
                {
                    ContentType = "application/json",
                    Description = "Test",
                    FileName = "Test.json",
                    FileType = "json",
                    IsMultiPart = true,
                    Md5 = "md5",
                    Seq = 1,
                    Size = 1
                },
                DataType = (uint?)VersionBData.DataType.File,
                BytesValue = [1, 2, 3, 4]
            },
            new()
            {
                Name = "Test21",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 21,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Template,
                TemplateValue = new VersionBProtoBufPayload.Template
                {
                    IsDefinition = true,
                    Version = "1.0",
                    TemplateRef = "TestRef1",
                    Parameters =
                    [
                        new()
                        {
                            Name = "Test1",
                            DataType = (uint?)VersionBData.DataType.Int8,
                            IntValue = 1
                        },
                        new()
                        {
                            DataType = (uint?)VersionBData.DataType.Float,
                            Name = "Test2",
                            FloatValue = 2
                        }
                    ],
                    Metrics =
                    [
                        new()
                        {
                            Name = "Test1",
                            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                            Alias = 1,
                            IsHistorical = true,
                            IsTransient = true,
                            IsNull = false,
                            DataType = (uint?)VersionBData.DataType.Int16,
                            IntValue = 1
                        },
                        new()
                        {
                            Name = "Test2",
                            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                            Alias = 2,
                            IsHistorical = true,
                            IsTransient = true,
                            IsNull = false,
                            DataType = (uint?)VersionBData.DataType.Double,
                            DoubleValue = 2
                        }
                    ]
                }
            },
            new()
            {
                Name = "Test22",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 22,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.String,
                StringValue = "Test22",
                PropertySetValue = new VersionBProtoBufPayload.PropertySet
                {
                    Keys = ["Test1", "Test2"],
                    Values =
                    [
                        new()
                        {
                            IsNull = false,
                            DataType = (uint?)VersionBData.DataType.Int8,
                            IntValue = 1
                        },
                        new()
                        {
                            IsNull = false,
                            DataType = (uint?)VersionBData.DataType.Int64,
                            LongValue = 2
                        }
                    ]
                }
            },
            // Todo: How to handle this?!
            //new()
            //{
            //    Name = "Test23",
            //    Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
            //    Alias = 23,
            //    IsHistorical = true,
            //    IsTransient = true,
            //    IsNull = false,
            //    DataType = (uint?)VersionBData.DataType.PropertySetList,
            //    PropertySetListValue = "c609f36e-92f9-4103-92f0-bf9d95c18be9"
            //},
            new()
            {
                Name = "Test24",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 24,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int8Array,
                BytesValue = [1, 2, 3, 4]
            },
            new()
            {
                Name = "Test25",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 25,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int16Array,
                BytesValue = [1, 0, 2, 0, 3, 0, 4, 0]
            },
            new()
            {
                Name = "Test26",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 26,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int32Array,
                BytesValue = [1, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 4, 0, 0, 0]
            },
            new()
            {
                Name = "Test27",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 27,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int64Array,
                BytesValue = [1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0]
            },
            new()
            {
                Name = "Test28",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 28,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.UInt8Array,
                BytesValue = [1, 2, 3, 4]
            },
            new()
            {
                Name = "Test29",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 29,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.UInt16Array,
                BytesValue = [1, 0, 2, 0, 3, 0, 4, 0]
            },
            new()
            {
                Name = "Test30",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 30,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.UInt32Array,
                BytesValue = [1, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 4, 0, 0, 0]
            },
            new()
            {
                Name = "Test31",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 31,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.UInt64Array,
                BytesValue = [1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0]
            },
            new()
            {
                Name = "Test32",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 32,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.FloatArray,
                BytesValue = [0x00, 0x00, 0x80, 0x3F, 0x00, 0x00, 0x00, 0x40, 0x00, 0x00, 0x40, 0x40, 0x00, 0x00, 0x80, 0x40]
            },
            new()
            {
                Name = "Test33",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 33,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.DoubleArray,
                BytesValue = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xf0, 0x3f,
                              0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x40,
                              0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x08, 0x40,
                              0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x40]
            },
            new()
            {
                Name = "Test34",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 34,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.BooleanArray,
                BytesValue = [0x04, 0x00, 0x00, 0x00, 0xa0]
            },
            new()
            {
                Name = "Test35",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 35,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.StringArray,
                BytesValue = [0x31, 0x00, 0x32, 0x00, 0x33, 0x00, 0x34, 0x00]
            },
            new()
            {
                Name = "Test36",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 36,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.DateTimeArray,
                BytesValue = [0x00, 0xE8, 0x66, 0x5E, 0x6F, 0x01, 0x00, 0x00,
                              0x00, 0x9C, 0xEF, 0x12, 0x7E, 0x01, 0x00, 0x00, 
                              0x00, 0xC8, 0xA0, 0x6A, 0x85, 0x01, 0x00, 0x00, 
                              0x00, 0xF4, 0x51, 0xC2, 0x8C, 0x01, 0x00, 0x00]
            },
            new()
            {
                Name = "Test37",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 37,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.DateTimeArray,
                BytesValue = [0x00, 0xE8, 0x66, 0x5E, 0x6F, 0x01, 0x00, 0x00,
                              0x00, 0x9C, 0xEF, 0x12, 0x7E, 0x01, 0x00, 0x00,
                              0x00, 0xC8, 0xA0, 0x6A, 0x85, 0x01, 0x00, 0x00,
                              0x00, 0xF4, 0x51, 0xC2, 0x8C, 0x01, 0x00, 0x00]
            },
            new()
            {
                Name = "Test38",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 38,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.DateTimeArray,
                BytesValue = [0x00, 0xE8, 0x66, 0x5E, 0x6F, 0x01, 0x00, 0x00,
                              0x00, 0x9C, 0xEF, 0x12, 0x7E, 0x01, 0x00, 0x00,
                              0x00, 0xC8, 0xA0, 0x6A, 0x85, 0x01, 0x00, 0x00,
                              0x00, 0xF4, 0x51, 0xC2, 0x8C, 0x01, 0x00, 0x00]
            },
            new()
            {
                Name = "Test39",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 39,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.DateTimeArray,
                BytesValue = [0x00, 0xE8, 0x66, 0x5E, 0x6F, 0x01, 0x00, 0x00,
                              0x00, 0x9C, 0xEF, 0x12, 0x7E, 0x01, 0x00, 0x00,
                              0x00, 0xC8, 0xA0, 0x6A, 0x85, 0x01, 0x00, 0x00,
                              0x00, 0xF4, 0x51, 0xC2, 0x8C, 0x01, 0x00, 0x00]
            }
        };
        var convertedMetrics = new List<VersionBData.Metric>
        {
            new("Test1", VersionBData.DataType.Int8, (sbyte)1, timestamp)
            {
                Alias = 1,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test2", VersionBData.DataType.Int16, (short)2, timestamp)
            {
                Alias = 2,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test3", VersionBData.DataType.Int32, (int)3, timestamp)
            {
                Alias = 3,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test4", VersionBData.DataType.Int64, (long)4, timestamp)
            {
                Alias = 4,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test5", VersionBData.DataType.UInt8, (byte)5, timestamp)
            {
                Alias = 5,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test6", VersionBData.DataType.UInt16, (ushort)6, timestamp)
            {
                Alias = 6,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test7", VersionBData.DataType.UInt32, (uint)7, timestamp)
            {
                Alias = 7,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test8", VersionBData.DataType.UInt64, (ulong)8, timestamp)
            {
                Alias = 8,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test9", VersionBData.DataType.Float, 9f, timestamp)
            {
                Alias = 9,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test10", VersionBData.DataType.Double, 10.0, timestamp)
            {
                Alias = 10,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test11", VersionBData.DataType.Boolean, true, timestamp)
            {
                Alias = 11,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test12", VersionBData.DataType.String, "12", timestamp)
            {
                Alias = 12,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test13", VersionBData.DataType.DateTime, timestamp.UtcDateTime, timestamp)
            {
                Alias = 13,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test14", VersionBData.DataType.DateTime, (ulong)timestamp.ToUnixTimeMilliseconds(), timestamp)
            {
                Alias = 14,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test15", VersionBData.DataType.DateTime, timestamp.ToUnixTimeMilliseconds(), timestamp)
            {
                Alias = 15,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test16", VersionBData.DataType.Text, "16", timestamp)
            {
                Alias = 16,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test17", VersionBData.DataType.Uuid, "c609f36e-92f9-4103-92f0-bf9d95c18be9", timestamp)
            {
                Alias = 17,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test18", VersionBData.DataType.DataSet, new VersionBData.DataSet
                {
                    Columns = ["Test1", "Test2"],
                    NumberOfColumns = 2,
                    Rows =
                    [
                        new VersionBData.Row
                        {
                            Elements =
                            [
                                new(VersionBData.DataType.Int8, 1)
                                {
                                },
                                new(VersionBData.DataType.Float, 2.0f)
                                {
                                }
                            ]
                        }
                    ],
                    Types = [1, 9]
                }, timestamp)
            {
                Alias = 18,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test19", VersionBData.DataType.Bytes, new byte[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 19,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test20", VersionBData.DataType.File, new byte[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 20,
                IsHistorical = true,
                IsTransient = true,
                MetaData = new VersionBData.MetaData
                {
                    ContentType = "application/json",
                    Description = "Test",
                    FileName = "Test.json",
                    FileType = "json",
                    IsMultiPart = true,
                    Md5 = "md5",
                    Seq = 1,
                    Size = 1
                }
            },
            new("Test21", VersionBData.DataType.Template,
                new VersionBData.Template
                {
                    IsDefinition = true,
                    Version = "1.0",
                    TemplateRef = "TestRef1",
                    Parameters =
                    [
                        new("Test1", VersionBData.DataType.Int8, 1)
                        {
                        },
                        new("Test2", VersionBData.DataType.Float, 2.0f)
                        {
                        }
                    ],
                    Metrics =
                    [
                        new("Test1", VersionBData.DataType.Int16, 1, timestamp)
                        {
                            Alias = 1,
                            IsHistorical = true,
                            IsTransient = true
                        },
                        new("Test2", VersionBData.DataType.Double, 2.0, timestamp)
                        {
                            Alias = 2,
                            IsHistorical = true,
                            IsTransient = true
                        }
                    ]
                }, timestamp)
            {
                Alias = 21,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test22", VersionBData.DataType.String, "Test22",timestamp)
            { 
                Properties = new VersionBData.PropertySet
                {
                    Keys = ["Test1", "Test2"],
                    Values =
                    [
                        new(VersionBData.DataType.Int8, 1)
                        {
                        },
                        new(VersionBData.DataType.Int64, (long)2)
                        {
                        }
                    ]
                },
                Alias = 22,
                IsHistorical = true,
                IsTransient = true
            },
            // Todo: How to handle this?!
            //new()
            //{
            //    Name = "Test23",
            //    Timestamp = (ulong)dateTime2.ToUnixTimeMilliseconds(),
            //    Alias = 23,
            //    IsHistorical = true,
            //    IsTransient = true,
            //    IsNull = false,
            //    DataType = VersionBData.DataType.PropertySetList,
            //    PropertySetListValue = "c609f36e-92f9-4103-92f0-bf9d95c18be9"
            //},
            new("Test24", VersionBData.DataType.Int8Array, new sbyte[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 24,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test25", VersionBData.DataType.Int16Array, new short[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 25,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test26", VersionBData.DataType.Int32Array, new int[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 26,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test27", VersionBData.DataType.Int64Array, new long[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 27,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test28", VersionBData.DataType.UInt8Array, new byte[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 28,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test29", VersionBData.DataType.UInt16Array, new ushort[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 29,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test30", VersionBData.DataType.UInt32Array, new uint[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 30,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test31", VersionBData.DataType.UInt64Array, new ulong[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 31,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test32", VersionBData.DataType.FloatArray, new float[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 32,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test33", VersionBData.DataType.DoubleArray, new double[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 33,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test34", VersionBData.DataType.BooleanArray, new bool[] { true, false, true, false }, timestamp)
            {
                Alias = 34,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test35", VersionBData.DataType.StringArray, new string[] { "1", "2", "3", "4" }, timestamp)
            {
                Alias = 35,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test36", VersionBData.DataType.DateTimeArray, dateArray1, timestamp)
            {
                Alias = 36,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test37", VersionBData.DataType.DateTimeArray, dateArray2, timestamp)
            {
                Alias = 37,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test38", VersionBData.DataType.DateTimeArray, dateArray3, timestamp)
            {
                Alias = 38,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test39", VersionBData.DataType.DateTimeArray, dateArray4, timestamp)
            {
                Alias = 39,
                IsHistorical = true,
                IsTransient = true
            }
        };
        var oldPayload = new VersionBProtoBufPayload
        {
            Body = bodyData,
            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
            Seq = 1,
            Uuid = "477a41e5-f0ba-4b98-9522-95d44861d993",
            Metrics = metrics
        };
        var payload = VersionBMain.PayloadConverter.ConvertVersionBPayload(oldPayload);
        Assert.IsNotNull(payload);
        CollectionAssert.AreEqual(bodyData, payload.Body);
        Assert.AreEqual((ulong)timestamp.ToUnixTimeMilliseconds(), payload.Timestamp);
        Assert.AreEqual((ulong)1, payload.Seq);
        Assert.AreEqual("477a41e5-f0ba-4b98-9522-95d44861d993", payload.Uuid);
        Assert.AreEqual(convertedMetrics.Count, payload.Metrics.Count);

        var count = 0;

        foreach (var metric in payload.Metrics)
        {
            EqualityHelper.MetricEquals(convertedMetrics[count++], metric);
        }
    }

    /// <summary>
    /// Tests that a metric known only by its alias is written without a name, as data and command messages require.
    /// </summary>
    [TestMethod]
    public void TestAliasOnlyMetricIsWrittenWithoutName()
    {
        var payload = new VersionBData.Payload
        {
            Metrics =
            [
                new(VersionBData.DataType.Int32, 5) { Alias = 3 },
                new("Named", VersionBData.DataType.Int32, 6) { Alias = 4 }
            ]
        };

        var protoPayload = VersionBMain.PayloadConverter.ConvertVersionBPayload(payload);
        var decoded = PayloadHelper.Deserialize<VersionBProtoBufPayload>(PayloadHelper.Serialize(protoPayload)!);

        Assert.IsNull(protoPayload.Metrics[0].Name);
        Assert.IsNull(decoded!.Metrics[0].Name);
        Assert.AreEqual(3UL, decoded.Metrics[0].Alias);
        Assert.AreEqual("Named", decoded.Metrics[1].Name);
        Assert.AreEqual(4UL, decoded.Metrics[1].Alias);
    }

    /// <summary>
    /// Tests that a blank name next to an alias is left out, as the known metric storage treats such a metric as alias only.
    /// </summary>
    /// <param name="name">The blank metric name.</param>
    [TestMethod]
    [DataRow("")]
    [DataRow(" ")]
    [DataRow("\t")]
    public void TestAliasOnlyMetricWithBlankNameIsWrittenWithoutName(string name)
    {
        var metric = new VersionBData.Metric(name, VersionBData.DataType.Int32, 5) { Alias = 3 };

        var protoMetric = VersionBMain.PayloadConverter.ConvertVersionBMetric(metric);

        Assert.IsNull(protoMetric.Name);
        Assert.AreEqual(3UL, protoMetric.Alias);
    }

    /// <summary>
    /// Tests the Sparkplug payload converter for converting a version B payload to Proto.
    /// </summary>
    [TestMethod]
    public void TestConvertVersionBPayloadToProto()
    {
        var timestamp = new DateTimeOffset(2019, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var dateTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var dateTime2 = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var dateTime3 = new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var dateTime4 = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var bodyData = new byte[] { 1, 2, 3, 4 };
        var dateArray1 = new DateTimeOffset[] { dateTime, dateTime2, dateTime3, dateTime4 };
        var dateArray2 = new DateTime[] { dateTime.UtcDateTime, dateTime2.UtcDateTime, dateTime3.UtcDateTime, dateTime4.UtcDateTime };
        var dateArray3 = new ulong[]
        {
            (ulong)dateTime.ToUnixTimeMilliseconds(),
            (ulong)dateTime2.ToUnixTimeMilliseconds(),
            (ulong)dateTime3.ToUnixTimeMilliseconds(),
            (ulong)dateTime4.ToUnixTimeMilliseconds()
        };
        var dateArray4 = new long[]
        {
            dateTime.ToUnixTimeMilliseconds(),
            dateTime2.ToUnixTimeMilliseconds(),
            dateTime3.ToUnixTimeMilliseconds(),
            dateTime4.ToUnixTimeMilliseconds()
        };

        var metrics = new List<VersionBData.Metric>
        {
            new("Test1", VersionBData.DataType.Int8, (sbyte)1, timestamp)
            {
                Alias = 1,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test2", VersionBData.DataType.Int16, (short)2, timestamp)
            {
                Alias = 2,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test3", VersionBData.DataType.Int32, 3, timestamp)
            {
                Alias = 3,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test4", VersionBData.DataType.Int64, (long)4, timestamp)
            {
                Alias = 4,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test5", VersionBData.DataType.UInt8, (byte)5, timestamp)
            {
                Alias = 5,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test6", VersionBData.DataType.UInt16, (ushort)6, timestamp)
            {
                Alias = 6,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test7", VersionBData.DataType.UInt32, (uint)7, timestamp)
            {
                Alias = 7,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test8", VersionBData.DataType.UInt64, (ulong)8, timestamp)
            {
                Alias = 8,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test9", VersionBData.DataType.Float, 9.0f, timestamp)
            {
                Alias = 9,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test10", VersionBData.DataType.Double, 10.0, timestamp)
            {
                Alias = 10,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test11", VersionBData.DataType.Boolean, true, timestamp)
            {
                Alias = 11,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test12", VersionBData.DataType.String, "12", timestamp)
            {
                Alias = 12,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test13", VersionBData.DataType.DateTime, timestamp.UtcDateTime, timestamp)
            {
                Alias = 13,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test14", VersionBData.DataType.DateTime, (ulong)timestamp.ToUnixTimeMilliseconds(), timestamp)
            {
                Alias = 14,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test15", VersionBData.DataType.DateTime, timestamp.ToUnixTimeMilliseconds(), timestamp)
            {
                Alias = 15,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test16", VersionBData.DataType.Text, "16", timestamp)
            {
                Alias = 16,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test17", VersionBData.DataType.Uuid, "c609f36e-92f9-4103-92f0-bf9d95c18be9", timestamp)
            {
                Alias = 17,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test18", VersionBData.DataType.DataSet, new VersionBData.DataSet
                {
                    Columns = ["Test1", "Test2"],
                    NumberOfColumns = 2,
                    Rows =
                    [
                        new VersionBData.Row
                        {
                            Elements =
                            [
                                new(VersionBData.DataType.Int16, 1)
                                {
                                },
                                new(VersionBData.DataType.Float, 2.0f)
                                {
                                }
                            ]
                        }
                    ],
                    Types = [1, 9]
                }, timestamp)
            {
                Alias = 18,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test19", VersionBData.DataType.Bytes, new byte[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 19,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test20", VersionBData.DataType.File, new byte[] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 20,
                IsHistorical = true,
                IsTransient = true,
                MetaData = new VersionBData.MetaData
                {
                    ContentType = "application/json",
                    Description = "Test",
                    FileName = "Test.json",
                    FileType = "json",
                    IsMultiPart = true,
                    Md5 = "md5",
                    Seq = 1,
                    Size = 1
                }
            },
            new("Test21", VersionBData.DataType.Template, new VersionBData.Template
                {
                    IsDefinition = true,
                    Version = "1.0",
                    Parameters =
                    [
                        new("Test1", VersionBData.DataType.Int8, (sbyte)1)
                        {
                        },
                        new("Test2", VersionBData.DataType.Float, 2.0f)
                        {
                        }
                    ],
                    Metrics =
                    [
                        new("Test1", VersionBData.DataType.Int16, (short)1)
                        {
                            Alias = 1,
                            IsHistorical = true,
                            IsTransient = true,
                            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds()
                        },
                        new("Test2", VersionBData.DataType.Double, 2.0)
                        {
                            Alias = 2,
                            IsHistorical = true,
                            IsTransient = true,
                            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds()
                        }
                    ]
                }, timestamp)
            {
                Alias = 21,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test22", VersionBData.DataType.String,"Test22",timestamp)
            { 
                Properties = new VersionBData.PropertySet
                {
                    Keys = ["Test1", "Test2"],
                    Values =
                    [
                        new(VersionBData.DataType.Int8, (sbyte)1)
                        {
                        },
                        new(VersionBData.DataType.Int64, (long)2)
                        {
                        }
                    ]
                },
                Alias = 22,
                IsHistorical = true,
                IsTransient = true
            },
            // Todo: How to handle this?!
            //new()
            //{
            //    Name = "Test23",
            //    Timestamp = (ulong)dateTime2.ToUnixTimeMilliseconds(),
            //    Alias = 23,
            //    IsHistorical = true,
            //    IsTransient = true,
            //    IsNull = false,
            //    DataType = VersionBData.DataType.PropertySetList,
            //    PropertySetListValue = "c609f36e-92f9-4103-92f0-bf9d95c18be9"
            //},
            new("Test24", VersionBData.DataType.Int8Array, new sbyte [] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 24,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test25", VersionBData.DataType.Int16Array, new short [] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 25,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test26", VersionBData.DataType.Int32Array, new int [] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 26,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test27", VersionBData.DataType.Int64Array, new long [] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 27,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test28", VersionBData.DataType.UInt8Array, new byte [] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 28,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test29", VersionBData.DataType.UInt16Array, new ushort [] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 29,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test30", VersionBData.DataType.UInt32Array, new uint [] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 30,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test31", VersionBData.DataType.UInt64Array, new ulong [] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 31,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test32", VersionBData.DataType.FloatArray, new float [] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 32,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test33", VersionBData.DataType.DoubleArray, new double [] { 1, 2, 3, 4 }, timestamp)
            {
                Alias = 33,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test34", VersionBData.DataType.BooleanArray, new bool [] { true, false, true, false }, timestamp)
            {
                Alias = 34,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test35", VersionBData.DataType.StringArray, new string [] { "1", "2", "3", "4" }, timestamp)
            {
                Alias = 35,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test36", VersionBData.DataType.DateTimeArray, dateArray1, timestamp)
            {
                Alias = 36,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test37", VersionBData.DataType.DateTimeArray, dateArray2, timestamp)
            {
                Alias = 37,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test38", VersionBData.DataType.DateTimeArray, dateArray3, timestamp)
            {
                Alias = 38,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test39", VersionBData.DataType.DateTimeArray, dateArray4, timestamp)
            {
                Alias = 39,
                IsHistorical = true,
                IsTransient = true
            }
        };
        var convertedMetrics = new List<VersionBProtoBufPayload.Metric>
        {
            new()
            {
                Name = "Test1",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 1,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int8,
                IntValue = 1
            },
            new()
            {
                Name = "Test2",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 2,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int16,
                IntValue = 2
            },
            new()
            {
                Name = "Test3",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 3,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int32,
                IntValue = 3
            },
            new()
            {
                Name = "Test4",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 4,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int64,
                LongValue = 4
            },
            new()
            {
                Name = "Test5",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 5,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.UInt8,
                IntValue = 5
            },
            new()
            {
                Name = "Test6",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 6,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.UInt16,
                IntValue = 6
            },
            new()
            {
                Name = "Test7",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 7,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.UInt32,
                IntValue = 7
            },
            new()
            {
                Name = "Test8",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 8,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.UInt64,
                LongValue = 8
            },
            new()
            {
                Name = "Test9",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 9,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Float,
                FloatValue = 9
            },
            new()
            {
                Name = "Test10",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 10,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Double,
                DoubleValue = 10
            },
            new()
            {
                Name = "Test11",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 11,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Boolean,
                BooleanValue = true
            },
            new()
            {
                Name = "Test12",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 12,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.String,
                StringValue = "12"
            },
            new()
            {
                Name = "Test13",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 13,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.DateTime,
                LongValue = (ulong)timestamp.ToUnixTimeMilliseconds()
            },
            new()
            {
                Name = "Test14",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 14,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.DateTime,
                LongValue = (ulong)timestamp.ToUnixTimeMilliseconds()
            },
            new()
            {
                Name = "Test15",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 15,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.DateTime,
                LongValue = (ulong)timestamp.ToUnixTimeMilliseconds()
            },
            new()
            {
                Name = "Test16",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 16,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Text,
                StringValue = "16"
            },
            new()
            {
                Name = "Test17",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 17,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Uuid,
                StringValue = "c609f36e-92f9-4103-92f0-bf9d95c18be9"
            },
            new()
            {
                Name = "Test18",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 18,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.DataSet,
                DataSetValue = new VersionBProtoBufPayload.DataSet
                {
                    Columns = ["Test1", "Test2"],
                    NumberOfColumns = 2,
                    Rows =
                    [
                        new VersionBProtoBufPayload.DataSet.Row
                        {
                            Elements =
                            [
                                new()
                                {
                                    IntValue = 1
                                },
                                new()
                                {
                                    FloatValue = 2
                                }
                            ]
                        }
                    ],
                    Types = [1, 9]
                }
            },
            new()
            {
                Name = "Test19",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 19,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Bytes,
                BytesValue = [1, 2, 3, 4]
            },
            new()
            {
                Name = "Test20",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 20,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                MetaData = new VersionBProtoBufPayload.MetaData
                {
                    ContentType = "application/json",
                    Description = "Test",
                    FileName = "Test.json",
                    FileType = "json",
                    IsMultiPart = true,
                    Md5 = "md5",
                    Seq = 1,
                    Size = 1
                },
                DataType = (uint?)VersionBProtoBuf.DataType.File,
                BytesValue = [1, 2, 3, 4]
            },
            new()
            {
                Name = "Test21",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 21,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Template,
                TemplateValue = new VersionBProtoBufPayload.Template
                {
                    IsDefinition = true,
                    Version = "1.0",
                    Parameters =
                    [
                        new()
                        {
                            Name = "Test1",
                            DataType = (uint?)VersionBProtoBuf.DataType.Int8,
                            IntValue = 1,
                        },
                        new()
                        {
                            DataType = (uint?)VersionBProtoBuf.DataType.Float,
                            Name = "Test2",
                            FloatValue = 2
                        }
                    ],
                    Metrics =
                    [
                        new()
                        {
                            Name = "Test1",
                            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                            Alias = 1,
                            IsHistorical = true,
                            IsTransient = true,
                            IsNull = false,
                            DataType = (uint?)VersionBProtoBuf.DataType.Int16,
                            IntValue = 1
                        },
                        new()
                        {
                            Name = "Test2",
                            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                            Alias = 2,
                            IsHistorical = true,
                            IsTransient = true,
                            IsNull = false,
                            DataType = (uint?)VersionBProtoBuf.DataType.Double,
                            DoubleValue = 2
                        }
                    ]
                }
            },
            new()
            {
                Name = "Test22",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 22,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.String,
                PropertySetValue = new VersionBProtoBufPayload.PropertySet
                {
                    Keys = ["Test1", "Test2"],
                    Values =
                    [
                        new()
                        {
                            IsNull = false,
                            DataType = (uint?)VersionBProtoBuf.DataType.Int8,
                            IntValue = 1
                        },
                        new()
                        {
                            IsNull = false,
                            DataType = (uint?)VersionBProtoBuf.DataType.Int64,
                            LongValue = 2
                        }
                    ]
                },
                StringValue = "Test22"
            },
            // Todo: How to handle this?!
            //new()
            //{
            //    Name = "Test23",
            //    Timestamp = (ulong)dateTime2.ToUnixTimeMilliseconds(),
            //    Alias = 23,
            //    IsHistorical = true,
            //    IsTransient = true,
            //    IsNull = false,
            //    DataType = (uint?)VersionBProtoBuf.DataType.PropertySetList,
            //    PropertySetListValue = "c609f36e-92f9-4103-92f0-bf9d95c18be9"
            //},
            new()
            {
                Name = "Test24",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 24,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int8Array,
                BytesValue = [ 1, 2, 3, 4 ]
            },
            new()
            {
                Name = "Test25",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 25,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int16Array,
                BytesValue = [1, 0, 2, 0, 3, 0, 4, 0]
            },
            new()
            {
                Name = "Test26",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 26,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int32Array,
                BytesValue = [1, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 4, 0, 0, 0]
            },
            new()
            {
                Name = "Test27",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 27,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int64Array,
                BytesValue = [1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0]
            },
            new()
            {
                Name = "Test28",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 28,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.UInt8Array,
                BytesValue = [1, 2, 3, 4]
            },
            new()
            {
                Name = "Test29",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 29,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.UInt16Array,
                BytesValue = [1, 0, 2, 0, 3, 0, 4, 0]
            },
            new()
            {
                Name = "Test30",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 30,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.UInt32Array,
                BytesValue = [1, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0, 4, 0, 0, 0]
            },
            new()
            {
                Name = "Test31",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 31,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.UInt64Array,
                BytesValue = [1, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0]
            },
            new()
            {
                Name = "Test32",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 32,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.FloatArray,
                BytesValue = [0x00, 0x00, 0x80, 0x3F, 0x00, 0x00, 0x00, 0x40, 0x00, 0x00, 0x40, 0x40, 0x00, 0x00, 0x80, 0x40]
            },
            new()
            {
                Name = "Test33",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 33,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.DoubleArray,
                BytesValue = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xf0, 0x3f,
                              0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x40,
                              0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x08, 0x40,
                              0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x10, 0x40]
            },
            new()
            {
                Name = "Test34",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 34,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.BooleanArray,
                BytesValue = [0x04, 0x00, 0x00, 0x00, 0xa0]
            },
            new()
            {
                Name = "Test35",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 35,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.StringArray,
                BytesValue = [0x31, 0x00, 0x32, 0x00, 0x33, 0x00, 0x34, 0x00]
            },
            new()
            {
                Name = "Test36",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 36,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.DateTimeArray,
                BytesValue = [0x00, 0xE8, 0x66, 0x5E, 0x6F, 0x01, 0x00, 0x00,
                              0x00, 0x9C, 0xEF, 0x12, 0x7E, 0x01, 0x00, 0x00, 
                              0x00, 0xC8, 0xA0, 0x6A, 0x85, 0x01, 0x00, 0x00, 
                              0x00, 0xF4, 0x51, 0xC2, 0x8C, 0x01, 0x00, 0x00]
            },
            new()
            {
                Name = "Test37",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 37,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.DateTimeArray,
                BytesValue = [0x00, 0xE8, 0x66, 0x5E, 0x6F, 0x01, 0x00, 0x00,
                              0x00, 0x9C, 0xEF, 0x12, 0x7E, 0x01, 0x00, 0x00,
                              0x00, 0xC8, 0xA0, 0x6A, 0x85, 0x01, 0x00, 0x00,
                              0x00, 0xF4, 0x51, 0xC2, 0x8C, 0x01, 0x00, 0x00]
            },
            new()
            {
                Name = "Test38",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 38,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.DateTimeArray,
                BytesValue = [0x00, 0xE8, 0x66, 0x5E, 0x6F, 0x01, 0x00, 0x00,
                              0x00, 0x9C, 0xEF, 0x12, 0x7E, 0x01, 0x00, 0x00,
                              0x00, 0xC8, 0xA0, 0x6A, 0x85, 0x01, 0x00, 0x00,
                              0x00, 0xF4, 0x51, 0xC2, 0x8C, 0x01, 0x00, 0x00]
            },
            new()
            {
                Name = "Test39",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 39,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.DateTimeArray,
                BytesValue = [0x00, 0xE8, 0x66, 0x5E, 0x6F, 0x01, 0x00, 0x00,
                              0x00, 0x9C, 0xEF, 0x12, 0x7E, 0x01, 0x00, 0x00,
                              0x00, 0xC8, 0xA0, 0x6A, 0x85, 0x01, 0x00, 0x00,
                              0x00, 0xF4, 0x51, 0xC2, 0x8C, 0x01, 0x00, 0x00]
            }
        };
        var oldPayload = new VersionBData.Payload
        {
            Body = bodyData,
            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
            Seq = 1,
            Uuid = "477a41e5-f0ba-4b98-9522-95d44861d993",
            Metrics = metrics
        };
        var payload = VersionBMain.PayloadConverter.ConvertVersionBPayload(oldPayload);
        Assert.IsNotNull(payload);
        CollectionAssert.AreEqual(bodyData, payload.Body);
        Assert.AreEqual((ulong)timestamp.ToUnixTimeMilliseconds(), payload.Timestamp);
        Assert.AreEqual((ulong)1, payload.Seq);
        Assert.AreEqual("477a41e5-f0ba-4b98-9522-95d44861d993", payload.Uuid);
        Assert.AreEqual(convertedMetrics.Count, payload.Metrics.Count);

        var count = 0;

        foreach (var metric in payload.Metrics)
        {
            EqualityHelper.MetricEquals(convertedMetrics[count++], metric);
        }
    }

    /// <summary>
    /// Tests the conversion of a VersionB payload to a ProtoBuf payload and vice versa with a property set metric.
    /// </summary>
    [TestMethod]
    public void TestPropertySetConversion()
    {
        var timestamp = new DateTimeOffset(2019, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var bodyData = new byte[] { 1, 2, 3, 4 };
        var metrics = new List<VersionBData.Metric>
        {
            new("Test22", VersionBData.DataType.String,"Test22", timestamp)
            {
                Properties =  new VersionBData.PropertySet
                {
                    Keys = ["Test1", "Test2"],
                    Values =
                    [
                        new(VersionBData.DataType.Int8, (sbyte)1)
                        {
                        },
                        new(VersionBData.DataType.Int64, (long)2)
                        {
                        }
                    ]
                },
                Alias = 22,
                IsHistorical = true,
                IsTransient = true
            }
        };

        var oldPayload = new VersionBData.Payload
        {
            Body = bodyData,
            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
            Seq = 1,
            Uuid = "477a41e5-f0ba-4b98-9522-95d44861d993",
            Metrics = metrics
        };
        var payload = VersionBMain.PayloadConverter.ConvertVersionBPayload(oldPayload);
        Assert.IsNotNull(payload);
        CollectionAssert.AreEqual(bodyData, payload.Body);
        Assert.AreEqual((ulong)timestamp.ToUnixTimeMilliseconds(), payload.Timestamp);
        Assert.AreEqual((ulong)1, payload.Seq);
        Assert.AreEqual("477a41e5-f0ba-4b98-9522-95d44861d993", payload.Uuid);
        Assert.AreEqual(1, payload.Metrics.Count);

        var againConvertedPayload = VersionBMain.PayloadConverter.ConvertVersionBPayload(payload);
        Assert.IsNotNull(againConvertedPayload);
        CollectionAssert.AreEqual(bodyData, againConvertedPayload.Body);
        Assert.AreEqual((ulong)timestamp.ToUnixTimeMilliseconds(), againConvertedPayload.Timestamp);
        Assert.AreEqual((ulong)1, againConvertedPayload.Seq);
        Assert.AreEqual("477a41e5-f0ba-4b98-9522-95d44861d993", againConvertedPayload.Uuid);
        Assert.AreEqual(1, againConvertedPayload.Metrics.Count);

        EqualityHelper.MetricEquals(metrics[0], againConvertedPayload.Metrics[0]);
    }

    /// <summary>
    /// Tests the Sparkplug payload converter for converting a version B payload from Proto (with negative values).
    /// </summary>
    [TestMethod]
    public void TestConvertVersionBPayloadFromProtoWithNegativeValues()
    {
        var value1 = -1;
        var value2 = -2;
        var value3 = -3;
        var value4 = -4;
        var timestamp = new DateTimeOffset(2019, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var bodyData = new byte[] { 1, 2, 3, 4 };
        var metrics = new List<VersionBProtoBufPayload.Metric>
        {
            new()
            {
                Name = "Test1",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 2,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int8,
                IntValue = unchecked((uint)value1)
            },
            new()
            {
                Name = "Test2",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 3,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int16,
                IntValue = unchecked((uint)value2)
            },
            new()
            {
                Name = "Test3",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 4,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int32,
                IntValue = unchecked((uint)value3)
            },
            new()
            {
                Name = "Test4",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 5,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBData.DataType.Int64,
                LongValue = unchecked((ulong)value4)
            }
        };
        var convertedMetrics = new List<VersionBData.Metric>
        {
            new("Test1", VersionBData.DataType.Int8, (sbyte)value1, timestamp)
            {
                Alias = 2,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test2", VersionBData.DataType.Int16, (short)value2, timestamp)
            {
                Alias = 3,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test3", VersionBData.DataType.Int32, (int)value3, timestamp)
            {
                Alias = 4,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test4", VersionBData.DataType.Int64, (long)value4, timestamp)
            {
                Alias = 5,
                IsHistorical = true,
                IsTransient = true
            }
        };
        var oldPayload = new VersionBProtoBufPayload
        {
            Body = bodyData,
            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
            Seq = 1,
            Uuid = "477a41e5-f0ba-4b98-9522-95d44861d993",
            Metrics = metrics
        };
        var payload = VersionBMain.PayloadConverter.ConvertVersionBPayload(oldPayload);
        Assert.IsNotNull(payload);
        CollectionAssert.AreEqual(bodyData, payload.Body);
        Assert.AreEqual((ulong)timestamp.ToUnixTimeMilliseconds(), payload.Timestamp);
        Assert.AreEqual((ulong)1, payload.Seq);
        Assert.AreEqual("477a41e5-f0ba-4b98-9522-95d44861d993", payload.Uuid);
        Assert.AreEqual(convertedMetrics.Count, payload.Metrics.Count);

        var count = 0;

        foreach (var metric in payload.Metrics)
        {
            EqualityHelper.MetricEquals(convertedMetrics[count++], metric);
        }
    }

    /// <summary>
    /// Tests the Sparkplug payload converter for converting a version B payload to Proto (With negative values).
    /// </summary>
    [TestMethod]
    public void TestConvertVersionBPayloadToProtoWithNegativeValues()
    {
        var value1 = -1;
        var value2 = -2;
        var value3 = -3;
        var value4 = -4;
        var timestamp = new DateTimeOffset(2019, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var bodyData = new byte[] { 1, 2, 3, 4 };

        var metrics = new List<VersionBData.Metric>
        {
            new("Test1", VersionBData.DataType.Int8, (sbyte)value1, timestamp)
            {
                Alias = 1,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test2", VersionBData.DataType.Int16, (short)value2, timestamp)
            {
                Alias = 2,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test3", VersionBData.DataType.Int32, (int)value3, timestamp)
            {
                Alias = 3,
                IsHistorical = true,
                IsTransient = true
            },
            new("Test4", VersionBData.DataType.Int64, (long)value4, timestamp)
            {
                Alias = 4,
                IsHistorical = true,
                IsTransient = true
            }
        };
        var convertedMetrics = new List<VersionBProtoBufPayload.Metric>
        {
            new()
            {
                Name = "Test1",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 1,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int8,
                IntValue = unchecked((uint)value1)
            },
            new()
            {
                Name = "Test2",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 2,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int16,
                IntValue = unchecked((uint)value2)
            },
            new()
            {
                Name = "Test3",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 3,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int32,
                IntValue = unchecked((uint)value3)
            },
            new()
            {
                Name = "Test4",
                Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
                Alias = 4,
                IsHistorical = true,
                IsTransient = true,
                IsNull = false,
                DataType = (uint?)VersionBProtoBuf.DataType.Int64,
                LongValue = unchecked((ulong)value4)
            }
        };
        var oldPayload = new VersionBData.Payload
        {
            Body = bodyData,
            Timestamp = (ulong)timestamp.ToUnixTimeMilliseconds(),
            Seq = 1,
            Uuid = "477a41e5-f0ba-4b98-9522-95d44861d993",
            Metrics = metrics
        };
        var payload = VersionBMain.PayloadConverter.ConvertVersionBPayload(oldPayload);
        Assert.IsNotNull(payload);
        CollectionAssert.AreEqual(bodyData, payload.Body);
        Assert.AreEqual((ulong)timestamp.ToUnixTimeMilliseconds(), payload.Timestamp);
        Assert.AreEqual((ulong)1, payload.Seq);
        Assert.AreEqual("477a41e5-f0ba-4b98-9522-95d44861d993", payload.Uuid);
        Assert.AreEqual(convertedMetrics.Count, payload.Metrics.Count);

        var count = 0;

        foreach (var metric in payload.Metrics)
        {
            EqualityHelper.MetricEquals(convertedMetrics[count++], metric);
        }
    }
}
