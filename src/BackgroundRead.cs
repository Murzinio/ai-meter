using System;
using System.Threading;
using System.Threading.Tasks;

namespace AIMeter
{
    /// <summary>
    /// One service's slow read (a command-line tool, or a call that can hang) run off the collection thread, so that
    /// it never holds up the other cards. Collect starts it when a read is due and builds the card from Latest, which
    /// keeps the last reading until the new one is ready, and sets the card's Refreshing to Busy so that a refresh
    /// requested through MCP waits for the read. When the read ends the collector is woken to show it at once.
    ///
    /// The read function must build and return a new reading without touching state that Collect also uses: the
    /// reading is published whole when it returns, so Collect never sees half of one. At most one read runs at a time.
    /// A read that throws is logged and leaves Latest as it was.
    /// </summary>
    internal sealed class BackgroundRead<T> where T : class
    {
        private readonly string id;
        private volatile T latest;
        private int busy;   // 1 from Start until the reading is published, before ReadFinished is called.

        /// <param name="id">The provider's id, which names the read's errors in errors.log.</param>
        public BackgroundRead(string id) { this.id = id; }

        /// <summary>The newest reading, or null before the first read returns.</summary>
        public T Latest { get { return latest; } }

        /// <summary>True while a read is running; false again by the time ReadFinished is called.</summary>
        public bool Busy { get { return Volatile.Read(ref busy) == 1; } }

        /// <summary>
        /// Starts read on the thread pool and returns true, or returns false when the previous read is still running.
        /// When the read ends, successful or not, the probe's ReadFinished is called from the pool thread.
        /// </summary>
        public bool Start(Probe probe, Func<T> read)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return false;
            var finished = probe.ReadFinished;
            Task.Run(() =>
            {
                try { latest = read(); }
                catch (Exception ex) { Program.LogError("read-" + id, ex); }
                Volatile.Write(ref busy, 0);
                if (finished != null) finished();
            });
            return true;
        }
    }
}
