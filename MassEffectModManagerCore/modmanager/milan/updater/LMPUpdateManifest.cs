using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ME3TweaksModManager.modmanager.milan.updater
{
    // Ported from Project Milan's MilanDeltaBundler. Property names must match.

    /// <summary>
    /// Describes how to turn one version of LMP into the next. Tied to its bundle by the hash in the bundle header
    /// </summary>
    internal class LMPUpdateManifest
    {
        /// <summary>
        /// Same as the bundle header version
        /// </summary>
        [JsonProperty(@"formatversion")]
        public int FormatVersion { get; set; }

        /// <summary>
        /// Game to target in the library
        /// </summary>
        [JsonProperty(@"game")]
        public string Game { get; set; } = @"LMP";

        /// <summary>
        /// Name to target in the library
        /// </summary>
        [JsonProperty(@"modname")]
        public string ModName { get; set; } = @"";

        /// <summary>
        /// Developer name to target in the library
        /// </summary>
        [JsonProperty(@"moddev")]
        public string ModDeveloper { get; set; } = @"";

        /// <summary>
        /// Version to target in the library
        /// </summary>
        [JsonProperty(@"fromversion")]
        public string FromVersion { get; set; } = @"";

        /// <summary>
        /// Version this update produces
        /// </summary>
        [JsonProperty(@"toversion")]
        public string ToVersion { get; set; } = @"";

        /// <summary>
        /// Exact size of the bundle file this manifest goes with
        /// </summary>
        [JsonProperty(@"bundlelength")]
        public long BundleLength { get; set; }

        /// <summary>
        /// List of all files in the source mod
        /// </summary>
        [JsonProperty(@"sourcefiles")]
        public List<LMPUpdateFileEntry> SourceFiles { get; set; } = new();

        /// <summary>
        /// List of all resultant files in the transformed output
        /// </summary>
        [JsonProperty(@"finalfiles")]
        public List<LMPUpdateFileEntry> FinalFiles { get; set; } = new();

        /// <summary>
        /// List of resulting directories
        /// </summary>
        [JsonProperty(@"directories")]
        public List<string> Directories { get; set; } = new();

        /// <summary>
        /// List of all operations to perform
        /// </summary>
        [JsonProperty(@"operations")]
        public List<LMPUpdateOperation> Operations { get; set; } = new();

        private static readonly HashSet<string> KnownOps = [LMPUpdateOps.Write, LMPUpdateOps.Copy, LMPUpdateOps.RawDelta, LMPUpdateOps.PackageDelta, LMPUpdateOps.TfcBuild];

        public static LMPUpdateManifest Deserialize(byte[] json)
        {
            // Disable date parsing as it changes between locales
            var root = JsonConvert.DeserializeObject<JObject>(Encoding.UTF8.GetString(json), new JsonSerializerSettings { DateParseHandling = DateParseHandling.None }) ?? throw new Exception(@"Update manifest is empty");

            // Is version valid?
            if (root[@"formatversion"] is not JValue { Type: JTokenType.Integer } version)
            {
                throw new Exception(@"Update manifest has no format version");
            }
            LMPUpdateFormat.CheckSupported(version.Value<int>());

            var manifest = root.ToObject<LMPUpdateManifest>() ?? throw new Exception(@"Update manifest is empty");

            // Shouldn't happen without a version bump, but fail now rather than halfway through the build
            var unknown = manifest.Operations.Select(o => o.Op).FirstOrDefault(o => !KnownOps.Contains(o));
            if (unknown != null)
            {
                throw new LMPUpdateFormatException($"This Legendary Edition Multiplayer update requires a newer version Mod Manager. Update Mod Manager and try again.");
            }
            return manifest;
        }
    }

    internal class LMPUpdateFileEntry
    {
        [JsonProperty(@"path")]
        public string Path { get; set; } = @"";

        [JsonProperty(@"size")]
        public long Size { get; set; }

        [JsonProperty(@"sha256")]
        public string Hash { get; set; } = @"";
    }

    /// <summary>
    /// A blob in the bundle file
    /// </summary>
    internal class LMPUpdatePayload
    {
        [JsonProperty(@"offset")]
        public long Offset { get; set; }

        [JsonProperty(@"length")]
        public long Length { get; set; }

        [JsonProperty(@"sha256")]
        public string Hash { get; set; } = @"";
    }

    internal static class LMPUpdateOps
    {
        /// <summary>
        /// Payload is the whole file
        /// </summary>
        public const string Write = @"write";

        /// <summary>
        /// Same bytes as another old file
        /// </summary>
        public const string Copy = @"copy";

        /// <summary>
        /// JPatch against the old file's bytes
        /// </summary>
        public const string RawDelta = @"rawdelta";

        /// <summary>
        /// JPatch against the old package's decompressed data, then recompressed
        /// </summary>
        public const string PackageDelta = @"pkgdelta";

        /// <summary>
        /// Assembled from ranges of old TFCs plus new bytes
        /// </summary>
        public const string TfcBuild = @"tfcbuild";
    }

    /// <summary>
    /// Defines an update operation for a file
    /// </summary>
    internal class LMPUpdateOperation
    {
        // This is a string and not an enum because unknown ops can be detected 
        // this way. Otherwise, it throws an exception which we can't as easily handle
        // Uglier, but alas...
        [JsonProperty(@"op")]
        public string Op { get; set; } = @"";

        /// <summary>
        /// File this op produces
        /// </summary>
        [JsonProperty(@"path")]
        public string Path { get; set; } = @"";

        /// <summary>
        /// Old file this op reads (copy and deltas)
        /// </summary>
        [JsonProperty(@"source", NullValueHandling = NullValueHandling.Ignore)]
        public string Source { get; set; }

        /// <summary>
        /// Old files a TFC build copies from, indexed by its ranges
        /// </summary>
        [JsonProperty(@"sources", NullValueHandling = NullValueHandling.Ignore)]
        public List<string> Sources { get; set; }

        /// <summary>
        /// Payload for this op (can be null if not used)
        /// </summary>
        [JsonProperty(@"payload", NullValueHandling = NullValueHandling.Ignore)]
        public LMPUpdatePayload Payload { get; set; }

        /// <summary>
        /// TFC build range table
        /// </summary>
        [JsonProperty(@"ranges", NullValueHandling = NullValueHandling.Ignore)]
        public LMPUpdatePayload Ranges { get; set; }

        /// <summary>
        /// Decompressed package hashes, checked before and after patching
        /// </summary>
        [JsonProperty(@"decompsourcesha256", NullValueHandling = NullValueHandling.Ignore)]
        public string DecompressedSourceHash { get; set; }

        [JsonProperty(@"decompdestsha256", NullValueHandling = NullValueHandling.Ignore)]
        public string DecompressedDestHash { get; set; }
    }
}
