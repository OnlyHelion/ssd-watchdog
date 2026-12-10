using SsdWatchdog.Detection;
using SsdWatchdog.Signatures;

namespace SsdWatchdog.Tests.Detection;

/// <summary>
/// Idle-writer presentation tests (ticket #3 hand-check round 1): the engine
/// payload the views paint the amber "writing while idle" chip from.
///
/// The hand-check found the chip on EVERY writer with any activity - 0.0 and
/// 0.1-0.3 MB/s rows included - because the view derived it from "any write
/// while the PC is idle". The engine's truth is narrower: a writer is an idle
/// writer when it is at or above the configured idle-rate threshold while the
/// PC is idle, or when an open idle-write episode names it. These tests pin
/// that payload (<see cref="DetectionResult.IdleWritersNow"/>) at the engine
/// seam: scripted observations + fake clock in, emitted decisions out.
/// </summary>
public class IdleWriterPresentationTests
{
    private const double OneMBps = 1_000_000; // spec default idle-rate threshold

    private static Signature NvidiaSignature() => new()
    {
        Id = "nvidia-nvlog-rewrite",
        Software = "NVIDIA graphics driver",
        Confidence = SignatureConfidence.VendorConfirmed,
        Processes = ["NVDisplay.Container"],
        Fix = new SignatureFix { Version = "621.40", Action = "Update your NVIDIA driver to 621.40 or newer." },
    };

    [Fact]
    public void WritersAtOrAboveTheIdleThresholdWhileIdleArePresentedAsIdleWriters()
    {
        // Exactly at the threshold counts ("at or above"); a byte under does
        // not; the allowlisted writer never does, however hard it writes.
        var config = new DetectionConfig { Allowlist = [new AllowlistEntry("chrome.exe")] };
        var harness = new EngineHarness(config);

        var at = harness.Tick(processes: [new ProcessWriteRate("agent.exe", OneMBps)]);
        Assert.Equal(["agent.exe"], at.IdleWritersNow);

        var below = harness.Tick(processes: [new ProcessWriteRate("agent.exe", OneMBps - 1)]);
        Assert.Empty(below.IdleWritersNow);

        var allowlisted = harness.Tick(processes: [new ProcessWriteRate("chrome.exe", 50 * OneMBps)]);
        Assert.Empty(allowlisted.IdleWritersNow);
    }

    [Fact]
    public void SubThresholdStreamsNeverRaiseEpisodesAndNeverPresentAsIdleWriters()
    {
        // Threshold discipline (hand-check round 1): neither the drive-level
        // nor the per-process sustained rule may fire below the configured
        // idle-rate threshold - and the presentation set stays empty too, so
        // a 0.9 MB/s background writer is never painted amber.
        var h = new EngineHarness();
        var processes = new[] { new ProcessWriteRate("indexer.exe", OneMBps - 1) };
        var drives = new[] { new DriveWriteRate("C:", OneMBps - 1) };

        // 30+ minutes of idle writing, one byte per second under.
        h.RunTicks(200, processes, drives);

        Assert.Empty(h.AllIncidents);
        Assert.Empty(h.AllAlerts);
        Assert.All(h.Results, r => Assert.Empty(r.IdleWritersNow));
    }

    [Fact]
    public void BurstyStreamAcrossTheThresholdNeverSustainsAnEpisode()
    {
        // Bursty writer: above threshold one tick, below the next. The
        // sustained windows reset on every sub-threshold sample - cumulative
        // above-threshold time is NOT the rule - and the presentation set is
        // empty on the cool ticks.
        var h = new EngineHarness();
        var hotProcess = new ProcessWriteRate[] { new("bursty.exe", 2 * OneMBps) };
        var coolProcess = new ProcessWriteRate[] { new("bursty.exe", 1_000) };
        var hotDrive = new DriveWriteRate[] { new("C:", 2 * OneMBps) };
        var coolDrive = new DriveWriteRate[] { new("C:", 1_000) };

        for (var i = 0; i < 120; i++)
        {
            var hot = i % 2 == 0;
            var result = h.Tick(
                hot ? hotProcess : coolProcess,
                hot ? hotDrive : coolDrive);

            if (hot)
            {
                Assert.Contains("bursty.exe", result.IdleWritersNow);
            }
            else
            {
                Assert.Empty(result.IdleWritersNow);
            }
        }

        Assert.Empty(h.AllIncidents);
        Assert.Empty(h.AllAlerts);
    }

