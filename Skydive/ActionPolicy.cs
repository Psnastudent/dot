using System;
using System.Text.RegularExpressions;

namespace Dot.Skydive;

internal sealed record ApprovalStamp(DateTimeOffset StagedAt, string ExpectedDestination);

internal sealed record PolicyDecision(
    bool Allowed,
    bool RequiresConfirmation,
    string BlockReason,
    string ConfirmationTitle,
    string ConfirmationSummary,
    string SpokenPrompt);

/// <summary>Centralized execution, privacy, and approval gate enforced in C# before input or external bridges run.</summary>
internal static class ActionPolicy
{
    internal static readonly TimeSpan ApprovalLifetime = TimeSpan.FromMinutes(2);

    private static readonly Regex DangerousButtonRegex = new(
        @"^(?:send|submit|post|publish|delete|remove|move|buy|purchase|pay|place\s+order|confirm\s+order|confirm\s+payment|empty\s+trash|erase|reset|transfer|checkout|deactivate)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IsDangerousControlLabel(string? label) =>
        !string.IsNullOrWhiteSpace(label) && DangerousButtonRegex.IsMatch(label.Trim());

    internal static bool RequiresConfirmation(SkydiveAction action) => action.Intent switch
    {
        SkydiveIntent.WhatsAppSend => true,
        SkydiveIntent.EmailSend => true,
        SkydiveIntent.AskAiProvider => true,
        SkydiveIntent.DictateToAiApp => true,
        SkydiveIntent.WebSearch => true,
        SkydiveIntent.CloseApp => true,
        SkydiveIntent.KeyAction => action.Target is "close_window" or "close_tab",
        _ => false
    };

    internal static bool IsCloseConfirmation(SkydiveAction? action) => action != null &&
        (action.Intent == SkydiveIntent.CloseApp ||
         (action.Intent == SkydiveIntent.KeyAction && action.Target is "close_window" or "close_tab"));

    internal static bool UsesDesktopInput(SkydiveAction action) => action.Intent switch
    {
        SkydiveIntent.TypeText => true,
        SkydiveIntent.ClickTarget => true,
        SkydiveIntent.Scroll => true,
        SkydiveIntent.OpenApp => true,
        SkydiveIntent.CloseApp => true,
        SkydiveIntent.SwitchWindow => true,
        SkydiveIntent.WhatsAppOpen => true,
        SkydiveIntent.WhatsAppSend => true,
        SkydiveIntent.WebSearch => true,
        SkydiveIntent.DictateToAiApp => true,
        SkydiveIntent.PlaySpotify => true,
        SkydiveIntent.AskAiProvider => !action.UseApi,
        SkydiveIntent.KeyAction => !InputDriver.IsGlobalMediaKey(action.Target),
        _ => false
    };

    internal static bool RequiresSafeForegroundWindow(SkydiveAction action) => action.Intent switch
    {
        SkydiveIntent.TypeText => true,
        SkydiveIntent.ClickTarget => true,
        SkydiveIntent.Scroll => true,
        SkydiveIntent.DictateToAiApp => true,
        SkydiveIntent.PlaySpotify => true,
        SkydiveIntent.WhatsAppOpen => true,
        SkydiveIntent.WhatsAppSend => true,
        SkydiveIntent.AskAiProvider => !action.UseApi,
        SkydiveIntent.KeyAction => !InputDriver.IsGlobalMediaKey(action.Target),
        _ => false
    };

    internal static string DestinationKey(SkydiveAction action) => action.Intent switch
    {
        SkydiveIntent.WhatsAppSend => (action.Destination?.PhoneDigits is { Length: > 0 } p
            ? p
            : action.Destination?.DisplayName ?? action.Recipient).Trim(),
        SkydiveIntent.EmailSend => $"{action.Sender.Trim()}=>{action.Recipient.Trim()}",
        SkydiveIntent.AskAiProvider or SkydiveIntent.DictateToAiApp => action.Provider.Trim(),
        SkydiveIntent.WebSearch => action.Text.Trim(),
        SkydiveIntent.CloseApp or SkydiveIntent.KeyAction => action.Target.Trim(),
        _ => ""
    };

    internal static PolicyDecision EvaluatePlan(SkydiveAction action, SkydiveSettings settings)
    {
        if (action.Intent == SkydiveIntent.None || !Enum.IsDefined(action.Intent))
            return new PolicyDecision(false, false, "Unsupported action.", "", "", "");

        if (action.Intent == SkydiveIntent.ClickTarget && IsDangerousControlLabel(action.Target))
        {
            return new PolicyDecision(false, false,
                "Review this action in the app and confirm it yourself. For a message, use Skydive’s draft preview.",
                "", "", "");
        }

        if (IsCloseConfirmation(action))
        {
            if (!settings.AllowDesktopControl)
            {
                return new PolicyDecision(false, false,
                    "Enable mouse, keyboard and typing control in Skydive first.", "", "", "");
            }
            string summary = action.Intent == SkydiveIntent.CloseApp
                ? $"Close {action.Target}?"
                : action.Target == "close_window"
                    ? "Close the active window?"
                    : "Close the active browser tab?";
            return new PolicyDecision(true, true, "", "Confirm before closing", summary,
                summary + " Click Approve or Cancel.");
        }

        if (RequiresConfirmation(action))
            return new PolicyDecision(true, true, "", "Confirm before sending", "", "");

        bool needsContactResolution = action.Intent == SkydiveIntent.WhatsAppOpen &&
            action.Destination == null && !string.IsNullOrWhiteSpace(action.Recipient);

        if (!needsContactResolution && UsesDesktopInput(action) && !settings.AllowDesktopControl)
        {
            return new PolicyDecision(false, false,
                "Enable mouse, keyboard and typing control in Skydive first.", "", "", "");
        }

        return new PolicyDecision(true, false, "", "", "", "");
    }

    internal static void ValidateExecution(
        SkydiveAction action,
        SkydiveSettings settings,
        nint targetWindow,
        ApprovalStamp? stamp = null,
        DateTimeOffset? now = null)
    {
        if (action.Intent == SkydiveIntent.None || !Enum.IsDefined(action.Intent))
            throw new InvalidOperationException("Unsupported action.");

        if (action.Intent == SkydiveIntent.ClickTarget && IsDangerousControlLabel(action.Target))
            throw new InvalidOperationException("Review this action in the app and confirm it yourself. For a message, use Skydive’s draft preview.");

        if (RequiresConfirmation(action))
        {
            if (stamp == null)
                throw new InvalidOperationException("Confirm this action in Skydive's preview before running it.");

            DateTimeOffset ts = now ?? DateTimeOffset.UtcNow;
            if (ts - stamp.StagedAt > ApprovalLifetime)
                throw new InvalidOperationException("This approval preview expired after 2 minutes. Ask Skydive again to review fresh details.");

            string currentDest = DestinationKey(action);
            if (!string.Equals(stamp.ExpectedDestination, currentDest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The destination changed after preview. Ask Skydive again to confirm.");
        }

        if (UsesDesktopInput(action) && !settings.AllowDesktopControl)
            throw new InvalidOperationException("Enable mouse, keyboard and typing control in Skydive first.");

        if (RequiresSafeForegroundWindow(action) && targetWindow != 0)
            InputDriver.EnsureSafeTarget(targetWindow);
    }
}
