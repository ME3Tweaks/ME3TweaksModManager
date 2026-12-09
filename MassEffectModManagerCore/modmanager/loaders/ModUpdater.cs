using System.Windows;
using LegendaryExplorerCore.Helpers;
using ME3TweaksCore.Misc;
using ME3TweaksModManager.modmanager.localizations;
using ME3TweaksModManager.modmanager.milan.updater;
using ME3TweaksModManager.modmanager.nexusmodsintegration;
using ME3TweaksModManager.modmanager.objects.mod;
using ME3TweaksModManager.modmanager.usercontrols;
using static ME3TweaksModManager.modmanager.me3tweaks.services.M3OnlineContent;
using M3OnlineContent = ME3TweaksModManager.modmanager.me3tweaks.services.M3OnlineContent;

namespace ME3TweaksModManager.modmanager.loaders
{
    /// <summary>
    /// Class that contains logic for checking for updates to mods.
    /// </summary>
    public class ModUpdater
    {
        public MainWindow mainWindow { get; set; }

        public static ModUpdater Instance { get; private set; }
        private ModUpdater() { }
        internal void CheckAllModsForUpdates()
        {
            var updatableMods = M3LoadedMods.Instance.AllLoadedMods.Where(x => x.IsUpdatable).ToList();
            if (updatableMods.Count > 0)
            {
                CheckModsForUpdates(updatableMods);
            }
        }

        internal void CheckNonWhitelistedNexusModsForUpdates()
        {
            var nonWhiteListed = M3LoadedMods.Instance.AllLoadedMods.Where(x => x.NexusModID > 0 && !x.IsUpdatable && x.NexusUpdateCheck).ToList();
            if (nonWhiteListed.Count > 0)
            {
                var updates = CheckForModUpdatesAgainstNexusAPI(nonWhiteListed).Distinct().ToList();
                if (updates.Any())
                {
                    Application.Current.Dispatcher.Invoke(delegate
                    {
                        var modUpdatesNotificationDialog = new ModUpdateInformationPanel(updates);
                        modUpdatesNotificationDialog.Close += (sender, args) =>
                        {
                            if (!mainWindow.HasQueuedPanel())
                            {
                                // No more batch panels so we should handle the result on Release
                                mainWindow.HandleBatchPanelResult = true;
                            }
                            mainWindow.ReleaseBusyControl();
                        };
                        mainWindow.ShowBusyControl(modUpdatesNotificationDialog);
                    });
                }
            }
        }

