using System.Threading;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using ME3TweaksCore.Helpers;
using ME3TweaksCore.Misc;
using ME3TweaksCoreWPF.UI;
using ME3TweaksModManager.modmanager.localizations;
using ME3TweaksModManager.modmanager.milan.updater;
using ME3TweaksModManager.modmanager.objects.mod;
using ME3TweaksModManager.ui;
using static ME3TweaksModManager.modmanager.me3tweaks.services.M3OnlineContent;

namespace ME3TweaksModManager.modmanager.usercontrols
{
    /// <summary>
    /// Pair for mod path and it should update game. Used for mod library reload
    /// </summary>
    internal record LMPLibraryUpdateResult(string ModPath, bool UpdateGame);

    /// <summary>
    /// Library mod that can be updated
    /// </summary>
    [AddINotifyPropertyChangedInterface]
    public class LMPUpdateCandidate
    {
        public Mod Mod { get; init; }
        // Bound by UI
        public string FolderName => Path.GetFileName(Mod.ModPath.TrimEnd(Path.DirectorySeparatorChar));
    }

    /// <summary>
    /// Applies an LMP update file to a library copy of Milan
    /// </summary>
    public partial class MilanUpdatePanel : MMBusyPanelBase
    {
        private enum EState
        {
            Ready,
            PickCopy,
            CantApply,
            Working,
            SourceMismatch,
            Error,
            Skipped,
            Done
        }

        /// <summary>
        /// The update to apply. Will be null if the update has not yet been downloaded
        /// </summary>
        private LMPUpdateArchiveInfo update;

        /// <summary>
        /// Set when the update comes from the LMP update service
        /// </summary>
        private readonly LMPModUpdateInfo online;

        /// <summary>
        /// Picks the status box's color and icon
        /// </summary>
        public enum EStatusKind
        {
            None,
            Info,
            Alert,
            Error,
            Success
        }

        private CancellationTokenSource cancellation;
        private LMPUpdater updater;
        private EState State { get; set; }

        /// <summary>
        /// If the library copy got replaced
        /// </summary>
        private bool replaced;

        #region Bindings
        public bool IsReady => State == EState.Ready;
        public bool IsPickCopy => State == EState.PickCopy;
        public bool IsCantApply => State == EState.CantApply;
        public bool IsWorking => State == EState.Working;
        public bool IsSourceMismatch => State == EState.SourceMismatch;
        public bool IsError => State == EState.Error;
        public bool IsSkipped => State == EState.Skipped;
        public bool IsDone => State == EState.Done;

        public BitmapSource Banner { get; private set; }
        public string FromVersion => update?.Manifest.FromVersion ?? online?.Delta.FromVersion;
        public string ToVersion => update?.Manifest.ToVersion ?? online?.Delta.ToVersion;
        private string ModName => update?.Manifest.ModName ?? online?.mod.ModName;
        public ObservableCollectionExtended<LMPUpdateCandidate> Candidates { get; } = new();
        public string ProgressText { get; private set; }

        /// <summary>
        /// Shown next to the step, e.g. downloaded / total size
        /// </summary>
        public string ProgressDetail { get; private set; }
        public double ProgressValue { get; private set; }
        public bool ProgressIndeterminate { get; private set; } = true;
        public Mod SelectedCopy { get; private set; }
        public EStatusKind StatusKind { get; private set; }
        public string StatusHeader { get; private set; }
        public string StatusText { get; private set; }
        public string DiskSpaceText { get; private set; }
        public bool ShowDiskSpace => !hasDiskSpace;
        public string UpdateSizeText { get; private set; }
        public string CancelButtonText { get; private set; } = "Cancel";
        public string MismatchedFilesText { get; private set; }
        public string StagingPath { get; private set; }
        public string GameHeader { get; private set; }
        public string GameText { get; private set; }
        public string GameActionText { get; private set; }
        public bool ShowGameAction { get; private set; }
        public bool ShowDownloadButton => (IsCantApply || IsSourceMismatch) && downloadUrl != null;
        #endregion

        private string downloadUrl;
        private bool hasDiskSpace { get; set; }
        private bool cancelRequested;

        public GenericCommand UpdateCommand { get; private set; }
        public GenericCommand CancelCommand { get; private set; }
        public GenericCommand OpenDownloadPageCommand { get; private set; }
        public GenericCommand GameActionCommand { get; private set; }

