using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Microsoft.Xrm.Sdk;

namespace XrmRun.Host
{
    /// <summary>
    /// The run's own service instance (spec 6.4): opened for the run when the caller hands over none, and disposed once nothing of
    /// the run can use it any more.
    /// </summary>
    static class OwnServices
    {
        /// <summary>
        /// Tries each of <paramref name="ways"/> in order; returns the first service one gives, or null when none does. A way that
        /// throws is logged and the next one is tried; the one that works is logged with its label and how long it took to open.
        /// </summary>
        public static IOrganizationService Open(IReadOnlyList<OwnServiceWay> ways, Action<string> log)
        {
            foreach (var way in ways ?? new OwnServiceWay[0])
            {
                try
                {
                    var clock = Stopwatch.StartNew();
                    var service = way?.Open?.Invoke();
                    if (service == null) continue;
                    log("Own service: " + way.Label + ", opened in " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
                    return service;
                }
                catch (Exception failed) { log("XrmRun could not open a service of its own this way: " + failed.GetType().Name + ": " + failed.Message); }
            }
            return null;
        }

        /// <summary>
        /// Disposes <paramref name="service"/> now, or, while a script of the run survives a Force stop (spec 6.7), once the last
        /// one ended: until then its thread could still reach the wrapper over it.
        /// </summary>
        public static void DisposeOnceFree(IDisposable service, RunCancel cancel)
        {
            var disposed = 0;
            void Dispose()
            {
                if (Interlocked.Exchange(ref disposed, 1) != 0) return;
                try { service.Dispose(); }
                catch (Exception) { } // the run is over; a client that fails to close changes nothing for it
            }
            // Subscribed before the check: a script that ends between the two still disposes it, once.
            cancel.SurvivingScriptEnded += Dispose;
            if (!cancel.IsScriptSurviving) Dispose();
        }
    }
}
