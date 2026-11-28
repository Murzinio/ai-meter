using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace AIMeter
{
    /// <summary>Microsoft Store package only: the steps of an update the user asked for in Settings.</summary>
    internal enum StoreUpdateState { Idle, Checking, UpToDate, Available, Installing, Failed, Unreachable }

    internal partial class Controller
    {
        // The first tick waits for the desktop to settle; later ticks only test whether a day has passed.
        private readonly DispatcherTimer updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        private bool updateRunning;

        /// <summary>Microsoft Store package only: where the update the user asked about stands.</summary>
        internal StoreUpdateState StoreUpdate { get; private set; }

        private void StartUpdateChecks()
        {
            updateTimer.Tick += (o, e) =>
            {
                updateTimer.Interval = TimeSpan.FromHours(1);
                CheckForUpdate();
                NotifyUpdate();
            };
            updateTimer.Start();
        }

        /// <summary>
        /// Check once a day, or after a Settings change that reset UpdateCheckedAt. The attempt is recorded before the
        /// request, so being offline or rate-limited never causes retries within the same day.
        /// The Microsoft Store package never checks by itself: the Store updates it, and is asked only on request.
        /// </summary>
        internal void CheckForUpdate()
        {
            if (Native.IsPackaged) return;
            if (updateRunning || !UpdateCheck.Enabled(Settings) || !UpdateCheck.Due(Settings.UpdateCheckedAt, DateTime.UtcNow)) return;
            Settings.UpdateCheckedAt = DateTime.UtcNow;
            Settings.Save();
            updateRunning = true;
            bool preReleases = Settings.UpdatePreReleases;
            ThreadPool.QueueUserWorkItem(state =>
            {
                var found = UpdateCheck.Find(preReleases, UpdateCheck.Download);
                ui.BeginInvoke(new Action(() => { updateRunning = false; ApplyUpdate(found); }));
            });
        }

        /// <summary>Microsoft Store package: ask the Store, on the user's request, whether an update is available.</summary>
        internal void CheckStoreUpdate(Window owner)
        {
#if MSIX
            if (StoreUpdate == StoreUpdateState.Checking || StoreUpdate == StoreUpdateState.Installing) return;
            SetStoreUpdate(StoreUpdateState.Checking);
            StoreUpdates.Find(new WindowInteropHelper(owner).Handle, available => ui.BeginInvoke(new Action(() =>
                SetStoreUpdate(available == null ? StoreUpdateState.Unreachable : available.Value ? StoreUpdateState.Available : StoreUpdateState.UpToDate))));
#endif
        }

        /// <summary>
        /// Microsoft Store package: have the Store download and install the update just found. The Store asks the user
        /// to confirm and closes the app to install; Windows starts it again (Native.RegisterRestartAfterUpdate).
        /// </summary>
        internal void InstallStoreUpdate(Window owner)
        {
#if MSIX
            if (StoreUpdate != StoreUpdateState.Available) return;
            SetStoreUpdate(StoreUpdateState.Installing);
            StoreUpdates.Install(new WindowInteropHelper(owner).Handle, installed => ui.BeginInvoke(new Action(() =>
                SetStoreUpdate(installed == null ? StoreUpdateState.Available : installed.Value ? StoreUpdateState.UpToDate : StoreUpdateState.Failed))));
#endif
        }

        private void SetStoreUpdate(StoreUpdateState state)
        {
            StoreUpdate = state;
            RefreshSettingsPage();
        }

        private void ApplyUpdate(SemVersion found)
        {
            if (found == null) return;   // Offline, rate-limited or unreadable: keep what the last check found.
            string latest = found.ToString();
            Settings.UpdateAvailable = UpdateCheck.IsNewer(latest, Version) ? latest : null;
            Settings.Save();
            NotifyUpdate();
            RefreshSettingsPage();
        }

        /// <summary>One quiet notification per new version, held back while a full-screen app is in front.</summary>
        private void NotifyUpdate()
        {
            string latest = Settings.UpdateAvailable;
            if (!UpdateCheck.Enabled(Settings) || !UpdateCheck.IsNewer(latest, Version) || latest == Settings.UpdateNotified) return;
            if (Native.UserIsBusyFullscreen()) return;
            Settings.UpdateNotified = latest;
            Settings.Save();
            balloonAction = () => OpenReleasePage(latest);
            tray.ShowBalloonTip(15000, L.F("AI Meter {0} is available", latest),
                L.F("Installed version: {0}", Version), Forms.ToolTipIcon.None);
        }

        internal static void OpenReleasePage(string version)
        {
            try { Process.Start(UpdateCheck.PageFor(version)); }
            catch (Exception ex) { Program.LogError("release-page", ex); }
        }

        private void RefreshSettingsPage()
        {
            if (settingsWindow != null && settingsWindow.IsVisible) settingsWindow.Build();
        }
    }
}