        /// <summary>
        /// Opens the update panel in front of anything queued
        /// </summary>
        internal static void ShowUpdate(MainWindow mw, LMPUpdateArchiveInfo update)
        {
            Show(mw, new MilanUpdatePanel(update, null), null);
        }

        /// <summary>
        /// Opens the update panel for an update from the LMP update service
        /// </summary>
        /// <param name="onFinished">Called on close with true/false based on if the library copy was updated</param>
        internal static void ShowOnlineUpdate(MainWindow mw, LMPModUpdateInfo info, Action<bool> onFinished)
        {
            Show(mw, new MilanUpdatePanel(null, info), onFinished);
        }

        private static void Show(MainWindow mw, MilanUpdatePanel panel, Action<bool> onFinished)
        {
            panel.Close += (a, b) =>
            {
                mw.ReleaseBusyControl();
                onFinished?.Invoke(panel.replaced);
                if (b.Data is LMPLibraryUpdateResult result)
                {
                    // Reload mod library with specific path
                    mw.OnLMPLibraryUpdated(result.ModPath, result.UpdateGame);
                }
            };
            mw.ShowBusyControl(panel, swapImmediately: true);
        }

        private MilanUpdatePanel(LMPUpdateArchiveInfo update, LMPModUpdateInfo online)
        {
            this.update = update;
            this.online = online;
            UpdateCommand = new GenericCommand(BeginUpdate, () => (IsReady || IsPickCopy) && SelectedCopy != null && hasDiskSpace);
            CancelCommand = new GenericCommand(Cancel, () => !IsWorking || (!cancelRequested && updater is not { IsReplacing: true }));
            OpenDownloadPageCommand = new GenericCommand(() => M3Utilities.OpenWebpage(downloadUrl), () => downloadUrl != null);
            GameActionCommand = new GenericCommand(() => CloseWithResult(true), () => IsDone);
        }

        public override void OnPanelVisible()
        {
            InitializeComponent();
            if (online != null)
            {
                SetupOnlineUpdate();
            }
            else
            {
                FindLibraryCopies();
            }
        }

        public override void HandleKeyPress(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && !IsWorking)
            {
                Cancel();
            }
        }

        private void FindLibraryCopies()
        {
            var manifest = update.Manifest;
            // We don't match by mod name specifically cause we rename some mods for development
            var sameMod = M3LoadedMods.Instance.AllLoadedMods.Where(m => m.Game == MEGame.LMP && m.IsProjectMilan && m.ModDeveloper == manifest.ModDeveloper).ToList();
            // Find matching versions for our update
            var matching = sameMod.Where(m => LMPUpdateVersions.Matches(m, manifest.FromVersion)).OrderBy(m => m.ModPath, StringComparer.OrdinalIgnoreCase).ToList();
            M3Log.Information($@"LMP update {manifest.FromVersion} -> {manifest.ToVersion}: {matching.Count} matching library copies");

            downloadUrl = sameMod.Select(m => m.ModWebsite).FirstOrDefault(IsWebLink);
            var bannerMod = matching.FirstOrDefault() ?? sameMod.FirstOrDefault();
            if (bannerMod != null)
            {
                // Fetch banner image
                bannerMod.LoadBannerImage();
                Banner = bannerMod.BannerBitmap;
            }

            if (matching.Count == 0)
            {
                SetStatus(EStatusKind.Error, CantApplyHeader, sameMod.Count == 0
                    // Not in library
                    ? $"{manifest.ModName} is not present in your mod library."
                    // In library but unable to be applied
                    : CantApplyText(manifest.ModName, sameMod.Select(m => m.ModVersionString).Distinct().ToList()));
                CancelButtonText = "Close";
                SetState(EState.CantApply);
                return;
            }

            SetDiskSpace(LMPUpdater.RequiredSpace(update));
            UpdateSizeText = FileSize.FormatSize(update.BundleSize);

            if (matching.Count == 1)
            {
                // 1 mod, ready to update
                SelectedCopy = matching[0];
                SetState(EState.Ready);
            }
            else
            {
                // May have multiple copies - force user to choose
                Candidates.ReplaceAll(matching.Select(m => new LMPUpdateCandidate { Mod = m }));
                SetStatus(EStatusKind.Alert, null, $"Your library has more than one copy of {manifest.ModName} that can be updated.");
                // Show options panel
                SetState(EState.PickCopy);
            }
        }

