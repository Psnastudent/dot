using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dot.Skydive;

// Narration and summary text never enter the Skydive command parser or shared chat history.
internal sealed record LiveNote(Guid Id, DateTime Started, string Title, string Transcript,
    string Outline, string Summary, int SummarizedThrough)
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private const string Omitted = "[Sensitive section omitted]";
    private static readonly Regex Credential = new(
        @"\b(?:pass[ -]?(?:word|code|phrase)|pin|o[.\s-]*t[.\s-]*p|one[ -]?time (?:code|password)|verification code|security code|bank account|account number|routing number|credit card|debit card|ifsc|cvv|iban|upi|api[ _-]?key|access token|private key|secret key)\b|" +
        @"கடவுச்சொல்|கடவுசொல்|வங்கி|அட்டை எண்|பின் எண்|ஒருமுறை குறியீடு|[ஓஒ][.\s-]*டி[.\s-]*பி|பாஸ்வேர்டு|பாஸ்வேர்ட்|ஏடிஎம்|யூபிஐ", Options);
    private static readonly Regex NumberFragment = new(
        @"^(?:\d|[\s,.\-]|zero|one|two|three|four|five|six|seven|eight|nine|double|triple|ஒன்று|இரண்டு|மூன்று|நான்கு|ஐந்து|ஆறு|ஏழு|எட்டு|ஒன்பது|பூஜ்ஜியம்)+$", Options);
    private static readonly Regex Digits = new(@"(?:\d[ -]?){13,}|^\s*(?:\d[ .-]?){4,}\s*$", Options);
    private static readonly Regex TaskLine = new(
        @"\b(?:to[ -]?do|action item|follow[ -]?up|need to|should|must|please|remember to|remind me|will|pannanum|seyyanum)\b|வேண்டும்|செய்யணும்|பண்ணணும்|நினைவூட்டு", Options);

    internal static bool IsSensitive(string text) => Credential.IsMatch(text) || Digits.IsMatch(text);

    // VAD may split "my password is" and its value into separate final turns.
    // Carry one bit of context through immutable snapshots, never the secret.
    private bool AwaitingValue { get; init; }
    internal bool ShouldOmit(string text) => IsSensitive(text) || AwaitingValue ||
        (Transcript.EndsWith(Omitted, StringComparison.Ordinal) && NumberFragment.IsMatch(text));
    internal static LiveNote Create()
    {
        var now = DateTime.Now;
        return new(Guid.NewGuid(), now, $"Notes · {now:dd MMM, HH:mm}", "", "", "", 0);
    }

    internal LiveNote Append(string final)
    {
        if (string.IsNullOrWhiteSpace(final)) return this;
        string safe = ShouldOmit(final) ? Omitted : final;
        string tail = Credential.Replace(final, "\n").Split('\n')[^1];
        bool awaiting = Credential.IsMatch(final) &&
            Regex.IsMatch(tail, @"^[\p{P}\s]*(?:(?:is|code|number|no|எண்|கணக்கு|க்|என்பது)[\p{P}\s]*)*$", Options);
        string original = Transcript.Length == 0 ? safe : Transcript + "\n" + safe;
        // Extractive outline remains usable offline even if the local language model is unavailable.
        var groups = original.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToLookup(line => TaskLine.IsMatch(line));
        var sections = new[] { "Key points\n" + string.Join('\n', groups[false].Select(s => "• " + s)),
            "Action items\n" + string.Join('\n', groups[true].Select(s => "☐ " + s)) };
        string outline = string.Join("\n\n", sections.Where((_, i) => groups.Contains(i == 1)));
        return this with { Transcript = original, Outline = outline, AwaitingValue = awaiting };
    }

    internal string PendingBatch()
    {
        var remaining = Transcript.AsSpan(SummarizedThrough);
        if (remaining.Length <= 1200) return remaining.ToString();
        int split = remaining[..1200].LastIndexOfAny('\n', ' ');
        if (split < 400) split = char.IsHighSurrogate(remaining[1199]) ? 1199 : 1200;
        return remaining[..split].ToString();
    }

    internal LiveNote WithSummary(string batch, string summary)
    {
        if (!Transcript.AsSpan(SummarizedThrough).StartsWith(batch.AsSpan(), StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(summary) || IsSensitive(summary)) return this;
        return this with
        {
            Summary = Summary.Length == 0 ? summary.Trim() : Summary + "\n\n" + summary.Trim(),
            SummarizedThrough = SummarizedThrough + batch.Length
        };
    }
}