    [Fact]
    public void WritingWhileThePcIsInUseIsNotAnIdleWrite()
    {
        var h = new EngineHarness();

        var result = h.Tick(
            processes: [new ProcessWriteRate("agent.exe", 50 * OneMBps)],
            isIdle: false);

        Assert.Empty(result.IdleWritersNow);
    }

    [Fact]
    public void WritersNamedByAnOpenIdleWriteEpisodeStayPresentedUntilDismissed()
    {
        // Incidents persist until dismissed (spec user story 18): while the
        // episode is open the engine's truth keeps naming its writer, even
        // once that writer has gone quiet.
        var h = new EngineHarness();
        var culprit = new[] { new ProcessWriteRate("bad.exe", 5 * OneMBps) };
        var hot = new[] { new DriveWriteRate("C:", 5 * OneMBps) };

        h.RunTicks(61, culprit, hot); // the drive episode fires, naming bad.exe
        Assert.Equal("bad.exe", Assert.Single(h.AllIncidents).TopWriterProcess);

        var quietProcess = new[] { new ProcessWriteRate("bad.exe", 0) };
        var quietDrive = new[] { new DriveWriteRate("C:", 1_000) };
        var stillNamed = h.Tick(quietProcess, quietDrive);
        Assert.Contains("bad.exe", stillNamed.IdleWritersNow);

        // Dismissal ends the episode - and with it the naming.
        Assert.True(h.Engine.Dismiss(Assert.Single(h.AllIncidents).Id));
        var afterDismiss = h.Tick(quietProcess, quietDrive);
        Assert.DoesNotContain("bad.exe", afterDismiss.IdleWritersNow);
    }

    [Fact]
    public void ASignatureConfirmedIdleWriteEpisodeKeepsNamingItsWriter()
    {
        // A Signature-confirmed incident replaces the generic one for the
        // SAME idle-write episode - the naming (and the presentation) must
        // survive the replacement.
        var h = new EngineHarness(signatures: [NvidiaSignature()]);
        var culprit = new[] { new ProcessWriteRate("NVDisplay.Container#1", 2 * OneMBps) };
        var hot = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, culprit, hot);
        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.SignatureMatch, incident.Kind);

        var quiet = h.Tick([new ProcessWriteRate("NVDisplay.Container#1", 0)], [new DriveWriteRate("C:", 1_000)]);
        Assert.Contains("NVDisplay.Container#1", quiet.IdleWritersNow);
    }

    [Fact]
    public void ABudgetEpisodeDoesNotMakeItsWriterAnIdleWriter()
    {
        // A daily-budget episode is NOT an idle-write episode: it must not
        // paint the amber "writing while idle" presentation. The writer stays
        // below the idle-rate threshold here, so the rate condition cannot
        // leak the writer in either.
        var config = new DetectionConfig { DailyBudgetBytes = 10_000_000 }; // 10 MB
        var h = new EngineHarness(config);
        var processes = new[] { new ProcessWriteRate("backup.exe", 500_000) }; // 30 MB per 60 s tick
        var drives = new[] { new DriveWriteRate("C:", 1_000) };
        var step = TimeSpan.FromSeconds(60);

        h.Tick(processes, drives, step: step); // primes the rate
        h.Tick(processes, drives, step: step); // 30 MB > 10 MB budget -> fires

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.DailyBudgetExceeded, incident.Kind);
        Assert.Empty(h.Results[^1].IdleWritersNow);
    }

    [Fact]
    public void InstanceIdentitiesAreKeptSeparateInTheIdleWriterSet()
    {
        // The leaderboard rows are per PDH instance ("msedge#3" vs "msedge#14"):
        // the set must carry raw names so a sibling's activity cannot paint
        // this row - the same reason the row's live rate is keyed raw.
        var h = new EngineHarness();

        var result = h.Tick(processes:
        [
            new ProcessWriteRate("msedge#3", 2 * OneMBps),
            new ProcessWriteRate("msedge#14", 1_000),
        ]);

        Assert.Equal(["msedge#3"], result.IdleWritersNow);
    }
}