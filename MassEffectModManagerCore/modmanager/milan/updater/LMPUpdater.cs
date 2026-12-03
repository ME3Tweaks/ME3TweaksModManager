using System.Threading;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading.Tasks;
using LegendaryExplorerCore.Helpers;
using ME3TweaksCore.Helpers;
using ME3TweaksCore.Misc;
using ME3TweaksModManager.modmanager.objects.mod;
using SevenZip;

namespace ME3TweaksModManager.modmanager.milan.updater
{
    /// <summary>
    /// LMP update wrapper for an archive that contains the update
    /// </summary>
    internal class LMPUpdateArchiveInfo
    {
        public string ArchivePath { get; init; }

        /// <summary>
        /// Archive stream if the archive was opened from one
        /// </summary>
        public Stream ArchiveStream { get; init; }

        public byte[] ManifestBytes { get; init; }
        public LMPUpdateManifest Manifest { get; init; }
        public int BundleIndex { get; init; }
        public long BundleSize { get; init; }

        /// <summary>
        /// Reads the manifest out of an update archive
        /// </summary>
        public static LMPUpdateArchiveInfo Read(SevenZipExtractor archive, ArchiveFileInfo manifestEntry, ArchiveFileInfo bundleEntry, string archivePath, Stream archiveStream)
        {
            using var ms = new MemoryStream();
            archive.ExtractFile(manifestEntry.Index, ms);
            var bytes = ms.ToArray();
            var manifest = LMPUpdateManifest.Deserialize(bytes);
            return new LMPUpdateArchiveInfo
            {
                ArchivePath = archivePath,
                ArchiveStream = archiveStream,
                ManifestBytes = bytes,
                Manifest = manifest,
                BundleIndex = bundleEntry.Index,
                BundleSize = (long)bundleEntry.Size
            };
        }

        /// <summary>
        /// Opens an LMP update archive on disk
        /// </summary>
        public static LMPUpdateArchiveInfo Open(string archivePath)
        {
            using var archive = new SevenZipExtractor(archivePath);
            var files = archive.ArchiveFileData.Where(x => !x.IsDirectory).ToList();
            var manifest = files.FirstOrDefault(x => Path.GetExtension(x.FileName).Equals(LMPUpdateFormat.ManifestExtension, StringComparison.OrdinalIgnoreCase));
            var bundle = files.FirstOrDefault(x => Path.GetExtension(x.FileName).Equals(LMPUpdateFormat.BundleExtension, StringComparison.OrdinalIgnoreCase));
            if (manifest == null || bundle == null)
            {
                throw new Exception(@"Downloaded file is not an LMP update");
            }
            return Read(archive, manifest, bundle, archivePath, null);
        }
    }

    /// <summary>
    /// What step the updater is currently on
    /// </summary>
    internal enum ELMPUpdateStep
    {
        /// <summary>
        /// Extracting update from archive
        /// </summary>
        Extract,
        /// <summary>
        /// Checking source mod
        /// </summary>
        CheckSource,
        /// <summary>
        /// Building new mod
        /// </summary>
        Build,
        /// <summary>
        /// Testing mod load
        /// </summary>
        CheckCanLoad,
        /// <summary>
        /// Replacing the original mod
        /// </summary>
        Replace
    }

    internal enum ELMPUpdateResult
    {
        /// <summary>
        /// OK
        /// </summary>
        Replaced,
        /// <summary>
        /// Declined
        /// </summary>
        Skipped,
        /// <summary>
        /// Source doesn't match for this update
        /// </summary>
        SourceMismatch
    }

    /// <summary>
    /// Builds the new version of a library LMP mod next to the old one, checks it, then swaps it in
    /// </summary>
    internal class LMPUpdater
    {
        public LMPUpdateArchiveInfo Update { get; }
        public Mod Target { get; }

        /// <summary>
        /// Current step and overall progress
        /// </summary>
        public Action<ELMPUpdateStep, double> Progress { get; init; }

        private ProgressTracker progress;

        /// <summary>
        /// Debug builds ask before replacing. Return false to skip
        /// </summary>
        public Func<string, bool> ConfirmReplace { get; init; }

        /// <summary>
        /// Library files that didn't match what the update was built from
        /// </summary>
        public List<string> MismatchedFiles { get; } = new();

        /// <summary>
        /// Set once the library copy starts being replaced. Cancelling is ignored after this as it would ruin stuff
        /// </summary>
        public bool IsReplacing { get; private set; }

