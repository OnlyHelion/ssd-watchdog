using System.Diagnostics;
using System.IO;
using SsdWatchdog.Config;
using SsdWatchdog.DeepScan;
using SsdWatchdog.Monitoring;
using SsdWatchdog.Persistence;

namespace SsdWatchdog;

/// <summary>
/// The Deep-scan entry modes' App half (ticket #24): the elevated collector
/// mode and the headless verification hooks, as their own partial-class file
/// (code-review finding - the divergent change: the headless entry-mode block
/// is a distinct concern from the composition root's tray/monitoring wiring;
/// the branch in <see cref="App.OnStartup"/> calls into these methods).
/// Mechanical move - behaviour identical.
/// </summary>
public partial class App
{
    // ---------- Deep-scan entry modes (ticket #24) ----------

    /// <summary>
    /// Collector mode: the app's own binary relaunched ELEVATED with the
    /// helper argument. No window, no tray, no monitoring - the collector owns
    /// the named ETW session and streams semantic write events to the app's
    /// pipe (it never touches the store). The process exits when the collector
    /// does: a shutdown result, the app-gone grace expiry, or a fatal start
    /// (e.g. elevation denied - the Enable flow's pipe wait reports that).
    /// </summary>
    private void RunCollectorMode(string[] args)
    {
        bool registerLogonTask = DeepScanEntryArgs.HasRegisterLogonTaskFlag(args);
        string exePath = Environment.ProcessPath ?? string.Empty;

        _ = Task.Run(async () =>
        {
            try
            {
                await new DeepScanCollector(exePath, registerLogonTask).RunAsync();
            }
            finally
            {
                // The collector exited: nothing left for this process to do.
                // Shutdown is explicit (ShutdownMode=OnExplicitShutdown) and
                // must run on the UI thread.
                _ = Dispatcher.BeginInvoke(new Action(Shutdown));
            }
        });
    }

    /// <summary>
    /// The headless verification hooks (ticket #24: "hardware verification
    /// may drive the mechanism directly"): the Enable/Disable flows without a
    /// UI. Enable launches the collector (one UAC), reports its result, and -
    /// when Enable succeeded - HOSTS the session: the client loop stays alive
    /// (the collector outlives app restarts; THIS process is the app side for
    /// the run) and the harness triggers Disable by creating the sentinel
    /// file. Disable drives the Disable flow against a possibly-running
    /// collector (within its grace window) and exits. No window, no tray, no
    /// monitoring.
    /// </summary>
    private void RunHeadlessDeepScanMode(string[] args, DeepScanEntryMode mode)
    {
        string? sentinelPath = DeepScanEntryArgs.TryGetDisableSentinelPath(args);

        _ = Task.Run(async () =>
        {
            try
            {
                if (mode == DeepScanEntryMode.Enable)
                {
                    await RunHeadlessEnableAsync(sentinelPath);
                }
                else
                {
                    await RunHeadlessDisableAsync(sentinelPath);
                }
            }
            catch (Exception ex)
            {
                // The hooks are verification tools: an unexpected failure is
                // reported, never a crash into the tray app.
                WriteHeadlessResult(sentinelPath, $"error: {ex.Message}");
            }
            finally
            {
                _ = Dispatcher.BeginInvoke(new Action(Shutdown));
            }
        });
    }

    /// <summary>
    /// The headless Enable flow: the real <see cref="DeepScanController.EnableAsync"/>
    /// (the UAC-cancel branch included), then - on success - the session host.
    /// A restart during verification (the config says enabled) skips the flow:
    /// reconnecting IS the flow, and the buffer continuity across the gap is
    /// what the harness checks.
    /// </summary>
    private async Task RunHeadlessEnableAsync(string? sentinelPath)
    {
        AppConfig appConfig = ConfigFile.Load();
        SqliteStore? store = TryOpenHeadlessStore(appConfig.Persistence);
        if (store is null)
        {
            WriteHeadlessResult(sentinelPath, "error: persistence unavailable - the verification host needs the store");
            return;
        }

        var controller = new DeepScanController(appConfig.Persistence, store, appConfig.DeepScan.Enabled);
        controller.Start();

        DeepScanEnableResult enableResult;
        if (controller.IsEnabled)
        {
            enableResult = new DeepScanEnableResult(
                DeepScanEnableOutcome.Enabled,
                "Deep scan was already enabled; this run hosts the reconnection.");
        }
        else
        {
            enableResult = await controller.EnableAsync();
        }

        WriteHeadlessResult(sentinelPath, $"enable: {enableResult.Outcome}: {enableResult.Detail}");

        if (enableResult.Outcome != DeepScanEnableOutcome.Enabled)
        {
            // Cancelled or failed: nothing changed, nothing to host.
            controller.Stop();
            store.Dispose();
            return;
        }

        await HostDeepScanSessionAsync(appConfig, controller, store, sentinelPath);
    }

