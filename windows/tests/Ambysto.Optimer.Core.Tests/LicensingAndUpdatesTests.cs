using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.Optimer.Core.Licensing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Ambysto.Optimer.Core.Tests;

[TestClass]
public sealed class LicensingAndUpdatesTests
{
    [TestMethod]
    public void EntitlementServiceStartsFreeAcceptsOptimerKeyRefusesOtherProductsAndTruncatesOnDeactivate()
    {
        // Criterion 7
        using var temp = new TempTestDirectory("optimer-entitlement");
        var checker = new FakeLicenseCheck();

        // Free by default, ShowPurchaseUi == false while purchaseUrl is null
        var service = new EntitlementService(temp.RootPath, checker, devProOverride: false, purchaseUrl: null);
        Assert.IsFalse(service.Current.IsPro);
        Assert.IsNull(service.Current.RegisteredTo);
        Assert.IsFalse(service.Current.ShowPurchaseUi);

        // When purchaseUrl is provided and Free -> ShowPurchaseUi is true
        var withStoreUrl = new EntitlementService(temp.RootPath, checker, devProOverride: false, purchaseUrl: new Uri("https://optimer.ambysto.com/buy"));
        Assert.IsTrue(withStoreUrl.Current.ShowPurchaseUi);

        // Refuses a valid key for another Ambysto product ("space" / "devbox")
        var wrongProductSnap = service.ActivateKey("VALID-SPACE-KEY");
        Assert.IsFalse(wrongProductSnap.IsPro);
        Assert.IsNull(wrongProductSnap.RegisteredTo);
        Assert.IsFalse(string.IsNullOrWhiteSpace(wrongProductSnap.StatusMessage));

        // Accepts a valid "optimer" key, persists license.key, and shows "Registered to Alice"
        var proSnap = service.ActivateKey("VALID-OPTIMER-KEY");
        Assert.IsTrue(proSnap.IsPro);
        Assert.AreEqual("Registered to Alice", proSnap.RegisteredTo);
        Assert.IsFalse(proSnap.ShowPurchaseUi);

        var licenseFilePath = Path.Combine(temp.RootPath, "license.key");
        Assert.IsTrue(File.Exists(licenseFilePath));

        // Reloading from disk restores Pro state
        var reloaded = new EntitlementService(temp.RootPath, checker);
        Assert.IsTrue(reloaded.Current.IsPro);
        Assert.AreEqual("Registered to Alice", reloaded.Current.RegisteredTo);

        // DeactivateKey returns to Free by truncating license.key (never File.Delete)
        service.DeactivateKey();
        Assert.IsFalse(service.Current.IsPro);
        Assert.IsNull(service.Current.RegisteredTo);
        Assert.IsTrue(File.Exists(licenseFilePath), "DeactivateKey must truncate license.key rather than deleting it.");
        Assert.AreEqual(0L, new FileInfo(licenseFilePath).Length);
    }

    [TestMethod]
    public void OptimerLicenseConfigVerifiesViaAmbystoKitLicenseAndRefusesMalformedKeys()
    {
        string productId = OptimerLicenseConfig.ProductId;
        Assert.AreEqual("optimer", productId);

        var bad = OptimerLicenseConfig.Instance.Verify("not-a-valid-key");
        Assert.IsNull(bad.License);
        Assert.IsFalse(string.IsNullOrWhiteSpace(bad.RefusalReason));
    }

