using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Transferio.History;
using Transferio.Pairing;
using Transferio.Pairing.Transfers;
using ShareTheme = Transferio.History.ThemeMode;

namespace Transferio.Desktop;

public partial class BrowserPairingWindow
{
    private readonly ObservableCollection<TransferRow> fileRows = [];
    private readonly HashSet<Guid> recordedText = [];
    private readonly Dictionary<Guid, long> observedTextEpochs = [];
    private readonly HashSet<Guid> savingFileReceipts = [];
    private readonly Dictionary<Guid, (FileTransferSnapshot File, long Epoch)> queuedFileReceipts = [];
    private Task pendingHistory = Task.CompletedTask;
    private bool settingControls, autoHistoryPresented;
    private HistoryWindow? activeHistory;
    private DateTimeOffset historyRetryAt;

    private sealed class TransferRow(FileTransferSnapshot snapshot) : INotifyPropertyChanged
    {
        public FileTransferSnapshot Current { get; private set; } = snapshot;
        public string FileName => Current.Name;
        public string Status
        {
            get
            {
                bool received = Current.Direction == "PhoneToPc";
                string size = Current.Size < 1024 ? $"{Current.Size:N0} B" : Current.Size < 1048576
                    ? $"{Current.Size / 1024.0:N1} KB" : $"{Current.Size / 1048576.0:N1} MB";
                string state = Current.State switch
                {
                    "Offered" => received ? "Awaiting your decision" : "Awaiting phone",
                    "Accepted" => received ? $"Receiving ({Progress:0}%)" : "Phone accepted; save not confirmed",
                    "Complete" => received ? "Saved to this PC" : "Finished",
                    "Declined" => "Declined",
                    "Cancelled" => "Cancelled",
                    "Failed" => "Failed; offer again if needed",
                    _ => Current.State
                };
                return $"{(received ? "From phone" : "To phone")}  |  {size}  |  {state}";
            }
        }
        public double Progress => Current.Size <= 0 ? 0 : Math.Clamp(Current.Offset * 100.0 / Current.Size, 0, 100);
        public Visibility ProgressVisibility => Visible(Current.Direction == "PhoneToPc" && Current.State == "Accepted");
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Notify([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
        public void Refresh(FileTransferSnapshot next)
        {
            if (Current == next) return;
            Current = next;
            Notify(nameof(FileName));
            Notify(nameof(Status));
            Notify(nameof(Progress));
            Notify(nameof(ProgressVisibility));
        }
    }

    private void InitializeSharing()
    {
        FileItems.ItemsSource = fileRows;
        ThemePicker.ItemsSource = Enum.GetValues<ShareTheme>();
        UpdateSettingsControls();
    }

    private void UpdateSettingsControls()
    {
        settingControls = true;
        try
        {
            var settings = DesktopData.Settings;
            SaveFolderLabel.Text = settings.DownloadDirectory is null
                ? "No automatic save folder selected."
                : $"Save folder: {settings.DownloadDirectory}";
            ThemePicker.SelectedItem = settings.Theme;
            AutoAccept.IsChecked = settings.AutoAcceptNewFiles;
            AutoAccept.IsEnabled = settings.DownloadDirectory is not null && !busy && !closing;
        }
        finally { settingControls = false; }
    }

    private void RenderFileActions()
    {
        if (AcceptFile is null || FileItems is null) return;
        var item = (FileItems.SelectedItem as TransferRow)?.Current;
        bool available = !closing && !busy && server?.GetSnapshot().Phase == "Ready";
        AcceptFile.IsEnabled = available && item?.Direction == "PhoneToPc" && item.State == "Offered";
        DeclineFile.IsEnabled = AcceptFile.IsEnabled;
        CancelFile.IsEnabled = available && (item?.State is "Offered" or "Accepted");
        ChooseFiles.IsEnabled = available;
        ChooseFolder.IsEnabled = !busy && !closing;
        ThemePicker.IsEnabled = ChooseFolder.IsEnabled;
        AutoAccept.IsEnabled = ChooseFolder.IsEnabled && DesktopData.Settings.DownloadDirectory is not null;
    }

    // Desktop-only final receipts outlive the network snapshots and are drained again after stop.
    private void CaptureCompletedFiles(PairingServer? active, bool force = false)
    {
        long epoch = DesktopData.HistoryEpoch;
        foreach (var discarded in queuedFileReceipts.Where(entry => entry.Value.Epoch != epoch).Select(entry => entry.Key).ToArray())
            queuedFileReceipts.Remove(discarded);
        if (active is not null)
            foreach (var receipt in active.Transfers.DrainCompletedDesktopReceipts())
            {
                if (queuedFileReceipts.Count < HistoryStore.Capacity)
                    queuedFileReceipts.TryAdd(receipt.Id, (receipt, epoch));
                else
                    Feedback.Text = "Local history needs attention. The saved files are unchanged.";
            }
        if (!force && DateTimeOffset.UtcNow < historyRetryAt) return;
        foreach (var (file, observedEpoch) in queuedFileReceipts.Values.ToArray())
        {
            if (!savingFileReceipts.Add(file.Id)) continue;
            var direction = file.Direction == "PhoneToPc" ? TransferDirection.Received : TransferDirection.Sent;
            HistoryEntry? saved = null;
            QueueHistory(observedEpoch, () => saved = DesktopData.History.AddFile(direction, file.Name, file.Size, file.SavedPath),
                retry: () => { savingFileReceipts.Remove(file.Id); },
                finished: () =>
                {
                    savingFileReceipts.Remove(file.Id);
                    queuedFileReceipts.Remove(file.Id);
                    NoticeSavedArrival(saved, observedEpoch);
                });
        }
    }

    private void RefreshFiles(bool ready)
    {
        CaptureCompletedFiles(server);
        var files = ready ? server?.Transfers.GetSnapshot() : null;
        if (files is null)
        {
            if (fileRows.Count > 0) fileRows.Clear();
            RenderFileActions();
            return;
        }
        foreach (var file in files)
        {
            var row = fileRows.FirstOrDefault(x => x.Current.Id == file.Id);
            if (row is null) fileRows.Add(new TransferRow(file)); else row.Refresh(file);

        }
        RenderFileActions();
    }

    private void RenderText(PairingSnapshot state)
    {
        var transcript = string.Join(Environment.NewLine, state.Messages.Select(m =>
            $"{m.Sender}{(m.Sender == "PC" ? (m.Delivered ? " [delivered]" : " [pending]") : "")}: {m.Text}"));
        if (Transcript.Text != transcript)
        {
            Transcript.Text = transcript;
            Transcript.ScrollToEnd();
        }
        var needAck = state.Messages.Where(m => m.Sender != "PC" && !m.Delivered).Select(m => m.Id).ToArray();
        if (needAck.Length > 0) server?.AcknowledgeDesktopMessages(needAck);
        long epoch = DesktopData.HistoryEpoch;
        foreach (var msg in state.Messages)
        {
            if (!observedTextEpochs.TryGetValue(msg.Id, out long observedEpoch))
                observedTextEpochs.Add(msg.Id, observedEpoch = epoch);
            if (observedEpoch != epoch) continue;
            var fromPc = msg.Sender == "PC";
            if ((!fromPc || msg.Delivered) && DateTimeOffset.UtcNow >= historyRetryAt && recordedText.Add(msg.Id))
            {
                HistoryEntry? saved = null;
                QueueHistory(observedEpoch, () => saved = DesktopData.History.AddText(fromPc ? TransferDirection.Sent : TransferDirection.Received, msg.Text),
                    retry: () => recordedText.Remove(msg.Id),
                    finished: () => NoticeSavedArrival(saved, observedEpoch));
            }
        }
    }

    private void QueueHistory(long epoch, Action action, Action retry, Action? finished = null)
    {
        pendingHistory = SaveAfter(pendingHistory, epoch, action, retry, finished);
    }

    private async Task SaveAfter(Task prior, long epoch, Action action, Action retry, Action? finished)
    {
        await prior;
        try { await DesktopData.WriteObservedHistoryAsync(epoch, action); finished?.Invoke(); }
        catch (Exception)
        {
            // Let the next render try again; never lose a saved file because its metadata failed.
            historyRetryAt = DateTimeOffset.UtcNow.AddSeconds(5);
            retry();
            if (!closing) { Feedback.Text = "Could not save history on this PC. The transfer result is unchanged."; }
        }
    }

    private void Draft_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (Send.IsEnabled) Send_Click(Send, new RoutedEventArgs());
        }
    }

