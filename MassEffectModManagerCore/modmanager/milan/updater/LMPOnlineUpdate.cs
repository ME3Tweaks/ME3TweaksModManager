using System.Text;
using ME3TweaksCore.Misc;
using ME3TweaksModManager.modmanager.me3tweaks.services;
using ME3TweaksModManager.modmanager.objects.mod;
using Newtonsoft.Json;

namespace ME3TweaksModManager.modmanager.milan.updater
{
    /// <summary>
    /// What ME3Tweaks says about the latest LMP and the delta updates to it
    /// </summary>
    public class LMPOnlineManifest
    {
        // TODO: Make fallback link
        public const string LMPUpdateCheckEndpoint = @"https://me3tweaks.com/lmp/updates/updatecheck";

        [JsonProperty(@"schemaversion")]
        public int SchemaVersion { get; set; }

        [JsonProperty(@"modname")]
        public string ModName { get; set; }

        [JsonProperty(@"moddev")]
        public string ModDeveloper { get; set; }

        [JsonProperty(@"latestversion")]
        public string LatestVersion { get; set; }

        /// <summary>
        /// Short plain text changelog
        /// </summary>
        [JsonProperty(@"changelog")]
        public string Changelog { get; set; }

        [JsonProperty(@"changelogurl")]
        public string ChangelogUrl { get; set; }

        /// <summary>
        /// Where to get the full release when no delta fits
        /// </summary>
        [JsonProperty(@"fullreleaseurl")]
        public string FullReleaseUrl { get; set; }

        /// <summary>
        /// Newest playtest version, only offered to users on the playtest channel. Optional
        /// </summary>
        [JsonProperty(@"latestplaytestversion")]
        public string LatestPlaytestVersion { get; set; }

        /// <summary>
        /// Changelog for the playtest version. Falls back to the normal one
        /// </summary>
        [JsonProperty(@"playtestchangelog")]
        public string PlaytestChangelog { get; set; }

        [JsonProperty(@"playtestchangelogurl")]
        public string PlaytestChangelogUrl { get; set; }

        /// <summary>
        /// Where to get the full playtest release. Falls back to the normal one
        /// </summary>
        [JsonProperty(@"playtestfullreleaseurl")]
        public string PlaytestFullReleaseUrl { get; set; }

        [JsonProperty(@"updates")]
        public List<LMPOnlineDelta> Updates { get; set; } = new();

        /// <summary>
        /// If the version we'd update to is the playtest one
        /// </summary>
        public bool IsPlaytestTarget(bool includePlaytest)
        {
            return includePlaytest && ProperVersion.TryParse(LatestPlaytestVersion, out var playtest) && (!ProperVersion.TryParse(LatestVersion, out var stable) || ProperVersion.IsGreaterThan(playtest, stable));
        }

        /// <summary>
        /// The version this channel should be on
        /// </summary>
        public string TargetVersion(bool includePlaytest) => IsPlaytestTarget(includePlaytest) ? LatestPlaytestVersion : LatestVersion;

        public string TargetChangelog(bool includePlaytest) => IsPlaytestTarget(includePlaytest) && !string.IsNullOrWhiteSpace(PlaytestChangelog) ? PlaytestChangelog : Changelog;

        public string TargetChangelogUrl(bool includePlaytest) => IsPlaytestTarget(includePlaytest) && !string.IsNullOrWhiteSpace(PlaytestChangelogUrl) ? PlaytestChangelogUrl : ChangelogUrl;

        public string TargetFullReleaseUrl(bool includePlaytest) => IsPlaytestTarget(includePlaytest) && !string.IsNullOrWhiteSpace(PlaytestFullReleaseUrl) ? PlaytestFullReleaseUrl : FullReleaseUrl;

