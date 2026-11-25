using System.Text;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Save;
using ME3TweaksModManager.modmanager.helpers;
using ME3TweaksModManager.modmanager.save.le1;

namespace ME3TweaksModManager.modmanager.milan
{
    /// <summary>
    /// Handles unlocking promo banners for Milan
    /// </summary>
    internal static class MilanPromoUnlocker
    {
        // LE1 Completed_Aherns_Challenge (Plot Bool)
        private const int PinnacleCompletedPlotBool = 7560;

        // ver;devVer;credits;...;hex
        private const int BaseFieldCount = 11;

        /// <summary>
        /// Maximum player variables that can be set in MP_Profile
        /// </summary>
        private const int MaxPlayerVariables = 1350;

        /// <summary>
        /// Sanity check for save files. If a user mod abuses fat tables we just skip it
        /// </summary>
        private const long MaxLE1SaveSize = 8 * 1024 * 1024;

        private record PromoUnlock(string Name, int VariableId, Func<bool> IsEarned);

        // IDs are hardcoded as MilanPlayerVariable.PromoUnlock_* in ProjectMilan's StoreCards.PromoBanners
        private static readonly PromoUnlock[] Promos =
        {
            new(@"promo_jedore_unlock", 773, HasModMakerMod),
            new(@"promo_me1randomizer_unlock", 774, () => LocalAppDataFolderExists(@"MassEffectRandomizer")),
            new(@"promo_le2randomizer_unlock", 775, () => LocalAppDataFolderExists(@"LE2Randomizer")),
            new(@"promo_pinnacle_unlock", 776, HasCompletedPinnacleStation),
        };

        /// <summary>
        /// Sets any promo unlocks the user has earned. Does nothing if there's no MP_Profile yet.
        /// </summary>
        public static void ApplyUnlocks()
        {
            var path = LMPDirectory.LocalProfilePath;
            if (!File.Exists(path))
            {
                // Nothing to edit
                return;
            }

            var profile = LocalProfile.DeserializeLocalProfile(path, MEGame.LMP, false, false);
            if (!profile.ProfileSettings.TryGetValue(0, out var baseSetting) || baseSetting.DataType != ProfileSetting.EProfileSettingType.STRING)
            {
                M3Log.Warning(@"MP_Profile not properly set up, skipping promo unlock check");
                return;
            }

            // Check if variable isn't set in save
            // Then check if we've earned it by running unlock delegate check
            var earned = Promos.Where(p => GetPlayerVariable(baseSetting.DataAsString, p.VariableId) == 0 && IsEarned(p)).ToList();
            if (earned.Count == 0)
            {
                // Either everything is unlocked or nothing can unlock
                return;
            }

            // New unlocks
            var bytes = ApplyToProfile(profile, earned.Select(p => p.VariableId));
            if (bytes == null)
            {
                return;
            }

            LmpProfileImport.WriteProfile(bytes);
            M3Log.Information($@"Unlocked Milan promo packs in MP_Profile: {string.Join(@", ", earned.Select(p => p.Name))}");
        }

        /// <summary>
        /// Builds new MP_Profile bytes with the given player variables set to 1
        /// </summary>
        /// <returns>The new profile, or null if nothing changed</returns>
        internal static byte[] ApplyToProfile(LocalProfile profile, IEnumerable<int> variableIds)
        {
            var settings = new SortedDictionary<int, object>();
            foreach (var (id, setting) in profile.ProfileSettings)
            {
                // Only write the types we know about
                settings[id] = setting.DataType switch
                {
                    ProfileSetting.EProfileSettingType.STRING => setting.DataAsString,
                    ProfileSetting.EProfileSettingType.INT => setting.DataAsInt,
                    _ => throw new InvalidDataException($@"MP_Profile setting {id} has unsupported data type for writing")
                };
            }

            if (!settings.TryGetValue(0, out var value) || value is not string baseSetting)
            {
                throw new InvalidDataException(@"MP_Profile has no base setting");
            }

            settings[0] = SetPlayerVariables(baseSetting, variableIds, out var changed);
            return changed ? Me3MpProfileConverter.Serialize(settings) : null;
        }

        /// <summary>
        /// Reads a player variable from the base setting. IDs past the end of the hex are 0
        /// </summary>
        internal static int GetPlayerVariable(string baseSetting, int variableId)
        {
            var hex = SplitBase(baseSetting)[^1];
            if (variableId < 0 || (variableId + 1) * 2 > hex.Length)
            {
                return 0;
            }
            return Convert.ToByte(hex.Substring(variableId * 2, 2), 16);
        }