        internal void CheckModsForUpdates(List<Mod> updatableMods, bool restoreMode = false)
        {
            M3Log.Information($@"Checking {updatableMods.Count} eligible mods for updates.");
            if (Settings.LogModUpdater)
            {
                foreach (var m in updatableMods)
                {
                    M3Log.Information($@" >> Checking for updates to {m.Game} {m.ModName} {m.ParsedModVersion}");
                }
            }

            foreach (var m in updatableMods)
            {
                m.IsCheckingForUpdates = true;
            }

            BackgroundTask bgTask = BackgroundTaskEngine.SubmitBackgroundJob(@"ModCheckForUpdates", M3L.GetString(M3L.string_checkingModsForUpdates), M3L.GetString(M3L.string_modUpdateCheckCompleted));
            void updateCheckProgressCallback(string newStr)
            {
                BackgroundTaskEngine.SubmitBackgroundTaskUpdate(bgTask, newStr);
            }

            // LMP has its own update service independent of Nexus/Classic
            var lmpMods = updatableMods.Where(x => x.IsLMPMilan).ToList();
            var otherMods = updatableMods.Where(x => !x.IsLMPMilan).ToList();

            var updates = new List<ModUpdateInfo>();
            var updateManifestModInfos = otherMods.Count > 0 ? M3OnlineContent.CheckForModUpdates(otherMods, restoreMode, updateCheckProgressCallback) : new List<ModUpdateInfo>();
            if (updateManifestModInfos != null)
            {
                //Calculate CLASSIC Updates
                updates.AddRange(updateManifestModInfos.Where(x => x.updatecode > 0 && (x.applicableUpdates.Count > 0 || x.filesToDelete.Count > 0)));
                foreach (var v in updates)
                {
                    M3Log.Information($@"Classic mod out of date: {v.mod.ModName} {v.mod.ParsedModVersion}, server version: {v.LocalizedServerVersionString}");
                }

                //Calculate MODMAKER Updates
                foreach (var mm in otherMods.Where(x => x.ModModMakerID > 0))
                {
                    var matchingServerMod = updateManifestModInfos.FirstOrDefault(x => x is M3OnlineContent.ModMakerModUpdateInfo mmui && mmui.ModMakerId == mm.ModModMakerID);
                    if (matchingServerMod != null)
                    {
                        var serverVer = Version.Parse(matchingServerMod.versionstr + @".0"); //can't have single digit version
                        if (ProperVersion.IsGreaterThan(serverVer, mm.ParsedModVersion) || restoreMode)
                        {
                            if (!restoreMode)
                            {
                                M3Log.Information($@"ModMaker mod out of date: {mm.ModName} {mm.ParsedModVersion}, server version: {serverVer}");
                            }
                            else
                            {
                                M3Log.Information($@"Restore mode: Show ModMaker mod {mm.ModName} as out of date. Server version: {serverVer}");
                            }
                            matchingServerMod.mod = mm;
                            updates.Add(matchingServerMod);
                            matchingServerMod.SetLocalizedInfo();
                        }
                    }
                }

                //Calculate NEXUSMOD Updates
                foreach (var mm in otherMods.Where(x => x.NexusModID > 0 && x.ModClassicUpdateCode == 0))
                {
                    var matchingUpdateInfoForMod = updateManifestModInfos.OfType<M3OnlineContent.NexusModUpdateInfo>().FirstOrDefault(x => x.NexusModsId == mm.NexusModID);
                    if (matchingUpdateInfoForMod != null)
                    {
                        if (Version.TryParse(matchingUpdateInfoForMod.versionstr, out var serverVer))
                        {
                            if (ProperVersion.IsGreaterThan(serverVer, mm.ParsedModVersion) || restoreMode)
                            {
                                // We need to make a clone in the event a mod uses duplicate code, such as Project Variety
                                M3OnlineContent.NexusModUpdateInfo clonedInfo = new M3OnlineContent.NexusModUpdateInfo(matchingUpdateInfoForMod) { mod = mm, IsRestoreMode = restoreMode };
                                updates.Add(clonedInfo);
                                clonedInfo.SetLocalizedInfo();
                                M3Log.Information($@"NexusMods mod out of date: {mm.ModName} {mm.ParsedModVersion}, server version: {serverVer}");
                            }
                        }
                        else
                        {
                            M3Log.Error($@"Cannot parse nexusmods version of mod, skipping update check for {mm.ModName}. Server version string is {matchingUpdateInfoForMod.versionstr}");
                        }
                    }
                }
            }
            else
            {
                bgTask.FinishedUIText = M3L.GetString(M3L.string_errorCheckingForModUpdates);
            }

            if (lmpMods.Count > 0)
            {
                // Check LMP endpoint for update information
                updateCheckProgressCallback(M3L.GetString(M3L.string_interp_checkingForModUpdatesX, lmpMods[0].ModName));
                var lmpUpdates = CheckLMPForUpdates(lmpMods, restoreMode);
                if (lmpUpdates == null)
                {
                    bgTask.FinishedUIText = M3L.GetString(M3L.string_errorCheckingForModUpdates);
                }
                else
                {
                    updates.AddRange(lmpUpdates);
                }
            }

            updates = updates.Distinct().ToList();
            if (updates.Count > 0)
            {
                Application.Current.Dispatcher.Invoke(delegate
                {
                    var modUpdatesNotificationDialog = new ModUpdateInformationPanel(updates);
                    modUpdatesNotificationDialog.Close += (sender, args) =>
                    {
                        if (!mainWindow.HasQueuedPanel())
                        {
                            // No more batch panels so we should handle the result on Release
                            mainWindow.HandleBatchPanelResult = true;
                        }
                        mainWindow.ReleaseBusyControl();
                    };
                    mainWindow.ShowBusyControl(modUpdatesNotificationDialog);
                });
            }
            foreach (var m in updatableMods)
            {
                m.IsCheckingForUpdates = false;
            }
            BackgroundTaskEngine.SubmitJobCompletion(bgTask);
        }

