#if MSIX
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Windows.Foundation;
using Windows.Services.Store;

namespace AIMeter
{
    /// <summary>
    /// Microsoft Store package only. Follows Microsoft's procedure for a packaged desktop app: on the user's request,
    /// from the UI thread and with the Store context tied to the app's window, ask which updates are available, then
    /// ask the Store to download and install them. The query is never run on its own in the background: it leaves the
    /// update paused in the Store's queue until something resumes it.
    /// Both calls answer on a WinRT thread; the caller returns to its own thread.
    /// </summary>
    internal static class StoreUpdates
    {
        /// <summary>How a desktop app tells a WinRT object which window owns the dialogs it may show.</summary>
        [ComImport, Guid("3E68D4BD-7135-4D10-8018-9FB6D9F33FA1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IInitializeWithWindow { void Initialize(IntPtr hwnd); }

        // What the last query found, kept for the install request that follows it.
        private static IReadOnlyList<StorePackageUpdate> found;

        private static StoreContext ContextFor(IntPtr owner)
        {
            var context = StoreContext.GetDefault();
            ((IInitializeWithWindow)(object)context).Initialize(owner);
            return context;
        }

        /// <summary>
        /// Ask the Store for this package's updates: true when one is available, false when there is none, null when
        /// the Store could not answer (offline, or a package that did not come from the Store).
        /// </summary>
        public static void Find(IntPtr owner, Action<bool?> done)
        {
            try
            {
                var query = ContextFor(owner).GetAppAndOptionalStorePackageUpdatesAsync();
                query.Completed = (operation, status) =>
                {
                    bool? available = null;
                    try
                    {
                        if (status == AsyncStatus.Completed)
                        {
                            found = operation.GetResults();
                            available = found != null && found.Count > 0;
                        }
                    }
                    catch (Exception ex) { Program.LogError("store-update", ex); }
                    done(available);
                };
            }
            catch (Exception ex) { Program.LogError("store-update", ex); done(null); }
        }

        /// <summary>
        /// Ask the Store to download and install what Find found; the Store shows its own confirmation and closes the
        /// app to install. True when installed, false when it failed, null when the user cancelled.
        /// </summary>
        public static void Install(IntPtr owner, Action<bool?> done)
        {
            if (found == null || found.Count == 0) { done(false); return; }
            try
            {
                var request = ContextFor(owner).RequestDownloadAndInstallStorePackageUpdatesAsync(found);
                request.Completed = (operation, status) =>
                {
                    bool? installed = false;
                    try
                    {
                        if (status == AsyncStatus.Completed)
                        {
                            var state = operation.GetResults().OverallState;
                            installed = state == StorePackageUpdateState.Completed ? true
                                : state == StorePackageUpdateState.Canceled ? (bool?)null : false;
                        }
                    }
                    catch (Exception ex) { Program.LogError("store-update", ex); }
                    done(installed);
                };
            }
            catch (Exception ex) { Program.LogError("store-update", ex); done(false); }
        }
    }
}
#endif
