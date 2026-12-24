using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using IniParser;
using IniParser.Model;
using ME3TweaksModManager.modmanager.diagnostics;
using ME3TweaksModManager.modmanager.helpers;
using ME3TweaksModManager.modmanager.nexusmodsintegration;
using ME3TweaksModManager.modmanager.telemetry;

namespace ME3TweaksModManager.modmanager
{
    [Localizable(false)]
    public static class Settings
    {
        #region Static Property Changed

        private static bool Loaded = false;
        public static event PropertyChangedEventHandler StaticPropertyChanged;
        /// <summary>
        /// Sets given property and notifies listeners of its change. IGNORES setting the property to same value.
        /// Should be called in property setters.
        /// </summary>
        /// <typeparam name="T">Type of given property.</typeparam>
        /// <param name="field">Backing field to update.</param>
        /// <param name="value">New value of property.</param>
        /// <param name="propertyName">Name of property.</param>
        /// <returns>True if success, false if backing field and new value aren't compatible.</returns>
        private static bool SetProperty<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            StaticPropertyChanged?.Invoke(null, new PropertyChangedEventArgs(propertyName));

            // Don't save session-only settings
            if (Loaded && !propertyName.StartsWith("SessionOnly_"))
            {
                LogSettingChanging(propertyName, value);
                Save();
            }
            return true;
        }

        private static void LogSettingChanging(string propertyName, object value)
        {
            if (Loaded && propertyName == nameof(LastSelectedTarget)) return; // This wil just generate a bunch of mostly useless logs. So only log the first one
            M3Log.Information($@"Setting changing: {propertyName} -> {value}");
        }

        #endregion
        private static bool _logModStartup = false;
        public static bool LogModStartup
        {
            get => _logModStartup;
            set => SetProperty(ref _logModStartup, value);
        }


        private static bool _logModUpdater = true;
        public static bool LogModUpdater
        {
            get => _logModUpdater;
            set => SetProperty(ref _logModUpdater, value);
        }

        private static bool _logBackupAndRestore;
        public static bool LogBackupAndRestore
        {
            get => _logBackupAndRestore;
            set => SetProperty(ref _logBackupAndRestore, value);
        }

        private static bool _launchGamesThroughOrigin = false; //Affects only ME1/ME2. ME3 always uses origin.
        public static bool LaunchGamesThroughOrigin
        {
            get => _launchGamesThroughOrigin;
            set => SetProperty(ref _launchGamesThroughOrigin, value);
        }

        private static bool _useOptimizedTextureRestore;
        public static bool UseOptimizedTextureRestore
        {
            get => _useOptimizedTextureRestore;
            set => SetProperty(ref _useOptimizedTextureRestore, value);
        }

        private static bool _generationSettingOT = true;
        public static bool GenerationSettingOT
        {
            get => _generationSettingOT;
            set
            {
                if (GenerationSettingLE || value)
                {
                    SetProperty(ref _generationSettingOT, value);
                }
                // Do not allow turning both options off
            }
        }

        private static bool _generationSettingLE = true;
        public static bool GenerationSettingLE
        {
            get => _generationSettingLE;
            set
            {
                if (GenerationSettingOT || value)
                {
                    SetProperty(ref _generationSettingLE, value);
                }
                // Do not allow turning both options off
            }
        }

        private static bool _ssuiLoadAllSAves = false;

        public static bool SSUILoadAllSaves
        {
            get => _ssuiLoadAllSAves;
            set => SetProperty(ref _ssuiLoadAllSAves, value);
        }

        private static bool _enableTelemetry = true;
        public static bool EnableTelemetry
        {
            get => _enableTelemetry;
            set => SetProperty(ref _enableTelemetry, value);
        }
        private static bool _betaMode = false;
        public static bool BetaMode
        {
            get => _betaMode;
            set => SetProperty(ref _betaMode, value);
        }


        private static bool _alphaMode = false;
        public static bool AlphaMode
        {
            get
            {
#if DEBUG && FALSE
                return true;
#else
                return _alphaMode;
#endif
            }
            set
            {
                SetProperty(ref _alphaMode, value);
            }
        }

        private static bool _configureNXMHandlerOnBoot = true;

        public static bool ConfigureNXMHandlerOnBoot
        {
            get => _configureNXMHandlerOnBoot;
            set => SetProperty(ref _configureNXMHandlerOnBoot, value);
        }

        private static bool _modMakerAutoInjectCustomKeybindsOption = false;

        public static bool ModMakerAutoInjectCustomKeybindsOption
        {
            get => _modMakerAutoInjectCustomKeybindsOption;
            set => SetProperty(ref _modMakerAutoInjectCustomKeybindsOption, value);
        }

        private static bool _modMakerControllerModOption = false;

        public static bool ModMakerControllerModOption
        {
            get => _modMakerControllerModOption;
            set => SetProperty(ref _modMakerControllerModOption, value);
        }