        /// <summary>
        /// Checks the LMP update service for latest LMP update info
        /// </summary>
        private static List<ModUpdateInfo> CheckLMPForUpdates(List<Mod> lmpMods, bool restoreMode)
        {
            var manifest = LMPOnlineManifest.Fetch();
            if (manifest == null)
            {
                // Failure already logged by Fetch
                return null;
            }

            var results = new List<ModUpdateInfo>();
            var playtest = Settings.EnableLMPPlaytestChannel;
            var target = manifest.TargetVersion(playtest);

            foreach (var mod in lmpMods)
            {
                if (!restoreMode && !manifest.IsNewerThan(mod, playtest))
                {
                    continue;
                }

                // Restore mode forces full redownload
                var delta = restoreMode ? null : manifest.FindDelta(mod, playtest);
                var info = new LMPModUpdateInfo
                {
                    mod = mod,
                    OnlineManifest = manifest,
                    IncludePlaytest = playtest,
                    Delta = delta,
                    versionstr = target
                };
                // Set UI variables
                info.ResolveVersionVar();
                info.SetLocalizedInfo();
                results.Add(info);
                M3Log.Information($@"LMP out of date: {mod.ModName} {mod.ModVersionString}, server version: {target}{(manifest.IsPlaytestTarget(playtest) ? @" (playtest)" : "")}");
                M3Log.Information(delta != null ? $"Delta update available ({FileSize.FormatSize(delta.Size)} with {delta.Parts.Count} parts" : "Full update required");
            }
            return results;
        }

        public static List<ModUpdateInfo> CheckForModUpdatesAgainstNexusAPI(List<Mod> updatableMods)
        {
            BackgroundTask bgTask = BackgroundTaskEngine.SubmitBackgroundJob(@"NexusModCheckForUpdates", M3L.GetString(M3L.string_checkingModsForUpdates), M3L.GetString(M3L.string_modUpdateCheckCompleted));

            M3Log.Information($@"Checking {updatableMods.Count} non-whitelisted mods for updates.");
            if (Settings.LogModUpdater)
            {
                foreach (var m in updatableMods)
                {
                    M3Log.Information($@" >> Checking for updates to {m.Game} {m.ModName} {m.ParsedModVersion}");
                }
            }

            foreach (var m in updatableMods)
            {
                m.IsCheckingForUpdates = true;
            }

            var mui = new List<ModUpdateInfo>();
            var client = NexusModsUtilities.GetClient();
            foreach (var m in updatableMods)
            {
                BackgroundTaskEngine.SubmitBackgroundTaskUpdate(bgTask, M3L.GetString(M3L.string_interp_checkingForModUpdatesX, m.ModName));
                var updateInfo = NexusModsUtilities.GetLatestVersion(m);
                if (updateInfo != null)
                {
                    mui.Add(updateInfo);
                }
                m.IsCheckingForUpdates = false;
            }

            BackgroundTaskEngine.SubmitJobCompletion(bgTask);
            return mui;
        }

        public static void InitializeModUpdater(MainWindow mainWindow)
        {
            Instance = new ModUpdater() { mainWindow = mainWindow };
        }
    }
}
