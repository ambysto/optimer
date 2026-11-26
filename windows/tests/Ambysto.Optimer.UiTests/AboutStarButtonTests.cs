using System;
using System.IO;
using System.Threading;
using Ambysto.Optimer.UiTests.Support;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Ambysto.Optimer.UiTests;

[TestClass]
[DoNotParallelize]
public sealed class AboutStarButtonTests
{
    private static readonly TimeSpan WinTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan ElemTimeout = TimeSpan.FromSeconds(15);

    [TestMethod]
    [TestCategory("Console")]
    public void StarOnGitHubButtonIsOnTheAboutPageAndClickingItKeepsTheAppRunning()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"optimer-ui-star-{Guid.NewGuid():N}");
        var seedDir = Path.Combine(tempRoot, "Profile");
        var suiteDir = Path.Combine(tempRoot, "Suite");
        Directory.CreateDirectory(seedDir);
        Directory.CreateDirectory(suiteDir);

        try
        {
            using var session = AppSession.Start("--no-shell-launch", "--test-seed", seedDir, "--suite-folder", suiteDir);
            var mainWin = session.MainWindow(WinTimeout);

            AppSession.Click(AppSession.Find(mainWin, "AboutNavButton", ElemTimeout));

            var starBtn = AppSession.Find(mainWin, "StarOnGitHubButton", ElemTimeout);
            Assert.AreEqual("Star us on GitHub", starBtn.Current.Name);
            Assert.IsTrue(starBtn.Current.IsEnabled, "Expected StarOnGitHubButton to be enabled.");
            Assert.IsTrue(starBtn.Current.IsKeyboardFocusable, "Expected StarOnGitHubButton to be keyboard-focusable.");

            var websiteBtn = AppSession.Find(mainWin, "OpenWebsiteButton", ElemTimeout);
            Assert.IsNotNull(websiteBtn);

            AppSession.Click(starBtn);
            Thread.Sleep(1500);

            Assert.IsFalse(session.Process.HasExited, "Expected the app to keep running after clicking StarOnGitHubButton.");
            var aboutTitle = AppSession.Find(mainWin, "AboutTitleText", ElemTimeout);
            Assert.IsFalse(aboutTitle.Current.IsOffscreen, "Expected the About view to still be shown.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
