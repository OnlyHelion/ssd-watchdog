using SsdWatchdog.Detection;
using SsdWatchdog.Signatures;

namespace SsdWatchdog.Tests.Detection;

/// <summary>
/// Signature-match tests at the Detection Engine seam (ticket #4): a Runaway
/// writer matched to a Signature is named (bug + one fix action), turns the
/// drive red, and fires exactly one alert; unknown writers keep the generic
/// amber rules. Driven by scripted observations + the fake clock, per the
/// engine-test convention.
/// </summary>
public class SignatureMatchTests
{
    private const double OneMBps = 1_000_000;

    private static Signature NvidiaSignature() => new()
    {
        Id = "nvidia-nvlog-rewrite",
        Software = "NVIDIA graphics driver",
        Confidence = SignatureConfidence.VendorConfirmed,
        Processes = ["NVDisplay.Container"],
        Fix = new SignatureFix { Version = "621.40", Action = "Update your NVIDIA driver to 621.40 or newer." },
    };

    [Fact]
    public void RunawayWriterMatchingSignatureIsNamedWithOneFixAction()
    {
        var h = new EngineHarness(signatures: [NvidiaSignature()]);
        var processes = new[] { new ProcessWriteRate("NVDisplay.Container#1", 2 * OneMBps) };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives);