    private void FileSelection_Changed(object sender, SelectionChangedEventArgs e) => RenderFileActions();

    private async void ChooseFiles_Click(object sender, RoutedEventArgs e)
    {
        if (server?.GetSnapshot().Phase != "Ready" || busy) return;
        var dialog = new OpenFileDialog { Multiselect = true, CheckFileExists = true, DereferenceLinks = false, Title = "Select files to offer to this phone" };
        if (dialog.ShowDialog(this) == true) await OfferFiles(dialog.FileNames);
    }

    private void Files_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !busy && server?.GetSnapshot().Phase == "Ready" && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Files_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (server?.GetSnapshot().Phase == "Ready" && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            await OfferFiles(paths);
    }

    private Task OfferFiles(IEnumerable<string> paths) => Act(async () =>
    {
        var active = server;
        if (active?.GetSnapshot().Phase != "Ready") return;
        var picks = paths.Distinct(StringComparer.OrdinalIgnoreCase).Take(17).ToArray();
        if (picks.Length > 16) { Feedback.Text = "Choose no more than 16 files."; return; }
        int offered = 0;
        foreach (var path in picks)
        {
            try
            {
                if (await active.Transfers.OfferFromDesktopAsync(path, lifetime.Token) is not null) offered++;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            if (active.GetSnapshot().Phase != "Ready") break;
        }
        Feedback.Text = $"Offered {offered} of {picks.Length} files. The phone still needs to accept them.";
    }, "Could not offer files. Select ordinary local files within the size and session limits.");

    private async void AcceptFile_Click(object sender, RoutedEventArgs e) => await Act(async () =>
    {
        var active = server;
        if (active is null || FileItems.SelectedItem is not TransferRow { Current.Direction: "PhoneToPc", Current.State: "Offered" } row) return;
        var picker = PickDirectory("Choose where to save the received file");
        if (picker is null) return;
        var accepted = await active.Transfers.AcceptFromPhoneAsync(row.Current.Id, picker, lifetime.Token);
        Feedback.Text = accepted ? "Accepted. The phone can now send the file." : "Could not accept the file. Check the selected folder or current offer.";
    }, "Could not accept into this folder. Choose a writable folder on this PC.");

    private void DeclineFile_Click(object sender, RoutedEventArgs e)
    {
        if (!DeclineFile.IsEnabled || FileItems.SelectedItem is not TransferRow row) return;
        server?.Transfers.DeclineFromPhone(row.Current.Id);
        Render();
    }

    private void CancelFile_Click(object sender, RoutedEventArgs e)
    {
        if (!CancelFile.IsEnabled || FileItems.SelectedItem is not TransferRow row) return;
        server?.Transfers.Cancel(row.Current.Id);
        Render();
    }

    private string? PickDirectory(string title)
    {
        var picker = new OpenFolderDialog { Title = title };
        var folder = DesktopData.Settings.DownloadDirectory;
        if (folder is not null && Directory.Exists(folder)) picker.InitialDirectory = folder;
        return picker.ShowDialog(this) == true ? DesktopData.SafeExistingDirectory(picker.FolderName) : null;
    }

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e) => await Act(async () =>
    {
        var folder = PickDirectory("Choose a local folder for incoming files");
        if (folder is not null) await ChangeSettings(DesktopData.Settings with { DownloadDirectory = folder });
    }, "Could not save that folder. Choose an ordinary folder on this PC.");

