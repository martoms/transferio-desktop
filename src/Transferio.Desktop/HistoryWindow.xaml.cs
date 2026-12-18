using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Transferio.History;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace Transferio.Desktop;

public partial class HistoryWindow : Window
{
    private sealed record Row(HistoryEntry Entry)
    {
        public string Title => Entry.Kind == EntryKind.File ? Entry.FileName ?? "File" : TextTitle(Entry.Text);
        public string Detail => $"{Entry.Direction} {Entry.Kind.ToString().ToLowerInvariant()}  |  {Entry.CreatedUtc.LocalDateTime:g}" +
            (Entry.SizeBytes is long size ? $"  |  {size:N0} B" : "");
        private static string TextTitle(string? text)
        {
            var line = text?.Split(new[] { '\r', '\n' }, 2)[0] ?? "";
            if (line.Length == 0) return "Message";
            return line.Length > 82 ? line[..82] + "…" : line;
        }
    }

    private static readonly HashSet<string> PlainTextTypes = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".csv", ".tsv", ".json", ".log", ".md", ".xml", ".yaml", ".yml" };
    private bool busy, historyLoadFailed, closed, showPrivateContent = true;
    private IReadOnlyList<HistoryEntry> loadedEntries = Array.Empty<HistoryEntry>();
    private int newArrivals;
    private EntryKind? firstArrival;
    private MediaPlayer? audio;
    private MediaSource? audioSource;
    private InMemoryRandomAccessStream? audioBuffer;
    private Row? Selected => Entries.SelectedItem as Row;

    public HistoryWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await Refresh();
        Closed += (_, _) => { closed = true; CloseAudio(); };
    }

    internal void PreparePrivateArrivalView(EntryKind kind)
    {
        showPrivateContent = false;
        firstArrival = kind;
        CategoryTabs.SelectedIndex = kind == EntryKind.File ? 2 : 1;
        RevealContents.Visibility = Visibility.Visible;
        AnnounceNewArrival(kind);
        Feedback.Text = "File names, text and previews are hidden until you choose Show saved contents.";
    }

    internal void ShowSavedContents()
    {
        if (showPrivateContent) return;
        showPrivateContent = true;
        if (newArrivals == 0) ArrivalStatus.Text = !showPrivateContent && firstArrival is { } arrival ? (arrival == EntryKind.File ? "A new file was saved." : "A new text was received.") : "";
        RevealContents.Visibility = Visibility.Collapsed;
        ApplyCategory(preserveSelection: false);
        Feedback.Text = "History is readable by your Windows account. Removing history never deletes saved files.";
    }

    internal void AnnounceNewArrival(EntryKind kind)
    {
        newArrivals = Math.Min(newArrivals + 1, 100);
        ArrivalStatus.Text = newArrivals == 1
            ? (kind == EntryKind.File ? "New file saved. Refresh to see the latest history." : "New text received. Refresh to see the latest history.")
            : $"{newArrivals} new arrivals. Refresh to see the latest history.";
    }

    private void RevealContents_Click(object sender, RoutedEventArgs e) => ShowSavedContents();

    private void Category_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Entries is not null && ReferenceEquals(e.Source, CategoryTabs))
            ApplyCategory(preserveSelection: false);
    }

    private void ApplyCategory(bool preserveSelection)
    {
        Guid? selectedId = preserveSelection ? Selected?.Entry.Id : null;
        EntryKind? category = CategoryTabs.SelectedIndex switch { 1 => EntryKind.Text, 2 => EntryKind.File, _ => null };
        var rows = showPrivateContent
            ? loadedEntries.Where(entry => category is null || entry.Kind == category.Value).Select(entry => new Row(entry)).ToArray()
            : Array.Empty<Row>();
        Entries.ItemsSource = rows;
        Entries.SelectedItem = rows.FirstOrDefault(row => row.Entry.Id == selectedId);
        UpdateActions();
    }

    private async Task Use(Func<Task> action, string failure)
    {
        if (busy) return;
        try { busy = true; UpdateActions(); await action(); }
        catch (Exception) { Feedback.Text = failure; }
        finally { busy = false; UpdateActions(); }
    }

    private async Task LoadEntries()
    {
        int arrivalsWhenStarted = newArrivals;
        IReadOnlyList<HistoryEntry> entries;
        try { entries = await Task.Run(DesktopData.History.Load); historyLoadFailed = false; }
        catch { historyLoadFailed = true; throw; }
        if (closed) return;
        loadedEntries = entries;
        ApplyCategory(preserveSelection: true);
        newArrivals = Math.Max(0, newArrivals - arrivalsWhenStarted);
        if (newArrivals == 0) ArrivalStatus.Text = !showPrivateContent && firstArrival is { } arrival ? (arrival == EntryKind.File ? "A new file was saved." : "A new text was received.") : "";
        int fileCount = entries.Count(e => e.Kind == EntryKind.File);
        Summary.Text = $"{entries.Count - fileCount:N0} texts  |  {fileCount:N0} files  |  Most recent 100 entries on this PC";
    }

    private Task Refresh() => Use(LoadEntries, "Could not read saved history. Use Clear history only if you want to discard the unreadable entries; saved files will remain.");
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await Refresh();

    private void Selected_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Details is null) return;
        CloseAudio();
        if (InlineImage is not null) { InlineImage.Source = null; ImageBorder.Visibility = Visibility.Collapsed; }
        var item = Selected?.Entry;
        Details.Text = item?.Kind switch
        {
            EntryKind.Text => item.Text ?? "",
            EntryKind.File => item.LocalPath ?? "No saved local copy was recorded for this item.",
            _ => ""
        };
        UpdateActions();
    }

    private void UpdateActions()
    {
        if (RemoveItem is null) return;
        var entry = Selected?.Entry;
        RemoveItem.IsEnabled = !busy && entry is not null;
        ClearItems.IsEnabled = showPrivateContent && !busy && (historyLoadFailed || loadedEntries.Count > 0);
        RevealFile.IsEnabled = !busy && entry is { Kind: EntryKind.File, LocalPath: not null };
        string ext = NativeHistoryPreview.Extension(entry?.LocalPath);
        PreviewFile.IsEnabled = RevealFile.IsEnabled &&
            (PlainTextTypes.Contains(ext) || NativeHistoryPreview.ImageExtension(ext) || ext is ".pdf" or ".wav");
        StopAudio.IsEnabled = audio is not null;
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Selected?.Entry.Id is not Guid id || MessageBox.Show(this, "Remove this entry from history? The saved file will not be deleted.", "Remove history entry?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Use(async () => { await Task.Run(() => DesktopData.History.Remove(id)); await LoadEntries(); }, "Could not remove the history entry.");
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Clear this PC's transfer history? Saved files will not be deleted. New transfers can still be recorded.", "Clear transfer history?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Use(async () => { await DesktopData.ClearHistoryAsync(); await LoadEntries(); }, "Could not clear saved history.");
    }

    private void StopAudio_Click(object sender, RoutedEventArgs e)
    {
        CloseAudio();
        Feedback.Text = "Audio stopped.";
    }

    private void CloseAudio()
    {
        if (audio is { } existing)
        {
            existing.MediaEnded -= MediaEnded;
            existing.MediaFailed -= MediaFailed;
            existing.Dispose();
        }
        audio = null;
        audioSource?.Dispose();
        audioSource = null;
        audioBuffer?.Dispose();
        audioBuffer = null;
        if (StopAudio is not null) StopAudio.IsEnabled = false;
    }

    private void MediaEnded(MediaPlayer sender, object args)
    {
        _ = Dispatcher.BeginInvoke(new Action(() => { if (ReferenceEquals(audio, sender)) CloseAudio(); }));
    }

    private void MediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ReferenceEquals(audio, sender)) return;
            CloseAudio();
            Feedback.Text = "Local audio playback is unavailable. The file can still be found in its folder.";
        }));
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (Selected?.Entry is not { LocalPath: string localPath } chosen) return;
        string ext = NativeHistoryPreview.Extension(localPath);
        if (PlainTextTypes.Contains(ext)) { await PreviewTextAsync(chosen); return; }
        if (!NativeHistoryPreview.ImageExtension(ext) && ext is not (".pdf" or ".wav")) return;
        await Use(async () =>
        {
            CloseAudio();
            InlineImage.Source = null;
            ImageBorder.Visibility = Visibility.Collapsed;
            var bytes = await Task.Run(() => NativeHistoryPreview.ReadBoundedAsync(localPath));
            if (ext == ".wav")
            {
                if (!NativeHistoryPreview.IsSimpleWave(bytes))
                {
                    Feedback.Text = "Audio preview supports mono or stereo PCM WAV clips under 30 seconds.";
                    return;
                }
                var stream = await NativeHistoryPreview.BufferAsync(bytes);
                if (closed || Selected?.Entry.Id != chosen.Id) { stream.Dispose(); return; }
                audioBuffer = stream;
                try
                {
                    audioSource = MediaSource.CreateFromStream(stream, "audio/wav");
                    audio = new MediaPlayer { AutoPlay = false, Volume = 0.65 };
                    audio.CommandManager.IsEnabled = false;
                    audio.MediaFailed += MediaFailed;
                    audio.MediaEnded += MediaEnded;
                    audio.Source = audioSource;
                    audio.Play();
                    Feedback.Text = "Playing a local WAV preview.";
                }
                catch { CloseAudio(); throw; }
            }
            else
            {
                var image = ext == ".pdf"
                    ? await Task.Run(() => NativeHistoryPreview.FirstPdfPageAsync(bytes))
                    : await Task.Run(() => NativeHistoryPreview.Image(ext, bytes));
                if (closed || Selected?.Entry.Id != chosen.Id) return;
                InlineImage.Source = image;
                ImageBorder.Visibility = Visibility.Visible;
                Feedback.Text = ext == ".pdf" ? "First page rendered locally." : "Image decoded locally.";
            }
        }, "This file could not be previewed on this PC. Use Show in folder to find it.");
    }

    private async Task PreviewTextAsync(HistoryEntry chosen)
    {
        if (chosen.LocalPath is null || !PlainTextTypes.Contains(NativeHistoryPreview.Extension(chosen.LocalPath))) return;
        await Use(async () =>
        {
            string? body = await Task.Run(async () =>
            {
                var file = DesktopData.SafeExistingFile(chosen.LocalPath);
                if (file is null) return null;
                await using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
                if (source.Length > 65536) return null;
                using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
                char[] chars = new char[65537];
                int count = await reader.ReadBlockAsync(chars.AsMemory());
                return count <= 65536 ? new string(chars, 0, count) : null;
            });
            if (Selected?.Entry.Id == chosen.Id) Details.Text = body ?? "Preview unavailable. Text previews are limited to 64 KB and ordinary local files.";
        }, "Could not preview that file. Nothing was opened outside Transferio.");
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        var fullPath = DesktopData.SafeExistingFile(Selected?.Entry.LocalPath);
        if (fullPath is null) { Feedback.Text = "That saved file has moved or is unavailable."; return; }
        try
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var explorer = new ProcessStartInfo(Path.Combine(windows, "explorer.exe")) { UseShellExecute = false };
            // Open the containing folder, not the potentially executable file.
            explorer.ArgumentList.Add(Path.GetDirectoryName(fullPath)!);
            Process.Start(explorer)?.Dispose();
        }
        catch (Exception) { Feedback.Text = "Could not open the containing folder."; }
    }
}
