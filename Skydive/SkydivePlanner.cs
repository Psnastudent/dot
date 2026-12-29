using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Dot.Assistant;

namespace Dot.Skydive;

/// <summary>Two-stage hybrid planner: Stage 1 deterministic parser -> Stage 2 structured qwen3.5:0.8b fallback.</summary>
internal sealed class SkydivePlanner
{
    internal const int MaxSteps = 5;
    private readonly LocalAi ai;
    private readonly Func<string> modelName;

    internal SkydivePlanner(LocalAi localAi, Func<string> selectedModel)
    {
        ai = localAi;
        modelName = selectedModel;
    }

    // Run only after direct parsing. Never append untrusted window titles or document text to the action planner.
    internal async Task<SkydiveAction> PlanAsync(string utterance, CancellationToken ct)
    {
        var steps = await PlanStepsAsync(utterance, ct).ConfigureAwait(false);
        return steps[0];
    }

    internal async Task<IReadOnlyList<SkydiveAction>> PlanStepsAsync(string utterance, CancellationToken ct, string? sessionHint = null)
    {
        ct.ThrowIfCancellationRequested();

        string model = modelName();
        if (string.IsNullOrWhiteSpace(model))
            return [new SkydiveAction(SkydiveIntent.ChatAnswer, Text: "Select an Ollama model in Settings first, or try a direct command like open Chrome or ask Claude.")];

        string contextLine = string.IsNullOrWhiteSpace(sessionHint) ? "" : $"\nSafe session state: {sessionHint}";
        string system =
            "You are Skydive inside Dot on Windows. Convert the user's speech (English or Tamil slang / Tanglish like pannu=do, podu=play, niruthu=stop, moodu=close, thirappu=open, anuppu=send, paaru=look, kora=lower) into ONE JSON object only.\n" +
            "Allowed intents: type_text, key_action, click_target, highlight_target, screen_annotate, paint_draw, scroll, open_app, open_url, close_app, switch_window, window_control, switch_profile, browser_control, file_action, play_spotify, media_play, media_pause, media_next, media_prev, media_stop, volume_up, volume_down, volume_mute, web_search, whatsapp_open, whatsapp_send, email_send, email_read, calendar_read, google_login, ask_ai, explain_screen, chat.\n" +
            "Use click_target ONLY if the user clearly asks to click/press a named control. Otherwise use chat or another matching intent.\n" +
            $"For a short multi-step request, optionally return {{\"steps\":[...]}} with at most {MaxSteps} objects.\n" +
            "Use exact user words for recipient/body/text; never invent recipients or extra body sentences.\n" +
            "Schema: {\"intent\":\"...\",\"target\":\"\",\"recipient\":\"\",\"subject\":\"\",\"body\":\"\",\"text\":\"\",\"provider\":\"\",\"reply\":\"\"}" +
            contextLine;

        var history = new List<(string Role, string Content)>
        {
            ("user", utterance.Trim())
        };

        string raw = await ai.ChatAsync(model, system, history, ct).ConfigureAwait(false);
        var parsedSteps = ParseModelSteps(raw);
        if (parsedSteps is { Count: > 0 }) return parsedSteps;

        return [new SkydiveAction(SkydiveIntent.ChatAnswer, Text: FormatUnparsedModelReply(raw, utterance))];
    }

    internal static string FormatUnparsedModelReply(string rawOutput, string utterance)
    {
        string raw = (rawOutput ?? "").Trim();
        if (raw.StartsWith("```", StringComparison.Ordinal))
            raw = Regex.Replace(raw, @"^`{3}(?:json)?\s*|\s*`{3}$", "", RegexOptions.IgnoreCase).Trim();

        if (raw.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("reply", out var replyProp) &&
                    replyProp.ValueKind == JsonValueKind.String)
                {
                    string reply = (replyProp.GetString() ?? "").Trim();
                    if (reply.Length > 0) return reply;
                }
            }
            catch (JsonException) { /* never surface raw malformed JSON */ }