        private LMPUpdateManifest Manifest => Update.Manifest;
        private string OldRoot => Target.ModPath;
        public static string WorkRoot => Path.Combine(M3LoadedMods.GetCurrentModLibraryDirectory(), @"_LMP_UPDATE");
        public string StagingPath => Path.Combine(WorkRoot, Path.GetFileName(OldRoot.TrimEnd(Path.DirectorySeparatorChar)));
        private string BundlePath => Path.Combine(WorkRoot, @"bundle", @"update" + LMPUpdateFormat.BundleExtension);

        public LMPUpdater(LMPUpdateArchiveInfo update, Mod target)
        {
            Update = update;
            Target = target;
        }

        /// <summary>
        /// Disk space the update needs on the library drive. This includes the whole new version plus the extracted bundle
        /// </summary>
        public static long RequiredSpace(LMPUpdateArchiveInfo update) => RequiredSpace(update.Manifest.FinalFiles.Sum(x => x.Size), update.BundleSize);

        /// <summary>
        /// Disk space for a new version of the given size plus its extracted bundle
        /// </summary>
        public static long RequiredSpace(long finalSize, long bundleSize) => finalSize + bundleSize + 100 * 1024 * 1024;

        #region Progress weights
        // Weights for attempting to make a useful progress bar
        // Oh the MEMories
        private const double HashCost = 1;
        private const double ExtractCost = 5;
        private const double CopyCost = 1.5;
        private const double WriteCost = 1;
        private const double RawDeltaCost = 4;
        private const double PackageDeltaCost = 14;
        private const double TfcBuildCost = 1.5;

        /// <summary>
        /// Super fast steps get a share but practically nothing
        /// </summary>
        private const double QuickStepShare = 0.005;

        private static long Cost(long bytes, double perByte) => (long)(bytes * perByte);

        private long OperationCost(LMPUpdateOperation op, Dictionary<string, LMPUpdateFileEntry> finalFiles)
        {
            var size = finalFiles.TryGetValue(op.Path, out var f) ? f.Size : 0;
            return Cost(size, op.Op switch
            {
                LMPUpdateOps.Write => WriteCost,
                LMPUpdateOps.Copy => CopyCost,
                LMPUpdateOps.RawDelta => RawDeltaCost,
                LMPUpdateOps.PackageDelta => PackageDeltaCost,
                LMPUpdateOps.TfcBuild => TfcBuildCost,
                _ => WriteCost
            });
        }

        /// <summary>
        /// Algorithm for weighting each step
        /// </summary>
        private long[] EstimateStepCosts()
        {
            var sourceFiles = SourceFilesByPath();
            var finalFiles = FinalFilesByPath();
            var costs = new long[Enum.GetValues<ELMPUpdateStep>().Length];
            var payloadBytes = Manifest.Operations.Sum(o => (o.Payload?.Length ?? 0) + (o.Ranges?.Length ?? 0));
            costs[(int)ELMPUpdateStep.Extract] = Cost(Update.BundleSize, ExtractCost) + Cost(payloadBytes, HashCost);
            costs[(int)ELMPUpdateStep.CheckSource] = NeededSourcePaths().Sum(p => Cost(sourceFiles.TryGetValue(p, out var f) ? f.Size : 0, HashCost));
            costs[(int)ELMPUpdateStep.Build] = UnchangedFiles().Sum(f => Cost(f.Size, CopyCost)) + Manifest.Operations.Sum(o => OperationCost(o, finalFiles));
            var quick = (long)(costs.Sum() * QuickStepShare);
            costs[(int)ELMPUpdateStep.CheckCanLoad] = quick;
            costs[(int)ELMPUpdateStep.Replace] = quick;
            return costs;
        }

        /// <summary>
        /// Adds up work done in each step and reports it as one overall fraction
        /// </summary>
        private sealed class ProgressTracker(Action<ELMPUpdateStep, double> report, long[] stepCosts)
        {
            private readonly long totalCost = Math.Max(1, stepCosts.Sum());
            private readonly long[] doneCosts = new long[stepCosts.Length];

            public void Set(ELMPUpdateStep step, long done)
            {
                Interlocked.Exchange(ref doneCosts[(int)step], done);
                Report(step, done);
            }

            public void Add(ELMPUpdateStep step, long cost) => Report(step, Interlocked.Add(ref doneCosts[(int)step], cost));

            public void Finish() => report?.Invoke(ELMPUpdateStep.Replace, 1);

