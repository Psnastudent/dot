using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Dot.Skydive;

// Only a resolved action can be staged. All remaining fields are immutable strings,
// value types or immutable recipient records. Record equality includes the entire
// payload, including case, whitespace, route, sender and any future action fields.
internal sealed class ApprovalStamp
{
    private readonly SkydiveAction preview;
    internal DateTimeOffset StagedAt { get; }

    private ApprovalStamp(SkydiveAction action, DateTimeOffset stagedAt)
    {
        preview = action;
        StagedAt = stagedAt;
    }

    internal static ApprovalStamp Create(SkydiveAction action, DateTimeOffset? now = null)
    {
        if (action.Choices != null || !ActionPolicy.RequiresConfirmation(action))
            throw new InvalidOperationException("Choose a single action to preview first.");
        return new ApprovalStamp(action, now ?? DateTimeOffset.UtcNow);
    }

    internal bool Matches(SkydiveAction action) => preview == action;
}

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

    // Early rejection gives useful feedback before looking at the screen. The
    // positive navigation list below is the final gate for *all* languages.
    private static readonly Regex DangerousButtonRegex = new(
        @"\b(?:btn|action|icon)?(?:send|submit|post|publish|share|delete|remove|move|buy|purchase|pay|payment|place\s*order|confirm|empty\s*trash|erase|reset|transfer|checkout|deactivate|unsubscribe|accept|agree|approve|forward|upload|close|discard|trash|anupu|anuppu|azhi|neeku|vaangu|enviar|eliminar|borrar|comprar|pagar|envoyer|supprimer|acheter|payer|senden|löschen|kaufen|bezahlen|invia|elimina|enviar|excluir|отправить|удалить)(?:button|btn|icon)?\b" +
        @"|அனுப்ப|அனுபபு|நீக்க|அழி|செலுத்த|வாங்க|பகிர|பதிவிட|வெளியிட|சமர்ப்பி|நகர்த்து|உறுதிப்படு|ஒப்புதல்|பரிமாற்ற|பதிவேற்ற|மூடு" +
        @"|भेज|हटाएँ|मिटा|खरीद|भुगतान|发送|删除|支付|购买|送信|削除|購入|إرسال|حذف|شراء|دفع",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex GenericName = new(
        @"^(?:icon|image|button|unla(?:bel|bell)ed|unnamed|unknown|graphic|symbol|control|ok|yes|x|பொத்தான்)(?:\s*button)?\s*\d*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool UnsafeDescriptor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (value.Length > 512 || value.Any(c => char.GetUnicodeCategory(c) is
            System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.PrivateUse)) return true;
        try { return DangerousButtonRegex.IsMatch(value.Normalize(NormalizationForm.FormKC).Replace('_', ' ')); }
        catch (ArgumentException) { return true; } // Invalid UTF-16 from another application.
    }

    internal static bool IsDangerousControlLabel(string? label) =>
        string.IsNullOrWhiteSpace(label) || !label.Any(char.IsLetter) || GenericName.IsMatch(label.Trim()) ||
        UnsafeDescriptor(label);

    // OCR, a plausible command, or an arbitrary accessibility name alone cannot
    // establish what an unknown button does. Unrecognized actions stay manual.
    internal static bool IsKnownNavigation(string label, string processName)
    {
        if (IsDangerousControlLabel(label)) return false;
        string name = label.Trim().ToLowerInvariant();
        if (name is "home" or "search" or "settings" or "help" or "back" or "go back" or "refresh" or
            "reload" or "inbox" or "compose" or "new tab" or "menu" or "profile" or "preferences" or
            "sign in" or "log in" or "login" or "continue with google" or "sign in with google" or
            "முகப்பு" or "தேடு" or "தேடல்" or "அமைப்புகள்" or "உதவி" or "பின்" or "பின்செல்" or
            "புதுப்பி" or "சுயவிவரம்" or "உள்நுழை" or "உள்நுழைக" or "புதிய தாவல்") return true;
        if (processName.Equals("chrome", StringComparison.OrdinalIgnoreCase))
            return name == "guest mode" || name.StartsWith("open ", StringComparison.Ordinal) &&
                name.EndsWith(" profile", StringComparison.Ordinal) && name.Length > "open  profile".Length;
        return processName.Equals("spotify", StringComparison.OrdinalIgnoreCase) &&
            name.StartsWith("play ", StringComparison.Ordinal);
    }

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
        SkydiveIntent.ComposeAndType => true,
        SkydiveIntent.ClickTarget => true,
        SkydiveIntent.Scroll => true,
        SkydiveIntent.OpenApp => true,
        SkydiveIntent.OpenUrl => true,
        SkydiveIntent.CloseApp => true,
        SkydiveIntent.SwitchWindow => true,
        SkydiveIntent.WindowControl => true,
        SkydiveIntent.BrowserControl => true,
        SkydiveIntent.FileAction => true,
        SkydiveIntent.PaintDraw => true,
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
        SkydiveIntent.ComposeAndType => true,
        SkydiveIntent.ClickTarget => true,
        SkydiveIntent.Scroll => true,
        SkydiveIntent.BrowserControl => true,
        SkydiveIntent.WindowControl => true,
        SkydiveIntent.PaintDraw => true,
        SkydiveIntent.DictateToAiApp => true,
        SkydiveIntent.PlaySpotify => true,
        SkydiveIntent.WhatsAppOpen => true,
        SkydiveIntent.WhatsAppSend => true,
        SkydiveIntent.AskAiProvider => !action.UseApi,
        SkydiveIntent.KeyAction => !InputDriver.IsGlobalMediaKey(action.Target),
        _ => false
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
                    : string.IsNullOrWhiteSpace(action.Text)
                        ? (string.IsNullOrWhiteSpace(action.Provider)
                            ? "Close the active browser tab?"
                            : $"Close the active tab in {action.Provider}?")
                        : (string.IsNullOrWhiteSpace(action.Provider)
                            ? $"Close the “{action.Text}” tab?"
                            : $"Close the “{action.Text}” tab in {action.Provider}?");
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

        if (stamp != null || RequiresConfirmation(action))
            ValidateApproval(action, stamp, now);

        if (UsesDesktopInput(action) && !settings.AllowDesktopControl)
            throw new InvalidOperationException("Enable mouse, keyboard and typing control in Skydive first.");

        if (RequiresSafeForegroundWindow(action) && targetWindow != 0)
            InputDriver.EnsureSafeTarget(targetWindow);
    }

    // Call again after waits, immediately before the final external operation.
    internal static void ValidateApproval(SkydiveAction action, ApprovalStamp? stamp, DateTimeOffset? now = null)
    {
        if (stamp == null)
            throw new InvalidOperationException("Confirm this action in Skydive's preview before running it.");
        TimeSpan age = (now ?? DateTimeOffset.UtcNow) - stamp.StagedAt;
        if (age < TimeSpan.Zero || age >= ApprovalLifetime)
            throw new InvalidOperationException("This approval preview expired. Review a new preview within 2 minutes.");
        if (!stamp.Matches(action))
            throw new InvalidOperationException("The destination or content changed after preview. Ask Skydive again to confirm.");
    }
}
