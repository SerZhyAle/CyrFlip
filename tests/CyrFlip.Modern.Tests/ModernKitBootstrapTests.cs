using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using CyrFlip.Modern.Host;
using Xunit;

// Every WPF test shares one Application, one kit host (language, scale) and the theme statics, so two test
// classes running side by side change each other's window while it is measured (CYRFLP-0414).
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CyrFlip.Modern.Tests
{
    public sealed class ModernKitBootstrapTests
    {
        // The race exists only before the first call in a process, so this proves it when run alone
        // (--filter ModernKitBootstrapTests); inside the whole suite the kit is usually up already. The kit is
        // deliberately not reset: re-merging its dictionaries under earlier tests' windows throws across threads.
        [Fact]
        public void FirstCallsFromManyThreadsShareOneHost()
        {
            const int Threads = 8;
            var hosts = new ConcurrentBag<object>();
            var failures = new ConcurrentBag<Exception>();
            using var together = new Barrier(Threads);
            Thread[] threads = Enumerable.Range(0, Threads).Select(_ => new Thread(() =>
            {
                try
                {
                    together.SignalAndWait();
                    // No language: a switch from eight threads at once is nothing the product does.
                    hosts.Add(KitBootstrap.Ensure());
                }
                catch (Exception ex) { failures.Add(ex); }
            })).ToArray();
            foreach (Thread thread in threads)
            {
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
            }
            foreach (Thread thread in threads)
                Assert.True(thread.Join(30000), "a bootstrap thread did not finish");

            Assert.Empty(failures);
            Assert.Equal(Threads, hosts.Count);
            Assert.Single(hosts.Distinct());
        }
    }
}