        /// <summary>
        /// The update list already picked the library copy, we only need to check it still fits
        /// </summary>
        private void SetupOnlineUpdate()
        {
            var delta = online.Delta;
            var mod = online.mod;
            downloadUrl = online.OnlineManifest.FullReleaseUrl;
            mod.LoadBannerImage();
            Banner = mod.BannerBitmap;

            if (!LMPUpdateVersions.Matches(mod, delta.FromVersion))
            {
                // Library changed since the update check
                SetStatus(EStatusKind.Error, CantApplyHeader, CantApplyText(mod.ModName, [mod.ModVersionString]));
                CancelButtonText = "Close";
                SetState(EState.CantApply);
                return;
            }

            SetDiskSpace(LMPUpdater.RequiredSpace(delta.FinalSize, delta.BundleSize) + LMPUpdateDownloader.DownloadSpace(delta));
            UpdateSizeText = FileSize.FormatSize(delta.Size);
            SelectedCopy = mod;
            SetState(EState.Ready);
        }

        private void SetDiskSpace(long needed)
        {
            var drive = Path.GetPathRoot(Path.GetFullPath(M3LoadedMods.GetCurrentModLibraryDirectory()));
            // Must be kept as it's used elsewhere
            hasDiskSpace = !MUtilities.DriveFreeBytes(M3LoadedMods.GetCurrentModLibraryDirectory(), out var free) || (long)free >= needed;
            DiskSpaceText = $"{FileSize.FormatSize(needed)} required (only {FileSize.FormatSize((long)free)} available)";
        }

