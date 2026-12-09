using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorerCore.Helpers;
using ME3TweaksCore.Helpers;

namespace ME3TweaksModManager.modmanager.milan.updater
{
    internal enum ELMPDownloadStep
    {
        Download,
        Verify
    }

    /// <summary>
    /// Handles downloading and building the update file
    /// </summary>
    internal class LMPUpdateDownloader
    {
        /// <summary>
        /// Location where LMP update is downloaded
        /// </summary>
        public static string DownloadFolder => Path.Combine(M3LoadedMods.GetCurrentModLibraryDirectory(), @"_LMP_UPDATE_DOWNLOAD");

        private static readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(8) };
        private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

        /// <summary>
        /// Downloaded online download info
        /// </summary>
        public LMPOnlineDelta Delta { get; }

        /// <summary>
        /// Step, part index, overall progress fraction from 0 to 1
        /// </summary>
        public Action<ELMPDownloadStep, int, double> Progress { get; init; }

        /// <summary>
        /// Where downloads go. Overridable for tests
        /// </summary>
        internal string Folder
        {
            get => folder ??= DownloadFolder;
            init => folder = value;
        }
        private string folder;

        /// <summary>
        /// Downloads a URL to a file and returns its SHA-256. Overridable for tests
        /// </summary>
        internal Func<Uri, string, Action<long>, CancellationToken, Task<string>> Fetch { get; init; } = DownloadToFileAsync;

        public LMPUpdateDownloader(LMPOnlineDelta delta)
        {
            Delta = delta;
        }

        /// <summary>
        /// Disk space needed on top of what the updater itself needs. The whole 7z is kept until the update is done
        /// </summary>
        public static long DownloadSpace(LMPOnlineDelta delta) => delta.Size + (delta.Parts.Count > 1 ? delta.Parts.Max(p => p.Size) : 0);

        /// <summary>
        /// Downloads and checks the update, returns the path to the 7z. Already downloaded parts are reused
        /// </summary>
        public async Task<string> DownloadAsync(CancellationToken token)
        {
            // Ensure hash isn't used as exploit
            if (!IsSha256(Delta.Hash) || Delta.Parts.Any(p => !IsSha256(p.Hash)))
            {
                throw new Exception(@"The server manifest has an invalid hash");
            }

            var dir = Directory.CreateDirectory(Folder);
            dir.Attributes |= FileAttributes.Hidden;
            var archivePath = Path.Combine(Folder, Delta.Hash.ToLowerInvariant() + @".7z");
            RemoveStaleFiles(archivePath);

            Progress?.Invoke(ELMPDownloadStep.Verify, 0, 0);

            // Precheck it see if we already have it downloaded from previous session
            if (IsValid(archivePath, Delta.Size, Delta.Hash))
            {
                M3Log.Information($@"LMP update {Delta.FromVersion} -> {Delta.ToVersion} was already downloaded");
                Progress?.Invoke(ELMPDownloadStep.Download, Delta.Parts.Count - 1, 1);
                return archivePath;
            }

            // Download each part
            M3Log.Information($@"Downloading LMP update {Delta.FromVersion} -> {Delta.ToVersion} in {Delta.Parts.Count} part(s), {FileSize.FormatSize(Delta.Size)}");
            var partPaths = new List<string>();
            long done = 0;
            for (int i = 0; i < Delta.Parts.Count; i++)
            {
                var part = Delta.Parts[i];
                var partPath = PartPath(part);
                if (IsValid(partPath, part.Size, part.Hash))
                {
                    M3Log.Information($@"Reusing downloaded part {i + 1} of LMP update");
                }
                else
                {
                    await DownloadPartAsync(part, i, partPath, done, token);
                }
                done += part.Size;
                Progress?.Invoke(ELMPDownloadStep.Download, i, Fraction(done));
                partPaths.Add(partPath);
            }

            Progress?.Invoke(ELMPDownloadStep.Verify, Delta.Parts.Count - 1, 1);
            if (Delta.Parts.Count == 1 && Delta.Parts[0].Hash.Equals(Delta.Hash, StringComparison.OrdinalIgnoreCase))
            {
                // If there's only one part it's the entire 7z, not chunked
                File.Move(partPaths[0], archivePath, true);
            }
            else
            {
                // Put em' together
                Join(partPaths, archivePath, token);
            }
            return archivePath;
        }

        /// <summary>
        /// Deletes everything downloaded for LMP updates
        /// </summary>
        public static void DeleteDownloads()
        {
            try
            {
                if (Directory.Exists(DownloadFolder))
                {
                    MUtilities.DeleteFilesAndFoldersRecursively(DownloadFolder);
                }
            }
            catch (Exception e)
            {
                M3Log.Warning($@"Couldn't delete LMP update downloads in {DownloadFolder}: {e.Message}");
            }
        }

        private double Fraction(long bytes) => Delta.Size <= 0 ? 0 : Math.Clamp(bytes / (double)Delta.Size, 0, 1);

        private string PartPath(LMPOnlineDeltaPart part) => Path.Combine(Folder, part.Hash.ToLowerInvariant() + @".part");