        private static string _selectedFilters;
        public static string SelectedFilters
        {
            get => _selectedFilters;
            set => SetProperty(ref _selectedFilters, value);
        }

        private static string _modDownloadCacheFolder;
        public static string ModDownloadCacheFolder
        {
            get => _modDownloadCacheFolder;
            set => SetProperty(ref _modDownloadCacheFolder, value);
        }

        private static string _lastSelectedTarget;
        public static string LastSelectedTarget
        {
            get => _lastSelectedTarget;
            set => SetProperty(ref _lastSelectedTarget, value);
        }

        private static int _webclientTimeout = 7; // Defaults to 7
        public static int WebClientTimeout
        {
            get => _webclientTimeout;
            set => SetProperty(ref _webclientTimeout, Math.Clamp(value, 1, 300)); // Clamp between 1-300 seconds
        }

        private static bool _logMixinStartup = false;
        public static bool LogMixinStartup
        {
            get => _logMixinStartup;
            set => SetProperty(ref _logMixinStartup, value);
        }

        private static bool _logModInstallation = false;
        public static bool LogModInstallation
        {
            get => _logModInstallation;
            set => SetProperty(ref _logModInstallation, value);
        }

        private static bool _developerMode;
        public static bool DeveloperMode
        {
            get => _developerMode;
            set => SetProperty(ref _developerMode, value);
        }

        private static bool _darkTheme;
        public static bool DarkTheme
        {
            get => _darkTheme;
            set => SetProperty(ref _darkTheme, value);
        }

        private static bool _autoUpdateLods4K = true;
        public static bool AutoUpdateLODs4K
        {
            get => _autoUpdateLods4K;
            set
            {
                if (SetProperty(ref _autoUpdateLods4K, value) && value && !changingLODSetting)
                {
                    changingLODSetting = true;
                    try
                    {
                        AutoUpdateLODs2K = false;
                    }
                    finally
                    {
                        changingLODSetting = false;
                    }
                }
            }
        }

        private static bool _autoUpdateLods2K = true;
        public static bool AutoUpdateLODs2K
        {
            get => _autoUpdateLods2K;
            set
            {
                SetProperty(ref _autoUpdateLods2K, value);
                if (!changingLODSetting && value)
                {
                    changingLODSetting = true;
                    AutoUpdateLODs4K = false;
                    changingLODSetting = false;
                }
            }
        }

        private static bool _preferCompressingPackages = true;
        public static bool PreferCompressingPackages
        {
            get => _preferCompressingPackages;
            set
            {
                SetProperty(ref _preferCompressingPackages, value);
            }
        }

        private static bool changingLODSetting;

        private static string _modLibraryPath;
        /// <summary>
        /// The path to the EXPLICITLY SET mod library. This value can be null; use the value from M3LoadedMods instead.
        /// </summary>
        public static string ModLibraryPath
        {
            get => _modLibraryPath;
            set => SetProperty(ref _modLibraryPath, value);
        }

        private static string _language;
        public static string Language
        {
            get => _language;
            set => SetProperty(ref _language, value);
        }

        private static DateTime _lastContentCheck = DateTime.MinValue;
        public static DateTime LastContentCheck
        {
            get => _lastContentCheck;
            set => SetProperty(ref _lastContentCheck, value);
        }

        private static DateTime _lastServicesFetch = DateTime.MinValue;
        /// <summary>
        /// When online services were last fetched from the server
        /// </summary>
        public static DateTime LastServicesFetch
        {
            get => _lastServicesFetch;
            set => SetProperty(ref _lastServicesFetch, value);
        }

        private static bool _showedPreviewPanel;
        public static bool ShowedPreviewPanel
        {
            get => _showedPreviewPanel;
            set => SetProperty(ref _showedPreviewPanel, value);
        }

        /// <summary>
        /// This option should be used to gate telemetry submissions; only after the onboarding dialog has shown will we allow telemetry data to be submitted.
        /// </summary>
        public static bool CanSendTelemetry => ShowedPreviewPanel && EnableTelemetry;

        private static bool _logModMakerCompiler;
        public static bool LogModMakerCompiler
        {
            get => _logModMakerCompiler;
            set => SetProperty(ref _logModMakerCompiler, value);
        }

        private static bool _skipLELauncher = true;
        public static bool SkipLELauncher
        {
            get => _skipLELauncher;
            set => SetProperty(ref _skipLELauncher, value);
        }

        private static bool _doubleClickModInstall = false;
        public static bool DoubleClickModInstall
        {
            get => _doubleClickModInstall;
            set => SetProperty(ref _doubleClickModInstall, value);
        }