        private static bool IsWebLink(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

        private void Candidate_Checked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton { Tag: LMPUpdateCandidate candidate })
            {
                SelectedCopy = candidate.Mod;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private const string CantApplyHeader = "This update is not applicable to your library";

        // We should localize this first sentence separately
        private string CantApplyText(string modName, List<string> libraryVersions) => libraryVersions.Count == 1
            ? $"This update is for {modName} {FromVersion} -> {ToVersion}. Your library copy {libraryVersions[0]} cannot apply this update."
            : $"This update is for {modName} {FromVersion} -> {ToVersion}. None of your library copies ({string.Join(", ", libraryVersions)}) can apply this update.";

        /// <summary>
        /// Sets what the status box shows. None hides it
        /// </summary>
        private void SetStatus(EStatusKind kind, string header, string text)
        {
            StatusKind = kind;
            StatusHeader = header;
            StatusText = text;
        }

        private void SetState(EState state)
        {
            if (state is EState.Ready or EState.Working)
            {
                // Nothing to report in these
                SetStatus(EStatusKind.None, null, null);
            }
            State = state;
            foreach (var p in new[] { nameof(IsReady), nameof(IsPickCopy), nameof(IsCantApply), nameof(IsWorking), nameof(IsSourceMismatch), nameof(IsError), nameof(IsSkipped), nameof(IsDone), nameof(ShowDownloadButton), nameof(ShowDiskSpace) })
            {
                TriggerPropertyChangedFor(p);
            }
            CommandManager.InvalidateRequerySuggested();
            // Each state shows different sections, shrink to fit
            TriggerResizeNextFrame();
        }

        private void BeginUpdate()
        {
            CancelButtonText = "Cancel";
            cancellation = new CancellationTokenSource();
            var token = cancellation.Token;

            if (update == null)
            {
                // Online update, get it first
                ResetProgress(DownloadStepText(ELMPDownloadStep.Download));
                SetState(EState.Working);
                Task.Run(() => DownloadOnlineUpdate(token)).ContinueWithOnUIThread(t =>
                {
                    if (HandleTaskFailure(t))
                    {
                        return;
                    }
                    update = ((Task<LMPUpdateArchiveInfo>)t).Result;
                    StartUpdater(token);
                });
                return;
            }

            SetState(EState.Working);
            StartUpdater(token);
        }

        private void StartUpdater(CancellationToken token)
        {
            ResetProgress(StepText(ELMPUpdateStep.Extract));
            updater = new LMPUpdater(update, SelectedCopy)
            {
                Progress = ReportProgress,
#if DEBUG
                ConfirmReplace = ConfirmReplaceDebug
#endif
            };
            var runner = updater;
            Task.Run(() => runner.Run(token)).ContinueWithOnUIThread(t => OnUpdateFinished((Task<ELMPUpdateResult>)t, runner));
        }

        /// <summary>
        /// Downloads and verifies update file
        /// </summary>
        private async Task<LMPUpdateArchiveInfo> DownloadOnlineUpdate(CancellationToken token)
        {
            var delta = online.Delta;
            var downloader = new LMPUpdateDownloader(delta) { Progress = ReportDownloadProgress };
            var archivePath = await downloader.DownloadAsync(token);
            token.ThrowIfCancellationRequested();

            var info = LMPUpdateArchiveInfo.Open(archivePath);
            var m = info.Manifest;
            if (!LMPUpdateVersions.Equal(m.FromVersion, delta.FromVersion) || !LMPUpdateVersions.Equal(m.ToVersion, delta.ToVersion))
            {
                throw new Exception($"The downloaded update is for {m.FromVersion} to {m.ToVersion}, but the server manifest indicates it's for {delta.FromVersion} to {delta.ToVersion}");
            }
            M3Log.Information($@"Downloaded LMP update {m.FromVersion} -> {m.ToVersion} to {archivePath}");
            return info;
        }

        #region Progress
        private object lastProgressKey;
        private readonly Stopwatch progressThrottle = Stopwatch.StartNew();

        /// <summary>
        /// Bumped when the bar resets so late reports from the previous phase are dropped
        /// </summary>
        private int progressPhase;

        private void ResetProgress(string text)
        {
            Interlocked.Increment(ref progressPhase);
            ProgressText = text;
            ProgressDetail = null;
            ProgressValue = 0;
            ProgressIndeterminate = true;
        }

        /// <summary>
        /// Called from worker threads
        /// </summary>
        private void ReportProgress(ELMPUpdateStep step, double overall) => ShowProgress(step, StepText(step), null, overall);

        /// <summary>
        /// Called from worker threads
        /// </summary>
        private void ReportDownloadProgress(ELMPDownloadStep step, int part, double overall)
        {
            var total = online.Delta.Size;
            var detail = step == ELMPDownloadStep.Download ? $"{FileSize.FormatSize((long)(overall * total))} / {FileSize.FormatSize(total)}" : null;
            ShowProgress(step, DownloadStepText(step), detail, overall);
        }

        private void ShowProgress(object key, string text, string detail, double overall)
        {
            lock (progressThrottle)
            {
                // Plenty of calls come in, only redraw a few times a second
                if (Equals(key, lastProgressKey) && overall < 1 && progressThrottle.ElapsedMilliseconds < 100)
                {
                    return;
                }
                lastProgressKey = key;
                progressThrottle.Restart();
            }

            var phase = Volatile.Read(ref progressPhase);
            Dispatcher.BeginInvoke(() =>
            {
                if (phase != Volatile.Read(ref progressPhase))
                {
                    return;
                }
                ProgressIndeterminate = false;
                // Parallel workers can report slightly out of order, don't let the bar jump back
                ProgressValue = Math.Max(ProgressValue, overall * 100);
                ProgressText = text;
                ProgressDetail = detail;
                CommandManager.InvalidateRequerySuggested();
            });
        }

        private string StepText(ELMPUpdateStep step) => step switch
        {
            ELMPUpdateStep.Extract => "Extracting update",
            ELMPUpdateStep.CheckSource => $"Checking library copy matches {FromVersion}",
            ELMPUpdateStep.Build => $"Building {ToVersion}",
            ELMPUpdateStep.CheckCanLoad => $"Checking {ToVersion} loads",
            ELMPUpdateStep.Replace => "Replacing library copy",
            _ => step.ToString()
        };

        private static string DownloadStepText(ELMPDownloadStep step) => step == ELMPDownloadStep.Verify ? "Verifying download" : "Downloading update";
        #endregion

#if DEBUG
        /// <summary>
        /// Debug only: Allow skiping replace step
        /// </summary>
        private bool ConfirmReplaceDebug(string stagingPath)
        {
            return Dispatcher.Invoke(() => M3L.ShowDialog(window, @"[DEBUG] Replace your library copy of LMP with the updated version?", @"Debug: replace library copy?", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
        }
#endif

        /// <summary>
        /// Shows cancellation or errors from a worker task. Returns true if it failed
        /// </summary>
        private bool HandleTaskFailure(Task task)
        {
            if (task.IsCanceled || task.Exception?.Flatten().InnerExceptions.Any(e => e is OperationCanceledException) == true)
            {
                M3Log.Information(@"LMP update was cancelled");
                CancelButtonText = "Close";
                OnClosing(DataEventArgs.Empty);
                return true;
            }

            if (task.Exception != null)
            {
                var e = task.Exception.Flatten().InnerExceptions.First();
                M3Log.Exception(e, @"LMP update failed:");
                CancelButtonText = "Close";
                SetStatus(EStatusKind.Error, "The update failed to complete. Your library copy was not modified.", e.Message);
                SetState(EState.Error);
                return true;
            }
            return false;
        }

        private void OnUpdateFinished(Task<ELMPUpdateResult> task, LMPUpdater runner)
        {
            if (HandleTaskFailure(task))
            {
                return;
            }

            CancelButtonText = "Close";
            switch (task.Result)
            {
                case ELMPUpdateResult.SourceMismatch:
                    var files = runner.MismatchedFiles;
                    SetStatus(EStatusKind.Error, "Your library copy has been manually modified", $"{files.Count} {(files.Count == 1 ? "file doesn't" : "files don't")} match {ModName} {FromVersion}. Delta updates cannot apply to modified copies of the mod.");
                    MismatchedFilesText = string.Join(Environment.NewLine, files.Select(f => f.Replace('/', Path.DirectorySeparatorChar)));
                    SetState(EState.SourceMismatch);
                    break;
                case ELMPUpdateResult.Skipped:
                    StagingPath = runner.StagingPath;
                    SetStatus(EStatusKind.Info, @"Debug: replacing was skipped", $"Debug: The library copy was not modifed.");
                    SetState(EState.Skipped);
                    break;
                default:
                    replaced = true;
                    SetStatus(EStatusKind.Success, $"Library copy updated to {ToVersion}", SelectedCopy.ModPath);
                    SetGameStatus();
                    SetState(EState.Done);
                    break;
            }
        }

        /// <summary>
        /// The game plays what's installed into it, not the library copy, so offer to bring it up to date
        /// </summary>
        private void SetGameStatus()
        {
            var lmpTarget = mainwindow?.GetCurrentTarget(MEGame.LMP);
            if (lmpTarget == null)
            {
                GameHeader = "Legendary Edition Multiplayer isn't installed yet";
                GameText = "You must install Legendary Edition Multiplayer in order to play it.";
                GameActionText = "Install LMP";
                ShowGameAction = true;
                CancelButtonText = "Not now";
            }
            else if (!ProperVersion.TryParse(lmpTarget.LMPVersion, out var installed) || !ProperVersion.TryParse(ToVersion, out var target) || ProperVersion.IsLessThan(installed, target))
            {
                GameHeader = $"Your game is still on {lmpTarget.LMPVersion ?? "an older version"}";
                GameText = "You must update your game installation for the update to take effect.";
                GameActionText = "Update game installation";
                ShowGameAction = true;
                CancelButtonText = "Not now";
            }
        }

        private void Cancel()
        {
            if (IsWorking)
            {
                cancelRequested = true;
                CancelButtonText = "Cancelling...";
                cancellation?.Cancel();
                CommandManager.InvalidateRequerySuggested();
                return;
            }

            if (IsDone)
            {
                CloseWithResult(false);
                return;
            }
            OnClosing(DataEventArgs.Empty);
        }

        private void CloseWithResult(bool updateGame)
        {
            OnClosing(new DataEventArgs(new LMPLibraryUpdateResult(SelectedCopy.ModPath, updateGame)));
        }

        protected override void OnClosing(DataEventArgs args)
        {
            // Handed over from the archive importer
            update?.ArchiveStream?.Dispose();
            cancellation?.Dispose();
            if (online != null && replaced)
            {
                // Kept otherwise so a retry doesn't download it all again
                LMPUpdateDownloader.DeleteDownloads();
            }
            base.OnClosing(args);
        }
    }
}
