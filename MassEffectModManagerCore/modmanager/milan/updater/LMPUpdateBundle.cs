using System.Threading;
using System.Security.Cryptography;
using LegendaryExplorerCore.Helpers;

namespace ME3TweaksModManager.modmanager.milan.updater
{
    /// <summary>
    /// Bundle file layout
    /// magic (LMPD)
    /// version (byte)
    /// SHA-256 of the manifest file
    /// payloads back to back
    /// </summary>
    internal static class LMPUpdateFormat
    {
        public static readonly byte[] Magic = @"LMPD"u8.ToArray();

        /// <summary>
        /// Newest format this build can apply. Only bump it when making a breaking change to the format
        /// </summary>
        public const byte Version = 2;

        /// <summary>
        /// Oldest format this build can still apply
        /// </summary>
        public const byte MinVersion = 2;

        public const int HeaderSize = 4 + 1 + 32;

        /// <summary>
        /// Extension that denotes an LMP update payload
        /// </summary>
        public const string BundleExtension = @".lmpdelta";

        /// <summary>
        /// Stored uncompressed for loading performance
        /// </summary>
        public const string ManifestExtension = @".lmpmanifest";

        /// <summary>
        /// Throws if this build can't apply the given format version
        /// </summary>
        public static void CheckSupported(int version)
        {
            if (version > Version)
            {
                throw new LMPUpdateFormatException("This Legendary Edition Multiplayer update needs a newer version of Mod Manager. Update Mod Manager and try again.");
            }

            // We don't do a min version check
        }
    }

    /// <summary>
    /// The update is fine, this build just can't apply it - custom subclass
    /// </summary>
    internal class LMPUpdateFormatException(string message) : Exception(message);

    /// <summary>
    /// Reads payloads out of an extracted bundle
    /// </summary>
    internal sealed class LMPUpdateBundleReader
    {
        public string FilePath { get; }
        public LMPUpdateManifest Manifest { get; }

        public LMPUpdateBundleReader(string path, byte[] manifestBytes, LMPUpdateManifest manifest)
        {
            FilePath = path;
            Manifest = manifest;

            using var fs = File.OpenRead(path);
            if (fs.Length != manifest.BundleLength)
            {
                throw new Exception(@"Update bundle is truncated or has extra data");
            }
            Span<byte> header = stackalloc byte[LMPUpdateFormat.HeaderSize];
            fs.ReadExactly(header);
            if (!header[..4].SequenceEqual(LMPUpdateFormat.Magic))
            {
                // Header magic is wrong
                throw new Exception($@"{Path.GetFileName(path)} is not an LMP update bundle");
            }
            if (header[4] != manifest.FormatVersion)
            {
                // Manifest was already checked against what this build supports
                throw new Exception($@"Update bundle is format {header[4]} but its manifest is format {manifest.FormatVersion}");
            }
            if (!header[5..].SequenceEqual(SHA256.HashData(manifestBytes)))
            {
                // Invalid hash
                throw new Exception(@"Update manifest doesn't belong to this bundle");
            }
        }

        /// <summary>
        /// Read-only view of one payload
        /// </summary>
        public Stream OpenPayload(LMPUpdatePayload payload) => new WindowStream(new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, (int)FileSize.MebiByte * 2), payload.Offset, payload.Length);

        /// <summary>
        /// Reads a single payload from the update bundle file
        /// </summary>
        /// <param name="payload"></param>
        /// <returns></returns>
        public byte[] ReadPayload(LMPUpdatePayload payload)
        {
            var data = new byte[payload.Length];
            using var s = OpenPayload(payload);
            s.ReadExactly(data);
            return data;
        }

        /// <summary>
        /// Hashes every payload up front so we don't have to hash stuff later
        /// </summary>
        /// <param name="progress">
        /// Called with the length of each payload once it's checked
        /// </param>
        public void VerifyPayloads(CancellationToken token, Action<long> progress = null)
        {
            var payloads = Manifest.Operations.SelectMany(o => new[] { o.Payload, o.Ranges }).Where(p => p != null).ToList();
            for (int i = 0; i < payloads.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                using var s = OpenPayload(payloads[i]);
                if (Convert.ToHexStringLower(SHA256.HashData(s)) != payloads[i].Hash)
                {
                    throw new Exception($@"Update bundle payload at 0x{payloads[i].Offset:X} is corrupt");
                }
                progress?.Invoke(payloads[i].Length);
            }
        }
    }

    /// <summary>
    /// Read-only window over part of a stream
    /// </summary>
    internal sealed class WindowStream : Stream
    {
        private readonly Stream baseStream;
        private readonly long start;
        private readonly long length;
        private long position;

        public WindowStream(Stream baseStream, long start, long length)
        {
            this.baseStream = baseStream;
            this.start = start;
            this.length = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;

        public override long Position
        {
            get => position;
            set => position = Math.Clamp(value, 0, length);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var toRead = (int)Math.Min(buffer.Length, length - position);
            if (toRead <= 0)
            {
                return 0;
            }
            baseStream.Position = start + position;
            var read = baseStream.Read(buffer[..toRead]);
            position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => position + offset,
                _ => length + offset
            };
            return position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                baseStream.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// Hashes data while writing to the wrapped stream so you don't need to do a secondary read after completion
    /// </summary>
    internal sealed class HashingWriteStream : Stream
    {
        private readonly Stream inner;
        private readonly IncrementalHash hasher;
        private long written;

        public HashingWriteStream(Stream inner, IncrementalHash hasher)
        {
            this.inner = inner;
            this.hasher = hasher;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => written;

        public override long Position
        {
            get => written;
            set
            {
                // JPatch resets the output to 0 before it starts
                // so this is not supported to change pos
                if (value != written)
                {
                    throw new NotSupportedException();
                }
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            hasher.AppendData(buffer);
            inner.Write(buffer);
            written += buffer.Length;
        }

        public override void WriteByte(byte value)
        {
            Span<byte> b = stackalloc byte[1];
            b[0] = value;
            Write(b);
        }

        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>
    /// Utility methods for hashing
    /// </summary>
    internal static class LMPUpdateHashing
    {
        /// <summary>
        /// Hashes the given file
        /// </summary>
        public static string Sha256(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, (int)FileSize.MebiByte * 2);
            return Convert.ToHexStringLower(SHA256.HashData(fs));
        }

        /// <summary>
        /// Hashes the whole stream
        /// </summary>
        public static string Sha256(Stream s)
        {
            s.Position = 0;
            return Convert.ToHexStringLower(SHA256.HashData(s));
        }
    }

    internal static class LMPUpdatePaths
    {
        /// <summary>
        /// Turns a manifest path (forward slashes and relative) into a full path under a root path.
        /// Throws if it tries to escape the root, since manifests aren't trusted
        /// </summary>
        public static string Resolve(string root, string rel)
        {
            var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(fullRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (Path.IsPathRooted(rel) || !full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new Exception($@"Update manifest has an invalid path: {rel}");
            }
            return full;
        }
    }
}
