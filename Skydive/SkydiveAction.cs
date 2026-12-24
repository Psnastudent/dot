namespace Dot.Skydive;

internal enum SkydiveIntent
{
    None,
    Confirm,
    Cancel,
    Stop,
    StartDictation,
    StopDictation,
    TypeText,
    KeyAction,
    ClickTarget,
    Scroll,
    OpenApp,
    CloseApp,
    PlaySpotify,
    WebSearch,
    SwitchWindow,
    WhatsAppSend,
    WhatsAppOpen,
    EmailSend,
    EmailRead,
    CalendarRead,
    GoogleLogin,
    SignInHelper,
    AskAiProvider,
    ReadAiApp,
    DictateToAiApp,
    ExplainScreen,
    ChatAnswer
}

internal sealed record SkydiveAction(
    SkydiveIntent Intent,
    string Target = "",
    string Recipient = "",
    string Subject = "",
    string Body = "",
    string Text = "",
    string Provider = "",
    int Amount = 0,
    bool RequiresConfirmation = false,
    WhatsAppRecipient? Destination = null,
    System.Collections.Generic.IReadOnlyList<WhatsAppRecipient>? Choices = null,
    string Sender = "",
    bool UseApi = false);