        /// <summary>
        /// Fetches the manifest from ME3Tweaks. This MUST run on a background thread!
        /// </summary>
        public static LMPOnlineManifest Fetch()
        {
            try
            {
                var download = M3OnlineContent.DownloadToMemory(LMPUpdateCheckEndpoint, logDownload: true);
                if (download.errorMessage != null || download.result == null)
                {
                    M3Log.Error($@"Unable to fetch LMP update manifest: {download.errorMessage}");
                    return null;
                }

                var json = Encoding.UTF8.GetString(download.result.ToArray());
                return JsonConvert.DeserializeObject<LMPOnlineManifest>(json, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
            }
            catch (Exception e)
            {
                M3Log.Exception(e, @"Unable to fetch LMP update manifest:");
                return null;
            }
        }

        /// <summary>
        /// If the server's latest version on this channel is newer than the given mod
        /// </summary>
        public bool IsNewerThan(Mod mod, bool includePlaytest)
        {
            var target = TargetVersion(includePlaytest);
            if (!ProperVersion.TryParse(target, out var latest))
            {
                M3Log.Error($@"Cannot parse LMP latest version from server: {target}");
                return false;
            }
            return mod.ParsedModVersion == null || ProperVersion.IsGreaterThan(latest, mod.ParsedModVersion);
        }

        /// <summary>
        /// Returns the delta (if any) that transforms the given mod to the latest version on this channel
        /// </summary>
        public LMPOnlineDelta FindDelta(Mod mod, bool includePlaytest)
        {
            var target = TargetVersion(includePlaytest);
            return Updates?.FirstOrDefault(d => d.Parts != null && d.Parts.Count > 0 && (includePlaytest || !d.Playtest) && LMPUpdateVersions.Matches(mod, d.FromVersion) && LMPUpdateVersions.Equal(d.ToVersion, target));
        }
    }

    /// <summary>
    /// Manifest for delta download
    /// </summary>
    public class LMPOnlineDelta
    {
        [JsonProperty(@"fromversion")]
        public string FromVersion { get; set; }

        [JsonProperty(@"toversion")]
        public string ToVersion { get; set; }

        /// <summary>
        /// LMPUpdateFormat version of the bundle, so we can refuse before downloading
        /// </summary>
        [JsonProperty(@"formatversion")]
        public int FormatVersion { get; set; }

        /// <summary>
        /// If update is only for playtesters
        /// </summary>
        [JsonProperty(@"playtest")]
        public bool Playtest { get; set; }

        /// <summary>
        /// Size of the final 7z
        /// </summary>
        [JsonProperty(@"size")]
        public long Size { get; set; }

        /// <summary>
        /// SHA-256 of the 7z
        /// </summary>
        [JsonProperty(@"sha256")]
        public string Hash { get; set; }

        /// <summary>
        /// Size of the extracted .lmpdelta
        /// </summary>
        [JsonProperty(@"bundlesize")]
        public long BundleSize { get; set; }

        /// <summary>
        /// Size of the whole updated mod
        /// </summary>
        [JsonProperty(@"finalsize")]
        public long FinalSize { get; set; }

        /// <summary>
        /// Updates are split to 500MiB chunks. If more than one part exists it will have .001, .002... extensions
        /// Together these make the final .7z. If there's only one part, it's the whole 7z
        /// </summary>
        [JsonProperty(@"parts")]
        public List<LMPOnlineDeltaPart> Parts { get; set; } = new();

        /// <summary>
        /// If this build of Mod Manager can apply it
        /// </summary>
        public bool IsSupported => FormatVersion <= LMPUpdateFormat.Version;
    }

    public class LMPOnlineDeltaPart
    {
        [JsonProperty(@"size")]
        public long Size { get; set; }

        [JsonProperty(@"sha256")]
        public string Hash { get; set; }

        /// <summary>
        /// Mirrors we can try if the others dont' work for some reason
        /// </summary>
        [JsonProperty(@"urls")]
        public List<string> Urls { get; set; } = new();
    }

    /// <summary>
    /// Helper methods for version checks
    /// </summary>
    internal static class LMPUpdateVersions
    {
        /// <summary>
        /// If the mod is the given version. 1.2 and 1.2.0 are the same
        /// </summary>
        public static bool Matches(Mod mod, string version)
        {
            if (mod.ModVersionString == version)
            {
                return true;
            }
            return mod.ParsedModVersion != null && ProperVersion.TryParse(version, out var parsed) && ProperVersion.CompareVersions(mod.ParsedModVersion, parsed) == 0;
        }

        public static bool Equal(string a, string b)
        {
            if (a == b)
            {
                return true;
            }
            return ProperVersion.TryParse(a, out var va) && ProperVersion.TryParse(b, out var vb) && ProperVersion.CompareVersions(va, vb) == 0;
        }
    }
}