        private static bool _oneTimeMessageModListIsNotListOfInstalledMods = true;
        public static bool OneTimeMessage_ModListIsNotListOfInstalledMods
        {
            get => _oneTimeMessageModListIsNotListOfInstalledMods;
            set => SetProperty(ref _oneTimeMessageModListIsNotListOfInstalledMods, value);
        }

        private static Guid _selectedLE1LaunchOption = Guid.Empty;
        public static Guid SelectedLE1LaunchOption
        {
            get => _selectedLE1LaunchOption;
            set => SetProperty(ref _selectedLE1LaunchOption, value);
        }

        private static Guid _selectedLE2LaunchOption = Guid.Empty;
        public static Guid SelectedLE2LaunchOption
        {
            get => _selectedLE2LaunchOption;
            set => SetProperty(ref _selectedLE2LaunchOption, value);
        }

        private static Guid _selectedLE3LaunchOption = Guid.Empty;
        public static Guid SelectedLE3LaunchOption
        {
            get => _selectedLE3LaunchOption;
            set => SetProperty(ref _selectedLE3LaunchOption, value);
        }

        private static Guid _selectedLMPLaunchOption = Guid.Empty;
        public static Guid SelectedLMPLaunchOption
        {
            get => _selectedLMPLaunchOption;
            set => SetProperty(ref _selectedLMPLaunchOption, value);
        }


        private static bool _enableLE1CoalescedMerge = true;
        public static bool EnableLE1CoalescedMerge
        {
            get => _enableLE1CoalescedMerge;
            set => SetProperty(ref _enableLE1CoalescedMerge, value);
        }


        private static bool _enableLMPPlaytestChannel = false;
        public static bool EnableLMPPlaytestChannel
        {
            get => _enableLMPPlaytestChannel;
            set => SetProperty(ref _enableLMPPlaytestChannel, value);
        }

        private static bool _enableLE12DAMerge = true;
        public static bool EnableLE12DAMerge
        {
            get => _enableLE12DAMerge;
            set => SetProperty(ref _enableLE12DAMerge, value);
        }

        private static bool _isLE1ConsoleKeySet;
        public static bool IsLE1ConsoleKeySet
        {
            get => _isLE1ConsoleKeySet;
            set => SetProperty(ref _isLE1ConsoleKeySet, value);
        }

        private static string _le1ConsoleKey;
        public static string LE1ConsoleKey
        {
            get => _le1ConsoleKey;
            set => SetProperty(ref _le1ConsoleKey, value);
        }

        private static Guid _instanceGuid = Guid.Empty;
        public static Guid InstanceGuid
        {
            get => _instanceGuid;
            set => SetProperty(ref _instanceGuid, value);
        }

        private static bool _isLE1MiniConsoleKeySet;
        public static bool IsLE1MiniConsoleKeySet
        {
            get => _isLE1MiniConsoleKeySet;
            set => SetProperty(ref _isLE1MiniConsoleKeySet, value);
        }

        private static string _le1MiniConsoleKey;
        public static string LE1MiniConsoleKey
        {
            get => _le1MiniConsoleKey;
            set => SetProperty(ref _le1MiniConsoleKey, value);
        }

        private static bool _enableTextureSafetyChecks = true;
        public static bool EnableTextureSafetyChecks
        {
            get => _enableTextureSafetyChecks;
            set => SetProperty(ref _enableTextureSafetyChecks, value);
        }

        private static bool _forcePullContentNextBoot = false;
        public static bool ForcePullContentNextBoot
        {
            get => _forcePullContentNextBoot;
            set => SetProperty(ref _forcePullContentNextBoot, value);
        }

        private static int _lastBootedBuild = 0;
        public static int LastBootedBuild
        {
            get => _lastBootedBuild;
            set => SetProperty(ref _lastBootedBuild, value);
        }

        private static bool _oneTimeMessageLe1CoalescedOverwriteWarning = true;
        public static bool OneTimeMessage_LE1CoalescedOverwriteWarning
        {
            get => _oneTimeMessageLe1CoalescedOverwriteWarning;
            set => SetProperty(ref _oneTimeMessageLe1CoalescedOverwriteWarning, value);
        }

        private static bool _oneTimeMessageLmpChallengeRepairAvailable = true;
        public static bool OneTimeMessage_LmpChallengeRepairAvailable
        {
            get => _oneTimeMessageLmpChallengeRepairAvailable;
            set => SetProperty(ref _oneTimeMessageLmpChallengeRepairAvailable, value);
        }

        // Linux stuff.
        private static bool _skipDarkNet = false;
        public static bool SkipDarkNet
        {
            get => _skipDarkNet;
            set => SetProperty(ref _skipDarkNet, value);
        }

        private static bool _showInstalledModsInLibrary;
        public static bool ShowInstalledModsInLibrary
        {
            get => _showInstalledModsInLibrary;
            set => SetProperty(ref _showInstalledModsInLibrary, value);
        }

