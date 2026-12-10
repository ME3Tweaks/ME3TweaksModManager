using System.Text.RegularExpressions;
using LegendaryExplorerCore.Coalesced;
using LegendaryExplorerCore.GameFilesystem;

namespace ME3TweaksModManager.modmanager.helpers
{
    /// <summary>
    /// Works out challenge points from completion counts. LMP only adds points in UnlockReward, which pays an accomplishment's PointValue every time it completes
    /// </summary>
    internal static class LmpChallengePoints
    {
        private const string AccomplishmentSection = @"sfxgame.sfxaccomplishmentmanager";
        private const string AccomplishmentProperty = @"accomplishmentdata";

        private static readonly Regex FieldRegex = new(@"(?:^\(|,)(Index|PointValue|IsMultiplayerOnly)=([^,)]+)", RegexOptions.Compiled);

        /// <summary>
        /// Reads multiplayer accomplishment point values from an LMP install
        /// </summary>
        /// <returns>Accomplishment index to point value</returns>
        public static Dictionary<int, int> LoadPointValues(string lmpRoot)
        {
            var files = new List<string> { Path.Combine(LMPDirectory.GetCookedPCPath(lmpRoot), @"Coalesced.bin") };
            foreach (var dlc in MELoadedDLC.GetDLCNamesInMountOrder(MEGame.LMP, lmpRoot))
            {
                var cooked = Path.Combine(LMPDirectory.GetDLCPath(lmpRoot), dlc, LMPDirectory.CookedName);
                if (Directory.Exists(cooked))
                {
                    files.AddRange(Directory.GetFiles(cooked, @"Default_*.bin"));
                }
            }

            var values = new List<CoalesceValue>();
            foreach (var file in files.Where(File.Exists))
            {
                var assets = CoalescedConverter.DecompileGame3ToAssets(file, stripExtensions: true);
                if (assets.TryGetValue(@"BioGame", out var bioGame) && bioGame.Sections.TryGetValue(AccomplishmentSection, out var section) && section.TryGetValue(AccomplishmentProperty, out var property))
                {
                    values.AddRange(property);
                }
            }

            var points = ParsePointValues(values);
            if (points.Count == 0)
            {
                throw new InvalidDataException("Could not find any challenge point values in the LMP game files.");
            }
            return points;
        }

        /// <summary>
        /// Applies config actions in order, then reads the point value of each multiplayer accomplishment
        /// </summary>
        internal static Dictionary<int, int> ParsePointValues(IEnumerable<CoalesceValue> values)
        {
            var entries = new List<string>();
            foreach (var value in values)
            {
                switch (value.ParseAction)
                {
                    case CoalesceParseAction.RemoveProperty:
                        entries.Clear();
                        break;
                    case CoalesceParseAction.Remove:
                        entries.Remove(value.Value);
                        break;
                    case CoalesceParseAction.AddUnique:
                        if (!value.IsNull && !entries.Contains(value.Value))
                        {
                            entries.Add(value.Value);
                        }
                        break;
                    case CoalesceParseAction.Add:
                    case CoalesceParseAction.New:
                        if (!value.IsNull)
                        {
                            entries.Add(value.Value);
                        }
                        break;
                }
            }

            var points = new Dictionary<int, int>();
            foreach (var entry in entries)
            {
                var fields = FieldRegex.Matches(entry).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
                if (fields.TryGetValue(@"Index", out var indexStr) && int.TryParse(indexStr, out var index) && fields.TryGetValue(@"IsMultiplayerOnly", out var mp) && mp.Equals(@"TRUE", StringComparison.OrdinalIgnoreCase))
                {
                    // Last one wins, same as the game finding it by index
                    points[index] = fields.TryGetValue(@"PointValue", out var pv) && int.TryParse(pv, out var p) ? p : 0;
                }
            }
            return points;
        }

        /// <summary>
        /// Sums each completion count times its point value. Single player slots have no value so they're skipped
        /// </summary>
        /// <param name="completion">Record 89: version,points,counts...</param>
        internal static int Calculate(string completion, IReadOnlyDictionary<int, int> pointValues)
        {
            var parts = completion?.Split(',') ?? Array.Empty<string>();
            long total = 0;
            for (int i = 2; i < parts.Length; i++)
            {
                if (long.TryParse(parts[i], out var count) && count > 0 && pointValues.TryGetValue(i - 2, out var value))
                {
                    total += count * value;
                }
            }
            return (int)Math.Min(total, int.MaxValue);
        }
    }
}