        // The generic sustained-idle incident is REPLACED by the named one:
        // one notification per incident, no duplicate alert.
        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.SignatureMatch, incident.Kind);
        Assert.Equal("signature-match:NVDisplay.Container", incident.Id);
        Assert.Equal("NVDisplay.Container", incident.Subject);
        Assert.Equal("C:", incident.Drive);
        Assert.Equal("NVDisplay.Container#1", incident.TopWriterProcess);

        var alert = Assert.Single(h.AllAlerts);
        Assert.Same(incident, alert.Incident);
        var match = alert.Signature;
        Assert.NotNull(match);
        Assert.Equal("nvidia-nvlog-rewrite", match!.SignatureId);
        Assert.Equal("NVIDIA graphics driver", match.Software);
        Assert.True(match.VendorConfirmed);
        Assert.Equal("Update your NVIDIA driver to 621.40 or newer.", match.FixAction);
        Assert.Equal("C:", match.Drive);

        // The result carries the active match for the view.
        var resultMatch = Assert.Single(h.Results[^1].SignatureMatches);
        Assert.Equal("nvidia-nvlog-rewrite", resultMatch.SignatureId);

        // Signature-confirmed problems are red (KnownProblem), not amber.
        var status = Assert.Single(h.Results[^1].DriveStatuses);
        Assert.Equal(DriveState.KnownProblem, status.State);
    }

    [Fact]
    public void UnknownWriterWithoutSignatureStaysGenericAmber()
    {
        var h = new EngineHarness(signatures: [NvidiaSignature()]);
        var processes = new[] { new ProcessWriteRate("mystery.exe", 2 * OneMBps) };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives);

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.SustainedIdleWrite, incident.Kind);
        Assert.Equal("sustained-idle-write:C:", incident.Id);
        Assert.Null(Assert.Single(h.AllAlerts).Signature);
        Assert.Empty(h.Results[^1].SignatureMatches);
        Assert.Equal(DriveState.WritingTooMuch, Assert.Single(h.Results[^1].DriveStatuses).State);
    }

    [Fact]
    public void SharedHostWriterNeedsArtifactEvidenceToBeNamed()
    {
        var signature = new Signature
        {
            Id = "adobe-acrobat-browser-extension",
            Software = "Adobe Acrobat browser extension",
            Confidence = SignatureConfidence.ReportBased,
            Processes = ["chrome"],
            RequireArtifactEvidence = true,
            Artifacts = [@"%LOCALAPPDATA%\Google\Chrome\User Data\*\Local Extension Settings\efaidnbmnnibpcajpcglclefindmkaj"],
            Fix = new SignatureFix { Action = "Disable or remove the Adobe Acrobat extension in your browser." },
        };
        // The template's %LOCALAPPDATA% expands on the running machine, so
        // the fixture hit must use the same base (as the production watcher
        // would produce).
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var hit = new ArtifactHit(Path.Combine(
            localAppData,
            @"Google\Chrome\User Data\Default\Local Extension Settings\efaidnbmnnibpcajpcglclefindmkaj"));
        var processes = new[] { new ProcessWriteRate("chrome#4", 5 * OneMBps) };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        // With the extension's artifact showing activity: named.
        var h = new EngineHarness(signatures: [signature]);
        h.RunTicks(61, processes, drives, artifactHits: [hit]);
        Assert.Equal(IncidentKind.SignatureMatch, Assert.Single(h.AllIncidents).Kind);

        // Without artifact evidence: the browser stays a generic anomaly.
        var h2 = new EngineHarness(signatures: [signature]);
        h2.RunTicks(61, processes, drives);
        var incident = Assert.Single(h2.AllIncidents);
        Assert.Equal(IncidentKind.SustainedIdleWrite, incident.Kind);
    }

    [Fact]
    public void ProcessNamesIgnoreExeAndInstanceSuffixesAndCase()
    {
        var signature = new Signature
        {
            Id = "amd-atieclxx-eeudumps",
            Software = "AMD graphics software",
            Confidence = SignatureConfidence.VendorConfirmed,
            Processes = ["atieclxx"],
            Fix = new SignatureFix { Action = "Update AMD Software (Adrenalin) to the latest version." },
        };
        var h = new EngineHarness(signatures: [signature]);

        // PDH reports instance names with #N suffixes; .exe may or may not be
        // present; case varies. All must match the curated process name.
        h.RunTicks(61, [new ProcessWriteRate("ATIECLXX.EXE#3", 2 * OneMBps)], [new DriveWriteRate("C:", OneMBps)]);

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.SignatureMatch, incident.Kind);
        Assert.Equal("signature-match:atieclxx", incident.Id);
    }

    [Fact]
    public void NamedProblemPersistsUntilDismissedAndRefiresAfterAFreshEpisode()
    {
        var h = new EngineHarness(signatures: [NvidiaSignature()]);
        var processes = new[] { new ProcessWriteRate("NVDisplay.Container#1", 2 * OneMBps) };
        var drives = new[] { new DriveWriteRate("C:", OneMBps) };

        h.RunTicks(61, processes, drives);
        var incident = Assert.Single(h.AllIncidents);

        // Still writing: the named problem persists, no new notification.
        h.RunTicks(120, processes, drives);
        Assert.Single(h.AllIncidents);
        Assert.Single(h.AllAlerts);
        Assert.Single(h.Results[^1].SignatureMatches);

        // Dismiss: the named problem goes away.
        Assert.True(h.Engine.Dismiss(incident.Id));
        h.Tick(processes, drives);
        Assert.Empty(h.Results[^1].SignatureMatches);

        // A fresh sustained episode re-fires it (once).
        h.RunTicks(61, processes, drives);
        Assert.Equal(2, h.AllIncidents.Count);
        Assert.Equal(2, h.AllAlerts.Count);
    }

    [Fact]
    public void BudgetExceedingProcessMatchingSignatureIsNamed()
    {
        var signature = new Signature
        {
            Id = "test-budget-signature",
            Software = "Backup software",
            Confidence = SignatureConfidence.ReportBased,
            Processes = ["backup.exe"],
            Fix = new SignatureFix { Action = "Check the backup software's settings." },
        };
        var h = new EngineHarness(signatures: [signature]);
        // DELIBERATE UPDATE (code-review finding 2): 200 MB/s = 12 GB per 60 s,
        // so the 100 GB budget crosses on the 10th tick - BEFORE the
        // per-process sustained window expires (tick 11). That keeps this
        // test's stated intent: the BUDGET path is what names the writer.
        var processes = new[] { new ProcessWriteRate("backup.exe", 200_000_000) };
        var drives = new[] { new DriveWriteRate("C:", 1_000) };
        var step = TimeSpan.FromSeconds(60);

        h.RunTicks(18, processes, drives, step: step);

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.SignatureMatch, incident.Kind);
        Assert.Equal("signature-match:backup.exe", incident.Id);
        Assert.Null(incident.Drive); // budget incidents have no drive attribution in v1
        Assert.NotNull(Assert.Single(h.AllAlerts).Signature);
    }

    [Fact]
    public void ASignaturedWriterBelowTheTopWriterIsStillNamed()
    {
        // The drive episode's Signature search considers every writer
        // candidate, not just the top writer (code-review finding 2): chrome
        // is the biggest writer, but the NVIDIA driver below it is the known
        // bug - it gets named and the drive turns red. Both tracked writers
        // stay under the rate threshold here (the drive counter also sees
        // untracked writes), so the per-process rule has no part to play:
        // the candidate-wide search is what names the bug.
        var h = new EngineHarness(signatures: [NvidiaSignature()]);
        var processes = new[]
        {
            new ProcessWriteRate("chrome.exe", 900_000),           // top writer, no signature
            new ProcessWriteRate("NVDisplay.Container#1", 830_000), // ~3 GB/h: the known bug
        };
        var drives = new[] { new DriveWriteRate("C:", 5 * OneMBps) };

        h.RunTicks(61, processes, drives);

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.SignatureMatch, incident.Kind);
        Assert.Equal("signature-match:NVDisplay.Container", incident.Id);
        Assert.Equal("NVDisplay.Container", incident.Subject);
        Assert.Equal("C:", incident.Drive);
        Assert.Equal("chrome.exe", incident.TopWriterProcess); // the biggest writer behind the episode

        var alert = Assert.Single(h.AllAlerts);
        Assert.NotNull(alert.Signature);

        var status = Assert.Single(h.Results[^1].DriveStatuses);
        Assert.Equal(DriveState.KnownProblem, status.State);
    }

    [Fact]
    public void ASustainedIdleProcessMatchingASignatureIsNamed()
    {
        // The per-process rule resolves Signature matches too: a writer above
        // the threshold while the PC is idle, with no drive episode in play,
        // is named (bug + one fix action) instead of staying a generic
        // anomaly.
        var h = new EngineHarness(signatures: [NvidiaSignature()]);
        var processes = new[] { new ProcessWriteRate("NVDisplay.Container#1", 2 * OneMBps) };

        h.RunTicks(61, processes); // no drives: the drive-level rule cannot fire

        var incident = Assert.Single(h.AllIncidents);
        Assert.Equal(IncidentKind.SignatureMatch, incident.Kind);
        Assert.Equal("signature-match:NVDisplay.Container", incident.Id);
        Assert.Null(incident.Drive); // v1: no per-process drive attribution
        Assert.NotNull(Assert.Single(h.AllAlerts).Signature);
    }
}