        private static bool _playDialogSounds = true;
        public static bool PlayDialogSounds
        {
            get => _playDialogSounds;
            set => SetProperty(ref _playDialogSounds, value);
        }

        private static int _maxConcurrentImportOperations;
        public static int MaxConcurrentImportOperations
        {
            get => _maxConcurrentImportOperations;
            set => SetProperty(ref _maxConcurrentImportOperations, value);
        }

        private static bool _autoImportModUpdates = true;
        public static bool AutoImportModUpdates
        {
            get => _autoImportModUpdates;
            set => SetProperty(ref _autoImportModUpdates, value);
        }

        #region SESSION ONLY SETTINGS - DO NOT SAVE OR LOAD THESE
        private static bool _sessionOnly_ShowWhichModsCanCheckForUpdates;

        /// <summary>
        /// Session only setting: Show the icon for mods being able to update
        /// </summary>
        public static bool SessionOnly_ShowWhichModsCanCheckForUpdates
        {
            get => _sessionOnly_ShowWhichModsCanCheckForUpdates;
            set => SetProperty(ref _sessionOnly_ShowWhichModsCanCheckForUpdates, value);
        }


        private static bool _sessionOnly_SuppressDLCMerge;

        /// <summary>
        /// Session only setting: Prevent DLC merges from being applied to game
        /// </summary>
        public static bool SessionOnly_SuppressDLCMerge
        {
            get => _sessionOnly_SuppressDLCMerge;
            set => SetProperty(ref _sessionOnly_SuppressDLCMerge, value);
        }

        #endregion

        public static readonly string SettingsPath = Path.Combine(M3Filesystem.GetAppDataFolder(), "settings.ini");

