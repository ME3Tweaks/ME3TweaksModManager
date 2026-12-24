using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Save;
using LegendaryExplorerCore.Unreal;
using ME3TweaksCore.GameFilesystem;
using ME3TweaksCore.Helpers;
using ME3TweaksCore.NativeMods;
using ME3TweaksCore.NativeMods.Interfaces;
using ME3TweaksCore.Services;
using ME3TweaksCore.Targets;
using ME3TweaksCoreWPF.Targets;
using ME3TweaksModManager.modmanager.localizations;
using ME3TweaksModManager.modmanager.objects.launcher;
using ME3TweaksModManager.modmanager.save.shared;
using ME3TweaksModManager.modmanager.telemetry;
using ME3TweaksModManager.modmanager.windows.input;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ME3TweaksModManager.modmanager.helpers
{
    public static class GameLauncher
    {
        private const string AUTOBOOT_KEY_NAME = @"LEAutobootArgs"; // DO NOT CHANGE - USED FOR AUTOBOOT IN BINK DLL

        // DO NOT CHANGE - USED BY MILANLAUNCHER ASI. It has its own value as the bink dll deletes LEAutobootArgs before ASIs load
        private const string MILANLAUNCHER_KEY_PATH = @"HKEY_CURRENT_USER\Software\ME3Tweaks\MilanLauncher";
        private const string MILANLAUNCHER_ARGS_NAME = @"LaunchArgs";

        /// <summary>
        /// First version of the MilanLauncher ASI that supports -executable
        /// </summary>
        private const int MILANLAUNCHER_MIN_VERSION = 3;

        /// <summary>
        /// Encodes a save file to a Bioware save file ID
        /// </summary>
        /// <param name="sf"></param>
        /// <returns></returns>
        private static int GetEncodedSaveId(ISaveFile sf)
        {
            switch (sf.SaveGameType)
            {
                case ESFXSaveGameType.SaveGameType_Manual:
                    return sf.SaveNumber;
                case ESFXSaveGameType.SaveGameType_Quick:
                    return 1000000;
                case ESFXSaveGameType.SaveGameType_Auto:
                    return 2000000;
                case ESFXSaveGameType.SaveGameType_Chapter:
                    return 3000000;
                case ESFXSaveGameType.SaveGameType_Export:
                    return 4000000;
                case ESFXSaveGameType.SaveGameType_Legend:
                    return 5000000;
            }
            return 0; // Manual save
        }

        /// <summary>
        /// Sets the save used by -RESUME.
        /// </summary>
        /// <param name="window"></param>
        /// <param name="SelectedGameTarget"></param>
        /// <param name="autoresumeSaveChanged"></param>
        public static void SetAutoresumeSave(MainWindow window, GameTargetWPF SelectedGameTarget, Action autoresumeSaveChanged = null)
        {
            SaveSelectorUI ssui = new SaveSelectorUI(window, SelectedGameTarget, M3L.GetString(M3L.string_autobootSave));
            ssui.Show();
            ssui.Closed += (sender, args) =>
            {
                if (ssui.SaveWasSelected && ssui.SelectedSaveFile != null)
                {
                    Task.Run(() =>
                    {
                        M3Log.Information($@"Adjusting autoboot save for {SelectedGameTarget.Game} to {ssui.SelectedSaveFile.SaveFilePath}");
                        var lpf = MEDirectories.GetProfileSave(SelectedGameTarget.Game);

                        if (!File.Exists(lpf))
                        {
                            M3Log.Warning(@"Cannot adjust autoboot save: local profile doesn't exist");
                            return;
                        }

                        var careerId = Directory.GetParent(ssui.SelectedSaveFile.SaveFilePath).Name;
                        if (SelectedGameTarget.Game == MEGame.LE1)
                        {
                            var lp = LocalProfileLE1.DeserializeLocalProfile(lpf);
                            lp.GamerProfile.LastPlayedCharacterID = Directory.GetParent(ssui.SelectedSaveFile.SaveFilePath).Name;
                            lp.GamerProfile.LastSaveGame = Path.GetFileNameWithoutExtension(ssui.SelectedSaveFile.SaveFilePath);
                            lp.Serialize().WriteToFile(lpf);
                        }
                        else if (SelectedGameTarget.Game is MEGame.LE2 or MEGame.LE3)
                        {
                            var lp = LocalProfile.DeserializeLocalProfile(lpf, SelectedGameTarget.Game);
                            var cSaveGameIdx = SelectedGameTarget.Game == MEGame.LE2 ? (int)LocalProfile.ELE2ProfileSetting.Setting_CurrentSaveGame : (int)LocalProfile.ELE3ProfileSetting.Setting_CurrentSaveGame;
                            var cCareerIdx = SelectedGameTarget.Game == MEGame.LE2 ? (int)LocalProfile.ELE2ProfileSetting.Setting_CurrentCareer : (int)LocalProfile.ELE3ProfileSetting.Setting_CurrentCareer;
                            lp.ProfileSettings[cSaveGameIdx].Data = GetEncodedSaveId(ssui.SelectedSaveFile);
                            lp.ProfileSettings[cCareerIdx].Data = careerId;
                            lp.Serialize().WriteToFile(lpf);
                        }
                        autoresumeSaveChanged?.Invoke();
                    });
                }
            };
        }

        /// <summary>
        /// Launches the specific target.
        /// </summary>
        /// <param name="target"></param>
        /// <param name="LaunchPackage"></param>
        /// <param name="skipLauncher"></param>
        /// <param name="autoresume"></param>
        public static void LaunchGame(GameTargetWPF target, LaunchOptionsPackage LaunchPackage, bool? skipLauncher = null, bool? autoresume = null)
        {
            if (!target.Game.IsLEGame()) return;

            string args = @"";

            if (skipLauncher ?? Settings.SkipLELauncher) // Autoboot
            {
                args += $@" -game {LaunchPackage.Game.ToMEMGameNum()} -autoterminate";

                // Custom option is the vanilla launch - do not add any extra params
                if (!LaunchPackage.IsCustomOption)
                {
                    args += $@" -Subtitles {LaunchPackage.SubtitleSize} ";
                    if (LaunchPackage.Game is MEGame.LE3 or MEGame.LMP)
                    {
                        args += $@"-language={LaunchPackage.ChosenLanguage} ";
                    }
                    else
                    {
                        args += $@"-OVERRIDELANGUAGE={LaunchPackage.ChosenLanguage}";
                    }

                    if (LaunchPackage.EnableMinidumps)
                    {
                        args += @" -enableminidumps";
                    }

                    if (autoresume ?? LaunchPackage.AutoResumeSave)
                    {
                        args += @" -RESUME";
                    }

                    if (LaunchPackage.NoForceFeedback)
                    {
                        args += @" -NOFORCEFEEDBACK";
                    }

                    // Custom options
                    args += @" " + LaunchPackage.CustomExtraArgs;
                }
            }

            LaunchGame(target, args);

            M3OpenTelemetry.TrackEvent(@"LE Game Launch", new Dictionary<string, string>()
            {
                {@"Game", target.Game.ToString()},
                {@"LaunchConfig", (!LaunchPackage.IsCustomOption).ToString()},
            });
        }

        /// <summary>
        /// Launches the game. This call is blocking as it may wait for Steam to run, so it should be run on a background thread.
        /// </summary>
        /// <param name="target"></param>
        public static void LaunchGame(GameTargetWPF target, string presuppliedArguments = null)
        {
            target.ReloadGameTarget(false);

            // Don't let an override from an earlier launch apply to this one
            RegistryHandler.DeleteRegistryKey(MILANLAUNCHER_KEY_PATH, MILANLAUNCHER_ARGS_NAME);

            var useLauncherOverride = target.Game == MEGame.LMP && target.Supported && !IsDefaultLMPLocation(target.TargetPath, LMPDirectory.DefaultGamePath);
            var skipLauncher = Settings.SkipLELauncher;
            if (useLauncherOverride && !PrepareLauncherForOverride())
            {
                // Drop the autoboot args and just open the launcher, as autoboot would run the default LMP instead of this one
                M3Log.Error(@"Launcher can't boot LMP from a custom location (MilanLauncher ASI is missing or too old)");
                useLauncherOverride = false;
                skipLauncher = false;
                presuppliedArguments = @"";
            }

            // Update LODs for target
            if (target.SupportsLODUpdates() && (Settings.AutoUpdateLODs4K || Settings.AutoUpdateLODs2K))
            {
                target.UpdateLODs(Settings.AutoUpdateLODs2K);
            }


            List<string> commandLineArgs = new();
            var exe = M3Directories.GetExecutablePath(target);
            var exeDir = M3Directories.GetExecutableDirectory(target);
            var environmentVars = new Dictionary<string, string>();
            if (target.GameSource != null)
            {
                // IS GAME STEAM BASED?
                // 07/26/2026 - Do not run if app is under WINE as steam will never actually be running in the prefix.
                if (target.GameSource.Contains(@"Steam") && !WineWorkarounds.WineDetected)
                {
                    var steamInstallPath = M3Utilities.GetRegistrySettingString(@"HKEY_LOCAL_MACHINE\SOFTWARE\Wow6432Node\Valve\Steam", @"InstallPath");
                    if (steamInstallPath != null && Directory.Exists(steamInstallPath))
                    {
                        environmentVars[@"SteamPath"] = steamInstallPath;

                        // Ensure steam is running and ready
                        var steamExe = Path.Combine(steamInstallPath, @"steam.exe");
                        EnsureSteamRunning(steamExe); // Can block up for some time!
                    }

                    int gameId = 0;
                    switch (target.Game)
                    {
                        case MEGame.ME1:
                            gameId = 17460;
                            break;
                        case MEGame.ME2:
                            gameId = 24980;
                            break;
                        case MEGame.ME3:
                            gameId = 1238020;
                            break;
                        case MEGame.LE1:
                        case MEGame.LE2:
                        case MEGame.LE3:
                        case MEGame.LMP:
                            gameId = 1328670;
                            break;
                    }

                    environmentVars[@"SteamAppId"] = gameId.ToString();
                    environmentVars[@"SteamGameId"] = gameId.ToString();
                    environmentVars[@"SteamOverlayGameId"] = gameId.ToString();

                    // Make steam_appid.txt next to exe. It can help launch game if steam.exe is already running
                    WriteSteamAppId(exeDir, gameId);
                }
            }

            if (skipLauncher && target.Game.IsLEGame() && !MRunningGameInfo.IsGameRunning(MEGame.LELauncher))
            {
                // Custom LMP installs don't have a launcher next to them
                var launcherPath = useLauncherOverride ? LEDirectory.LauncherPath : Path.Combine(target.TargetPath, @"..", @"Launcher");
                var launcherTarget = new GameTargetWPF(MEGame.LELauncher, launcherPath, false);
                var failedValidationReason = launcherTarget.ValidateTarget();
                if (failedValidationReason == null)
                {
                    // Ensure bypass is installed
#if DEBUG
                    launcherTarget.InstallBinkBypass(false); // If bink fails to install, whatever. Launcher may be running.
#else
                    // In release mode we will always install bink bypass
                    launcherTarget.InstallBinkBypass(false); // If bink fails to install, whatever. Launcher may be running.
#endif
                }
                commandLineArgs.Add($@"-game"); // Autoboot dll
                commandLineArgs.Add((target.Game.ToMEMGameNum()).ToString()); // MEM Game Num is 1-3, 4 is LMP
                commandLineArgs.Add(@"-autoterminate");

            }

#if DEBUG
            if (target.Game.IsLEGame() && !target.Supported)
            {
                commandLineArgs.Add(@"-NoHomeDir");
            }
#endif

            if (useLauncherOverride)
            {
                var overrideArgs = BuildMilanLauncherArgs(exe, presuppliedArguments ?? string.Join(@" ", commandLineArgs));
                WriteLEAutobootValue(@""); // Strip autoboot - ASI handles it
                RegistryHandler.WriteRegistryString(MILANLAUNCHER_KEY_PATH, MILANLAUNCHER_ARGS_NAME, overrideArgs);
                M3Log.Information($@"Wrote MilanLauncher command line: '{overrideArgs}'");
                RunGame(target, exe, overrideArgs, null, environmentVars);
            }
            else if (presuppliedArguments != null)
            {
                // We were passed in arguments to use
                if (target.Supported)
                {
                    WriteLEAutobootValue(presuppliedArguments);
                }
                RunGame(target, exe, presuppliedArguments, null, environmentVars);
            }
            else
            {
                // We use the generated command line arguments as none were passed in
                if (target.Game.IsLEGame() && target.Supported)
                {
                    WriteLEAutobootValue(string.Join(@" ", commandLineArgs));
                }
                RunGame(target, exe, null, commandLineArgs, environmentVars);
                //M3Utilities.RunProcess(exe, commandLineArgs, false, true, false, false, environmentVars);
            }

            Thread.Sleep(3500); // Keep task alive for a bit
        }

        /// <summary>
        /// If the path is where the launcher expects LMP to be, next to the other LE games
        /// </summary>
        /// <param name="targetPath">The LMP target's path</param>
        /// <param name="defaultPath">The default LMP path. If null, we don't know where LE is, so the target is assumed to be the default</param>
        internal static bool IsDefaultLMPLocation(string targetPath, string defaultPath)
        {
            if (string.IsNullOrWhiteSpace(defaultPath))
            {
                return true;
            }

            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetPath)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(defaultPath)), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Converts bink autoboot arguments to ones for the MilanLauncher ASI
        /// </summary>
        /// <param name="exe">LMP executable to run</param>
        /// <param name="args">Autoboot arguments</param>
        internal static string BuildMilanLauncherArgs(string exe, string args)
        {
            // Bink dll boots the default LMP if it sees -game - strip it out
            if (args != null)
            {
                args = args.Replace(@"-game 4", @"").Trim();
            }
            return $@"-executable ""{Path.GetFullPath(exe)}"" {args}".Trim();
        }

        /// <summary>
        /// Makes sure the LE launcher can boot an LMP that isn't in the default location
        /// </summary>
        /// <returns>False if the launcher won't be able to</returns>
        private static bool PrepareLauncherForOverride()
        {
            var launcherPath = LEDirectory.LauncherPath;
            if (launcherPath == null)
            {
                M3Log.Error(@"Could not find the LE launcher");
                return false;
            }

            var launcherTarget = new GameTargetWPF(MEGame.LELauncher, launcherPath, false);
            var failedValidationReason = launcherTarget.ValidateTarget();
            if (failedValidationReason != null)
            {
                M3Log.Error($@"LE launcher at {launcherPath} is not a valid target: {failedValidationReason}");
                return false;
            }

            try
            {
                // ASI won't load without this. It'll fail if the launcher is running, but then it's probably already installed
                if (!MRunningGameInfo.IsGameRunning(MEGame.LELauncher))
                {
                    launcherTarget.InstallBinkBypass(false);
                }

                if (!HasUsableMilanLauncherASI(launcherTarget))
                {
                    ASIManager.InstallASIToTargetByGroupID(ASIModUpdateGroupID.LEL_MilanLauncher, @"Milan Launcher", launcherTarget).Wait();
                }
            }
            catch (Exception e)
            {
                M3Log.Exception(e, @"Error preparing launcher for custom LMP location:");
            }

            return launcherTarget.IsBinkBypassInstalled() && HasUsableMilanLauncherASI(launcherTarget);
        }

        private static bool HasUsableMilanLauncherASI(GameTarget launcherTarget)
        {
            return launcherTarget.GetInstalledASIs().Any(x => x switch
            {
                IKnownInstalledASIMod known => known.AssociatedManifestItem.OwningMod.UpdateGroupId == (int)ASIModUpdateGroupID.LEL_MilanLauncher && known.AssociatedManifestItem.Version >= MILANLAUNCHER_MIN_VERSION,
                // Look at build info
                IUnknownInstalledASIMod unknown => unknown.DllVersionInfo?.OriginalFilename == @"LELMilanLauncher.asi" && unknown.DllVersionInfo.FileMajorPart >= MILANLAUNCHER_MIN_VERSION,
                _ => false
            });
        }

        /// <summary>
        /// Writes the steam App ID to the given exectuable directory so steam can know its a steam game
        /// </summary>
        /// <param name="exeDir"></param>
        /// <param name="gameId"></param>
        public static void WriteSteamAppId(string exeDir, int gameId)
        {
            var steamappidfile = Path.Combine(exeDir, @"steam_appid.txt");
            if (!File.Exists(steamappidfile))
            {
                try
                {
                    File.WriteAllText(steamappidfile, gameId.ToString());
                }
                catch (Exception e)
                {
                    M3Log.Error($@"Could not install steam_appid.txt: {e.Message}");
                }
            }
        }

        private static void RunGame(GameTargetWPF target, string exe, string commandLineArgsString, List<string> commandLineArgsList, Dictionary<string, string> environmentVars)
        {
            // If the game source is steam and it's LE, we can use Link2EA as they all require EA app to run.
            // ME3 is also included
            // ME1 and ME2 do not use EA App and are natively on steam
            if (target.GameSource != null && target.GameSource.Contains(@"Steam") && (target.Game == MEGame.ME3 || target.Game.IsLEGame() || target.Game == MEGame.LELauncher))
            {
                // Experimental: Use Link2EA to boot without EA sign in
                var link2EA = RegistryHandler.GetRegistryString(@"HKEY_CLASSES_ROOT\link2ea\shell\open\command", "");
                if (link2EA != null)
                {
                    // We found Link2EA
                    var splitStr = link2EA.Split('"')
                        .Select((element, index) => index % 2 == 0  // If even index
                            ? element.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)  // Split the item
                            : new string[] { element })  // Keep the entire item
                        .SelectMany(element => element).ToList();
                    exe = splitStr[0]; // Use EA Link

                    var theme = target.Game == MEGame.ME3 ? @"me3" : @"met";
                    var gameId = target.Game == MEGame.ME3 ? 1238020 : 1328670; // Game IDs on steam
                    commandLineArgsString = $@"link2ea://launchgame/{gameId}?platform=steam&theme={theme}"; // The id of what to run.
                }
            }

            // Run game with command line arguments - either built (string) or passed in (list). We always build for steam games ME3/LE if we find Link2EA.
            if (commandLineArgsString != null)
            {
                MUtilities.RunProcess(exe, argsS: commandLineArgsString, waitForProcess: false, allowReattemptAsAdmin: true, environmentVariables: environmentVars);
            }
            else if (commandLineArgsList != null)
            {
                MUtilities.RunProcess(exe, argsL: commandLineArgsList, waitForProcess: false, allowReattemptAsAdmin: true, environmentVariables: environmentVars);
            }
            else
            {
                // Re-attempt as admin is allowed for ME1.
                MUtilities.RunProcess(exe, waitForProcess: false, allowReattemptAsAdmin: true, environmentVariables: environmentVars);
            }
        }

        private static void WriteLEAutobootValue(string bootArgs)
        {
            // a space must precede the arguments - I'm too lazy to fix the terrible cmdline C++ code I wrote 
            MSharedSettings.WriteSettingString(AUTOBOOT_KEY_NAME, bootArgs);
            M3Log.Information($@"Wrote autoboot command line: '{bootArgs}'");
        }

        /// <summary>
        /// Ensures steam is running and the user is logged in.
        /// </summary>
        /// <param name="steamExe"></param>
        private static bool EnsureSteamRunning(string steamExe)
        {
            int numTicksSteamLoggedIn = 0;
            int numRetries = 10;
            int timeBetweenRetries = 2000; // 2 seconds
            bool startingUpSteam = false;
            while (numRetries > 0)
            {
                var steamInfo = getRunningSteamInfo();
                if (steamInfo.steamProcessId > 0 && steamInfo.steamUserId > 0)
                {
                    // Steam is running, user is logged in, we are good to go
                    if (!startingUpSteam || numTicksSteamLoggedIn > 1)
                    {
                        M3Log.Information(@"Steam running and user is logged in, continuing game launch");
                        return true;
                    }
                    else
                    {
                        M3Log.Information($@"Waiting for steam to finish initializing... ({numRetries} retries left)");
                        numTicksSteamLoggedIn++;
                    }

                }
                else if (steamInfo.steamProcessId > 0 && steamInfo.steamUserId <= 0)
                {
                    // Steam is running but the user is not yet logged in
                    M3Log.Information($@"Steam running, but not yet logged in, will retry running game ({numRetries} retries left)");
                }
                else if (steamInfo.steamProcessId <= 0 && !startingUpSteam)
                {
                    // Steam is not running
                    // We need to run steam or it's going to throw the application error message.
                    M3Log.Information($@"Steam not running. Launching now.");
                    startingUpSteam = true;
                    MUtilities.RunProcess(steamExe, waitForProcess: false);
                }
                else if (startingUpSteam)
                {
                    M3Log.Information($@"Waiting for steam process to startup ({numRetries} retries left)");
                }
                Thread.Sleep(timeBetweenRetries);
                numRetries--;
            }

            M3Log.Error(@"Steam could not be launched + logged into within the retry period. The game executable may throw application error message when it's launched. Running steam games requires steam to be running");
            return false;
        }

        private static (int steamProcessId, int steamUserId) getRunningSteamInfo()
        {
            var currentSteamPid = M3Utilities.GetRegistrySettingInt(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", @"pid"); // Set when the steam client has started up
            var currentSteamUser = M3Utilities.GetRegistrySettingInt(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", @"ActiveUser"); // Set when the user is logged in. Cannot launch until this is set

            return (currentSteamPid, currentSteamUser);
        }
    }
}
