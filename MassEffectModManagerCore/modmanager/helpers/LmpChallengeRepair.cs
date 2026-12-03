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
        /// Called before LMP launches. If the challenge list was wiped, offers to repair it first
        /// </summary>
        public static void OfferRepairAtLaunch(Window window)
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

            M3Log.Warning(@"MP_Profile challenge list has been wiped, offering repair");
            window.Dispatcher.Invoke(() =>
            {
                // Must ask now or challenge data will be irreparable changed
                var repair = M3L.ShowDialog(window, "Your LMP multiplayer profile has lost its challenge progress due to a bug in an earlier LMP release. Repair it from an earlier profile import before launching? You must do this before running the game as once the game saves it will be irreparable.\n\nYou can manually reset your challenge points using the repair menu item in the Tools menu.",
                    "Repair challenge data", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) == MessageBoxResult.Yes;
                if (repair)
                {
                    PromptAndRepair(window);
                }
            });
        }

        /// <summary>
        /// Prompts a user to select a profile and repair it
        /// </summary>
        public static void PromptAndRepair(Window window)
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
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select a profile to restore challenge data from",
                Filter = "Profile imports and backups|*.json;*.zip;*.txt;MP_Profile*|All files|*.*",
                CheckFileExists = true,
                InitialDirectory = Directory.Exists(cache) ? cache : LMPDirectory.SaveFolderPath
            };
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

            var scrape = zip.GetEntry(@"scrape.");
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
            if (string.IsNullOrEmpty(sourceCompletion) || sourceCompletion.Split(',').Length <= 2)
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