        public static void Load()
        {
            IniData settingsIni = null;

            if (File.Exists(SettingsPath))
            {
                try
                {
                    settingsIni = new FileIniDataParser().ReadFile(SettingsPath);
                }
                catch (Exception e)
                {
                    M3Log.Error(@"Error reading settings.ini file: " + e.Message);
                    M3Log.Error(@"Mod Manager will use the defaults instead");
                }
            }
            else
            {
                M3Log.Information(@"No settings.ini file found, using defaults");
                settingsIni = new IniData();
            }

            ShowedPreviewPanel = LoadSettingBool(settingsIni, "ModManager", "ShowedPreviewMessage2", false);
            Language = LoadSettingString(settingsIni, "ModManager", "Language", "int");
            LastSelectedTarget = LoadSettingString(settingsIni, "ModManager", "LastSelectedTarget", null);
            LastContentCheck = LoadSettingDateTime(settingsIni, "ModManager", "LastContentCheck", DateTime.MinValue);
            LastServicesFetch = LoadSettingDateTime(settingsIni, "ModManager", "LastServicesFetch", DateTime.MinValue);
            BetaMode = LoadSettingBool(settingsIni, "ModManager", "BetaMode", false);
            AutoUpdateLODs2K = LoadSettingBool(settingsIni, "ModManager", "AutoUpdateLODs2K", false);
            AutoUpdateLODs4K = LoadSettingBool(settingsIni, "ModManager", "AutoUpdateLODs4K", true);
            PreferCompressingPackages = LoadSettingBool(settingsIni, "ModManager", "PreferCompressingPackages", false); // 'May set to true in the future.
            WebClientTimeout = LoadSettingInt(settingsIni, "ModManager", "WebclientTimeout", 5);
            SelectedFilters = LoadSettingString(settingsIni, "ModManager", "SelectedFilters", null);
            ModMakerControllerModOption = LoadSettingBool(settingsIni, "ModMaker", "AutoAddControllerMixins", false);
            ModMakerAutoInjectCustomKeybindsOption = LoadSettingBool(settingsIni, "ModMaker", "AutoInjectCustomKeybinds", false);
            ModDownloadCacheFolder = LoadSettingString(settingsIni, "ModManager", "ModDownloadCacheFolder", null);
            PlayDialogSounds = LoadSettingBool(settingsIni, "UI", "PlayDialogSounds", true);

            LogModStartup = LoadSettingBool(settingsIni, "Logging", "LogModStartup", false);
            LogModUpdater = LoadSettingBool(settingsIni, "Logging", "LogModUpdater", false);
            LogBackupAndRestore = LoadSettingBool(settingsIni, "Logging", "LogBackupAndRestore", false);
            LogMixinStartup = LoadSettingBool(settingsIni, "Logging", "LogMixinStartup", false);
            EnableTelemetry = LoadSettingBool(settingsIni, "Logging", "EnableTelemetry", true);
            LogModInstallation = LoadSettingBool(settingsIni, "Logging", "LogModInstallation", false);
            LogModMakerCompiler = LoadSettingBool(settingsIni, "Logging", "LogModMakerCompiler", false);

            ModLibraryPath = LoadSettingString(settingsIni, "ModLibrary", "LibraryPath", null);

            DeveloperMode = LoadSettingBool(settingsIni, "UI", "DeveloperMode", false);
            DarkTheme = LoadSettingBool(settingsIni, "UI", "DarkTheme", false);
            SkipDarkNet = LoadSettingBool(settingsIni, "UI", "SkipDarkNet", false);

            ConfigureNXMHandlerOnBoot = LoadSettingBool(settingsIni, "ModManager", "ConfigureNXMHandlerOnBoot", true);
            DoubleClickModInstall = LoadSettingBool(settingsIni, "ModManager", "DoubleClickModInstall", false);

            SSUILoadAllSaves = LoadSettingBool(settingsIni, "SaveSelector", "SSUILoadAllSaves", false);
            ForcePullContentNextBoot = LoadSettingBool(settingsIni, "ModManager", "ForcePullContentNextBoot", false);
            LastBootedBuild = LoadSettingInt(settingsIni, "ModManager", "LastBootedBuild", 0);
            InstanceGuid = LoadSettingGuid(settingsIni, "ModManager", "InstanceGuid", Guid.Empty);

            // LEGENDARY
            SkipLELauncher = LoadSettingBool(settingsIni, "ModManager", "SkipLELauncher", true);
            EnableLE1CoalescedMerge = LoadSettingBool(settingsIni, "ModManager", "EnableLE1CoalescedMerge", true);
            EnableLMPPlaytestChannel = LoadSettingBool(settingsIni, "ModManager", "EnableLMPPlaytestChannel", false);
            EnableLE12DAMerge = LoadSettingBool(settingsIni, "ModManager", "EnableLE12DAMerge", true);
            GenerationSettingLE = LoadSettingBool(settingsIni, "ModManager", "GenerationSettingLE", true);
            GenerationSettingOT = LoadSettingBool(settingsIni, "ModManager", "GenerationSettingOT", true);

            SelectedLE1LaunchOption = LoadSettingGuid(settingsIni, "ModManager", "SelectedLE1LaunchOption", Guid.Empty);
            SelectedLE2LaunchOption = LoadSettingGuid(settingsIni, "ModManager", "SelectedLE2LaunchOption", Guid.Empty);
            SelectedLE3LaunchOption = LoadSettingGuid(settingsIni, "ModManager", "SelectedLE3LaunchOption", Guid.Empty);
            SelectedLMPLaunchOption = LoadSettingGuid(settingsIni, "ModManager", "SelectedLMPLaunchOption", Guid.Empty);

            // Debugging options - these have no UI.
            UseOptimizedTextureRestore = LoadSettingBool(settingsIni, "ModManagerDebug", "UseOptimizedTextureRestore", true);
            EnableTextureSafetyChecks = LoadSettingBool(settingsIni, "ModManagerDebug", "EnableTextureSafetyChecks", true);

            // Dismiss messages -> True means dialog should be shown
            OneTimeMessage_ModListIsNotListOfInstalledMods = LoadSettingBool(settingsIni, "ModManager", "ShowModListNotInstalledModsMessage", true);
            OneTimeMessage_LE1CoalescedOverwriteWarning = LoadSettingBool(settingsIni, "ModManager", "ShowLE1CoalescedMergeOverwritesFile", true);
            OneTimeMessage_LmpChallengeRepairAvailable = LoadSettingBool(settingsIni, "ModManager", "ShowLmpChallengeRepairAvailable", true);

            // Config Merge
            IsLE1ConsoleKeySet = LoadSettingBool(settingsIni, "ConfigMerge", "IsLE1ConsoleKeySet", false);
            if (IsLE1ConsoleKeySet)
            {
                // Only read if value is set so we don't have a blank
                LE1ConsoleKey = LoadSettingString(settingsIni, "ConfigMerge", "LE1ConsoleKey", null);
            }

            IsLE1MiniConsoleKeySet = LoadSettingBool(settingsIni, "ConfigMerge", "IsLE1MiniConsoleKeySet", false);
            if (IsLE1MiniConsoleKeySet)
            {
                // Only read if value is set so we don't have a blank
                LE1MiniConsoleKey = LoadSettingString(settingsIni, "ConfigMerge", "LE1MiniConsoleKey", null);
            }

            // Downloads Manager
            MaxConcurrentImportOperations = LoadSettingInt(settingsIni, "ModManager", "MaxConcurrentImportOperations", 3);
            AutoImportModUpdates = LoadSettingBool(settingsIni, "ModManager", "AutoImportModUpdates", true);

            // BETA OPTIONS
            ShowInstalledModsInLibrary = LoadSettingBool(settingsIni, "ModManager", "ShowInstalledModsInLibrary", false);


            Loaded = true;
        }

