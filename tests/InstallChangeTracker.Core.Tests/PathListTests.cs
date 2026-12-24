using InstallChangeTracker.Core.Undo;

namespace InstallChangeTracker.Core.Tests;

[TestClass]
public sealed class PathListTests
{
    [TestMethod]
    public void EntryInMiddle_Removed_OthersKeepTheirOrderAndText()
    {
        var result = PathList.Remove(@"%SystemRoot%\system32;C:\Foo\bin;C:\Tools", @"C:\Foo\bin");

        Assert.AreEqual(@"%SystemRoot%\system32;C:\Tools", result);
    }

    [TestMethod]
    public void EntryWithDifferentCaseAndTrailingSlash_Removed_StillMatches()
    {
        var result = PathList.Remove(@"C:\A;c:\foo\BIN\;C:\B", @"C:\Foo\bin");

        Assert.AreEqual(@"C:\A;C:\B", result);
    }

    [TestMethod]
    public void EntryListedTwice_Removed_BothGo()
    {
        var result = PathList.Remove(@"C:\Foo;C:\A;C:\Foo", @"C:\Foo");

        Assert.AreEqual(@"C:\A", result);
    }

    [TestMethod]
    public void EntryThatIsOnlyAPrefix_Removed_NotTouched()
    {
        var result = PathList.Remove(@"C:\Foo\bin;C:\A", @"C:\Foo");

        Assert.AreEqual(@"C:\Foo\bin;C:\A", result);
    }

    [TestMethod]
    public void QuotedEntry_Checked_FoundWithoutQuotes()
    {
        Assert.IsTrue(PathList.Contains("\"C:\\Program Files\\Foo\";C:\\A", @"C:\Program Files\Foo"));
    }
}
