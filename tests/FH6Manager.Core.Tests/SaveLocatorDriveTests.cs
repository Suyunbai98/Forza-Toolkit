using FH6Manager.Core.Save;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class SaveLocatorDriveTests
{
    [Fact]
    public void ScansAllFixedReadyDrivesInsteadOfHardcodedLetters()
    {
        var roots = SaveLocator.FixedDriveRoots().ToList();
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory);

        Assert.NotEmpty(roots);
        Assert.Contains(systemRoot, roots);
        Assert.Equal(roots.Count, roots.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
