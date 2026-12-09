using SsdWatchdog.Startup;
using Xunit;

namespace SsdWatchdog.Tests;

/// <summary>
/// Tests for the first-run "start with Windows" offer (ticket 9 seam).
///
/// The seam is <see cref="FirstRunStartupOffer"/> over fakes of the two things
/// it touches: the first-run marker (has the offer already been made?) and the
/// start-with-Windows entry (the per-user HKCU Run key). The offer decides
/// whether to show the toggle and which operations to request; the registry
/// and file-marker adapters themselves are thin and verified by hand.
/// </summary>
public class FirstRunStartupOfferTests
{
    private sealed class FakeFirstRunMarker : IFirstRunMarker
    {
        public bool Completed { get; private set; }
        public int MarkCalls { get; private set; }

        public bool HasCompletedFirstRun => Completed;

        public void MarkFirstRunComplete()
        {
            Completed = true;
            MarkCalls++;
        }
    }

    private sealed class FakeStartWithWindowsEntry : IStartWithWindowsEntry
    {
        public bool Enabled { get; set; }
        public List<bool> SetCalls { get; } = [];

        public bool IsEnabled => Enabled;

        public void SetEnabled(bool enabled)
        {
            Enabled = enabled;
            SetCalls.Add(enabled);
        }
    }

    [Fact]
    public void OffersTheToggleOnFirstRun()
    {
        var offer = new FirstRunStartupOffer(new FakeFirstRunMarker(), new FakeStartWithWindowsEntry());

        Assert.True(offer.ShouldOffer);
    }

    [Fact]
    public void DoesNotOfferAgainAfterFirstRun()
    {
        var marker = new FakeFirstRunMarker();
        marker.MarkFirstRunComplete();
        var offer = new FirstRunStartupOffer(marker, new FakeStartWithWindowsEntry());

        Assert.False(offer.ShouldOffer);
    }

    [Fact]
    public void TogglingOnEnablesStartWithWindows()
    {
        var entry = new FakeStartWithWindowsEntry();
        var offer = new FirstRunStartupOffer(new FakeFirstRunMarker(), entry);

        offer.ApplyStartWithWindows(true);

        Assert.Equal([true], entry.SetCalls);
        Assert.True(entry.IsEnabled);
    }

    [Fact]
    public void TogglingOffDisablesStartWithWindows()
    {
        var entry = new FakeStartWithWindowsEntry { Enabled = true };
        var offer = new FirstRunStartupOffer(new FakeFirstRunMarker(), entry);

        offer.ApplyStartWithWindows(false);

        Assert.Equal([false], entry.SetCalls);
        Assert.False(entry.IsEnabled);
    }

    [Fact]
    public void TogglingAloneDoesNotCompleteFirstRun()
    {
        // The offer stays pending until the dialog closes: flipping the toggle
        // must not silently consume the one-time offer.
        var marker = new FakeFirstRunMarker();
        var offer = new FirstRunStartupOffer(marker, new FakeStartWithWindowsEntry());

        offer.ApplyStartWithWindows(true);

        Assert.Equal(0, marker.MarkCalls);
        Assert.True(offer.ShouldOffer);
    }

    [Fact]
    public void ClosingTheOfferMarksFirstRunComplete()
    {
        var marker = new FakeFirstRunMarker();
        var offer = new FirstRunStartupOffer(marker, new FakeStartWithWindowsEntry());

        offer.MarkOffered();

        Assert.Equal(1, marker.MarkCalls);
        Assert.False(offer.ShouldOffer);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ToggleInitialStateReflectsCurrentStartupState(bool enabled)
    {
        var entry = new FakeStartWithWindowsEntry { Enabled = enabled };
        var offer = new FirstRunStartupOffer(new FakeFirstRunMarker(), entry);

        Assert.Equal(enabled, offer.IsStartWithWindowsEnabled);
    }
}