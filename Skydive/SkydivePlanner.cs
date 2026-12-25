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
        ct.ThrowIfCancellationRequested();

        string model = modelName();
        if (string.IsNullOrWhiteSpace(model))
            return new SkydiveAction(SkydiveIntent.ChatAnswer, Text: "Select an Ollama model in Settings first, or try a direct command like open Chrome or ask Claude.");

        string system =
            "You are Skydive inside Dot on Windows. Convert the user's speech (English or Tamil slang / Tanglish like pannu=do, podu=play, niruthu=stop, moodu=close, thirappu=open, anuppu=send, paaru=look, kora=lower) into ONE JSON object only.\n" +
            "Allowed intents: type_text, click_target, scroll, open_app, close_app, web_search, whatsapp_open, whatsapp_send, email_send, email_read, calendar_read, google_login, ask_ai, explain_screen, chat.\n" +
            "Use click_target ONLY if the user clearly asks to click/press a named control. Otherwise use chat or another matching intent.\n" +
            "Use exact user words for recipient/body/text; never invent recipients or extra body sentences.\n" +
            "Schema: {\"intent\":\"...\",\"target\":\"\",\"recipient\":\"\",\"subject\":\"\",\"body\":\"\",\"text\":\"\",\"provider\":\"\",\"reply\":\"\"}";

        var history = new List<(string Role, string Content)>
        {
            ("user", utterance.Trim())
        };

        string raw = await ai.ChatAsync(model, system, history, ct).ConfigureAwait(false);
        var parsed = ParseModelJson(raw);
        if (parsed != null) return parsed;

        return new SkydiveAction(SkydiveIntent.ChatAnswer, Text: FormatUnparsedModelReply(raw, utterance));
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
        if (string.IsNullOrWhiteSpace(rawOutput)) return null;
        string raw = rawOutput.Trim();
        if (raw.StartsWith("```", StringComparison.Ordinal))
            raw = Regex.Replace(raw, @"^`{3}(?:json)?\s*|\s*`{3}$", "", RegexOptions.IgnoreCase).Trim();
        if (!raw.StartsWith('{') || raw.Length > 3000) return null;

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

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
                "click_target" when target.Length > 0 => new SkydiveAction(SkydiveIntent.ClickTarget, Target: target, Text: "left"),
                "scroll" => new SkydiveAction(SkydiveIntent.Scroll, Amount: text.Contains("up", StringComparison.OrdinalIgnoreCase) ? 360 : -360),
                "open_app" when target.Length > 0 => new SkydiveAction(SkydiveIntent.OpenApp, Target: target),
                "close_app" when target.Length > 0 => new SkydiveAction(SkydiveIntent.CloseApp, Target: AppCatalog.NormalizeAppAlias(target)),
                "web_search" when text.Length > 0 => new SkydiveAction(SkydiveIntent.WebSearch, Text: text),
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
                "chat" => new SkydiveAction(SkydiveIntent.ChatAnswer, Text: reply.Length > 0 ? reply : text),
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
