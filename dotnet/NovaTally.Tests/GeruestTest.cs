using NovaTally.Core;

namespace NovaTally.Tests;

public class GeruestTest
{
    [Fact]
    public void AppName_ist_gesetzt() => Assert.Equal("NovaTally", AppInfo.AppName);
}
