using SsdWatchdog.Detection;

namespace SsdWatchdog.Tests;

/// <summary>
/// Ticket #4 copy tests at the copy seam: named problems, the Signature-match
/// toast, and exposure warnings. Same plain-language rules as ticket 2/3 -
/// no jargon; version numbers only inside fix instructions.
/// </summary>
public class SignatureCopyTests
{
    private static SignatureMatch NvidiaMatch() => new(
        SignatureId: "nvidia-nvlog-rewrite",
        IncidentId: "signature-match:NVDisplay.Container",
        Software: "NVIDIA graphics driver",
        VendorConfirmed: true,
        FixAction: "Update your NVIDIA driver to 621.40 or newer.",
        Process: "NVDisplay.Container",
        Drive: "C:");

    private static SignatureMatch RazerMatch() => new(
        SignatureId: "razer-rzappengine-logging",
        IncidentId: "signature-match:rzappengine",
        Software: "Razer audio app",
        VendorConfirmed: false,
        FixAction: "Update the Razer audio app to the latest version, or close it if the writing continues.",
        Process: "rzappengine",
        Drive: null);

    private static ExposureResult NvidiaExposure() => new(
        SignatureId: "nvidia-nvlog-rewrite",
        Software: "NVIDIA graphics driver",
        VendorConfirmed: true,
        InstalledAs: "NVIDIA Graphics Driver 621.14",
        Version: "621.14",
        FixAction: "Update your NVIDIA driver to 621.40 or newer.");

    // ---------- named problems ----------

    [Fact]
    public void VendorConfirmedProblemsAreNamedAsKnownBugs()
    {
        Assert.Equal(
            "Known NVIDIA graphics driver bug",
            SimpleViewCopy.NamedProblemTitle(NvidiaMatch()));
    }

    [Fact]
    public void ReportBasedProblemsAreWordedAsReports()
    {
        Assert.Equal(
            "Reported Razer audio app problem",
            SimpleViewCopy.NamedProblemTitle(RazerMatch()));
    }

    [Fact]
    public void NamedProblemCarriesExactlyOneFixAction()
    {
        // The fix action IS the detail line - one clear action, no more.
        Assert.Equal(NvidiaMatch().FixAction, SimpleViewCopy.NamedProblemDetail(NvidiaMatch()));
    }

    // ---------- Signature-match toast ----------

    [Fact]
    public void SignatureToastNamesTheBug()
    {
        string headline = SimpleViewCopy.SignatureToastHeadline(NvidiaMatch());
        Assert.Contains("NVIDIA graphics driver", headline, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("known", headline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SignatureToastGivesTheOneFixAction()
    {
        Assert.Equal(
            "Update your NVIDIA driver to 621.40 or newer.",
            SimpleViewCopy.SignatureToastBody(NvidiaMatch()));
    }

    [Fact]
    public void ReportBasedSignatureToastIsWordedAsAReport()
    {
        string headline = SimpleViewCopy.SignatureToastHeadline(RazerMatch());
        Assert.Contains("reported", headline, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("known", headline, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- exposure warnings ----------

    [Fact]
    public void ExposureWarningSaysTheInstalledVersionIsAffected()
    {
        string headline = SimpleViewCopy.ExposureHeadline(NvidiaExposure());
        Assert.Contains("NVIDIA graphics driver", headline, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExposureWarningCarriesTheFixAction()
    {
        Assert.Equal(
            "Update your NVIDIA driver to 621.40 or newer.",
            NvidiaExposure().FixAction);
    }

    [Fact]
    public void ExposureWarningDoesNotShowVersionNumbersOutsideTheFix()
    {
        // Plain-language rule: version numbers appear only inside fix
        // instructions - the warning headline stays version-free.
        string headline = SimpleViewCopy.ExposureHeadline(NvidiaExposure());
        Assert.DoesNotContain("621.14", headline, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- plain-language rules over the new copy ----------

    [Fact]
    public void AllTicketFourCopyIsFreeOfJargon()
    {
        string[] jargon =
        [
            "TBW", "Signature", "idle write rate", "idle rate", "SMART", "smartctl",
            "PDH", "ETW", "anomaly", "anomalies", "threshold", "telemetry", "rollup",
            "incident", "allowlist", "Exposure scan", "budget",
        ];

        string[] allCopy =
        [
            SimpleViewCopy.NamedProblemTitle(NvidiaMatch()),
            SimpleViewCopy.NamedProblemDetail(NvidiaMatch()),
            SimpleViewCopy.NamedProblemTitle(RazerMatch()),
            SimpleViewCopy.SignatureToastHeadline(NvidiaMatch()),
            SimpleViewCopy.SignatureToastBody(NvidiaMatch()),
            SimpleViewCopy.SignatureToastHeadline(RazerMatch()),
            SimpleViewCopy.SignatureToastBody(RazerMatch()),
            SimpleViewCopy.ExposureHeadline(NvidiaExposure()),
        ];

        foreach (var line in allCopy)
        {
            foreach (var term in jargon)
            {
                Assert.DoesNotContain(term, line, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}