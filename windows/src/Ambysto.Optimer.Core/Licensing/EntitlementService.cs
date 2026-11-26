using System;
using System.IO;
using System.Text;

namespace Ambysto.Optimer.Core.Licensing;

public sealed record EntitlementSnapshot(
    bool IsPro,
    string? RegisteredTo,
    string? StatusMessage,
    Uri? PurchaseUrl,
    bool ShowPurchaseUi);

public sealed class EntitlementService
{
    public const string ProductId = OptimerLicenseConfig.ProductId;
    public const string LicenseFileName = "license.key";

    private readonly string _storageDirectory;
    private readonly string _licenseFilePath;
    private readonly ILicenseCheck _licenseCheck;
    private readonly Uri? _purchaseUrl;

    public EntitlementService(
        string storageDirectory,
        ILicenseCheck? licenseCheck = null,
        bool devProOverride = false,
        Uri? purchaseUrl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        _storageDirectory = storageDirectory;
        _licenseFilePath = Path.Combine(storageDirectory, LicenseFileName);
        _licenseCheck = licenseCheck ?? OptimerLicenseConfig.Instance;
        _purchaseUrl = purchaseUrl;

        if (devProOverride)
        {
            Current = new EntitlementSnapshot(
                IsPro: true,
                RegisteredTo: "Registered to Development Pro Override",
                StatusMessage: null,
                PurchaseUrl: _purchaseUrl,
                ShowPurchaseUi: false);
            return;
        }

        Current = LoadSavedEntitlement();
    }

    public EntitlementSnapshot Current { get; private set; }

    public EntitlementSnapshot ActivateKey(string rawKeyText)
    {
        ArgumentNullException.ThrowIfNull(rawKeyText);
        var trimmed = rawKeyText.Trim();
        if (trimmed.Length == 0)
        {
            Current = BuildFreeSnapshot("Enter a valid Ambysto Optimer license key.");
            return Current;
        }

        var evaluated = EvaluateKey(trimmed);
        if (evaluated.IsPro)
        {
            Directory.CreateDirectory(_storageDirectory);
            File.WriteAllText(_licenseFilePath, trimmed, Encoding.UTF8);
        }

        Current = evaluated;
        return Current;
    }

    public void DeactivateKey()
    {
        if (File.Exists(_licenseFilePath))
        {
            using var stream = new FileStream(_licenseFilePath, FileMode.Truncate, FileAccess.Write, FileShare.Read);
        }

        Current = BuildFreeSnapshot(statusMessage: null);
    }

    private EntitlementSnapshot LoadSavedEntitlement()
    {
        if (!File.Exists(_licenseFilePath))
        {
            return BuildFreeSnapshot(statusMessage: null);
        }

        string saved;
        try
        {
            saved = File.ReadAllText(_licenseFilePath, Encoding.UTF8).Trim();
        }
        catch (IOException)
        {
            return BuildFreeSnapshot(statusMessage: null);
        }
        catch (UnauthorizedAccessException)
        {
            return BuildFreeSnapshot(statusMessage: null);
        }

        if (saved.Length == 0)
        {
            return BuildFreeSnapshot(statusMessage: null);
        }

        var evaluated = EvaluateKey(saved);
        return evaluated.IsPro ? evaluated : BuildFreeSnapshot(evaluated.StatusMessage);
    }

    private EntitlementSnapshot EvaluateKey(string trimmedKey)
    {
        LicenseCheckResult checkResult;
        try
        {
            checkResult = _licenseCheck.Verify(trimmedKey);
        }
#pragma warning disable CA1031 // Fail closed on any verifier error
        catch (Exception)
        {
            return BuildFreeSnapshot("License key could not be verified.");
        }
#pragma warning restore CA1031

        if (checkResult.License is not { } license)
        {
            var reason = string.IsNullOrWhiteSpace(checkResult.RefusalReason)
                ? "License key could not be verified."
                : checkResult.RefusalReason;
            return BuildFreeSnapshot(reason);
        }

        if (!license.ProductIds.Contains(ProductId) || string.IsNullOrWhiteSpace(license.Licensee))
        {
            return BuildFreeSnapshot("This license key is not valid for Ambysto Optimer.");
        }

        return new EntitlementSnapshot(
            IsPro: true,
            RegisteredTo: $"Registered to {license.Licensee.Trim()}",
            StatusMessage: null,
            PurchaseUrl: _purchaseUrl,
            ShowPurchaseUi: false);
    }

    private EntitlementSnapshot BuildFreeSnapshot(string? statusMessage) =>
        new(
            IsPro: false,
            RegisteredTo: null,
            StatusMessage: statusMessage,
            PurchaseUrl: _purchaseUrl,
            ShowPurchaseUi: _purchaseUrl is not null);
}
