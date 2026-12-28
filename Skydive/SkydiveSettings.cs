using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Dot.Assistant;

namespace Dot.Skydive;

/// <summary>Encrypted user preferences for Skydive hands-free automation.</summary>
public sealed class SkydiveSettings
{
    public const string DefaultWhisperModel = "ggml-base.en-q5_1.bin";

    public bool Enabled { get; set; }
    public bool ContinuousMode { get; set; }
    public string MicrophoneId { get; set; } = "";
    public bool LivePreview { get; set; } = true;
    public bool HeadsetInterruption { get; set; }
    public bool UseMemory { get; set; }
    public bool ConversationMode { get; set; }
    public string ConversationLanguageName { get; set; } = nameof(ConversationLanguage.Auto);
    public bool SpeakReplies { get; set; } = true;
    public bool ConfirmExternalActions { get; set; } = true;
    public bool AllowDesktopControl { get; set; } = true;
    public bool AutoQueryOnlineProviders { get; set; }
    public string LiveModel { get; set; } = GeminiLive.Model;
    public bool WakeToSkydive { get; set; }
    public string VoiceName { get; set; } = "";
    public int SpeechRate { get; set; }
    public int VoiceFocus { get; set; } = 1;
    public string WhisperModelName { get; set; } = DefaultWhisperModel;
    public Dictionary<string, string> Contacts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> NameCorrections { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal static string NameKey(string? name) =>
        Regex.Replace((name ?? "").Trim().TrimEnd('.', '!', '?'), @"[\s,]+", " ").Trim();

    internal static bool IsName(string value) => value.Length is >= 2 and <= 64 &&
        Regex.IsMatch(value, @"^\p{L}[\p{L}\p{M} .'’\-]*$");

    internal string CorrectName(string name) =>
        NameCorrections.TryGetValue(NameKey(name), out var spelling) ? spelling : name;

    // Apply only after intent parsing. A spelling is data, never a new command or a text replacement.
    internal SkydiveAction CorrectAction(SkydiveAction action) => action.Intent switch
    {
        SkydiveIntent.WhatsAppOpen or SkydiveIntent.WhatsAppSend =>
            action with { Recipient = CorrectName(action.Recipient) },
        SkydiveIntent.SignInHelper when action.Target == "Chrome" =>
            action with { Text = CorrectName(action.Text) },
        _ => action
    };

    /// <summary>Clamp rates, sanitize model filenames, and normalize contact aliases.</summary>
    public void Normalize()
    {
        MicrophoneId ??= "";
        if (!GeminiLive.ValidModel(LiveModel)) LiveModel = GeminiLive.Model;
        if (!Enum.TryParse(ConversationLanguageName, out ConversationLanguage language) || !Enum.IsDefined(language))
            ConversationLanguageName = nameof(ConversationLanguage.Auto);
        SpeechRate = Math.Clamp(SpeechRate, -10, 10);
        ConfirmExternalActions = true;
        VoiceFocus = Math.Clamp(VoiceFocus, 0, 2);
        VoiceName = (VoiceName ?? "").Trim();

        var model = (WhisperModelName ?? "").Trim();
        if (string.IsNullOrEmpty(model) ||
            model.Contains("..") ||
            model.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0 ||
            !model.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
        {
            WhisperModelName = DefaultWhisperModel;
        }
        else
        {
            WhisperModelName = model;
        }

        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Contacts != null)
        {
            foreach (var (rawKey, rawValue) in Contacts)
            {
                string key = (rawKey ?? "").Trim();
                string value = (rawValue ?? "").Trim();
                if (key.Length > 0 && key.Length <= 80 && value.Length > 0 && value.Length <= 120 &&
                    !key.Any(char.IsControl) && !value.Any(char.IsControl))
                {
                    normalized[key] = value;
                }
            }
        }
        Contacts = normalized;

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (heard, spelling) in NameCorrections ?? [])
        {
            string key = NameKey(heard), value = NameKey(spelling);
            if (IsName(key) && IsName(value) && !key.Equals(value, StringComparison.OrdinalIgnoreCase))
                names[key] = value;
        }
        NameCorrections = names;
    }
}
