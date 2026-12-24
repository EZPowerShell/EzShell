using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace EzShell.Settings;

/// <summary>Reads out something that changed on screen away from the keyboard focus.</summary>
internal static class ScreenReader
{
    /// <summary>
    /// Sends a UI Automation notification from <paramref name="window"/>. (Marking a text as a live region does
    /// nothing in WPF unless the program also raises the event for it.) Free when nothing is listening. A newer
    /// text replaces one with the same <paramref name="subject"/> that hasn't been spoken yet.
    /// </summary>
    public static void Say(Window? window, string? text, string subject)
    {
        if (window == null || string.IsNullOrWhiteSpace(text)) return;
        if (!AutomationPeer.ListenerExists(AutomationEvents.Notification)) return;
        var peer = UIElementAutomationPeer.FromElement(window) ?? UIElementAutomationPeer.CreatePeerForElement(window);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent,
            text, "EzShell.Settings." + subject);
    }
}
