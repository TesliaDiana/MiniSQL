using FluentAssertions;
using MiniSQL.Core;
using Xunit;

namespace MiniSQL.Tests;

public class SmokeTests
{
    [Fact]
    public void EngineConstants_ShouldMatchStorageSpecification()
    {
        EngineConstants.MagicSignature.Should().Be("MSQL");
        EngineConstants.PageSize.Should().Be(4096);
        EngineConstants.InvalidPageId.Should().Be(0xFFFFFFFFu);
    }
}
