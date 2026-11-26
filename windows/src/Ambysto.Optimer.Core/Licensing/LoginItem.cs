using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace Ambysto.Optimer.Core.Licensing;

public sealed class LoginItem
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "Ambysto Optimer";

    private static readonly HashSet<string> ShortHiveNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "HKLM",
        "HKCU",
        "HKCR",
        "HKU",
        "HKCC"
    };

    private readonly string _executablePath;
    private readonly string _keyPath;

    public LoginItem(string executablePath, string keyPath = RunKeyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyPath);

        if (!Path.IsPathFullyQualified(executablePath) || executablePath.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException("The executable path must be a fully qualified path without quotes.", nameof(executablePath));
        }

        var firstSegment = keyPath.Split('\\')[0];
        if (keyPath.StartsWith('\\')
            || firstSegment.StartsWith("HKEY_", StringComparison.OrdinalIgnoreCase)
            || ShortHiveNames.Contains(firstSegment)
            || firstSegment.Equals("Registry", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The key path must be relative to HKEY_CURRENT_USER.", nameof(keyPath));
        }

        _executablePath = executablePath;
        _keyPath = keyPath;
    }

    public bool IsOn
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: false);
            return key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value
                && NamesThisExecutable(value);
        }
    }

    public void TurnOn()
    {
        using var key = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true);
        key.SetValue(ValueName, "\"" + _executablePath + "\"", RegistryValueKind.String);
    }

    public void TurnOff()
    {
        if (!IsOn)
        {
            return;
        }

        using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    private bool NamesThisExecutable(string value)
    {
        var text = value.Trim();
        if (text.StartsWith('"'))
        {
            var close = text.IndexOf('"', 1);
            return close > 0 && string.Equals(text[1..close], _executablePath, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(text, _executablePath, StringComparison.OrdinalIgnoreCase)
            || text.StartsWith(_executablePath + " ", StringComparison.OrdinalIgnoreCase);
    }
}