            return $"I didn't catch an action for \"{utterance.Trim()}\". Say open an app, click a visible button, or message someone on WhatsApp.";
        }

        return string.IsNullOrWhiteSpace(raw)
            ? $"I didn't catch what to do for \"{utterance.Trim()}\"."
            : raw;
    }

    internal static SkydiveAction? ParseModelJson(string rawOutput)
    {
        var steps = ParseModelSteps(rawOutput);
        return steps is { Count: 1 } ? steps[0] : null;
    }

    internal static IReadOnlyList<SkydiveAction>? ParseModelSteps(string rawOutput)
    {
        if (string.IsNullOrWhiteSpace(rawOutput)) return null;
        string raw = rawOutput.Trim();
        if (raw.StartsWith("```", StringComparison.Ordinal))
            raw = Regex.Replace(raw, @"^`{3}(?:json)?\s*|\s*`{3}$", "", RegexOptions.IgnoreCase).Trim();
        if (!raw.StartsWith('{') || raw.Length > 6000) return null;

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            if (root.TryGetProperty("steps", out var stepsProp) && stepsProp.ValueKind == JsonValueKind.Array)
            {
                int count = stepsProp.GetArrayLength();
                if (count is 0 or > MaxSteps) return null;
                var list = new List<SkydiveAction>(count);
                foreach (var item in stepsProp.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) return null;
                    var parsed = ParseModelObject(item);
                    if (parsed == null) return null;
                    list.Add(parsed);
                }
                return list;
            }

            var single = ParseModelObject(root);
            return single != null ? [single] : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static readonly HashSet<string> AllowedKeyTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        "enter", "newline", "backspace", "tab", "escape",
        "select_all", "copy", "paste", "cut", "undo", "save",
        "new_tab", "close_tab", "close_window", "alt_tab",
        "volume_up", "volume_down", "volume_mute",
        "media_play", "media_pause", "media_play_pause", "media_stop", "media_next", "media_prev"
    };

    private static SkydiveAction? ParseModelObject(JsonElement root)
    {
        string Get(string key) =>
            root.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String
                ? val.GetString()?.Trim() ?? ""
                : "";

        string intent = Get("intent").ToLowerInvariant();
        string target = Get("target");
        string recipient = Get("recipient");
        string subject = Get("subject");
        string body = Get("body");
        string text = Get("text");
        string provider = SkydiveParser.NormalizeProvider(Get("provider"));
        string reply = Get("reply");

        return intent switch
        {
            "type_text" when text.Length > 0 => new SkydiveAction(SkydiveIntent.TypeText, Text: text),
            "key_action" when AllowedKeyTargets.Contains(target) =>
                new SkydiveAction(SkydiveIntent.KeyAction, Target: target.ToLowerInvariant()),
            "click_target" when target.Length > 0 => new SkydiveAction(SkydiveIntent.ClickTarget, Target: target, Text: "left"),
            "highlight_target" => new SkydiveAction(SkydiveIntent.HighlightTarget, Target: target.Length > 0 ? target : text),
            "screen_annotate" when target is "numbers" or "circle" or "arrow" or "box" or "clear" or "read_screen" =>
                new SkydiveAction(SkydiveIntent.ScreenAnnotate, Target: target, Text: text),
            "paint_draw" when target.Length > 0 || text.Length > 0 =>
                new SkydiveAction(SkydiveIntent.PaintDraw, Target: target.Length > 0 ? target : text, Provider: provider),
            "scroll" => new SkydiveAction(SkydiveIntent.Scroll,
                Target: target is "left" or "right" ? target : "",
                Amount: text.Contains("up", StringComparison.OrdinalIgnoreCase) || target == "right" ? 360 : -360),
            "open_app" when target.Length > 0 => new SkydiveAction(SkydiveIntent.OpenApp, Target: target),
            "open_url" when target.Length > 0 && BrowserControlService.ResolveKnownWebsiteUrl(target) is { } url =>
                new SkydiveAction(SkydiveIntent.OpenUrl, Target: url, Provider: provider),
            "window_control" when target is "minimize" or "maximize" or "restore" or "snap_left" or "snap_right" =>
                new SkydiveAction(SkydiveIntent.WindowControl, Target: target, Text: text),
            "browser_control" when target is "back" or "forward" or "refresh" or "next_tab" or "prev_tab" or "switch_tab" or "find_in_page" or "open_result" or "list_results" =>
                new SkydiveAction(SkydiveIntent.BrowserControl, Target: target, Text: text, Amount: target == "open_result" ? 1 : 0),
            "file_action" when target is "open_folder" or "open_document" && text.Length > 0 =>
                new SkydiveAction(SkydiveIntent.FileAction, Target: target, Text: text),
            "switch_window" when target.Length > 0 =>
                new SkydiveAction(SkydiveIntent.SwitchWindow, Target: AppCatalog.NormalizeAppAlias(target)),
            "switch_profile" when text.Length > 0 || target.Length > 0 =>
                new SkydiveAction(SkydiveIntent.SignInHelper, Target: "Chrome", Text: text.Length > 0 ? text : target),
            "play_spotify" when text.Length > 0 || target.Length > 0 =>
                new SkydiveAction(SkydiveIntent.PlaySpotify, Text: text.Length > 0 ? text : target),
            "media_play" or "media_pause" or "media_play_pause" or "media_stop" or "media_next" or "media_prev"
                or "volume_up" or "volume_down" or "volume_mute" =>
                new SkydiveAction(SkydiveIntent.KeyAction, Target: intent),
            "close_app" when target.Length > 0 => SkydiveParser.BuildCloseAction(target),
            "web_search" when text.Length > 0 => new SkydiveAction(SkydiveIntent.WebSearch, Target: target, Text: text, Provider: provider),
            "whatsapp_open" => new SkydiveAction(SkydiveIntent.WhatsAppOpen, Recipient: recipient.Length > 0 ? recipient : target),
            "whatsapp_send" when recipient.Length > 0 && body.Length > 0 => new SkydiveAction(
                SkydiveIntent.WhatsAppSend, Recipient: recipient, Body: body, RequiresConfirmation: true),
            "email_send" when recipient.Length > 0 => new SkydiveAction(
                SkydiveIntent.EmailSend, Recipient: recipient, Subject: subject.Length > 0 ? subject : "Quick note", Body: body, RequiresConfirmation: true),
            "email_read" => new SkydiveAction(SkydiveIntent.EmailRead),
            "calendar_read" => new SkydiveAction(SkydiveIntent.CalendarRead),
            "google_login" => new SkydiveAction(SkydiveIntent.GoogleLogin),
            "ask_ai" when provider.Length > 0 && text.Length > 0 => new SkydiveAction(
                SkydiveIntent.AskAiProvider, Provider: provider, Text: text),
            "explain_screen" => new SkydiveAction(SkydiveIntent.ExplainScreen, Text: text),
            "chat" when reply.Length > 0 || text.Length > 0 => new SkydiveAction(SkydiveIntent.ChatAnswer, Text: reply.Length > 0 ? reply : text),
            _ => null
        };
    }
}
