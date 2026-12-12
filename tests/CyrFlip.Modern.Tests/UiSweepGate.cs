using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace CyrFlip.Modern.Tests
{
    /// <summary>Marks a WPF test method that creates real windows across languages or pages: gateable by CYRFLIP_SWEEP=full.</summary>
    [XunitTestCaseDiscoverer("CyrFlip.Modern.Tests.UiSweepFactDiscoverer", "CyrFlip.Modern.Tests")]
    public sealed class UiSweepFactAttribute : FactAttribute
    {
    }

    /// <summary>[Theory] twin of <see cref="UiSweepFactAttribute"/>: every row is skipped unless CYRFLIP_SWEEP=full.</summary>
    [XunitTestCaseDiscoverer("CyrFlip.Modern.Tests.UiSweepTheoryDiscoverer", "CyrFlip.Modern.Tests")]
    public sealed class UiSweepTheoryAttribute : TheoryAttribute
    {
    }

    internal sealed class UiSweepFactDiscoverer : FactDiscoverer
    {
        public UiSweepFactDiscoverer(IMessageSink diagnosticMessageSink) : base(diagnosticMessageSink) { }

        protected override IXunitTestCase CreateTestCase(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo factAttribute)
            => new UiSweepTestCase(DiagnosticMessageSink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod);
    }

    internal sealed class UiSweepTheoryDiscoverer : TheoryDiscoverer
    {
        public UiSweepTheoryDiscoverer(IMessageSink diagnosticMessageSink) : base(diagnosticMessageSink) { }

        protected override IEnumerable<IXunitTestCase> CreateTestCasesForDataRow(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo theoryAttribute, object[] dataRow)
            => new IXunitTestCase[] { new UiSweepTestCase(DiagnosticMessageSink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod, dataRow) };

        protected override IEnumerable<IXunitTestCase> CreateTestCasesForTheory(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo theoryAttribute)
            => new IXunitTestCase[] { new UiSweepTheoryTestCase(DiagnosticMessageSink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod) };
    }

    internal sealed class UiSweepTestCase : XunitTestCase
    {
        [Obsolete("Called by the deserializer", true)]
        public UiSweepTestCase() { }

        public UiSweepTestCase(IMessageSink diagnosticMessageSink, TestMethodDisplay defaultMethodDisplay, TestMethodDisplayOptions defaultMethodDisplayOptions, ITestMethod testMethod, object[]? testMethodArguments = null)
            : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod, testMethodArguments!) { }

        public override async Task<RunSummary> RunAsync(IMessageSink diagnosticMessageSink, IMessageBus messageBus, object[] constructorArguments, ExceptionAggregator aggregator, CancellationTokenSource cancellationTokenSource)
        {
            if (UiSweepGate.ShouldSkip(out string reason))
            {
                var test = new XunitTest(this, DisplayName);
                messageBus.QueueMessage(new TestSkipped(test, reason));
                messageBus.QueueMessage(new TestFinished(test, 0m, string.Empty));
                return new RunSummary { Total = 1, Skipped = 1 };
            }
            return await base.RunAsync(diagnosticMessageSink, messageBus, constructorArguments, aggregator, cancellationTokenSource);
        }
    }

    internal sealed class UiSweepTheoryTestCase : XunitTheoryTestCase
    {
        [Obsolete("Called by the deserializer", true)]
        public UiSweepTheoryTestCase() { }

        public UiSweepTheoryTestCase(IMessageSink diagnosticMessageSink, TestMethodDisplay defaultMethodDisplay, TestMethodDisplayOptions defaultMethodDisplayOptions, ITestMethod testMethod)
            : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod) { }

        public override async Task<RunSummary> RunAsync(IMessageSink diagnosticMessageSink, IMessageBus messageBus, object[] constructorArguments, ExceptionAggregator aggregator, CancellationTokenSource cancellationTokenSource)
        {
            if (UiSweepGate.ShouldSkip(out string reason))
            {
                var test = new XunitTest(this, DisplayName);
                messageBus.QueueMessage(new TestSkipped(test, reason));
                messageBus.QueueMessage(new TestFinished(test, 0m, string.Empty));
                return new RunSummary { Total = 1, Skipped = 1 };
            }
            return await base.RunAsync(diagnosticMessageSink, messageBus, constructorArguments, aggregator, cancellationTokenSource);
        }
    }

    internal static class UiSweepGate
    {
        public const string EnvVar = "CYRFLIP_SWEEP";

        public static bool ShouldSkip(out string reason)
        {
            string? mode = Environment.GetEnvironmentVariable(EnvVar)?.Trim().ToLowerInvariant();
            if (mode == "full")
            {
                reason = "";
                return false;
            }
            reason = "UI sweep skipped (builds real WPF windows across languages or pages): runs only when " + EnvVar + "=full is set by hand.";
            return true;
        }
    }
}