    [TestMethod]
    public void LoginItemValidatesArgumentsAndTogglesRunRegistryValueInScratchSubkey()
    {
        // Relative executable paths, paths containing quotes, or hive-prefixed keyPaths must be refused
        Assert.ThrowsExactly<ArgumentException>(() => _ = new LoginItem(@"AmbystoOptimer.exe"));
        Assert.ThrowsExactly<ArgumentException>(() => _ = new LoginItem(@"""C:\Program Files\Ambysto Optimer\AmbystoOptimer.exe"""));
        Assert.ThrowsExactly<ArgumentException>(() => _ = new LoginItem(@"C:\Program Files\Ambysto Optimer\AmbystoOptimer.exe", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run"));
        Assert.ThrowsExactly<ArgumentException>(() => _ = new LoginItem(@"C:\Program Files\Ambysto Optimer\AmbystoOptimer.exe", @"HKLM\Software\Microsoft\Windows\CurrentVersion\Run"));
        Assert.ThrowsExactly<ArgumentException>(() => _ = new LoginItem(@"C:\Program Files\Ambysto Optimer\AmbystoOptimer.exe", @"HKEY_CURRENT_USER\Software"));
        Assert.ThrowsExactly<ArgumentException>(() => _ = new LoginItem(@"C:\Program Files\Ambysto Optimer\AmbystoOptimer.exe", @"\Software\Microsoft"));

        var scratchSubKey = $@"Software\Ambysto\OptimerTestRun-{Guid.NewGuid():N}";
        var exePath = @"C:\Users\alice\AppData\Local\Programs\Ambysto Optimer\AmbystoOptimer.exe";

        try
        {
            var loginItem = new LoginItem(exePath, scratchSubKey);
            Assert.IsFalse(loginItem.IsOn);

            loginItem.TurnOn();
            Assert.IsTrue(loginItem.IsOn);

            loginItem.TurnOff();
            Assert.IsFalse(loginItem.IsOn);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratchSubKey, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    public async Task UpdateCheckerHandlesAvailableCurrentAndAllMalformedOrUnsafeManifests()
    {
        Assert.AreEqual(new Uri("https://optimer.ambysto.com/windows/latest.json"), UpdateChecker.FeedUri);
        int maxBytes = UpdateChecker.MaxManifestBytes;
        Assert.AreEqual(16384, maxBytes);

        var installed = new Version(0, 1, 0);

        // 1. Newer version with valid https landing page -> Available
        using (var checker = CreateChecker(HttpStatusCode.OK, """{"version":"0.2.0","downloadUrl":"https://optimer.ambysto.com/download"}"""))
        {
            var res = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Available, res.State);
            Assert.AreEqual(new Version(0, 2, 0), res.Version);
            Assert.AreEqual(new Uri("https://optimer.ambysto.com/download"), res.DownloadPage);
        }

        // 2. Same version -> Current
        using (var checker = CreateChecker(HttpStatusCode.OK, """{"version":"0.1.0","downloadUrl":"https://optimer.ambysto.com/download"}"""))
        {
            var res = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Current, res.State);
        }

        // 3. Non-200 status (404 / 302 redirect) -> Failed
        using (var checker = CreateChecker(HttpStatusCode.NotFound, "{}"))
        {
            var res = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }

        using (var checker = CreateChecker(HttpStatusCode.Found, "{}"))
        {
            var res = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }

        // 4. Payload > 16 KB -> Failed
        string oversized = "{\"version\":\"0.2.0\",\"downloadUrl\":\"https://optimer.ambysto.com/\",\"pad\":\"" + new string('x', 17000) + "\"}";
        using (var checker = CreateChecker(HttpStatusCode.OK, oversized))
        {
            var res = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }

        // 5. Non-https downloadUrl -> Failed
        using (var checker = CreateChecker(HttpStatusCode.OK, """{"version":"0.2.0","downloadUrl":"http://optimer.ambysto.com/download"}"""))
        {
            var res = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }

        // 6. Direct .msi or .exe binary link -> Failed (must open landing page, never direct installer)
        using (var checker = CreateChecker(HttpStatusCode.OK, """{"version":"0.2.0","downloadUrl":"https://optimer.ambysto.com/AmbystoOptimer.msi"}"""))
        {
            var res = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }

        using (var checker = CreateChecker(HttpStatusCode.OK, """{"version":"0.2.0","downloadUrl":"https://optimer.ambysto.com/AmbystoOptimer.exe"}"""))
        {
            var res = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }

        // 7. Duplicate JSON keys -> Failed
        using (var checker = CreateChecker(HttpStatusCode.OK, """{"version":"0.2.0","version":"0.3.0","downloadUrl":"https://optimer.ambysto.com/download"}"""))
        {
            var res = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }

        // 8. Invalid UTF-8 bytes -> Failed
        using (var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([0xFF, 0xFE, 0x80, 0x81])
        }))
        using (var checker = new UpdateChecker(handler))
        {
            var res = await checker.CheckAsync(installed, CancellationToken.None).ConfigureAwait(false);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }
    }

    private static UpdateChecker CreateChecker(HttpStatusCode status, string body)
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(status)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body))
        });
        return new UpdateChecker(handler);
    }

    private sealed class FakeLicenseCheck : ILicenseCheck
    {
        public LicenseCheckResult Verify(string keyText)
        {
            var trimmed = keyText.Trim();
            if (string.Equals(trimmed, "VALID-OPTIMER-KEY", StringComparison.Ordinal))
            {
                return new LicenseCheckResult(
                    new LicenseFacts("Alice", new HashSet<string>(StringComparer.Ordinal) { "optimer" }),
                    null);
            }

            if (string.Equals(trimmed, "VALID-SPACE-KEY", StringComparison.Ordinal))
            {
                return new LicenseCheckResult(
                    new LicenseFacts("Bob", new HashSet<string>(StringComparer.Ordinal) { "space" }),
                    null);
            }

            return new LicenseCheckResult(null, "Invalid license key.");
        }
    }

    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
            _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
