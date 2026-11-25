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
        /// Step, done, total. Total of 0 means indeterminate
        /// </summary>
        public Action<ELMPUpdateStep, long, long> Progress { get; init; }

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
        public static long RequiredSpace(LMPUpdateArchiveInfo update) => update.Manifest.FinalFiles.Sum(x => x.Size) + update.BundleSize + 100 * 1024 * 1024;

        public ELMPUpdateResult Run(CancellationToken token)
        {
            var keepStaging = false;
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
            Progress?.Invoke(ELMPUpdateStep.Extract, 0, 100);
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
                archive.Extracting += (_, e) => Progress?.Invoke(ELMPUpdateStep.Extract, e.PercentDone, 100);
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
            reader.VerifyPayloads(token, (done, total) => Progress?.Invoke(ELMPUpdateStep.Extract, done, total));
            return reader;
        }

        /// <summary>
        /// Every old file the update reads or keeps must be exactly what it was built against
        /// </summary>
        private bool CheckSources(CancellationToken token)
        {
            var sourceFiles = Manifest.SourceFiles.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
            var produced = Manifest.Operations.Select(o => o.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unchanged = Manifest.FinalFiles.Where(f => !produced.Contains(f.Path)).ToList();
            foreach (var f in unchanged)
            {
                if (!sourceFiles.TryGetValue(f.Path, out var src) || src.Hash != f.Hash)
                {
                    throw new Exception($@"Update is inconsistent, {f.Path} has no operation but changed");
                }
            }

            var needed = Manifest.Operations.SelectMany(o => o.Sources ?? (o.Source != null ? [o.Source] : []))
                .Concat(unchanged.Select(f => f.Path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            M3Log.Information($@"Checking {needed.Count} files in {OldRoot} against LMP {Manifest.FromVersion}");
            var bad = new ConcurrentBag<string>();
            long done = 0;
            Parallel.ForEach(needed, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token }, path =>
            {
                var full = LMPUpdatePaths.Resolve(OldRoot, path);
                if (!sourceFiles.TryGetValue(path, out var expected) || !File.Exists(full) || LMPUpdateHashing.Sha256(full) != expected.Hash)
                {
                    bad.Add(path);
                }
                Progress?.Invoke(ELMPUpdateStep.CheckSource, Interlocked.Increment(ref done), needed.Count);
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
            var finalFiles = Manifest.FinalFiles.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
            var produced = Manifest.Operations.Select(o => o.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unchanged = Manifest.FinalFiles.Where(f => !produced.Contains(f.Path)).ToList();
            long total = Manifest.FinalFiles.Count;
            long done = 0;

            Directory.CreateDirectory(StagingPath);
            foreach (var dir in Manifest.Directories)
            {
                Directory.CreateDirectory(LMPUpdatePaths.Resolve(StagingPath, dir));
            }
            foreach (var f in unchanged)
            {
                token.ThrowIfCancellationRequested();
                File.Copy(LMPUpdatePaths.Resolve(OldRoot, f.Path), LMPUpdatePaths.Resolve(StagingPath, f.Path));
                Progress?.Invoke(ELMPUpdateStep.Build, ++done, total);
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
                Progress?.Invoke(ELMPUpdateStep.Build, Interlocked.Increment(ref done), total);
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
            Progress?.Invoke(ELMPUpdateStep.CheckCanLoad, 0, 0);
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
            Progress?.Invoke(ELMPUpdateStep.Replace, 0, 0);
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
