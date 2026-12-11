namespace Test.Shared
{
    using System.Collections.Generic;
    using Redish.Server.Settings;
    using Test.Shared.Suites;
    using Touchstone.Core;

    /// <summary>
    /// Central registry of every Touchstone test suite for the RedisRespServer library and the
    /// Redish.Server platform. This is the single source of truth exercised by every runner
    /// (the console CLI, the xUnit adapter, and the NUnit adapter).
    /// </summary>
    public static class TestSuites
    {

        #region Public-Members

        /// <summary>
        /// Gets all test suites in a stable, deterministic order.
        /// </summary>
        /// <value>The complete list of suites.</value>
        public static IReadOnlyList<TestSuiteDescriptor> All
        {
            get
            {
                return new List<TestSuiteDescriptor>
                {
                    // Core RedisRespServer library - unit level
                    RedisValueSuite.Build(),
                    EnumSuite.Build(),
                    EventArgsSuite.Build(),
                    ClientInfoSuite.Build(),

                    // Core RedisRespServer library - listener and protocol (integration)
                    RespListenerLifecycleSuite.Build(),
                    Resp2ParsingSuite.Build(),
                    Resp3ParsingSuite.Build(),
                    RespNegativeSuite.Build(),
                    ClientConnectionSuite.Build(),
                    RespInterfaceSuite.Build(),
                    StressSuite.Build(),
                    RespTelemetrySuite.Build(),
                    ProxyProtocolSuite.Build(),
                    RespInlineProtocolSuite.Build(),
                    RespRequestFramingSuite.Build(),
                    RespTypedFramingSuite.Build(),
                    RespPipelineSuite.Build(),
                    RespConnectionApiSuite.Build(),
                    RespClientRegistrySuite.Build(),
                    RespTlsSuite.Build(),
                    RespReplyBufferSuite.Build(),
                    RespReplyWriterSuite.Build(),
                    RespReplyReaderSuite.Build(),
                    RespRequestViewSuite.Build(),
                    RespDetachSuite.Build(),
                    RespTryParseSuite.Build(),
                    RespWireSuite.Build(),

                    // Redish.Server platform - model types (unit)
                    StringValueSuite.Build(),
                    HashValueSuite.Build(),
                    ListValueSuite.Build(),
                    SetValueSuite.Build(),
                    SortedSetValueSuite.Build(),
                    JsonValueSuite.Build(),
                    StreamValueSuite.Build(),

                    // Redish.Server platform - storage engine (unit)
                    StorageSuite.Build(),

                    // Redish.Server platform - end-to-end command dispatch (integration)
                    ServerCommandSuite.Build(),
                    ServerCommandExtendedSuite.Build(),
                    ServerCommandSuite.Build(StorageModeEnum.Sqlite),
                    ServerCommandExtendedSuite.Build(StorageModeEnum.Sqlite),
                    RedishProtocolSuite.Build(),
                    RedishAuthSuite.Build(),
                    RedishAuthSettingsSuite.Build(),
                    RedishCommandTableSuite.Build(),
                    RedishDatabasesSuite.Build(),
                    RedishDatabasesSuite.Build(StorageModeEnum.Sqlite),
                    RedishAtomicitySuite.Build(),
                    RedishAtomicitySuite.Build(StorageModeEnum.Sqlite),
                    RedishScanSuite.Build(),
                    RedishScanSuite.Build(StorageModeEnum.Sqlite),
                    RedishSqliteSuite.Build(),
                    RedishAdminSuite.Build(),
                    RedishAdminSuite.Build(StorageModeEnum.Sqlite),
                    RedishBinarySuite.Build(),
                    RedishBinarySuite.Build(StorageModeEnum.Sqlite),

                    // Redish.Server platform - telemetry (metrics, spans, sweep job, Radiant host)
                    RedishTelemetrySuite.Build(),
                };
            }
        }

        #endregion


        #region Private-Members

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        #endregion


        #region Private-Methods

        #endregion

    }
}