            private void Report(ELMPUpdateStep step, long done)
            {
                if (report == null)
                {
                    return;
                }
                long before = 0;
                for (int i = 0; i < (int)step; i++)
                {
                    before += stepCosts[i];
                }

                report(step, Math.Clamp((before + Math.Min(done, stepCosts[(int)step])) / (double)totalCost, 0, 1));
            }
        }
        #endregion

        private Dictionary<string, LMPUpdateFileEntry> SourceFilesByPath() => Manifest.SourceFiles.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, LMPUpdateFileEntry> FinalFilesByPath() => Manifest.FinalFiles.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets list of files that haven't changed between versions
        /// </summary>
        private List<LMPUpdateFileEntry> UnchangedFiles()
        {
            var produced = Manifest.Operations.Select(o => o.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Manifest.FinalFiles.Where(f => !produced.Contains(f.Path)).ToList();
        }

        /// <summary>
        /// Old files the update reads or keeps
        /// </summary>
        private List<string> NeededSourcePaths() => Manifest.Operations.SelectMany(o => o.Sources ?? (o.Source != null ? [o.Source] : []))
            .Concat(UnchangedFiles().Select(f => f.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        public ELMPUpdateResult Run(CancellationToken token)
        {
            var keepStaging = false;
            progress = new ProgressTracker(Progress, EstimateStepCosts());
            try
            {
                PrepareWorkRoot();
                var reader = ExtractBundle(token);
                if (!CheckSources(token))
                {
                    //Bwomp bwomp
                    return ELMPUpdateResult.SourceMismatch;
                }
                BuildStaging(reader, token);
                CheckModCanLoad();

                if (ConfirmReplace != null && !ConfirmReplace(StagingPath))
                {
                    M3Log.Information($@"Skipped replacing {OldRoot}, built copy left at {StagingPath}");
                    keepStaging = true;
                    return ELMPUpdateResult.Skipped;
                }

                Replace();
                return ELMPUpdateResult.Replaced;
            }
            finally
            {
                Cleanup(keepStaging);
            }
        }

        private void PrepareWorkRoot()
        {
            // Leftovers from a skipped or interrupted run
            if (Directory.Exists(WorkRoot))
            {
                M3Log.Information($@"Removing previous LMP update work folder {WorkRoot}");
                MUtilities.DeleteFilesAndFoldersRecursively(WorkRoot, throwOnFailed: true);
            }
            var dir = Directory.CreateDirectory(WorkRoot);
            dir.Attributes |= FileAttributes.Hidden;
            Directory.CreateDirectory(Path.GetDirectoryName(BundlePath));
        }

        private LMPUpdateBundleReader ExtractBundle(CancellationToken token)
        {
            M3Log.Information($@"Extracting LMP update bundle to {BundlePath}");
            progress.Set(ELMPUpdateStep.Extract, 0);
            var extractCost = Cost(Update.BundleSize, ExtractCost);
            SevenZipExtractor archive;
            if (Update.ArchiveStream != null)
            {
                Update.ArchiveStream.Position = 0;
                archive = new SevenZipExtractor(Update.ArchiveStream);
            }
            else
            {
                archive = new SevenZipExtractor(Update.ArchivePath);
            }

            try
            {
                archive.Extracting += (_, e) => progress.Set(ELMPUpdateStep.Extract, extractCost * e.PercentDone / 100);
                using var fs = new FileStream(BundlePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, (int)FileSize.MebiByte * 2);
                archive.ExtractFile(Update.BundleIndex, fs);
            }
            finally
            {
                if (Update.ArchiveStream != null)
                {
                    archive.DisposeObjectOnly();
                }
                else
                {
                    archive.Dispose();
                }
            }
            token.ThrowIfCancellationRequested();

            var reader = new LMPUpdateBundleReader(BundlePath, Update.ManifestBytes, Manifest);
            progress.Set(ELMPUpdateStep.Extract, extractCost);
            reader.VerifyPayloads(token, length => progress.Add(ELMPUpdateStep.Extract, Cost(length, HashCost)));
            return reader;
        }

        /// <summary>
        /// Every old file the update reads or keeps must be exactly what it was built against
        /// </summary>
        private bool CheckSources(CancellationToken token)
        {
            var sourceFiles = SourceFilesByPath();
            foreach (var f in UnchangedFiles())
            {
                if (!sourceFiles.TryGetValue(f.Path, out var src) || src.Hash != f.Hash)
                {
                    throw new Exception($@"Update is inconsistent, {f.Path} has no operation but changed");
                }
            }

            var needed = NeededSourcePaths();
            M3Log.Information($@"Checking {needed.Count} files in {OldRoot} against LMP {Manifest.FromVersion}");
            progress.Set(ELMPUpdateStep.CheckSource, 0);
            var bad = new ConcurrentBag<string>();
            Parallel.ForEach(needed, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token }, path =>
            {
                var full = LMPUpdatePaths.Resolve(OldRoot, path);
                if (!sourceFiles.TryGetValue(path, out var expected) || !File.Exists(full) || LMPUpdateHashing.Sha256(full) != expected.Hash)
                {
                    bad.Add(path);
                }
                progress.Add(ELMPUpdateStep.CheckSource, Cost(expected?.Size ?? 0, HashCost));
            });

            if (!bad.IsEmpty)
            {
                MismatchedFiles.AddRange(bad.Order(StringComparer.OrdinalIgnoreCase));
                M3Log.Error($@"{bad.Count} files in {OldRoot} don't match LMP {Manifest.FromVersion}:");
                foreach (var f in MismatchedFiles)
                {
                    M3Log.Error($@"  {f}");
                }
                return false;
            }
            return true;
        }

        private void BuildStaging(LMPUpdateBundleReader reader, CancellationToken token)
        {
            M3Log.Information($@"Building LMP {Manifest.ToVersion} in {StagingPath}");
            var finalFiles = FinalFilesByPath();
            progress.Set(ELMPUpdateStep.Build, 0);

            Directory.CreateDirectory(StagingPath);
            foreach (var dir in Manifest.Directories)
            {
                Directory.CreateDirectory(LMPUpdatePaths.Resolve(StagingPath, dir));
            }
            foreach (var f in UnchangedFiles())
            {
                token.ThrowIfCancellationRequested();
                File.Copy(LMPUpdatePaths.Resolve(OldRoot, f.Path), LMPUpdatePaths.Resolve(StagingPath, f.Path));
                progress.Add(ELMPUpdateStep.Build, Cost(f.Size, CopyCost));
            }

            var failures = new ConcurrentBag<string>();
            // Biggest first so a huge package doesn't end up last on its own. Capped since package deltas hold a few copies of a package in memory.
            var ordered = Manifest.Operations.OrderByDescending(o => o.Payload?.Length ?? 0).ToList();
            Parallel.ForEach(ordered, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4), CancellationToken = token }, op =>
            {
                try
                {
                    if (!finalFiles.TryGetValue(op.Path, out var expected))
                    {
                        failures.Add($@"{op.Path}: not in the final file list");
                    }
                    else if (Produce(reader, op, token) != expected.Hash)
                    {
                        failures.Add($@"{op.Path}: output doesn't match ({op.Op})");
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    failures.Add($@"{op.Path}: {e.Message} ({op.Op})");
                }
                progress.Add(ELMPUpdateStep.Build, OperationCost(op, finalFiles));
            });

            if (!failures.IsEmpty)
            {
                foreach (var f in failures.Order())
                {
                    M3Log.Error($@"LMP update failed: {f}");
                }
                throw new Exception($"{failures.Count} files couldn't be built. The first was:\n{failures.Order().First()}");
            }
        }

        /// <summary>
        /// Produces one output file and returns its hash
        /// </summary>
        private string Produce(LMPUpdateBundleReader reader, LMPUpdateOperation op, CancellationToken token)
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var file = new FileStream(LMPUpdatePaths.Resolve(StagingPath, op.Path), FileMode.CreateNew, FileAccess.Write, FileShare.None, (int)FileSize.MebiByte * 2))
            using (var sink = new HashingWriteStream(file, hasher))
            {
                switch (op.Op)
                {
                    case LMPUpdateOps.Write:
                    {
                        using var payload = reader.OpenPayload(op.Payload);
                        payload.CopyTo(sink, (int)FileSize.MebiByte * 2);
                        break;
                    }
                    case LMPUpdateOps.Copy:
                    {
                        using var src = File.OpenRead(LMPUpdatePaths.Resolve(OldRoot, op.Source));
                        src.CopyTo(sink, (int)FileSize.MebiByte * 2);
                        break;
                    }
                    case LMPUpdateOps.RawDelta:
                    {
                        using var src = new MemoryStream(File.ReadAllBytes(LMPUpdatePaths.Resolve(OldRoot, op.Source)));
                        using var patch = reader.OpenPayload(op.Payload);
                        if (!JPatch.ApplyJPatch(src, patch, sink))
                        {
                            throw new Exception(@"JPatch failed");
                        }
                        break;
                    }
                    case LMPUpdateOps.PackageDelta:
                    {
                        using var src = MEPackage.GetDecompressedPackageStream(new MemoryStream(File.ReadAllBytes(LMPUpdatePaths.Resolve(OldRoot, op.Source))));
                        if (LMPUpdateHashing.Sha256(src) != op.DecompressedSourceHash)
                        {
                            throw new Exception(@"Decompressed source doesn't match");
                        }
                        using var patched = new MemoryStream();
                        using (var patch = reader.OpenPayload(op.Payload))
                        {
                            if (!JPatch.ApplyJPatch(src, patch, patched))
                            {
                                throw new Exception(@"JPatch failed");
                            }
                        }
                        if (LMPUpdateHashing.Sha256(patched) != op.DecompressedDestHash)
                        {
                            throw new Exception(@"Patched package data doesn't match");
                        }
                        sink.Write(LMPUpdatePackageData.Recompress(patched, op.Path));
                        break;
                    }
                    case LMPUpdateOps.TfcBuild:
                    {
                        using var data = reader.OpenPayload(op.Payload);
                        LMPUpdateTfc.Build(reader.ReadPayload(op.Ranges), op.Sources.Select(s => LMPUpdatePaths.Resolve(OldRoot, s)).ToList(), data, sink, token);
                        break;
                    }
                    default:
                        throw new Exception($@"Unknown operation {op.Op}");
                }
            }
            return Convert.ToHexStringLower(hasher.GetHashAndReset());
        }

