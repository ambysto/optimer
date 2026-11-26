using System;
using Ambysto.Optimer.Core.Cleanup;
using Ambysto.Optimer.Core.Monitor;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.Optimer.Core.Tests;

[TestClass]
public sealed class ScaffoldTests
{
    [TestMethod]
    public void ScreenRectComputesRightAndBottom()
    {
        var rect = new ScreenRect(10, 20, 300, 400);
        Assert.AreEqual(310, rect.Right);
        Assert.AreEqual(420, rect.Bottom);
    }

    [TestMethod]
    public void CleanupSessionDefaultsToRecycleBinMode()
    {
        var session = new CleanupSession();
        Assert.AreNotEqual(Guid.Empty, session.SessionId);
        Assert.AreEqual(DeleteMode.RecycleBin, session.CurrentDeleteMode);
    }
}