        private static Guid LoadSettingGuid(IniData ini, string section, string key, Guid defaultValue)
        {
            // This is stored as string but is parsed on load
            if (ini == null) return defaultValue;
            var value = LoadSettingString(ini, section, key, null);
            if (value == null) return defaultValue;
            if (Guid.TryParse(value, out var result))
            {
                return result;
            }

            return defaultValue;
        }

        private static bool LoadSettingBool(IniData ini, string section, string key, bool defaultValue)
        {
            if (ini == null) return defaultValue;
            if (bool.TryParse(ini[section][key], out var boolValue))
            {
                if (boolValue != defaultValue)
                {
                    LogSettingChanging(key, boolValue);
                }
                return boolValue;
            }

            return defaultValue;
        }

        private static string LoadSettingString(IniData ini, string section, string key, string defaultValue)
        {
            if (ini == null) return defaultValue;

            if (string.IsNullOrEmpty(ini[section][key]))
            {
                return defaultValue;
            }

            if (ini[section][key] != defaultValue)
            {
                LogSettingChanging(key, ini[section][key]);
            }
            return ini[section][key];
        }

        private static DateTime LoadSettingDateTime(IniData ini, string section, string key, DateTime defaultValue)
        {
            if (ini == null) return defaultValue;

            if (string.IsNullOrEmpty(ini[section][key])) return defaultValue;
            try
            {
                if (long.TryParse(ini[section][key], out var dateLong))
                {
                    var dt = DateTime.FromBinary(dateLong);
                    if (!dt.Equals(defaultValue))
                    {
                        LogSettingChanging(key, dt);
                    }
                    return dt;
                }
            }
            catch (Exception)
            {
            }
            return defaultValue;
        }

        private static int LoadSettingInt(IniData ini, string section, string key, int defaultValue)
        {
            if (ini == null) return defaultValue;

            if (int.TryParse(ini[section][key], out var intValue))
            {
                if (intValue != defaultValue) { LogSettingChanging(key, intValue); }
                return intValue;
            }
            else
            {
                return defaultValue;
            }
        }

        public static void SaveUpdaterServiceEncryptedValues(string entropy, string encryptedPW)
        {
            IniData settingsIni = new IniData();
            if (File.Exists(SettingsPath))
            {
                settingsIni = new FileIniDataParser().ReadFile(SettingsPath);
            }
            SaveSettingString(settingsIni, "UpdaterService", "Entropy", entropy);
            SaveSettingString(settingsIni, "UpdaterService", "EncryptedPassword", encryptedPW);
            try
            {
                File.WriteAllText(SettingsPath, settingsIni.ToString());
            }
            catch (Exception e)
            {
                M3Log.Error("Error commiting settings: " + App.FlattenException(e));
            }
        }

        public static string DecryptUpdaterServicePassword()
        {

            IniData settingsIni = new IniData();
            if (File.Exists(SettingsPath))
            {
                settingsIni = new FileIniDataParser().ReadFile(SettingsPath);
            }

            var entropy = LoadSettingString(settingsIni, "UpdaterService", "Entropy", null);
            var encryptedPW = LoadSettingString(settingsIni, "UpdaterService", "EncryptedPassword", null);

            if (entropy != null && encryptedPW != null)
            {
                try
                {
                    using MemoryStream fs = new MemoryStream(Convert.FromBase64String(encryptedPW));
                    return Encoding.Unicode.GetString(NexusModsUtilities.DecryptDataFromStream(Convert.FromBase64String(entropy), DataProtectionScope.CurrentUser, fs, (int)fs.Length));
                }
                catch (Exception e)
                {
                    M3Log.Error(@"Can't decrypt ME3Tweaks Updater Service password: " + e.Message);
                }
            }
            return null; //No password
        }

        public enum SettingsSaveResult
        {
            SAVED,
            FAILED_UNAUTHORIZED,
            FAILED_OTHER,
        }

        /// <summary>
        /// Saves the settings. Note this does not update the Updates/EncryptedPassword value. Returns false if commiting failed
        /// </summary>
        private static readonly object SaveLock = new object();

