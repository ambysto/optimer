using System;
using System.Runtime.InteropServices;
using Ambysto.Optimer.Core.Monitor;
using Windows.UI.Notifications;

namespace Ambysto.Optimer.App;

internal static partial class AlertNotifier
{
    internal const string AppId = "Ambysto.Optimer";

    internal static void UseAppId() => _ = SetCurrentProcessExplicitAppUserModelID(AppId);

    internal static bool TryNotify(TriggeredAlert alert)
    {
        ArgumentNullException.ThrowIfNull(alert);
        return TryNotify(alert.Title, alert.Body);
    }

    internal static bool TryNotify(string title, string body)
    {
        try
        {
            var notifier = ToastNotificationManager.CreateToastNotifier(AppId);
            if (notifier.Setting != NotificationSetting.Enabled)
            {
                return false;
            }

            var xml = ToastNotificationManager.GetTemplateContent(ToastTemplateType.ToastText02);
            var texts = xml.GetElementsByTagName("text");
            texts[0].AppendChild(xml.CreateTextNode(title));
            texts[1].AppendChild(xml.CreateTextNode(body));
            notifier.Show(new ToastNotification(xml));
            return true;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetCurrentProcessExplicitAppUserModelID(string appId);
}
