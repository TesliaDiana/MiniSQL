using FluentAssertions;
using MiniSQL.Core;
using MiniSQL.Core.Storage;
using Xunit;

namespace MiniSQL.Tests.Storage;

public class LruReplacerTests
{
    [Fact]
    public void TryEvict_OnEmptyReplacer_ShouldReturnFalseWithInvalidPageId()
    {
        var replacer = new LruReplacer();

        replacer.TryEvict(out uint pageId).Should().BeFalse();

        pageId.Should().Be(EngineConstants.InvalidPageId);
    }

    [Fact]
    public void TryEvict_ShouldReturnPagesInUnpinOrderAndRemoveThem()
    {
        var replacer = new LruReplacer();
        replacer.Unpin(5);
        replacer.Unpin(7);
        replacer.Unpin(6);

        replacer.TryEvict(out uint first).Should().BeTrue();
        replacer.TryEvict(out uint second).Should().BeTrue();
        replacer.TryEvict(out uint third).Should().BeTrue();

        first.Should().Be(5);
        second.Should().Be(7);
        third.Should().Be(6);
        replacer.TryEvict(out _).Should().BeFalse();
    }

    [Fact]
    public void Unpin_OfAlreadyTrackedPage_ShouldMoveItToMostRecentPosition()
    {
        var replacer = new LruReplacer();
        replacer.Unpin(1);
        replacer.Unpin(2);
        replacer.Unpin(1);

        replacer.TryEvict(out uint first).Should().BeTrue();
        replacer.TryEvict(out uint second).Should().BeTrue();

        first.Should().Be(2);
        second.Should().Be(1);
        replacer.TryEvict(out _).Should().BeFalse();
    }

    [Fact]
    public void Pin_ShouldRemoveCandidateAndIgnoreUnknownPages()
    {
        var replacer = new LruReplacer();
        replacer.Unpin(1);
        replacer.Unpin(2);

        replacer.Pin(1);
        replacer.Pin(99);

        replacer.TryEvict(out uint evicted).Should().BeTrue();
        evicted.Should().Be(2);
        replacer.TryEvict(out _).Should().BeFalse();
    }

    [Fact]
    public void Unpin_AfterPinOrEviction_ShouldTrackPageAgainAsMostRecent()
    {
        var replacer = new LruReplacer();
        replacer.Unpin(1);
        replacer.Unpin(2);
        replacer.Pin(1);
        replacer.Unpin(1);

        replacer.TryEvict(out uint first).Should().BeTrue();
        first.Should().Be(2);

        replacer.Unpin(2); // уже витіснену сторінку можна відстежувати знову

        replacer.TryEvict(out uint second).Should().BeTrue();
        replacer.TryEvict(out uint third).Should().BeTrue();
        second.Should().Be(1);
        third.Should().Be(2);
    }
}