        /// <summary>
        /// Cleans up old leftover parts that might be in the download folder
        /// </summary>
        private void RemoveStaleFiles(string archivePath)
        {
            var keep = Delta.Parts.Select(PartPath).Append(archivePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.GetFiles(Folder))
            {
                if (!keep.Contains(f))
                {
                    try
                    {
                        File.Delete(f);
                    }
                    catch (Exception e)
                    {
                        M3Log.Warning($@"Couldn't delete old LMP update download {f}: {e.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// Downloads a part of the LMP update
        /// </summary>
        /// <param name="part"></param>
        /// <param name="index"></param>
        /// <param name="partPath"></param>
        /// <param name="doneBefore"></param>
        /// <param name="token"></param>
        /// <returns></returns>
        /// <exception cref="OperationCanceledException"></exception>
        /// <exception cref="Exception"></exception>
        private async Task DownloadPartAsync(LMPOnlineDeltaPart part, int index, string partPath, long doneBefore, CancellationToken token)
        {
            var tmp = partPath + @".tmp";
            string lastError = @"No download links";
            foreach (var url in part.Urls ?? [])
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                {
                    M3Log.Error($@"Skipping invalid LMP update link: {url}");
                    continue;
                }

                M3Log.Information($@"Downloading LMP update part {index + 1} from {url}");
                try
                {
                    var hash = await Fetch(uri, tmp, read => Progress?.Invoke(ELMPDownloadStep.Download, index, Fraction(doneBefore + Math.Min(read, part.Size))), token);
                    var size = new FileInfo(tmp).Length;
                    if (size != part.Size)
                    {
                        throw new Exception($@"Wrong size: expected {part.Size}, got {size}");
                    }
                    if (!hash.Equals(part.Hash, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new Exception($@"Wrong hash: expected {part.Hash}, got {hash}");
                    }
                    File.Move(tmp, partPath, true);
                    return;
                }
                catch (Exception) when (token.IsCancellationRequested)
                {
                    // Delete temp file on abort
                    MUtilities.TryDelete(tmp);
                    throw new OperationCanceledException(token);
                }
                catch (Exception e)
                {
                    lastError = e.Message;
                    M3Log.Error($@"LMP update part {index + 1} failed from {url}: {e.Message}");
                    MUtilities.TryDelete(tmp);
                    // Loop will try next mirror
                }
            }

            throw new Exception($"Unable to download update part {index + 1}, exhausted all endpoints. Is the server manifest wrong? The last error was:\n{lastError}");
        }

        /// <summary>
        /// Downloads to a file, hashing as it goes. Returns the SHA-256
        /// </summary>
        private static async Task<string> DownloadToFileAsync(Uri uri, string path, Action<long> progress, CancellationToken token)
        {
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var content = await response.Content.ReadAsStreamAsync(token);
            await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, (int)FileSize.MebiByte, true);
            var buffer = new byte[(int)FileSize.KibiByte * 256];
            long read = 0;
            while (true)
            {
                // A stalled connection never ends on its own
                using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
                stall.CancelAfter(StallTimeout);
                int n;
                try
                {
                    n = await content.ReadAsync(buffer, stall.Token);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new TimeoutException(@"Download stopped responding");
                }

                if (n == 0)
                {
                    break;
                }
                hasher.AppendData(buffer, 0, n);
                await fs.WriteAsync(buffer.AsMemory(0, n), token);
                read += n;
                progress(read);
            }
            return Convert.ToHexStringLower(hasher.GetHashAndReset());
        }

        /// <summary>
        /// Combines the listed part paths into the final archivePath
        /// </summary>
        private void Join(List<string> partPaths, string archivePath, CancellationToken token)
        {
            var tmp = archivePath + @".tmp";
            try
            {
                using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, (int)FileSize.MebiByte * 2))
                using (var sink = new HashingWriteStream(output, hasher))
                {
                    foreach (var p in partPaths)
                    {
                        token.ThrowIfCancellationRequested();
                        using (var input = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.Read, (int)FileSize.MebiByte * 2))
                        {
                            input.CopyTo(sink, (int)FileSize.MebiByte * 2);
                        }
                        File.Delete(p);
                    }
                }

                var size = new FileInfo(tmp).Length;
                var hash = Convert.ToHexStringLower(hasher.GetHashAndReset());
                if (size != Delta.Size || !hash.Equals(Delta.Hash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new Exception($@"The downloaded update doesn't match the server manifest! Our size and hash: {size} {hash}, expected: {Delta.Size}, {Delta.Hash}");
                }
                File.Move(tmp, archivePath, true);
            }
            finally
            {
                MUtilities.TryDelete(tmp);
            }
        }

        private static bool IsSha256(string hash) => hash != null && Regex.IsMatch(hash, @"^[0-9a-fA-F]{64}$");

        private static bool IsValid(string path, long size, string hash)
        {
            if (!File.Exists(path) || new FileInfo(path).Length != size)
            {
                return false;
            }
            return LMPUpdateHashing.Sha256(path).Equals(hash, StringComparison.OrdinalIgnoreCase);
        }
    }
}