        /// <summary>
        /// Makes sure Mod Manager will load the built copy as the new version
        /// </summary>
        private void CheckModCanLoad()
        {
            progress.Set(ELMPUpdateStep.CheckCanLoad, 0);
            var built = new Mod(Path.Combine(StagingPath, @"moddesc.ini"), MEGame.LMP);
            if (!built.ValidMod)
            {
                throw new Exception($"The updated mod doesn't load:\n{built.LoadFailedReason}");
            }
        }

        /// <summary>
        /// Changes over the mods via rename
        /// </summary>
        /// <exception cref="Exception"></exception>
        private void Replace()
        {
            IsReplacing = true;
            progress.Set(ELMPUpdateStep.Replace, 0);
            var backup = StagingPath + @".old";
            M3Log.Information($@"Replacing {OldRoot} with {StagingPath}");

            // Fails without changing anything if something has a file open in the old copy
            Directory.Move(OldRoot, backup);
            originalIsInWorkRoot = true;
            try
            {
                Directory.Move(StagingPath, OldRoot);
            }
            catch (Exception e)
            {
                M3Log.Exception(e, @"Couldn't move the updated LMP into place, putting the original back:");
                try
                {
                    Directory.Move(backup, OldRoot);
                }
                catch (Exception restoreError)
                {
                    M3Log.Exception(restoreError, @"Couldn't put the original LMP back:");
                    throw new Exception($"The updated mod couldn't be moved into place, and the original couldn't be put back. The original is at:\n{backup}\n\nMove it back to:\n{OldRoot}", restoreError);
                }
                originalIsInWorkRoot = false;
                throw;
            }
            originalIsInWorkRoot = false;
            progress.Finish();
            M3Log.Information($@"Update complete! Library copy is now LMP {Manifest.ToVersion}");
        }

        /// <summary>
        /// Set while the user's original copy only exists in the work folder, so cleanup never deletes it
        /// </summary>
        private bool originalIsInWorkRoot;

        private void Cleanup(bool keepStaging)
        {
            try
            {
                if (!Directory.Exists(WorkRoot))
                {
                    return;
                }
                if (originalIsInWorkRoot)
                {
                    M3Log.Error($@"Original LMP couldn't be put back, leaving it at {StagingPath}.old");
                    return;
                }
                if (keepStaging)
                {
                    MUtilities.DeleteFilesAndFoldersRecursively(Path.GetDirectoryName(BundlePath));
                }
                else
                {
                    MUtilities.DeleteFilesAndFoldersRecursively(WorkRoot);
                }
            }
            catch (Exception e)
            {
                M3Log.Warning($@"Couldn't clean up LMP update work folder {WorkRoot}: {e.Message}");
            }
        }
    }
}
