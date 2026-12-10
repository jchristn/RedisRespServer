namespace Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Test.Shared;
    using Touchstone.Cli;
    using Touchstone.Core;

    /// <summary>
    /// Console entry point that executes every shared Touchstone suite through the built-in
    /// tabular console runner. Returns a non-zero exit code when any test fails, making it
    /// suitable for CI pipelines.
    /// </summary>
    internal static class Program
    {

        #region Public-Methods

        /// <summary>
        /// Runs all shared test suites.
        /// </summary>
        /// <param name="args">Optional single argument: a path to which JSON results are written.</param>
        /// <returns>Zero when all tests pass; one when any test fails.</returns>
        /// <remarks>
        /// Set the environment variable <c>REDISRESP_TEST_SUITES</c> to a comma-separated list of suite ids to run only
        /// those suites.
        /// </remarks>
        private static async Task<int> Main(string[] args)
        {
            string resultsPath = args != null && args.Length > 0 ? args[0] : null;
            IReadOnlyList<TestSuiteDescriptor> suites = TestSuites.All;
            string filter = Environment.GetEnvironmentVariable("REDISRESP_TEST_SUITES");
            if (!String.IsNullOrWhiteSpace(filter))
            {
                HashSet<string> wanted = new HashSet<string>(filter.Split(',').Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
                suites = suites.Where(s => wanted.Contains(s.SuiteId)).ToList();
            }

            return await ConsoleRunner.RunAsync(suites, null, resultsPath, CancellationToken.None)
                .ConfigureAwait(false);
        }

        #endregion

    }
}