        /// <summary>
        /// Sets each player variable to 1 if it's 0, padding the hex if it's too short
        /// </summary>
        /// <param name="changed">True if any variable went from 0 to 1</param>
        /// <returns>The updated base setting</returns>
        internal static string SetPlayerVariables(string baseSetting, IEnumerable<int> variableIds, out bool changed)
        {
            changed = false;
            var fields = SplitBase(baseSetting);
            var hex = new StringBuilder(fields[^1]);
            foreach (var id in variableIds)
            {
                if (id < 0 || id >= MaxPlayerVariables)
                {
                    throw new ArgumentOutOfRangeException(nameof(variableIds), id, @"Player variable ID is out of range");
                }

                var end = (id + 1) * 2;
                if (hex.Length < end)
                {
                    hex.Append('0', end - hex.Length);
                }

                if (hex[id * 2] == '0' && hex[id * 2 + 1] == '0')
                {
                    hex[id * 2 + 1] = '1';
                    changed = true;
                }
            }

            fields[^1] = hex.ToString();
            return string.Join(@";", fields);
        }

        /// <summary>
        /// Splits the base setting
        /// </summary>
        private static string[] SplitBase(string baseSetting)
        {
            var fields = baseSetting?.Split(';');
            if (fields == null || fields.Length != BaseFieldCount)
            {
                throw new InvalidDataException(@"MP_Profile base setting isn't in the expected format");
            }

            return fields;
        }

        /// <summary>
        /// Try/catch wrapped IsEarned(). Returns false if it throws
        /// </summary>
        /// <param name="promo"></param>
        /// <returns></returns>
        private static bool IsEarned(PromoUnlock promo)
        {
            try
            {
                return promo.IsEarned();
            }
            catch (Exception e)
            {
                M3Log.Exception(e, $@"Error checking Milan promo unlock {promo.Name}:");
                return false;
            }
        }

        /// <summary>
        /// Checks if you have any modmaker mods cached
        /// </summary>
        /// <returns></returns>
        private static bool HasModMakerMod()
        {
            return Directory.EnumerateFiles(M3Filesystem.GetModmakerDefinitionsCache(), @"*.xml").Any();
        }

        /// <summary>
        /// Does a specific folder exist in your app data?
        /// </summary>
        /// <param name="folderName"></param>
        /// <returns></returns>
        private static bool LocalAppDataFolderExists(string folderName)
        {
            return Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folderName));
        }

        /// <summary>
        /// Looks through LE1 career saves, newest first, for one that finished Pinnacle Station
        /// </summary>
        private static bool HasCompletedPinnacleStation()
        {
            var saveRoot = LE1Directory.SaveFolderPath;
            if (!Directory.Exists(saveRoot))
            {
                return false;
            }

            var careers = Directory.EnumerateDirectories(saveRoot)
                // Ignore Char and PROFILE, not real saves
                .Where(d => !Path.GetFileName(d).Equals(@"Char", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(d).Equals(@"PROFILE", StringComparison.OrdinalIgnoreCase))
                .Select(d => new DirectoryInfo(d).EnumerateFiles(@"*.pcsav").ToList());

            foreach (var save in OrderSavesForScan(careers))
            {
                if (save.Length > MaxLE1SaveSize)
                {
                    continue;
                }

                try
                {
                    using var fs = File.OpenRead(save.FullName);
                    if (LE1SaveFile.ReadPlotBool(fs, PinnacleCompletedPlotBool))
                    {
                        M3Log.Information($@"Found Pinnacle Station completion in LE1 save {save.FullName}");
                        return true;
                    }
                }
                catch (Exception e)
                {
                    M3Log.Warning($@"Couldn't read LE1 save {save.FullName} for Pinnacle Station check: {e.Message}");
                }
            }
            return false;
        }

        /// <summary>
        /// Gets saves in order from newest to oldest to make plot scans likely to hit faster
        /// </summary>
        /// <param name="careers">Saves, one list per career folder</param>
        internal static IEnumerable<FileInfo> OrderSavesForScan(IEnumerable<List<FileInfo>> careers)
        {
            // Order by latest write
            var sorted = careers.Select(c => c.OrderByDescending(f => f.LastWriteTimeUtc)
            // Then by highest number
            .ThenByDescending(f => GetSaveNumber(f.Name)).ToList())
                .Where(c => c.Count > 0)
                .ToList();
            // Look at latest save per career first, as that's the most likely up to date save
            // Then just do the rest
            var newestPerCareer = sorted.Select(c => c[0]);
            var rest = sorted.SelectMany(c => c.Skip(1));
            return newestPerCareer.OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => GetSaveNumber(f.Name))
                .Concat(rest.OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => GetSaveNumber(f.Name)));
        }

        /// <summary>
        /// The number after the last underscore, e.g. Alden00_Feros completed_29.pcsav is 29. AutoSave and QuickSave don't use this format
        /// </summary>
        internal static int GetSaveNumber(string fileName)
        {
            var name = Path.GetFileNameWithoutExtension(fileName);
            var underscore = name.LastIndexOf('_');
            if (underscore >= 0 && int.TryParse(name[(underscore + 1)..], out var number))
            {
                return number;
            }
            return -1;
        }
    }
}