    /// <summary>
    /// The headless Disable flow: the real <see cref="DeepScanController.DisableAsync"/>.
    /// The controller starts with the connection desired, so a collector still
    /// alive (the host was killed; the grace window covers it) accepts the
    /// shutdown - including the collector-directed task removal the non-
    /// elevated app may be denied.
    /// </summary>
    private async Task RunHeadlessDisableAsync(string? sentinelPath)
    {
        AppConfig appConfig = ConfigFile.Load();
        SqliteStore? store = TryOpenHeadlessStore(appConfig.Persistence);
        if (store is null)
        {
            WriteHeadlessResult(sentinelPath, "error: persistence unavailable - the Disable flow needs the store");
            return;
        }

        // The enable state is irrelevant to this run (Disable sets it false at
        // the end); what matters is the connection attempt to a live collector.
        var controller = new DeepScanController(appConfig.Persistence, store, initialEnabled: true);
        controller.Start();

        // Give a running collector a moment to accept the connection (the pipe
        // is single-instance: a still-alive host blocks it, and the flow then
        // falls back to the app's own schtasks /delete - reported honestly).
        for (int waited = 0; waited < 20 && !controller.IsCollectorConnected; waited++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        DeepScanDisableResult disableResult = await controller.DisableAsync();
        WriteHeadlessResult(sentinelPath, $"disable: {disableResult.Outcome}: {disableResult.Detail}");

        controller.Stop();
        store.Dispose();
    }

    /// <summary>
    /// The verification host loop: keep the client loop alive (the app side of
    /// the session), accelerate the flush cadence so rollup rows land inside
    /// the run (the real app flushes on its 10-minute interval - the harness
    /// cannot wait that long; the commit path is identical), run the Self-
    /// footprint meter (dogfooding: the collector's ingestion overhead rides
    /// THIS process's writes - Design A), and watch the disable sentinel: the
    /// harness triggers Disable by deleting (if present) then creating the
    /// file, and the host runs the real Disable flow.
    /// </summary>
    private async Task HostDeepScanSessionAsync(
        AppConfig appConfig, DeepScanController controller, SqliteStore store, string? sentinelPath)
    {
        SelfFootprintMeter meter = new(appConfig.Persistence, store);
        try
        {
            using var tick = new PeriodicTimer(TimeSpan.FromSeconds(1));
            int ticks = 0;

            // The sentinel's trigger state: absent at start = armed for the
            // first appearance. The host's own result writes keep the file
            // present; only a delete-then-create cycle re-triggers.
            bool sentinelArmed = sentinelPath is null || !File.Exists(sentinelPath);

            while (await tick.WaitForNextTickAsync())
            {
                ticks++;

                if (ticks % 30 == 0)
                {
                    controller.Flush();
                }

                if (ticks % 10 == 0)
                {
                    meter.Sample(DateTimeOffset.UtcNow);
                }

                if (sentinelPath is null)
                {
                    continue;
                }

                if (File.Exists(sentinelPath))
                {
                    if (sentinelArmed)
                    {
                        // The harness triggered Disable: run the real flow.
                        DeepScanDisableResult disableResult = await controller.DisableAsync();
                        WriteHeadlessResult(sentinelPath, $"disable: {disableResult.Outcome}: {disableResult.Detail}");
                        break;
                    }
                }
                else
                {
                    sentinelArmed = true; // gone: re-arm for the next appearance.
                }
            }
        }
        catch (Exception ex)
        {
            WriteHeadlessResult(sentinelPath, $"error: host loop failed: {ex.Message}");
        }
        finally
        {
            // Persist the day total, flush the pending rows, close the store -
            // in that order (each step writes; the store closes last).
            meter.Dispose();
            controller.Stop();
            store.Dispose();
        }
    }

    private static SqliteStore? TryOpenHeadlessStore(PersistenceConfig persistenceConfig)
    {
        try
        {
            return new SqliteStore(SqliteStore.GetDefaultDatabasePath(), persistenceConfig);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] headless deep-scan: persistence unavailable: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The headless hooks' result reporting: stdout (a harness redirecting the
    /// process output reads it) AND the sentinel file (the harness polls it for
    /// the flow's outcome). Never throws - a verification tool reports however
    /// it can.
    /// </summary>
    private static void WriteHeadlessResult(string? sentinelPath, string result)
    {
        try
        {
            Console.WriteLine($"[ssd-watchdog] {result}");
        }
        catch (Exception)
        {
            // No console (a bare GUI launch): the sentinel carries the result.
        }

        if (sentinelPath is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(sentinelPath)!);
            File.WriteAllText(sentinelPath, result + Environment.NewLine);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[ssd-watchdog] headless deep-scan: could not write the sentinel '{sentinelPath}': {ex.Message}");
        }
    }
}