        private static SettingsSaveResult Save()
        {
            lock (SaveLock)
            {
                Debug.WriteLine(@"Saving settings");
                try
                {
                    var settingsIni = new IniData();
                    if (File.Exists(SettingsPath))
                    {
                        settingsIni = new FileIniDataParser().ReadFile(SettingsPath); // Read file in so we don't lose any settings
                    }

                    SaveSettingBool(settingsIni, "Logging", "LogModStartup", LogModStartup);
                    SaveSettingBool(settingsIni, "Logging", "LogMixinStartup", LogMixinStartup);
                    SaveSettingBool(settingsIni, "Logging", "LogModUpdater", LogModUpdater);
                    SaveSettingBool(settingsIni, "Logging", "LogBackupAndRestore", LogBackupAndRestore);

                    SaveSettingBool(settingsIni, "Logging", "LogModMakerCompiler", LogModMakerCompiler);
                    SaveSettingBool(settingsIni, "Logging", "EnableTelemetry", EnableTelemetry);
                    SaveSettingBool(settingsIni, "UI", "DeveloperMode", DeveloperMode);
                    SaveSettingBool(settingsIni, "UI", "DarkTheme", DarkTheme);
                    SaveSettingBool(settingsIni, "UI", "SkipDarkNet", SkipDarkNet);
                    SaveSettingBool(settingsIni, "UI", "PlayDialogSounds", PlayDialogSounds);
                    SaveSettingBool(settingsIni, "Logging", "LogModInstallation", LogModInstallation);
                    SaveSettingString(settingsIni, "ModLibrary", "LibraryPath", ModLibraryPath);
                    SaveSettingString(settingsIni, "ModManager", "Language", Language);
                    SaveSettingString(settingsIni, "ModManager", "LastSelectedTarget", LastSelectedTarget);
                    SaveSettingDateTime(settingsIni, "ModManager", "LastContentCheck", LastContentCheck);
                    SaveSettingDateTime(settingsIni, "ModManager", "LastServicesFetch", LastServicesFetch);
                    SaveSettingBool(settingsIni, "ModManager", "BetaMode", BetaMode);
                    SaveSettingBool(settingsIni, "ModManager", "ShowedPreviewMessage2", ShowedPreviewPanel);
                    SaveSettingBool(settingsIni, "ModManager", "AutoUpdateLODs4K", AutoUpdateLODs4K);
                    SaveSettingBool(settingsIni, "ModManager", "AutoUpdateLODs2K", AutoUpdateLODs2K);
                    SaveSettingBool(settingsIni, "ModManager", "PreferCompressingPackages", PreferCompressingPackages);
                    SaveSettingInt(settingsIni, "ModManager", "WebclientTimeout", WebClientTimeout);
                    SaveSettingBool(settingsIni, "ModManager", "ConfigureNXMHandlerOnBoot", ConfigureNXMHandlerOnBoot);
                    SaveSettingBool(settingsIni, "ModManager", "SkipLELauncher", SkipLELauncher);
                    SaveSettingBool(settingsIni, "ModManager", "GenerationSettingOT", GenerationSettingOT);
                    SaveSettingBool(settingsIni, "ModManager", "GenerationSettingLE", GenerationSettingLE);
                    SaveSettingString(settingsIni, "ModManager", "SelectedFilters", SelectedFilters);
                    SaveSettingBool(settingsIni, "ModManager", "DoubleClickModInstall", DoubleClickModInstall);
                    SaveSettingBool(settingsIni, "ModManager", "ShowModListNotInstalledModsMessage", OneTimeMessage_ModListIsNotListOfInstalledMods);
                    SaveSettingBool(settingsIni, "ModManager", "ShowLE1CoalescedMergeOverwritesFile", OneTimeMessage_LE1CoalescedOverwriteWarning);
                    SaveSettingBool(settingsIni, "ModManager", "ShowLmpChallengeRepairAvailable", OneTimeMessage_LmpChallengeRepairAvailable);
                    SaveSettingString(settingsIni, "ModManager", "ModDownloadCacheFolder", ModDownloadCacheFolder);
                    SaveSettingGuid(settingsIni, "ModManager", "SelectedLE1LaunchOption", SelectedLE1LaunchOption);
                    SaveSettingGuid(settingsIni, "ModManager", "SelectedLE2LaunchOption", SelectedLE2LaunchOption);
                    SaveSettingGuid(settingsIni, "ModManager", "SelectedLE3LaunchOption", SelectedLE3LaunchOption);
                    SaveSettingGuid(settingsIni, "ModManager", "SelectedLMPLaunchOption", SelectedLMPLaunchOption);
                    if (InstanceGuid != Guid.Empty)
                    {
                        SaveSettingGuid(settingsIni, "ModManager", "InstanceGuid", InstanceGuid);
                    }

                    SaveSettingBool(settingsIni, "ModManager", "EnableLE1CoalescedMerge", EnableLE1CoalescedMerge);
                    SaveSettingBool(settingsIni, "ModManager", "EnableLE12DAMerge", EnableLE12DAMerge);
                    SaveSettingBool(settingsIni, "ModManager", "EnableLMPPlaytestChannel", EnableLMPPlaytestChannel);
                    SaveSettingBool(settingsIni, "ModManager", "ForcePullContentNextBoot", ForcePullContentNextBoot);
                    SaveSettingInt(settingsIni, "ModManager", "LastBootedBuild", LastBootedBuild);
                    SaveSettingBool(settingsIni, "ModManager", "ShowInstalledModsInLibrary", ShowInstalledModsInLibrary);

                    SaveSettingBool(settingsIni, "ModMaker", "AutoAddControllerMixins", ModMakerControllerModOption);
                    SaveSettingBool(settingsIni, "ModMaker", "AutoInjectCustomKeybinds", ModMakerAutoInjectCustomKeybindsOption);

                    // Save Selector
                    SaveSettingBool(settingsIni, "SaveSelector", "SSUILoadAllSaves", SSUILoadAllSaves);

                    // Debug options
                    SaveSettingBool(settingsIni, "ModManagerDebug", "UseOptimizedTextureRestore", UseOptimizedTextureRestore);
                    SaveSettingBool(settingsIni, "ModManagerDebug", "EnableTextureSafetyChecks", EnableTextureSafetyChecks);

                    // Config Merge
                    #region LE1 Console Key
                    SaveSettingBool(settingsIni, "ConfigMerge", "IsLE1ConsoleKeySet", IsLE1ConsoleKeySet);
                    if (!IsLE1ConsoleKeySet)
                    {
                        // Remove the value if this is not bound
                        RemoveSetting(settingsIni, "ConfigMerge", "LE1ConsoleKey");
                    }
                    else
                    {
                        SaveSettingString(settingsIni, "ConfigMerge", "LE1ConsoleKey", LE1ConsoleKey);
                    }
                    #endregion

                    #region LE1 Mini Console Key
                    SaveSettingBool(settingsIni, "ConfigMerge", "IsLE1MiniConsoleKeySet", IsLE1MiniConsoleKeySet);
                    if (!IsLE1MiniConsoleKeySet)
                    {
                        // Remove the value if this is not bound
                        RemoveSetting(settingsIni, "ConfigMerge", "LE1MiniConsoleKey");
                    }
                    else
                    {
                        SaveSettingString(settingsIni, "ConfigMerge", "LE1MiniConsoleKey", LE1MiniConsoleKey);
                    }
                    #endregion

                    // Download Manager
                    SaveSettingInt(settingsIni, "ModManager", "MaxConcurrentImportOperations", MaxConcurrentImportOperations);
                    SaveSettingBool(settingsIni, "ModManager", "AutoImportModUpdates", AutoImportModUpdates);

                    File.WriteAllText(SettingsPath, settingsIni.ToString());
                    return SettingsSaveResult.SAVED;
                }
                catch (UnauthorizedAccessException uae)
                {
                    M3Log.Error("Unauthorized access exception: " + App.FlattenException(uae));
                    return SettingsSaveResult.FAILED_UNAUTHORIZED;
                }
                catch (Exception e)
                {
                    M3Log.Error("Error commiting settings: " + App.FlattenException(e));
                }
            }

            return SettingsSaveResult.FAILED_OTHER;
        }

