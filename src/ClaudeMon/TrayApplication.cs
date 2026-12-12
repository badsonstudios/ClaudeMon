namespace ClaudeMon;

using System.Diagnostics;
using System.Drawing;
using ClaudeMon.Configuration;
using ClaudeMon.Models;
using ClaudeMon.Monitoring;
using ClaudeMon.Services;
using ClaudeMon.UI;

public sealed class TrayApplication : IDisposable
{
    // How often to check GitHub for a newer release while running.
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);

    // Recent window used to estimate the 5-hour burn rate ("current rate").
    private static readonly TimeSpan BurnRateWindow = TimeSpan.FromMinutes(30);

    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly UsageMonitor _monitor;
    private readonly ClaudeApiClient _apiClient;
    private readonly ServiceStatusClient _serviceStatusClient;
    private readonly TokenRefresher _tokenRefresher;
    private readonly Logger _logger;
    private readonly UsageHistoryStore _history;
    private readonly LocalUsageMonitor _localUsage;
    private readonly CapacityEstimateRecorder _capacityEstimates;
    private readonly LimitLogStore _limitLogStore;
    private readonly DriftMonitor _driftMonitor;
    private readonly ConfigManager _configManager;
    private readonly SynchronizationContext _syncContext;
    private readonly FlyoutPanel _flyout;
    private readonly TaskbarOverlayManager _taskbarOverlay;

    // The escalation effects' brain (#208) and the usage it last judged — kept so a settings
    // change can re-judge right away instead of waiting for the next poll. Null while there is
    // no reading to judge (signed out, nothing fetched yet).
    private readonly TaskbarEffectTracker _effectTracker;
    private UsageResponse? _effectUsage;
    private readonly AlertManager _alertManager;
    private readonly PushNotifier _pushNotifier;
    private readonly UpdateChecker _updateChecker;
    private readonly UpdateInstaller _updateInstaller;
    private readonly System.Timers.Timer _updateTimer;
    private readonly SessionLockWatcher _sessionWatcher;
    private readonly CancellationTokenSource _updateCts = new();
    private readonly ToolStripMenuItem _downloadUpdateItem =
        new("Download update...") { Visible = false };
    private readonly ToolStripMenuItem _snoozeMenu = new("Snooze notifications");
    private readonly ToolStripMenuItem _resumeAlertsItem = new("Resume alerts") { Visible = false };
    private readonly ToolStripSeparator _resumeSeparator = new() { Visible = false };
    private string? _updateUrl;
    private string? _latestVersion;
    private string? _installerUrl;
    private string? _checksumUrl;
    private bool _settingsOpen;
    private bool _updateDialogOpen;
    private bool _aboutOpen;
    private bool _breakdownOpen;

    // The download/install dialog while it's showing — WatchInstallerProcess closes it if
    // the installer aborts without installing, so an "Installing…" window can't linger.
    private UpdateDownloadDialog? _openDownloadDialog;
    private bool _updateInstallInProgress;
    private volatile bool _disposed;

    // UTC ticks of the last update-check attempt (0 = never). Written at the top of
    // CheckForUpdatesAsync — possibly from a timer thread-pool thread — and read on the
    // UI thread in the session-unlock handler, hence Volatile on a long rather than a
    // DateTimeOffset field (which could tear).
    private long _lastUpdateCheckTicks;

    private static Version CurrentVersion =>
        typeof(TrayApplication).Assembly.GetName().Version ?? new Version(0, 0);

    // Where "Get the update" / "Download update" land if a release somehow has no html_url.
    private const string ReleasesFallbackUrl = "https://github.com/badsonstudios/ClaudeMon/releases";

    /// <summary>
    /// Formats a version as the 3-part display/comparison form ("0.12.0"). The skip-this-version
    /// comparison matches persisted strings against this, so every version string in the update
    /// flow must come from here.
    /// </summary>
    private static string FormatVersion(Version v) => $"{v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}";

    public TrayApplication(Logger logger)
    {
        // Explicitly the WinForms context (#206): Application.SetColorMode installs a plain
        // base SynchronizationContext on the main thread before any control exists, so
        // capturing Current here picked that up — and the base Post is
        // ThreadPool.QueueUserWorkItem, which ran every usage update on pool threads racing
        // the UI thread (five "Collection was modified" crashes during display changes).
        // Re-installed as Current so await continuations marshal back to this thread too.
        var uiContext = SynchronizationContext.Current as WindowsFormsSynchronizationContext
            ?? new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(uiContext);
        _syncContext = uiContext;

        _configManager = new ConfigManager();
        _configManager.Load();

        _logger = logger;
        _logger.Info($"ClaudeMon {CurrentVersion} starting.");
        _logger.Info($"UI dispatch context: {_syncContext.GetType().Name}.");

        _history = new UsageHistoryStore();
        _history.Load();

        // Local cost estimates from the Claude Code transcripts (issue #73).
        // Active only when ~/.claude/projects exists; degrades silently otherwise.
        // Finalized days are banked in the warehouse (issue #126) so cost history
        // outlives Claude Code's ~30-day transcript purge; retention is read live
        // from settings (0 = unlimited), so a hand-edited value applies at the
        // next roll-in without a restart.
        var warehouse = new UsageWarehouse(
            retentionDays: () => _configManager.Settings.WarehouseRetentionDays, logger: _logger);
        var localUsageStore = new LocalUsageStore(
            pricing: PricingTable.LoadEmbedded(_logger), logger: _logger, warehouse: warehouse);
        localUsageStore.Load();
        _localUsage = new LocalUsageMonitor(localUsageStore, _logger);
        // Budget alerts (issue #74) re-evaluate after every transcript scan.
        _localUsage.ScanCompleted += OnLocalScanCompleted;

        // The correlated limit log (issue #184): pairs every successful poll's utilization
        // percentages with the scanner's cumulative tokens-by-model, appended forever under
        // %LocalAppData%\ClaudeMon\limit-log. The plan is read live from settings so a change
        // takes effect at the next poll; missed windows finalize (flagged) before polling starts.
        _limitLogStore = new LimitLogStore();
        var limitLogStore = _limitLogStore;
        // The implied-capacity engine (issue #185) rides the same store and the same samples;
        // it loads (or rebuilds from the log) before polling starts so backfill and live
        // samples can never interleave.
        _capacityEstimates = new CapacityEstimateRecorder(
            limitLogStore, () => _configManager.Settings.Plan, _logger);
        var limitLog = new LimitLogRecorder(
            limitLogStore,
            _localUsage.TokensByModel,
            () => _configManager.Settings.Plan,
            _logger,
            capacity: _capacityEstimates);
        limitLog.FinalizeMissedOnStartup();
        _capacityEstimates.LoadOrBackfillOnStartup();
        // Throttle-drift detection (#186): evaluated per poll against the capacity estimates,
        // acknowledged by opening the Limit history tab.
        _driftMonitor = new DriftMonitor(_limitLogStore, _logger);
        _driftMonitor.LoadOnStartup();

        _apiClient = new ClaudeApiClient();
        _tokenRefresher = new TokenRefresher();
        // Anthropic's status page (issue #132), fetched on the usage poll's cadence so there is
        // no second timer and it pauses with the poll while the workstation is locked.
        _serviceStatusClient = new ServiceStatusClient();
        var credentialReader = new CredentialReader();
        _monitor = new UsageMonitor(
            credentialReader, _apiClient, _configManager.Settings.PollInterval,
            _tokenRefresher, _logger, _history, _serviceStatusClient, limitLog);
        _monitor.UsageUpdated += OnUsageUpdated;
        _monitor.ServiceStatusUpdated += OnServiceStatusUpdated;

        _flyout = new FlyoutPanel(_logger);
        // The flyout's gear button opens Settings (the flyout hides itself when it loses focus).
        _flyout.SettingsRequested += (_, _) =>
        {
            _flyout.Hide();
            ShowSettings();
        };

        _taskbarOverlay = new TaskbarOverlayManager(_logger);
        _taskbarOverlay.SetColors(
            _configManager.Settings.TaskbarDisplay.LabelColor,
            _configManager.Settings.TaskbarDisplay.NumberColor);
        _taskbarOverlay.SetStyle(_configManager.Settings.TaskbarDisplay.Style);
        _taskbarOverlay.SetBarWidth(_configManager.Settings.TaskbarDisplay.BarWidth);
        _taskbarOverlay.SetSize(_configManager.Settings.TaskbarDisplay.SizePercent);
        _taskbarOverlay.SetColorMode(_configManager.Settings.ColorMode);
        _taskbarOverlay.SetDisplay(
            _configManager.Settings.TaskbarDisplay.Metrics,
            _configManager.Settings.TaskbarDisplay.ShowPercentSign,
            _configManager.Settings.TaskbarDisplay.Bars);
        _taskbarOverlay.SetHorizontalOffsets(
            _configManager.Settings.TaskbarDisplay.PrimaryHorizontalOffset,
            _configManager.Settings.TaskbarDisplay.HorizontalOffset);
        _taskbarOverlay.SetAllMonitors(_configManager.Settings.TaskbarDisplay.AllMonitors);
        _taskbarOverlay.SetEnabled(_configManager.Settings.TaskbarDisplay.Enabled);
        _taskbarOverlay.SetEffectsEnabled(EffectsEnabled);
        _taskbarOverlay.SetEffectSoundsEnabled(_configManager.Settings.TaskbarDisplay.EffectSounds);
        _effectTracker = new TaskbarEffectTracker(_configManager.Settings.TaskbarEffectState);
        // Smoke rises over the area the flyout opens into; stand the effects down while it's up
        // rather than drift across it (#208).
        _flyout.VisibleChanged += (_, _) => _taskbarOverlay.SetEffectsSuppressed(_flyout.Visible);
        // Clicking a monitor's readout opens the detail flyout on THAT monitor (issue #104),
        // anchored at the readout's top-centre — a pixel guaranteed inside the clicked monitor,
        // so Screen.FromPoint resolves to it and the flyout stays there. The same click
        // dismisses any smoke or fire on the way (#208): one click does both.
        _taskbarOverlay.OverlayClicked += (_, bounds) =>
        {
            DismissTaskbarEffects();
            ToggleFlyout(new Point(bounds.Left + bounds.Width / 2, bounds.Top));
        };
        // Middle-click (or Ctrl+left-click) cycles which metric the readout leads with (#71).
        _taskbarOverlay.CycleRequested += (_, _) => CycleTaskbarMetric();

        _contextMenu = CreateContextMenu();
        _notifyIcon = new NotifyIcon
        {
            Icon = IconRenderer.RenderErrorIcon(),
            Text = "ClaudeMon - Starting...",
            Visible = true,
            ContextMenuStrip = _contextMenu,
        };
        _notifyIcon.MouseClick += OnTrayMouseClick;
        _pushNotifier = new PushNotifier(_logger);
        // Route every AlertManager notification through both the desktop balloon and, when a
        // push topic is configured, ntfy — so a rate-limit warning reaches your phone too.
        _alertManager = new AlertManager(_notifyIcon, ShowAlert, _configManager.Settings.AlertLatchState);

        _updateChecker = new UpdateChecker();
        _updateInstaller = new UpdateInstaller();
        _updateTimer = new System.Timers.Timer(UpdateCheckInterval.TotalMilliseconds)
        {
            AutoReset = true,
        };
        _updateTimer.Elapsed += (_, _) => _ = CheckForUpdatesAsync(manual: false);

        // Smart polling (issue #69): stop hitting the usage API while the workstation is
        // locked, and refresh immediately on unlock so the readout is fresh within seconds.
        // The update-check timer pauses too; on unlock it resumes only if the setting is
        // still on (the setting stays the source of truth — no "was running" flag needed).
        _sessionWatcher = new SessionLockWatcher(new SystemSessionEvents(), _logger);
        _sessionWatcher.Locked += (_, _) =>
        {
            _monitor.Pause();
            _localUsage.Pause();
            _updateTimer.Stop();
        };
        _sessionWatcher.Unlocked += (_, _) =>
        {
            _monitor.Resume();
            _localUsage.Resume();
            if (_configManager.Settings.CheckForUpdates)
            {
                // Stop()/Start() resets the 24h countdown, so on a machine that locks at
                // least once a day the timer alone would never fire again after startup.
                // Compensate the same way Resume() does for the poll timer: run a check
                // now if one is overdue.
                _updateTimer.Start();
                var last = Volatile.Read(ref _lastUpdateCheckTicks);
                if (DateTimeOffset.UtcNow.UtcTicks - last >= UpdateCheckInterval.Ticks)
                    _ = CheckForUpdatesAsync(manual: false);
            }
        };

        // If the last run launched a silent update, report how it went, and sweep installers
        // that finished updates left in %TEMP% (a running installer can't delete itself).
        NotifyIfJustUpdated();
        UpdateInstaller.CleanUpStaleDownloads();

        _monitor.Start();
        _localUsage.Start();

        if (_configManager.Settings.CheckForUpdates)
        {
            _updateTimer.Start();
            _ = CheckForUpdatesAsync(manual: false);
        }
    }

    private void OnUsageUpdated(object? sender, UsageUpdatedEventArgs e)
    {
        if (_disposed) return;

        _syncContext.Post(_ =>
        {
            if (_disposed) return;

            // Auth expired: show an actionable message instead of usage numbers.
            // SetError carries the last (now-stale) usage, so this must precede the
            // usage branch or we'd render old percentages with no hint of what's wrong.
            if (e.Status == MonitorStatus.AuthError)
            {
                var oldIcon = _notifyIcon.Icon;
                _notifyIcon.Icon = IconRenderer.RenderErrorIcon();
                oldIcon?.Dispose();
                _notifyIcon.Text = $"ClaudeMon\n{MonitorStatusText.SignInExpired}";
                _taskbarOverlay.ShowSignInExpired();
                ClearTaskbarEffects();
                return;
            }

            if (e.Usage is not null)
            {
                var fiveHour = e.Usage.FiveHour;
                var sevenDay = e.Usage.SevenDay;

                // Plans with no 5-hour limit (Ultra) report only the weekly bucket — the icon
                // and readout fall back to it rather than staying stuck on the waiting marker.
                var (headline, headlineWindow) = fiveHour is not null
                    ? (fiveHour, UsageWindows.FiveHour)
                    : (sevenDay, UsageWindows.SevenDay);

                if (headline is not null)
                {
                    // Colour the tray icon by the selected mode (pace-aware by default).
                    var iconColor = IconRenderer.GetUsageColor(
                        headline.UtilizationPct,
                        headline.ElapsedFraction(headlineWindow),
                        _configManager.Settings.ColorMode);

                    var oldIcon = _notifyIcon.Icon;
                    _notifyIcon.Icon = IconRenderer.RenderUsageIcon(headline.UtilizationPct, iconColor);
                    oldIcon?.Dispose();

                    _taskbarOverlay.UpdateUsage(new TaskbarReading(
                        fiveHour?.UtilizationPct,
                        fiveHour?.ElapsedFraction(UsageWindows.FiveHour),
                        sevenDay?.UtilizationPct,
                        sevenDay?.ElapsedFraction(UsageWindows.SevenDay),
                        // The headline window's reset: the 5-hour one, or the weekly one on
                        // plans without a 5-hour limit, so the countdown never reads "—" there.
                        headline.ResetAt,
                        // The optional time-to-limit element re-derives per poll — unlike the
                        // countdown, an estimate can't be run down by a clock between polls.
                        EstimateTimeToLimit(fiveHour),
                        LimitDisplay.MostConstrainedScopedWeekly(e.Usage)?.Percent));
                }

                _effectUsage = e.Usage;
                EvaluateTaskbarEffects();

                _notifyIcon.Text = TrayTooltip.Compose(e.Usage, e.Status);

                _alertManager.Check(e.Usage, _configManager.Settings);

                // Throttle-drift check (#186): pure decision (DriftDetector, via the monitor's
                // glue), once per episode, deferred while snoozed. Same alert channels as
                // everything else. At most one drift alert per poll in practice — a second
                // balloon in the same poll would overwrite (the accepted NotifyIcon quirk).
                foreach (var drift in _driftMonitor.Evaluate(
                    _capacityEstimates.Snapshot(), _configManager.Settings, DateTimeOffset.UtcNow))
                {
                    ShowAlert(drift.Title, drift.Text, ToolTipIcon.Warning);
                }
                // Persisted unconditionally, unlike BudgetAlertState's Equals-guard — the
                // per-bucket Dictionary here doesn't get structural equality from the record,
                // so a reference comparison would always look "changed" anyway. The write is a
                // small atomic JSON save on the normal 2-10 minute poll cadence, not a hot loop.
                _configManager.Update(
                    _configManager.Settings with { AlertLatchState = _alertManager.GetLatchState() });
            }
            else if (e.Error is not null)
            {
                var oldIcon = _notifyIcon.Icon;
                _notifyIcon.Icon = IconRenderer.RenderErrorIcon();
                oldIcon?.Dispose();
                _notifyIcon.Text = $"ClaudeMon\n{Truncate(e.Error, 100)}";

                // No usage carried with the error means nothing was ever cached (SetError
                // forwards the last reading when there is one) — keep the taskbar readout
                // visibly alive with the waiting marker instead of leaving it blank. With a
                // cached reading the overlay keeps showing the last known numbers, as today.
                _taskbarOverlay.ShowWaiting();
                ClearTaskbarEffects();
            }
        }, null);
    }

    /// <summary>Whether the escalation effects apply: their own toggle, and the readout they ride on.</summary>
    private bool EffectsEnabled =>
        _configManager.Settings.TaskbarDisplay.Enabled && _configManager.Settings.TaskbarDisplay.EscalationEffects;

    /// <summary>
    /// Judge the latest usage for smoke/fire/nuke (#208) and push the verdict to the readouts.
    /// Skipped entirely while the effects are off — the tracker only records what the user could
    /// actually see, so turning them on at 100% still plays the nuke once. Guarded: this runs in
    /// the usage callback ahead of the alerts, and decoration must never cost the user an alert.
    /// </summary>
    private void EvaluateTaskbarEffects()
    {
        try
        {
            if (!EffectsEnabled || _effectUsage is null)
            {
                // Nothing on screen, so nothing the tracker should believe is showing — a click
                // now must not dismiss smoke from a reading the user never saw.
                _effectTracker.Observe(Array.Empty<TaskbarEffectReading>());
                _taskbarOverlay.SetEffect(TaskbarLoopingEffect.None);
                return;
            }

            var decision = _effectTracker.Observe(
                TaskbarEffectInputs.From(_effectUsage, _configManager.Settings.ColorMode));
            _taskbarOverlay.SetEffect(decision.Looping);
            if (decision.PlayNuke)
            {
                _logger.Info("Usage limit reached 100% — playing the taskbar nuke.");
                _taskbarOverlay.PlayNuke();
            }
            SaveTaskbarEffectState();
        }
        catch (Exception ex)
        {
            _logger.Warn($"Taskbar effects update failed: {ex.Message}");
        }
    }

    /// <summary>No reading to judge (signed out, or nothing fetched): stop the loop, keep the memory.</summary>
    private void ClearTaskbarEffects()
    {
        _effectUsage = null;
        EvaluateTaskbarEffects();
    }

    // Guarded like EvaluateTaskbarEffects: this runs ahead of opening the flyout, which a
    // failed save must not prevent.
    private void DismissTaskbarEffects()
    {
        try
        {
            // While the flyout is open the effects are stood down (hidden), so the click that
            // closes it must not silence something the user never saw.
            if (!EffectsEnabled || _flyout.Visible || !_effectTracker.Dismiss())
                return;

            _taskbarOverlay.SetEffect(_effectTracker.Current);
            SaveTaskbarEffectState();
        }
        catch (Exception ex)
        {
            _logger.Warn($"Dismissing taskbar effects failed: {ex.Message}");
        }
    }

    // Written only when something persistable changed — a dismissal, a nuke, a window reset —
    // not on every poll.
    private void SaveTaskbarEffectState()
    {
        if (!_effectTracker.HasUnsavedChanges)
            return;

        _configManager.Update(_configManager.Settings with { TaskbarEffectState = _effectTracker.GetState() });
        _effectTracker.MarkSaved();
    }

    /// <summary>
    /// The optional incident notification (off by default). The decision — including the
    /// opt-in toggle, the master notifications switch, and the snooze — is pure
    /// (<see cref="ServiceStatusAlerts"/>); this handler only marshals to the UI thread, shows
    /// what comes back, and persists the latch so a restart mid-incident stays quiet (#138).
    /// </summary>
    private void OnServiceStatusUpdated(object? sender, ServiceStatusUpdatedEventArgs e)
    {
        if (_disposed) return;

        _syncContext.Post(_ =>
        {
            if (_disposed) return;

            var (latch, alert) = ServiceStatusAlerts.Evaluate(
                _configManager.Settings.ServiceIncidentLevel, e.Current,
                _configManager.Settings.Notifications, DateTimeOffset.UtcNow);

            if (alert is not null)
                ShowAlert(alert.Title, alert.Text, alert.Icon);

            // Runs on the UI thread (the _configManager.Update contract). The status only
            // changes rarely, and the latch rarer still, so this is a handful of saves per
            // incident rather than one per poll.
            if (latch != _configManager.Settings.ServiceIncidentLevel)
                _configManager.Update(_configManager.Settings with { ServiceIncidentLevel = latch });
        }, null);
    }

    private void OnTrayMouseClick(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        ToggleFlyout(Cursor.Position);
    }

    /// <summary>
    /// Opens the detail flyout anchored above <paramref name="anchor"/> (or hides it if already
    /// open). Shared by the tray-icon left-click (anchored at the cursor) and a click on a
    /// taskbar readout (anchored at that readout's top-centre), so both open the flyout on the
    /// monitor that was clicked. With the flyout open on one monitor, a click on another
    /// monitor's readout hides it (plain toggle); the next click opens it there.
    /// </summary>
    private void ToggleFlyout(Point anchor)
    {
        if (_flyout.Visible)
        {
            _flyout.Hide();
            return;
        }

        var fiveHourTrend = _history.Recent(TimeSpan.FromHours(5))
            .Select(s => s.FiveHourPct)
            .ToList();

        var timeToLimit = EstimateTimeToLimit(_monitor.LastUsage?.FiveHour);

        var settings = _configManager.Settings;
        // Month-to-date is only fetched for the framing that draws it — near a month
        // boundary it can read through to the warehouse on disk.
        var flatPlanLines = PlanUsageText.UseFlatPlanLines(settings.UsageLineMode, settings.Plan);
        _flyout.UpdateData(
            _monitor.LastUsage, _monitor.Status, _monitor.LastUpdated, fiveHourTrend, timeToLimit,
            settings.ColorMode, _localUsage.Snapshot(), _monitor.LastServiceStatus,
            _capacityEstimates.Snapshot(),
            flatPlanLines ? _localUsage.MonthToDate() : null,
            settings.UsageLineMode, settings.Plan, settings.PlanMonthlyUsd);
        _flyout.ShowNear(anchor);
    }

    /// <summary>
    /// Projects time-to-limit for a 5-hour bucket from the recent burn rate (last 30 min of
    /// samples). The latest history sample is recorded from the same poll that produced the
    /// bucket, so the current pct and the slope's newest point agree. A null reset is passed
    /// when <c>ResetAt</c> is unknown (<c>TimeUntilReset</c> returns Zero for both "unknown"
    /// and "expired/idle" — only the latter should read as reset-beats-projection). The window
    /// start goes with it so samples from before the last reset can't drag the slope down (#160);
    /// it is null for the same unknown-reset case, where the whole lookback is used as before.
    /// Shared by the flyout's "to limit" line and the taskbar readout's optional element so they
    /// can't disagree about the same projection.
    /// </summary>
    private TimeToLimitEstimate EstimateTimeToLimit(UsageBucket? fiveHour)
    {
        if (fiveHour is null)
            return TimeToLimitEstimate.NoEstimate;

        TimeSpan? timeUntilReset = fiveHour.ResetAt is null ? null : fiveHour.TimeUntilReset;
        return BurnRate.EstimateTimeToLimit(
            _history.Recent(BurnRateWindow), fiveHour.UtilizationPct, timeUntilReset,
            fiveHour.WindowStart(UsageWindows.FiveHour));
    }

    /// <summary>
    /// Advances the taskbar readout to the next stop in the cycle (issue #71), persists the
    /// choice, and flashes its name on every readout. The gesture writes the same display
    /// toggles Settings edits — <see cref="TaskbarMetricCycle"/> owns every decision, including
    /// which composition the ring wraps back to (#156) — so the two can never drift apart, and a
    /// restart comes back exactly where you left the cycle.
    /// </summary>
    private void CycleTaskbarMetric()
    {
        // While Settings is open the readouts are that dialog's live preview and it owns them:
        // a cycle behind its back would be silently reverted (Cancel restores the saved
        // appearance) or overwritten (OK rebuilds the display settings from its own toggles),
        // leaving what's on screen disagreeing with what's on disk.
        if (_settingsOpen)
            return;

        var taskbar = _configManager.Settings.TaskbarDisplay;
        // Home is saved in the same write as the toggles it describes: a crash between the two
        // would leave a collapsed readout with no record of what to restore — exactly the loss
        // this ticket exists to prevent.
        TaskbarDisplaySettings updated;
        string label;
        if (taskbar.Style == TaskbarStyle.Bar)
        {
            // The plain Bars layout has no number row, so the gesture cycles which bars are drawn
            // — the bar switches, expressed as a session/weekly selection for the shared ring.
            var bars = new TaskbarMetricSelection(taskbar.SessionBar, taskbar.WeeklyBar, false, false);
            var step = TaskbarMetricCycle.Step(bars, taskbar.CycleHome, taskbar.Style);
            updated = taskbar with
            {
                ShowSessionBar = step.Metrics.Session,
                ShowWeeklyBar = step.Metrics.Weekly,
                CycleHome = step.Home,
            };
            label = step.Label;
        }
        else
        {
            var step = TaskbarMetricCycle.Step(taskbar.Metrics, taskbar.CycleHome, taskbar.Style);
            updated = taskbar.WithMetrics(step.Metrics) with { CycleHome = step.Home };
            label = step.Label;
        }

        _configManager.Update(_configManager.Settings with { TaskbarDisplay = updated });
        // Hint first: it outranks the readout either way, so raising it before the new metric
        // lands makes the intermediate frame structurally impossible rather than merely unlikely.
        _taskbarOverlay.ShowMetricHint(label);
        _taskbarOverlay.SetDisplay(updated.Metrics, updated.ShowPercentSign, updated.Bars);
    }

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 3)] + "...";

    private ContextMenuStrip CreateContextMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Refresh Now", null, async (_, _) => await _monitor.RefreshNowAsync());
        menu.Items.Add("Settings...", null, (_, _) => ShowSettings());
        // The cost-breakdown window (issue #74): per-model / per-project tables
        // from the local transcripts, with CSV export.
        menu.Items.Add("Usage && costs...", null, (_, _) => ShowUsageBreakdown());

        // Fires the exact same two channels a real alert would (balloon + push), so this is a
        // way to confirm end-to-end delivery — including to your phone — without waiting for
        // an actual threshold to trip. Deliberately does not touch AlertManager's fired/latch
        // state, so sending a test never suppresses or delays the next real alert.
        menu.Items.Add("Send test alert", null, (_, _) => ShowAlert(
            "Test Alert",
            "This is a test alert from ClaudeMon — if it reached your phone, push notifications are working.",
            ToolTipIcon.Info));

        // Snooze (issue #14): quiet the alert balloons for a while; polling and the
        // tray/taskbar readouts keep updating. The submenu's header doubles as the snoozed
        // indicator ("Alerts snoozed — 42m left"), refreshed each time the menu opens.
        _snoozeMenu.DropDownItems.Add("For 30 minutes", null, (_, _) => Snooze(TimeSpan.FromMinutes(30)));
        _snoozeMenu.DropDownItems.Add("For 1 hour", null, (_, _) => Snooze(TimeSpan.FromHours(1)));
        _snoozeMenu.DropDownItems.Add("For 3 hours", null, (_, _) => Snooze(TimeSpan.FromHours(3)));
        _snoozeMenu.DropDownItems.Add("Until next 5-hour reset", null, (_, _) => SnoozeUntilReset());
        _snoozeMenu.DropDownItems.Add(_resumeSeparator);
        _resumeAlertsItem.Click += (_, _) => ResumeAlerts();
        _snoozeMenu.DropDownItems.Add(_resumeAlertsItem);
        menu.Items.Add(_snoozeMenu);
        menu.Opening += (_, _) => UpdateSnoozeMenu();

        menu.Items.Add(new ToolStripSeparator());

        // Hidden until a check finds a newer release; clicking downloads + installs it silently
        // (or opens the release page if the release has no verifiable installer asset).
        _downloadUpdateItem.Click += (_, _) => StartInteractiveUpdateInstall();
        menu.Items.Add(_downloadUpdateItem);
        menu.Items.Add("Check for updates", null, async (_, _) => await CheckForUpdatesAsync(manual: true));

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("View logs", null, (_, _) => OpenLogs());
        menu.Items.Add("About ClaudeMon", null, (_, _) => ShowAbout());
        menu.Items.Add("Exit", null, (_, _) => Application.Exit());
        return menu;
    }

    /// <summary>
    /// Queries GitHub for a newer release. When one is found, the update dialog offers
    /// Get / Ignore / Skip-this-version (skip suppresses automatic prompts for that exact
    /// version; see <see cref="UpdatePrompt"/>), and the "Download update" menu item appears
    /// as a persistent affordance either way. On a manual check the user always gets feedback
    /// (the dialog even for a skipped version / up-to-date / failed); automatic checks stay
    /// silent unless a new, unskipped version is found.
    /// </summary>
    private async Task CheckForUpdatesAsync(bool manual)
    {
        // Always invoked fire-and-forget (timer tick / menu click), so it must never let
        // an exception escape. CheckAsync is already non-throwing, but guard regardless.
        try
        {
            // Attempts count, not just successes: a failing check shouldn't make every
            // unlock retry it (the daily timer already handles retries).
            Volatile.Write(ref _lastUpdateCheckTicks, DateTimeOffset.UtcNow.UtcTicks);

            var result = await _updateChecker.CheckAsync(CurrentVersion, _updateCts.Token);

            _syncContext.Post(_ =>
            {
                if (_disposed) return;

                if (result.UpdateAvailable && result.LatestVersion is not null)
                {
                    var version = FormatVersion(result.LatestVersion);
                    _updateUrl = result.ReleaseUrl ?? ReleasesFallbackUrl;
                    _latestVersion = version;
                    _installerUrl = result.InstallerUrl;
                    _checksumUrl = result.ChecksumUrl;
                    _downloadUpdateItem.Text = $"Download update (v{version})...";
                    _downloadUpdateItem.Visible = true;

                    // Opted-in automatic install: an automatic check downloads and installs
                    // without prompting (superseding a skipped version — opting into every
                    // update outranks suppressing one prompt). Deferred while Settings or an
                    // update dialog is open — the install restarts the app, which would eat
                    // unsaved edits — and while an install is already running; the next daily
                    // check retries. Manual checks keep the dialog so the user sees feedback.
                    if (!manual && _configManager.Settings.AutoInstallUpdates
                        && result.InstallerUrl is not null && result.ChecksumUrl is not null
                        && !_updateDialogOpen && !_settingsOpen && !_updateInstallInProgress)
                    {
                        _updateInstallInProgress = true;
                        _ = AutoInstallUpdateAsync(version, result.InstallerUrl, result.ChecksumUrl);
                    }
                    // A second dialog can't stack on the open one (the 24h timer keeps ticking
                    // while it's up), and an automatic prompt won't pop over the Settings dialog
                    // — the menu item is already visible and the next check reminds. A manual
                    // check still prompts there (the tray menu stays reachable under ShowDialog,
                    // and asking is explicit intent — same reason it overrides a skipped version).
                    else if (UpdatePrompt.ShouldPrompt(manual, version, _configManager.Settings.IgnoredUpdateVersion)
                        && !_updateDialogOpen && (manual || !_settingsOpen))
                    {
                        ShowUpdateDialog(version);
                    }
                }
                else if (manual && result.ErrorMessage is null)
                {
                    _notifyIcon.ShowBalloonTip(
                        5000, "ClaudeMon", "You're on the latest version.", ToolTipIcon.Info);
                }
                else if (manual)
                {
                    _notifyIcon.ShowBalloonTip(
                        5000, "Update check failed", "Couldn't check for updates right now.", ToolTipIcon.Warning);
                }
            }, null);
        }
        catch (OperationCanceledException)
        {
            // App is shutting down — ignore.
        }
        catch
        {
            // Update checks are best-effort; never crash the app over one.
        }
    }

    /// <summary>
    /// Runs the modal update dialog for <paramref name="version"/> and acts on the choice:
    /// Get downloads and silently installs the update, Skip persists the version so automatic
    /// checks stop prompting for it, Ignore does nothing (the next check reminds again).
    /// </summary>
    private void ShowUpdateDialog(string version)
    {
        _updateDialogOpen = true;
        try
        {
            // The notes link goes to the releases INDEX, not the offered release's own page:
            // several versions can ship between updates, and the index shows everything the
            // user is about to get, newest-first (#89). "Get the update"'s no-installer
            // fallback still opens the specific release page via _updateUrl.
            // Resolved once for the whole flow: by the time the download dialog opens, this
            // dialog has closed and the foreground window may be something else (or nothing),
            // which would send the progress window to a different monitor than the one the
            // user just clicked "Get the update" on (#108).
            var placementArea = DialogPlacement.ForegroundWorkingArea();

            using var dialog = new UpdateAvailableDialog(
                FormatVersion(CurrentVersion), version, ReleasesFallbackUrl, placementArea);
            dialog.ShowDialog();

            switch (dialog.Choice)
            {
                case UpdateDialogChoice.GetUpdate:
                    StartInteractiveUpdateInstall(placementArea);
                    break;
                case UpdateDialogChoice.SkipVersion:
                    // All _configManager.Update calls run on the UI thread (this dialog and
                    // the Settings dialog), so this read-modify-write is safe.
                    _configManager.Update(
                        _configManager.Settings with { IgnoredUpdateVersion = version });
                    break;
            }
        }
        finally
        {
            _updateDialogOpen = false;
        }
    }

    /// <summary>
    /// The user-visible install path ("Get the update" / the tray "Download update" item): runs
    /// the download dialog (progress + cancel), then hands the verified installer to
    /// <see cref="LaunchDownloadedInstaller"/>. A release without a verifiable installer asset
    /// (no installer, or no checksum to verify it against) opens the release page instead, as
    /// does the dialog's failure fallback. Runs on the UI thread.
    /// </summary>
    /// <param name="placementArea">
    /// The monitor working area the calling flow already resolved, so a chained prompt →
    /// download sequence stays on one monitor. Null (the tray "Download update" entry point,
    /// which has no preceding dialog) resolves it fresh.
    /// </param>
    private void StartInteractiveUpdateInstall(Rectangle? placementArea = null)
    {
        if (_latestVersion is null || _installerUrl is null || _checksumUrl is null)
        {
            OpenUpdatePage();
            return;
        }

        // An install is already downloading/launching (auto, or another entry point) — a second
        // one would race it for the same %TEMP% file. Say so rather than silently ignoring the click.
        if (_updateInstallInProgress)
        {
            _notifyIcon.ShowBalloonTip(
                5000, "ClaudeMon update", "An update is already being installed.", ToolTipIcon.Info);
            return;
        }

        // The dialog launches the installer itself (issue #94: it stays open through the
        // install for continuous feedback — normally the installer kills this process and
        // ShowDialog never returns). The version is captured for the callback because
        // ShowDialog pumps messages: a check could complete mid-download and overwrite
        // _latestVersion.
        var version = _latestVersion;
        using var dialog = new UpdateDownloadDialog(
            _updateInstaller, _installerUrl, _checksumUrl, version,
            path => LaunchDownloadedInstaller(path, version), placementArea);
        _openDownloadDialog = dialog;

        // Claim the flag for the whole dialog + launch: ShowDialog pumps messages, so a 24h
        // timer tick can fire mid-download and must see the install as in progress. Set
        // AFTER construction — the ctor doesn't pump, and claiming before it would leak the
        // claim if the ctor threw (it's outside the try so `using` can reach the finally).
        _updateInstallInProgress = true;
        try
        {
            dialog.ShowDialog();

            if (dialog.Outcome == UpdateDownloadOutcome.OpenReleasePage)
                OpenUpdatePage();
        }
        finally
        {
            // Reaching here at all means the installer did NOT kill us: keep the claim only
            // when it's still presumed running (safety-timeout / user-dismissed exits).
            // Aborted, cancelled, and failed exits — and a ShowDialog exception — release it.
            _updateInstallInProgress = dialog.Outcome == UpdateDownloadOutcome.Installing;
            _openDownloadDialog = null;
        }
    }

    /// <summary>
    /// The opted-in automatic path: download + verify with no UI, then install. Failures are
    /// non-fatal — a warning balloon points at the tray menu (where "Download update" is already
    /// showing) and the next daily check retries.
    /// </summary>
    private async Task AutoInstallUpdateAsync(string version, string installerUrl, string checksumUrl)
    {
        try
        {
            var result = await _updateInstaller.DownloadAndVerifyAsync(
                installerUrl, checksumUrl, progress: null, _updateCts.Token);

            _syncContext.Post(_ =>
            {
                if (_disposed) return;

                if (result.InstallerPath is not null)
                {
                    _logger.Info($"Auto-update: installing v{version} silently.");
                    _updateInstallInProgress = LaunchDownloadedInstaller(result.InstallerPath, version);
                }
                else
                {
                    _updateInstallInProgress = false;
                    _logger.Warn($"Auto-update download failed: {result.ErrorMessage}");
                    _notifyIcon.ShowBalloonTip(
                        5000, "ClaudeMon update",
                        $"v{version} couldn't be installed automatically. Use \"Download update\" in the tray menu.",
                        ToolTipIcon.Warning);
                }
            }, null);
        }
        catch (OperationCanceledException)
        {
            // App is shutting down — ignore (the stuck flag dies with the process).
        }
        catch (Exception ex)
        {
            // Fire-and-forget: nothing may escape (same contract as CheckForUpdatesAsync), and
            // the in-progress claim must be released or updates stay wedged until restart.
            _logger.Warn($"Auto-update failed unexpectedly: {ex.Message}");
            _syncContext.Post(_ =>
            {
                if (!_disposed)
                    _updateInstallInProgress = false;
            }, null);
        }
    }

    /// <summary>
    /// Launches a verified installer silently and lets it take over: it stops this process,
    /// installs, and relaunches the new version (releasing the single-instance mutex when this
    /// process dies). <see cref="AppSettings.PendingUpdateVersion"/> is persisted first — before
    /// the installer can kill us — so the relaunched version knows to announce the update. The
    /// argument line pins the installer's startup task to the current registry state so a silent
    /// upgrade can't flip "run at Windows startup" (issue #63). Runs on the UI thread
    /// (_configManager.Update contract).
    /// </summary>
    private bool LaunchDownloadedInstaller(string installerPath, string version)
    {
        _configManager.Update(_configManager.Settings with { PendingUpdateVersion = version });

        var arguments = UpdateInstaller.BuildInstallerArguments(ConfigManager.IsRunAtStartupEnabled());
        var installer = UpdateInstaller.LaunchInstaller(installerPath, arguments);
        if (installer is null)
        {
            // Nothing was installed, so don't leave the "did it land?" marker behind.
            _configManager.Update(_configManager.Settings with { PendingUpdateVersion = null });
            _logger.Warn("Update installer failed to start; falling back to the release page.");
            OpenUpdatePage();
            return false;
        }

        _logger.Info($"Update installer launched for v{version}.");
        WatchInstallerProcess(installer, version);
        return true;
    }

    /// <summary>
    /// A successful install kills this process before the installer exits, so observing the
    /// installer's exit means it aborted before installing (another Inno setup holding the
    /// global setup mutex, AV blocking the temp exe, …) — silently, under /SUPPRESSMSGBOXES.
    /// Without this the in-progress claim and <see cref="AppSettings.PendingUpdateVersion"/>
    /// would stay stuck until the app restarts, wedging every future update attempt.
    /// </summary>
    private void WatchInstallerProcess(Process installer, string version)
    {
        installer.Exited += (_, _) =>
        {
            var exitCode = installer.ExitCode;
            installer.Dispose();
            _syncContext.Post(_ =>
            {
                if (_disposed) return;

                _updateInstallInProgress = false;
                if (_configManager.Settings.PendingUpdateVersion == version)
                    _configManager.Update(_configManager.Settings with { PendingUpdateVersion = null });

                // If the interactive "Installing…" window is still up, take it down with the
                // failure balloon (flipping its outcome so the modal caller releases the
                // in-progress claim rather than re-asserting it).
                _openDownloadDialog?.InstallerExited();

                _logger.Warn($"Update installer exited (code {exitCode}) without installing.");
                _notifyIcon.ShowBalloonTip(
                    5000, "ClaudeMon update",
                    $"The v{version} installer didn't complete. Use \"Download update\" in the tray menu to retry.",
                    ToolTipIcon.Warning);
            }, null);
        };
        // Set after subscribing: if the installer already exited, this raises Exited immediately.
        installer.EnableRaisingEvents = true;
    }

    /// <summary>
    /// Startup counterpart of <see cref="LaunchDownloadedInstaller"/>: if the previous run
    /// launched a silent install, announce it when the running version proves it landed, and
    /// clear the marker either way (a mismatch means the installer never finished — the next
    /// update check simply offers the version again).
    /// </summary>
    private void NotifyIfJustUpdated()
    {
        var pending = _configManager.Settings.PendingUpdateVersion;
        if (pending is null)
            return;

        _configManager.Update(_configManager.Settings with { PendingUpdateVersion = null });

        if (string.Equals(pending, FormatVersion(CurrentVersion), StringComparison.OrdinalIgnoreCase))
        {
            _logger.Info($"Updated to v{pending}.");
            _notifyIcon.ShowBalloonTip(
                5000, "ClaudeMon updated", $"You're now on v{pending}.", ToolTipIcon.Info);
        }
        else
        {
            _logger.Warn(
                $"Update to v{pending} did not complete (running v{FormatVersion(CurrentVersion)}).");
        }
    }

    // Only ever shells out to an http(s) URL (GitHub's release page), never an arbitrary
    // scheme — the guard lives in BrowserLauncher, shared with the update dialog's
    // release-notes link.
    private void OpenUpdatePage() => BrowserLauncher.TryOpenHttp(_updateUrl);

    private void OpenLogs()
    {
        try
        {
            // Open the newest log file (today's, or the most recent day's if nothing
            // has been logged yet today); otherwise open the logs folder so the user
            // still lands somewhere useful before anything has been logged.
            if (_logger.LatestExistingFilePath is { } logFile)
            {
                Process.Start(new ProcessStartInfo(logFile) { UseShellExecute = true });
            }
            else
            {
                Directory.CreateDirectory(_logger.DirectoryPath);
                Process.Start(new ProcessStartInfo(_logger.DirectoryPath) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            // Best-effort: record why the shell couldn't open the log (path is
            // app-controlled, so this is a rare environment issue, not user input).
            _logger.Warn($"Could not open logs: {ex.Message}");
        }
    }

    private void ShowSettings()
    {
        // ShowDialog() is modal only to same-thread windows it disables — not the tray context
        // menu or the taskbar readouts. Without this guard the user could open Settings again
        // (tray menu, or a readout → flyout → gear) on top of the open dialog, stacking two modal
        // SettingsForms that share one config + one overlay preview and revert against each other.
        // All entry points run on the UI thread, so a plain bool is enough.
        if (_settingsOpen)
            return;

        _settingsOpen = true;
        try
        {
            // Pass the live overlays so the taskbar appearance previews on the real taskbar as the
            // visual settings change; the form reverts to the saved values if the dialog is cancelled.
            using var form = new SettingsForm(_configManager, _taskbarOverlay, _monitor.LastUsage);
            if (form.ShowDialog() == DialogResult.OK)
            {
                _monitor.UpdateInterval(_configManager.Settings.PollInterval);
                _taskbarOverlay.SetColors(
                    _configManager.Settings.TaskbarDisplay.LabelColor,
                    _configManager.Settings.TaskbarDisplay.NumberColor);
                _taskbarOverlay.SetStyle(_configManager.Settings.TaskbarDisplay.Style);
                _taskbarOverlay.SetBarWidth(_configManager.Settings.TaskbarDisplay.BarWidth);
                _taskbarOverlay.SetSize(_configManager.Settings.TaskbarDisplay.SizePercent);
                _taskbarOverlay.SetColorMode(_configManager.Settings.ColorMode);
                _taskbarOverlay.SetDisplay(
                    _configManager.Settings.TaskbarDisplay.Metrics,
                    _configManager.Settings.TaskbarDisplay.ShowPercentSign,
                    _configManager.Settings.TaskbarDisplay.Bars);
                _taskbarOverlay.SetHorizontalOffsets(
                    _configManager.Settings.TaskbarDisplay.PrimaryHorizontalOffset,
                    _configManager.Settings.TaskbarDisplay.HorizontalOffset);
                _taskbarOverlay.SetAllMonitors(_configManager.Settings.TaskbarDisplay.AllMonitors);
                _taskbarOverlay.SetEnabled(_configManager.Settings.TaskbarDisplay.Enabled);
                _taskbarOverlay.SetEffectsEnabled(EffectsEnabled);
                _taskbarOverlay.SetEffectSoundsEnabled(_configManager.Settings.TaskbarDisplay.EffectSounds);
                // Re-judge now: the colour mode may have changed, or the effects just came on.
                EvaluateTaskbarEffects();

                // Start/stop update checks live to match the toggle; check immediately when
                // newly enabled so the user doesn't wait up to a day for the first result.
                if (_configManager.Settings.CheckForUpdates)
                {
                    if (!_updateTimer.Enabled)
                    {
                        _updateTimer.Start();
                        _ = CheckForUpdatesAsync(manual: false);
                    }
                }
                else
                {
                    _updateTimer.Stop();
                }
            }
        }
        finally
        {
            _settingsOpen = false;
        }
    }

    /// <summary>
    /// Shows one alert through both channels a real one uses — the desktop balloon, and,
    /// when a push topic is configured, ntfy — so <see cref="AlertManager"/>'s callback and
    /// the "Send test alert" menu item exercise identical delivery code, not a parallel copy
    /// that could silently drift from what real alerts actually do.
    /// </summary>
    private void ShowAlert(string title, string text, ToolTipIcon icon)
    {
        _notifyIcon.ShowBalloonTip(5000, title, text, icon);
        _pushNotifier.Notify(_configManager.Settings.Notifications, title, text);
    }

    /// <summary>Snoozes alert notifications for <paramref name="duration"/> from now.</summary>
    private void Snooze(TimeSpan duration) => SetSnooze(DateTimeOffset.UtcNow + duration);

    /// <summary>
    /// Snoozes until the 5-hour window resets. When the reset time is unknown or already past
    /// (idle window), falls back to 5 hours from now. For an idle window that's a floor, not
    /// exact — the next window starts on first API use, so the real reset can be later and
    /// the snooze simply expires early (#61 made idle a first-class state).
    /// </summary>
    private void SnoozeUntilReset()
    {
        var resetAt = _monitor.LastUsage?.FiveHour?.ResetAt;
        var now = DateTimeOffset.UtcNow;
        SetSnooze(resetAt is { } r && r > now ? r : now + TimeSpan.FromHours(5));
    }

    private void ResumeAlerts() => SetSnooze(null);

    // Menu clicks run on the UI thread (the _configManager.Update contract).
    private void SetSnooze(DateTimeOffset? until)
    {
        _configManager.Update(_configManager.Settings with
        {
            Notifications = _configManager.Settings.Notifications with { SnoozeUntil = until },
        });
        _logger.Info(until is { } u
            ? $"Alerts snoozed until {u:u}."
            : "Alerts resumed.");
    }

    // The submenu header doubles as the snoozed-state indicator; recomputed on each menu
    // open (no timer needed — the text only matters while the menu is visible).
    private void UpdateSnoozeMenu()
    {
        var now = DateTimeOffset.UtcNow;
        var until = _configManager.Settings.Notifications.SnoozeUntil;
        var snoozed = _configManager.Settings.Notifications.IsSnoozed(now);
        _snoozeMenu.Text = snoozed
            ? $"Alerts snoozed — {IconRenderer.FormatTaskbarCountdown(until - now)} left"
            : "Snooze notifications";
        _resumeAlertsItem.Visible = snoozed;
        _resumeSeparator.Visible = snoozed;
    }

    private void ShowUsageBreakdown()
    {
        // Same stacking guard as ShowSettings/ShowAbout: an ownerless ShowDialog
        // doesn't disable the tray menu, so the user could pile up copies.
        if (_breakdownOpen)
            return;

        _breakdownOpen = true;
        try
        {
            using var form = new UsageBreakdownForm(
                _localUsage, _logger, _limitLogStore, _driftMonitor.Acknowledge);
            form.ShowDialog();
        }
        finally
        {
            _breakdownOpen = false;
        }
    }

    /// <summary>
    /// Budget check, run after every transcript scan (issue #74). Evaluation is
    /// pure (<see cref="BudgetAlerts"/>); this handler owns the UI-thread
    /// marshaling, the snooze/notifications gate, showing the balloons, and
    /// persisting the once-per-period latch. While snoozed nothing latches, and
    /// because period cost only grows, a crossed threshold still fires on the
    /// first scan after the snooze expires.
    /// </summary>
    private void OnLocalScanCompleted(object? sender, EventArgs e)
    {
        if (_disposed) return;

        _syncContext.Post(_ =>
        {
            if (_disposed) return;

            var settings = _configManager.Settings;
            if (!settings.Budgets.DailyEnabled && !settings.Budgets.WeeklyEnabled)
                return;
            if (!settings.Notifications.Enabled || settings.Notifications.IsSnoozed(DateTimeOffset.UtcNow))
                return;

            var totals = _localUsage.BudgetTotals();
            if (totals is null)
                return;

            var (state, alerts) = BudgetAlerts.Evaluate(totals, settings.Budgets, settings.BudgetAlertState);

            foreach (var alert in alerts)
                _logger.Info($"Budget alert: {alert.Title} — {alert.Text}");

            // NotifyIcon shows one balloon at a time — a second call replaces
            // the first instantly. When daily and weekly cross on the same scan
            // (both latch regardless), combine them so neither is lost.
            if (alerts.Count == 1)
            {
                _notifyIcon.ShowBalloonTip(5000, alerts[0].Title, alerts[0].Text, alerts[0].Icon);
            }
            else if (alerts.Count > 1)
            {
                var worstIcon = alerts.Max(a => a.Icon);
                var text = string.Join("\n", alerts.Select(a => a.Text));
                _notifyIcon.ShowBalloonTip(5000, "Budget alerts", text, worstIcon);
            }

            // Runs on the UI thread (the _configManager.Update contract).
            if (!Equals(state, settings.BudgetAlertState))
                _configManager.Update(_configManager.Settings with { BudgetAlertState = state });
        }, null);
    }

    private void ShowAbout()
    {
        // Same stacking guard as ShowSettings: an ownerless ShowDialog doesn't disable the
        // tray menu, so without this the user could pile up identical About dialogs.
        if (_aboutOpen)
            return;

        _aboutOpen = true;
        try
        {
            // A themed dialog instead of a MessageBox so the repo link is clickable (#86).
            using var dialog = new AboutDialog(
                FormatVersion(CurrentVersion), MonitorStatusText.Describe(_monitor.Status));
            dialog.ShowDialog();
        }
        finally
        {
            _aboutOpen = false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _logger.Info("ClaudeMon shutting down.");
        _sessionWatcher.Dispose();
        _updateTimer.Stop();
        _updateCts.Cancel();
        _updateTimer.Dispose();
        _updateCts.Dispose();
        _updateChecker.Dispose();
        _updateInstaller.Dispose();
        _monitor.Dispose();
        _localUsage.Dispose();
        _apiClient.Dispose();
        _serviceStatusClient.Dispose();
        _tokenRefresher.Dispose();
        _pushNotifier.Dispose();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _flyout.Dispose();
        _taskbarOverlay.Dispose();
    }
}