    private async void AutoAccept_Changed(object sender, RoutedEventArgs e)
    {
        if (settingControls || AutoAccept is null || !IsInitialized) return;
        var enable = AutoAccept.IsChecked == true;
        await Act(async () =>
        {
            if (enable && DesktopData.SafeExistingDirectory(DesktopData.Settings.DownloadDirectory) is null)
            {
                UpdateSettingsControls();
                Feedback.Text = "Choose a writable local save folder before enabling automatic acceptance.";
                return;
            }
            await ChangeSettings(DesktopData.Settings with { AutoAcceptNewFiles = enable });
        }, "Could not change automatic acceptance.");
        UpdateSettingsControls();
    }

    private async void Theme_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (settingControls || ThemePicker?.SelectedItem is not ShareTheme theme || !IsInitialized) return;
        await Act(() => ChangeSettings(DesktopData.Settings with { Theme = theme }), "Could not save the theme.");
        UpdateSettingsControls();
    }

    private async Task ChangeSettings(TransferSettings settings)
    {
        // An explicit disable takes effect before disk writes, including if writing settings fails.
        if (!settings.AutoAcceptNewFiles) server?.Transfers.SetAutoAcceptFromPhone(null);
        await DesktopData.SaveSettings(settings);
        UpdateSettingsControls();
        ApplyAutoAccept();
    }

    private void ApplyAutoAccept()
    {
        if (server is null) return;
        var preferences = DesktopData.Settings;
        var folder = preferences.AutoAcceptNewFiles ? DesktopData.SafeExistingDirectory(preferences.DownloadDirectory) : null;
        if (!server.Transfers.SetAutoAcceptFromPhone(folder) || preferences.AutoAcceptNewFiles && folder is null)
            Feedback.Text = "Automatic acceptance is unavailable for this folder. New offers will ask first.";
    }

    private async void StartOver_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "End this session and clear its unsent draft and pending transfers? Saved files and completed history remain.", "Start over?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Act(async () =>
        {
            await StopSession();
            Draft.Clear();
            Feedback.Text = "Session cleared. Start a new invitation when ready.";
        }, "Could not clear the session. Close Transferio to stop the connection.");
    }

    private async void History_Click(object sender, RoutedEventArgs e)
    {
        CaptureCompletedFiles(server, force: true);
        await pendingHistory;
        if (closing) return;
        try { OpenHistory(); }
        catch (Exception) { Feedback.Text = "Could not open local transfer history."; }
    }

    private void ResetAutoHistory()
    {
        autoHistoryPresented = false;
        ArrivalNotice.Text = "";
    }

    private void NoticeSavedArrival(HistoryEntry? saved, long observedEpoch)
    {
        if (saved is not { Direction: TransferDirection.Received } ||
            observedEpoch != DesktopData.HistoryEpoch || closing || !IsVisible) return;
        ArrivalNotice.Text = saved.Kind == EntryKind.File
            ? "A new file was saved. Use transfer history to view it."
            : "A new text was received. Use transfer history to read it.";
        if (activeHistory is not null)
        {
            autoHistoryPresented = true;
            activeHistory.AnnounceNewArrival(saved.Kind);
            return;
        }
        if (autoHistoryPresented || server?.GetSnapshot().Phase != "Ready") return;
        // Closing the panel is respected for the remainder of this session.
        autoHistoryPresented = true;
        try { OpenHistory(saved.Kind); }
        catch (Exception) { /* The nonblocking arrival status remains visible. */ }
    }

    private void OpenHistory(EntryKind? automaticKind = null)
    {
        if (closing || !IsVisible) return;
        if (activeHistory is { } existing)
        {
            if (automaticKind is null)
            {
                existing.ShowSavedContents();
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.Activate(); // only an explicit click.
            }
            return;
        }

        var history = new HistoryWindow { Owner = this, ShowActivated = automaticKind is null, ShowInTaskbar = false };
        if (automaticKind is { } kind) history.PreparePrivateArrivalView(kind);
        history.Closed += (_, _) =>
        {
            if (ReferenceEquals(activeHistory, history)) activeHistory = null;
        };
        activeHistory = history;
        try { history.Show(); }
        catch { activeHistory = null; throw; }
    }
}
