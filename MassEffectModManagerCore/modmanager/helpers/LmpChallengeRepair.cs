using System.IO.Compression;
using System.Windows;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Save;
using ME3TweaksCore.Helpers;
using ME3TweaksModManager.modmanager.helpers.n7hq;
using ME3TweaksModManager.modmanager.localizations;
using LegendaryExplorerCore.Gammtek.Extensions;

namespace ME3TweaksModManager.modmanager.helpers
{
    /// <summary>
    /// Restores MP_Profile's challenge records (89-95) from an earlier profile import due to LMP 1.0.34/1.0.36 not properly saving challenge arrays
    /// </summary>
    internal static class LmpChallengeRepair
    {
        private const int CompletionId = 89; // version,points,completion counts
        private const int ProgressId = 90; // version,counters
        private const int RewardLevelsId = 91; // version,banner levels
        private const int BannerId = 92; // selected banner
        private static readonly int[] CompletionTimeIds = { 93, 94, 95 }; // no version

        /// <summary>
        /// Challenge totals shown before repairing
        /// </summary>
        internal record ChallengeSummary(int Points, int Completed);

        /// <summary>
        /// Called before LMP launches and after LMP is installed or updated. If the challenge list was wiped, offers to repair it
        /// </summary>
        public static void OfferRepairIfWiped(Window window)
        {
            var path = LMPDirectory.LocalProfilePath;
            if (!File.Exists(path) || MRunningGameInfo.IsGameRunning(MEGame.LMP, true))
            {
                return;
            }

            LocalProfile profile;
            try
            {
                profile = LocalProfile.DeserializeLocalProfile(path, MEGame.LMP, false, false);
            }
            catch (Exception e)
            {
                M3Log.Warning($@"Could not read MP_Profile for challenge check: {e.Message}");
                return;
            }

            if (!HasWipedChallenges(profile))
            {
                return;
            }

            var sources = FindRepairSources();
            if (sources.Count == 0)
            {
                // Nothing to repair from. Tell them once where the repair lives
                M3Log.Warning(@"MP_Profile challenge list has been wiped, but there are no imports or backups to repair it from");
                if (Settings.OneTimeMessage_LmpChallengeRepairAvailable)
                {
                    window.Dispatcher.Invoke(() =>
                    {
                        M3L.ShowDialog(window, "Your LMP multiplayer profile has lost its challenge progress due to a bug in an earlier LMP release.\n\nIf you want to repair your challenge progress, and have an ME3 multiplayer profile, you can restore your challenge data by importing it with Tools > LMP profile import, then using Tools > LMP profile import > Repair LMP challenge data. If you don't have one, Tools > LMP profile import > Reset LMP challenge data clears your challenge data.\n\nThis message will not be shown again.",
                            "Repair challenge data", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                    Settings.OneTimeMessage_LmpChallengeRepairAvailable = false;
                }
                return;
            }

            M3Log.Warning($@"MP_Profile challenge list has been wiped, offering repair. Found {sources.Count} possible sources");
            window.Dispatcher.Invoke(() =>
            {
                // Must ask now or challenge data will be irreparable changed
                var repair = M3L.ShowDialog(window, "Your LMP multiplayer profile has lost its challenge progress due to a bug in an earlier LMP release. Repair it from an earlier profile import or backup now? You must do this before playing, as once the game saves it can no longer be repaired.\n\nYou can also repair it later with Tools > LMP profile import > Repair LMP challenge data.",
                    "Repair challenge data", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) == MessageBoxResult.Yes;
                if (repair)
                {
                    PromptAndRepair(window, Path.GetDirectoryName(sources[0]));
                }
            });
        }

        /// <summary>
        /// Finds imports and MP_Profile backups that still have challenge data, newest first
        /// </summary>
        internal static List<string> FindRepairSources() => FindRepairSources(LmpProfileImport.ImportCacheFolder, LMPDirectory.SaveFolderPath);

        /// <summary>
        /// Finds imports and MP_Profile backups that still have challenge data, newest first
        /// </summary>
        internal static List<string> FindRepairSources(string importFolder, string saveFolder)
        {
            var candidates = new List<FileInfo>();
            AddFiles(importFolder, @"*.json");
            AddFiles(importFolder, @"*.zip");
            AddFiles(saveFolder, @"MP_Profile.backup-*");

            var sources = new List<string>();
            foreach (var file in candidates.OrderByDescending(f => f.LastWriteTimeUtc))
            {
                try
                {
                    if (HasChallengeList(LoadSource(file.FullName)))
                    {
                        sources.Add(file.FullName);
                    }
                }
                catch (Exception e)
                {
                    M3Log.Warning($@"Skipping {file.Name} as a challenge repair source: {e.Message}");
                }
            }
            return sources;

            void AddFiles(string folder, string pattern)
            {
                if (Directory.Exists(folder))
                {
                    candidates.AddRange(new DirectoryInfo(folder).GetFiles(pattern));
                }
            }
        }

        /// <summary>
        /// True if record 89 has completion counts after the version and points
        /// </summary>
        private static bool HasChallengeList(LocalProfile profile)
        {
            var completion = GetString(profile, CompletionId);
            return !string.IsNullOrEmpty(completion) && completion.Split(',').Length > 2;
        }

        /// <summary>
        /// Prompts a user to select a profile and repair it
        /// </summary>
        /// <param name="initialDirectory">Folder to open the picker in. Defaults to the import cache</param>
        public static void PromptAndRepair(Window window, string initialDirectory = null)
        {
            if (MRunningGameInfo.IsGameRunning(MEGame.LMP, true))
            {
                M3L.ShowDialog(window, $"Cannot repair challenge data while {MEGame.LMP.ToGameName()} is running.", M3L.GetString(M3L.string_error), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var destination = LMPDirectory.LocalProfilePath;
            if (!File.Exists(destination))
            {
                M3L.ShowDialog(window, "No MP_Profile found to repair.", "Repair challenge data", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var cache = LmpProfileImport.ImportCacheFolder;
            if (string.IsNullOrEmpty(initialDirectory) || !Directory.Exists(initialDirectory))
            {
                initialDirectory = Directory.Exists(cache) ? cache : LMPDirectory.SaveFolderPath;
            }
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select a profile to restore challenge data from",
                Filter = "Profile imports and backups|*.json;*.zip;*.txt;MP_Profile*|All files|*.*",
                CheckFileExists = true,
                InitialDirectory = initialDirectory
            };

            // Imports and MP_Profile backups live in different folders
            foreach (var place in new[] { cache, LMPDirectory.SaveFolderPath })
            {
                if (Directory.Exists(place))
                {
                    ofd.CustomPlaces.Add(new Microsoft.Win32.FileDialogCustomPlace(place));
                }
            }
            if (ofd.ShowDialog(window) != true)
            {
                return;
            }

            try
            {
                var source = LoadSource(ofd.FileName);
                var current = LocalProfile.DeserializeLocalProfile(destination, MEGame.LMP, false, false);
                var repaired = BuildRepairedProfile(current, source);
                var before = Summarize(current);
                var after = Summarize(Me3MpProfileConverter.ReadProfile(repaired));

                var prompt = $"Only challenge data will be replaced. All other data will be kept.\n\nCurrent: {Describe(before)}\nAfter repair: {Describe(after)}\n\nSource:\n{ofd.FileName}\n\nRepair challenge data?";
                if (M3L.ShowDialog(window, prompt, "Repair challenge data", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    return;
                }

                LmpProfileImport.WriteProfile(repaired);
                M3Log.Information($@"Repaired MP_Profile challenge data from {ofd.FileName}: {before.Points} -> {after.Points} points, {before.Completed} -> {after.Completed} completed");
                M3L.ShowDialog(window, "Challenge data repaired.", "Repair challenge data", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception e)
            {
                M3Log.Exception(e, @"Failed to repair MP_Profile challenge data");
                M3L.ShowDialog(window, $"Challenge data could not be repaired: {e.Message}", "Repair challenge data", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Asks, then clears all challenge data so it starts over
        /// </summary>
        public static void PromptAndReset(Window window)
        {
            if (MRunningGameInfo.IsGameRunning(MEGame.LMP, true))
            {
                M3L.ShowDialog(window, $"Cannot reset challenge data while {MEGame.LMP.ToGameName()} is running.", M3L.GetString(M3L.string_error), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var destination = LMPDirectory.LocalProfilePath;
            if (!File.Exists(destination))
            {
                M3L.ShowDialog(window, "No MP_Profile found to reset.", "Reset challenge data", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var current = LocalProfile.DeserializeLocalProfile(destination, MEGame.LMP, false, false);
                var before = Summarize(current);
                var prompt = $"This clears all challenge progress, challenge points and challenge banners, so challenges start over from zero. All other data will be kept.\n\nCurrent challenge points: {Describe(before)}\n\nReset challenge data?";
                if (M3L.ShowDialog(window, prompt, "Reset challenge data", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    return;
                }

                LmpProfileImport.WriteProfile(BuildResetProfile(current));
                M3Log.Information($@"Reset MP_Profile challenge data: was {before.Points} points, {before.Completed} completed");
                M3L.ShowDialog(window, "Challenge data reset.", "Reset challenge data", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception e)
            {
                M3Log.Exception(e, @"Failed to reset MP_Profile challenge data");
                M3L.ShowDialog(window, $"Challenge data could not be reset: {e.Message}", "Reset challenge data", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Empties records 89-95, which is the same as as a profile imported without challenge data
        /// </summary>
        internal static byte[] BuildResetProfile(LocalProfile current)
        {
            var settings = Me3MpProfileConverter.ToSettings(current);
            foreach (var id in CompletionTimeIds.Append(CompletionId).Append(ProgressId).Append(RewardLevelsId))
            {
                settings[id] = "";
            }
            settings[BannerId] = 0;
            return Me3MpProfileConverter.Serialize(settings);
        }

        /// <summary>
        /// Asks a user if they want to recalculate their challenge points
        /// </summary>
        /// <param name="lmpRoot">LMP install to read point values from</param>
        public static void PromptAndRecalculate(Window window, string lmpRoot)
        {
            if (MRunningGameInfo.IsGameRunning(MEGame.LMP, true))
            {
                M3L.ShowDialog(window, $"Cannot recalculate challenge points while {MEGame.LMP.ToGameName()} is running.", M3L.GetString(M3L.string_error), MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var destination = LMPDirectory.LocalProfilePath;
            if (!File.Exists(destination))
            {
                M3L.ShowDialog(window, "No MP_Profile found to recalculate.", "Recalculate challenge points", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // This better exist...
            if (string.IsNullOrEmpty(lmpRoot) || !Directory.Exists(lmpRoot))
            {
                M3L.ShowDialog(window, "An LMP installation is required to look up challenge point values.", "Recalculate challenge points", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            try
            {
                var current = LocalProfile.DeserializeLocalProfile(destination, MEGame.LMP, false, false);
                var pointValues = LmpChallengePoints.LoadPointValues(lmpRoot);
                var before = Summarize(current);
                var recalculated = BuildRecalculatedProfile(current, pointValues);
                var after = Summarize(Me3MpProfileConverter.ReadProfile(recalculated));
                if (after.Points == before.Points)
                {
                    M3L.ShowDialog(window, $"Your challenge points already match your completed challenges ({before.Points:N0} points).", "Recalculate challenge points", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var prompt = $"This sets your challenge points to what your completed challenges are worth in LMP. Challenge progress, completions and banners are kept.\n\nCurrent: {before.Points:N0} challenge points\nAfter recalculating: {after.Points:N0} challenge points\n\nRecalculate challenge points?";
                if (M3L.ShowDialog(window, prompt, "Recalculate challenge points", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    return;
                }

                LmpProfileImport.WriteProfile(recalculated);
                M3Log.Information($@"Recalculated MP_Profile challenge points: {before.Points} -> {after.Points}");
                M3L.ShowDialog(window, "Challenge points recalculated.", "Recalculate challenge points", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception e)
            {
                M3Log.Exception(e, @"Failed to recalculate MP_Profile challenge points");
                M3L.ShowDialog(window, $"Challenge points could not be recalculated: {e.Message}", "Recalculate challenge points", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Replaces only the points total in record 89
        /// </summary>
        internal static byte[] BuildRecalculatedProfile(LocalProfile current, IReadOnlyDictionary<int, int> pointValues)
        {
            var completion = GetString(current, CompletionId);
            var parts = completion?.Split(',');
            if (parts == null || parts.Length < 2)
            {
                throw new InvalidDataException("The profile has no challenge data to recalculate.");
            }

            parts[1] = LmpChallengePoints.Calculate(completion, pointValues).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var settings = Me3MpProfileConverter.ToSettings(current);
            settings[CompletionId] = string.Join(',', parts);
            return Me3MpProfileConverter.Serialize(settings);
        }

        private static string Describe(ChallengeSummary summary) => $"{summary.Points:N0} challenge points, {summary.Completed:N0} challenges completed";

        /// <summary>
        /// The broken LMP build left record 89 as just "version,points" with no completion list
        /// </summary>
        internal static bool HasWipedChallenges(LocalProfile profile)
        {
            var completion = GetString(profile, CompletionId);
            if (string.IsNullOrEmpty(completion))
            {
                return false;
            }

            var parts = completion.Split(',');
            return parts.Length == 2 && int.TryParse(parts[1], out var points) && points > 0;
        }

        /// <summary>
        /// Reads a profile source from disk
        /// </summary>
        internal static LocalProfile LoadSource(string path)
        {
            var bytes = Path.GetExtension(path).ToLowerInvariant() switch
            {
                @".json" => Me3MpProfileConverter.Convert(File.ReadAllText(path)),
                @".zip" => ConvertN7HqArchive(path),
                @".txt" => LempMpProfileConverter.Convert(File.ReadAllText(path)),
                _ => File.ReadAllBytes(path)
            };

            try
            {
                return Me3MpProfileConverter.ReadProfile(bytes);
            }
            catch (Exception e)
            {
                throw new InvalidDataException("Provided file is not a multiplayer profile", e);
            }
        }

        /// <summary>
        /// Converts a cached N7HQ export to a MilanHost MP_Profile
        /// </summary>
        private static byte[] ConvertN7HqArchive(string path)
        {
            using var zip = ZipFile.OpenRead(path);
            var export = zip.GetEntry(@"ME3_MP_Profile.json");
            if (export != null)
            {
                return Me3MpProfileConverter.Convert(ReadEntry(export));
            }

            var scrape = zip.GetEntry(@"scrape.json") ?? throw new InvalidDataException("The archive isn't an N7HQ profile import.");
            var converted = N7HqProfileConverter.Convert(N7HqScrape.FromJson(ReadEntry(scrape)), N7HqGameData.Embedded);
            return Me3MpProfileConverter.Convert(converted.Export.ToString());
        }

        private static string ReadEntry(ZipArchiveEntry entry)
        {
            using var reader = new StreamReader(entry.Open());
            return reader.ReadToEnd();
        }

        /// <summary>
        /// Merges the source challenge data into the current profile
        /// </summary>
        internal static byte[] BuildRepairedProfile(LocalProfile current, LocalProfile source)
        {
            var sourceCompletion = GetString(source, CompletionId);
            if (!HasChallengeList(source))
            {
                throw new InvalidDataException("The selected profile has no challenge completion data");
            }

            var settings = Me3MpProfileConverter.ToSettings(current);
            settings[CompletionId] = MergeList(sourceCompletion, GetString(current, CompletionId), 2, CompletionId);
            settings[ProgressId] = MergeList(GetString(source, ProgressId), GetString(current, ProgressId), 1, ProgressId);
            settings[RewardLevelsId] = MergeList(GetString(source, RewardLevelsId), GetString(current, RewardLevelsId), 1, RewardLevelsId);
            foreach (var id in CompletionTimeIds)
            {
                settings[id] = MergeTimes(GetString(source, id), GetString(current, id), id);
            }

            // Banner is optional
            var banner = GetInt(current, BannerId);
            settings[BannerId] = banner != 0 ? banner : GetInt(source, BannerId);
            return Me3MpProfileConverter.Serialize(settings);
        }

        /// <summary>
        /// Takes the source's list
        /// </summary>
        /// <param name="headerCount">Leading values that aren't challenge slots (version, points)</param>
        internal static string MergeList(string source, string current, int headerCount, int id)
        {
            if (string.IsNullOrEmpty(source))
            {
                // Source doesn't have this one
                return current ?? "";
            }

            var src = source.Split(',');
            if (src.Length < headerCount || src.Any(v => !long.TryParse(v, out _)))
            {
                throw new InvalidDataException($"Challenge record {id} in the selected profile isn't in the expected format.");
            }

            var cur = current?.Split(',');
            if (cur == null || cur.Length <= src.Length)
            {
                return source;
            }
            return string.Join(',', src.Concat(cur.Skip(src.Length)));
        }

        /// <summary>
        /// Takes the source's time where it has one, otherwise the current one. N7HQ only has a few times and leaves the rest 0
        /// </summary>
        internal static string MergeTimes(string source, string current, int id)
        {
            var merged = MergeList(source, current, 0, id);
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(current))
            {
                return merged;
            }

            var values = merged.Split(',');
            var cur = current.Split(',');
            for (int i = 0; i < values.Length && i < cur.Length; i++)
            {
                if (values[i] == @"0")
                {
                    values[i] = cur[i];
                }
            }
            return string.Join(',', values);
        }

        /// <summary>
        /// Reads the points total and how many challenges have been completed
        /// </summary>
        internal static ChallengeSummary Summarize(LocalProfile profile)
        {
            var parts = GetString(profile, CompletionId)?.Split(',') ?? Array.Empty<string>();
            var points = parts.Length > 1 && int.TryParse(parts[1], out var p) ? p : 0;
            var completed = parts.Skip(2).Count(v => long.TryParse(v, out var n) && n != 0);
            return new ChallengeSummary(points, completed);
        }

        private static string GetString(LocalProfile profile, int id)
        {
            return profile.ProfileSettings.TryGetValue(id, out var s) && s.DataType == ProfileSetting.EProfileSettingType.STRING ? s.DataAsString : null;
        }

        private static int GetInt(LocalProfile profile, int id)
        {
            return profile.ProfileSettings.TryGetValue(id, out var s) && s.DataType == ProfileSetting.EProfileSettingType.INT ? s.DataAsInt : 0;
        }
    }
}
