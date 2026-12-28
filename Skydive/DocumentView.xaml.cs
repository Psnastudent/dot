using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Dot.Assistant;

namespace Dot.Skydive;

public partial class DocumentView : UserControl
{
    private LocalAi ai = null!;
    private Func<string> model = () => "";
    private Action<string> audit = _ => { };
    private CancellationTokenSource? current;
    private DocumentChoice? chosen;
    private DocumentPage? page;
    private string? folder;
    private bool tamil;
    private int version;

    public DocumentView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Stop(); };
    }

    internal void Initialize(LocalAi local, Func<string> selectedModel, Action<string> auditAction)
    {
        ai = local;
        model = selectedModel;
        audit = auditAction;
    }

    internal void Open(string text)
    {
        Stop();
        bool pdf = text.Contains("pdf", StringComparison.OrdinalIgnoreCase) || text.Contains("பிடிஎஃப்");
        tamil = SkydiveSpeaker.ContainsTamil(text);
        Filter.Text = pdf ? ".pdf" : "";
        Hint.Text = (text.Contains("download", StringComparison.OrdinalIgnoreCase) ? "Choose your Downloads folder. " : "Choose a local folder. ") +
            "Search by name in that folder only. PDF, text and code up to 8 MB.";
    }

    internal void Stop()
    {
        ++version;
        BackToFiles();
        Matches.ItemsSource = null;
        Filter.Clear();
        folder = null;
        Search.IsEnabled = false;
        Hint.Text = "Choose a local folder to start.";
    }

    private void BackToFiles()
    {
        current?.Cancel();
        current = null;
        chosen = null;
        ClearPage();
        ReviewPath.Clear();
        ReviewDetails.Text = "";
        Question.Clear();
        ApprovalPanel.Visibility = Viewer.Visibility = Visibility.Collapsed;
        SearchPanel.Visibility = Visibility.Visible;
        Browse.IsEnabled = true;
        Search.IsEnabled = folder != null;
        Review.IsEnabled = Matches.SelectedItem != null;
        Hint.Text = folder == null ? "Choose a local folder." : "Select a file and review the full path.";
    }

    private void ClearPage()
    {
        page = null;
        Answer.Clear();
        Answer.Visibility = Visibility.Collapsed;
        Picture.Source = null;
        ContentText.Clear();
        PageLabel.Text = "";
        Next.IsEnabled = Prev.IsEnabled = Explain.IsEnabled = false;
    }

    private async Task RunAsync(string operation, Func<CancellationToken, Task> work)
    {
        using var source = new CancellationTokenSource();
        current?.Cancel();
        current = source;
        Browse.IsEnabled = Search.IsEnabled = Review.IsEnabled = Explain.IsEnabled = false;
        try
        {
            audit("Skydive local document · " + operation);
            await work(source.Token);
        }
        catch (UnauthorizedAccessException)
        {
            Hint.Text = operation == "search"
                ? "Windows denied access to this folder. Check folder permissions and try another."
                : "Windows denied access to this file. Choose another readable item.";
            audit("Skydive local document · access denied");
        }
        catch (Exception) when (source.IsCancellationRequested) { }
        catch (Exception)
        {
            Hint.Text = operation == "question" ? "Check the local AI model, then try again."
                : "Couldn’t read this item. Try another local file or choose the folder again.";
            audit("Skydive local document · operation failed");
        }
        finally
        {
            if (current == source)
            {
                current = null;
                Browse.IsEnabled = true;
                Search.IsEnabled = folder != null;
                Review.IsEnabled = Matches.SelectedItem != null;
                Explain.IsEnabled = page is { Sensitive: false } && !string.IsNullOrWhiteSpace(page.Text);
            }
        }
    }

    private async void BrowseClick(object sender, RoutedEventArgs e)
    {
        int session = version;
        var path = PrivatePicker.Choose(Window.GetWindow(this), "Choose a folder for local documents", [], folder: true);
        if (path == null || session != version || !IsVisible) return;
        BackToFiles();
        folder = path;
        await SearchAsync();
    }

    private async void SearchClick(object sender, RoutedEventArgs e) => await SearchAsync();
    private async void FilterKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !Search.IsEnabled) return;
        e.Handled = true;
        await SearchAsync();
    }

    private async Task SearchAsync()
    {
        if (folder is not { } directory) return;
        Matches.ItemsSource = null;
        string filter = Filter.Text.Trim();
        Hint.Text = "Searching this folder…";
        await RunAsync("search", async ct =>
        {
            var result = await Task.Run(() => DocumentTools.SearchWithReport(directory, filter, ct), ct);
            ct.ThrowIfCancellationRequested();
            Matches.ItemsSource = result.Items;
            string deniedNote = result.DeniedPaths.Length == 0
                ? ""
                : $" Skipped {result.DeniedPaths.Length} denied/inaccessible file(s): {string.Join(", ", result.DeniedPaths[..Math.Min(3, result.DeniedPaths.Length)])}" +
                  (result.DeniedPaths.Length > 3 ? "…" : "") + ".";
            Hint.Text = $"{result.Items.Length} matches in this folder." +
                (result.Truncated ? " Reached the 500-file limit." : " Review a file to open it.") + deniedNote;
        });
    }

    private void MatchChanged(object sender, SelectionChangedEventArgs e) =>
        Review.IsEnabled = current == null && Matches.SelectedItem != null;

    private void ReviewClick(object sender, RoutedEventArgs e)
    {
        if (current != null || Matches.SelectedItem is not DocumentChoice item) return;
        chosen = item;
        ReviewPath.Text = item.FullName;
        ReviewDetails.Text = $"{item.Size:N0} bytes. Show PDF pages with Windows OCR or up to 4,000 text characters inside Dot. No external apps or uploads.";
        SearchPanel.Visibility = Visibility.Collapsed;
        ApprovalPanel.Visibility = Visibility.Visible;
        Hint.Text = "Check the file name and folder before opening.";
        audit("Skydive local document · review");
    }

    private void BackClick(object sender, RoutedEventArgs e) => BackToFiles();

    private async void ApproveClick(object sender, RoutedEventArgs e)
    {
        if (chosen == null || current != null || ApprovalPanel.Visibility != Visibility.Visible) return;
        ApprovalPanel.Visibility = Visibility.Collapsed;
        Viewer.Visibility = Visibility.Visible;
        Question.Text = tamil ? "இதை எளிய தமிழில் விளக்கவும்." : "Summarize this in plain language.";
        audit("Skydive local document · approved open");
        await ReadPage(0);
    }

    private async void PrevClick(object sender, RoutedEventArgs e) => await ReadPage((page?.Number ?? 0) - 1);
    private async void NextClick(object sender, RoutedEventArgs e) => await ReadPage((page?.Number ?? 0) + 1);

    private async Task ReadPage(int number)
    {
        if (chosen is not { } item || number < 0) return;
        ClearPage();
        Hint.Text = "Opening inside Dot…";
        await RunAsync("page", async ct =>
        {
            var next = await Task.Run(() => DocumentTools.ReadAsync(item, number, ct), ct);
            ct.ThrowIfCancellationRequested();
            page = next;
            Picture.Source = next.Picture;
            ContentText.Text = next.Text;
            PageLabel.Text = next.Picture == null ? "Text excerpt" : $"Page {number+1} / {next.Pages}";
            Next.IsEnabled = next.Pages > number + 1;
            Prev.IsEnabled = number > 0;
            Hint.Text = next.Sensitive ? "Potentially sensitive text. Local AI is paused for this page."
                : string.IsNullOrWhiteSpace(next.Text) ? "Windows OCR found no readable text."
                : "Ask about this excerpt locally. The model receives up to 2,600 characters of text.";
            Body.ScrollToTop();
        });
    }

    private async void ExplainClick(object sender, RoutedEventArgs e)
    {
        if (page == null || current != null || string.IsNullOrWhiteSpace(Question.Text)) return;
        string question = Question.Text.Trim();
        if (LiveNote.IsSensitive(question)) { Hint.Text = "Remove sensitive information from the question."; return; }
        var source = page;
        Answer.Clear();
        Hint.Text = "Thinking on this PC…";
        await RunAsync("question", async ct =>
        {
            var response = await DocumentTools.ExplainAsync(ai, model(), source, question, ct);
            ct.ThrowIfCancellationRequested();
            Answer.Text = response;
            Answer.Visibility = Visibility.Visible;
            Hint.Text = "Local answer from the current excerpt. Check it against the original.";
            Body.ScrollToTop();
        });
    }
}