        /// <summary>
        /// Removes a setting value from the settings ini
        /// </summary>
        /// <param name="settingsIni"></param>
        /// <param name="section"></param>
        /// <param name="key"></param>
        /// <returns></returns>
        private static bool RemoveSetting(IniData settingsIni, string section, string key)
        {
            return settingsIni.Sections[section]?.RemoveKey(key) ?? false;
        }

        private static void SaveSettingString(IniData settingsIni, string section, string key, string value)
        {
            settingsIni[section][key] = value;
        }

        private static void SaveSettingGuid(IniData settingsIni, string section, string key, Guid value)
        {
            settingsIni[section][key] = value.ToString();
        }

        private static void SaveSettingBool(IniData settingsIni, string section, string key, bool value)
        {
            settingsIni[section][key] = value.ToString();
        }

        private static void SaveSettingInt(IniData settingsIni, string section, string key, int value)
        {
            settingsIni[section][key] = value.ToString();
        }

        private static void SaveSettingDateTime(IniData settingsIni, string section, string key, DateTime value)
        {
            settingsIni[section][key] = value.ToBinary().ToString();
        }

        /// <summary>
        /// Tests saving the settings and returns the save result.
        /// </summary>
        /// <returns></returns>
        public static SettingsSaveResult SaveTest()
        {
            if (File.Exists(SettingsPath))
            {
                try
                {
                    var bytes = File.ReadAllBytes(SettingsPath);
                    if (bytes.Length > 0 && bytes.Sum(x => x) == 0)
                    {
                        // all bytes are zero. The ini file has become corrupt. 
                        // This issue has been observed but not replicated
                        // Delete the settings.ini
                        M3OpenTelemetry.TrackEvent(@"Corrupted settings.ini detected",
                            new Dictionary<string, string>()
                            {
                                {@"Filesize", bytes.Length.ToString()}
                            });
                        M3Log.Fatal(@"DETECTED CORRUPT SETTINGS.INI FILE. This file will be deleted and reset to defaults.");
                        File.Delete(SettingsPath);
                    }
                }
                catch (Exception e)
                {
                    M3Log.Error($@"Unable to test if settings.ini file is corrupted: {e.Message}");
                }
            }

            return Save();
        }
    }
}
