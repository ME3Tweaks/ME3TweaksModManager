using System.Threading;
using System.Buffers.Binary;
using LegendaryExplorerCore.Helpers;

namespace ME3TweaksModManager.modmanager.milan.updater
{
    /// <summary>
    /// Handles delta updates for packages. Must match Project Milan's MilanDeltaBundler exactly
    /// </summary>
    internal static class LMPUpdatePackageData
    {
        /// <summary>
        /// Recompresses decompressed packages and strips LECL tag
        /// </summary>
        public static byte[] Recompress(MemoryStream decompressed, string associatedPath)
        {
            decompressed.Position = 0;
            using var package = MEPackageHandler.OpenMEPackageFromStream(decompressed, associatedPath);
            using var saved = package.SaveToStream(compress: true);
            return StripLECL(saved.ToArray());
        }

        // From ProjectMilan
        public static byte[] StripLECL(byte[] data)
        {
            if (data.Length >= 8 && @"LECL"u8.SequenceEqual(data.AsSpan(data.Length - 4)))
            {
                var payloadSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(data.Length - 8));
                return data[..(data.Length - payloadSize - 8)];
            }
            return data;
        }
    }

    /// <summary>
    /// Rebuilds a TFC from ranges of the old TFCs plus new bytes.
    /// </summary>
    /// <remarks>
    /// Range table layout (little endian):
    /// int32 entry count, then that many entries with this format:
    ///   byte  kind   - 0 = copy from an old TFC, 1 = take from the data payload
    ///   int32 source - copy: index into the op's sources list. data: unused (-1)
    ///   int64 offset - where to read from, in the old TFC or the data payload
    ///   int64 length - bytes to append
    /// </remarks>
    internal static class LMPUpdateTfc
    {
        /// <summary>
        /// Range kind that copies from an old TFC. Anything else reads from the data payload.
        /// </summary>
        private const byte Kind_Copy = 0;

        /// <summary>
        /// kind + source + offset + length
        /// </summary>
        private const int EntrySize = 1 + 4 + 8 + 8;

        public static void Build(byte[] rangeTable, IReadOnlyList<string> sourcePaths, Stream data, Stream output, CancellationToken token)
        {
            var sources = sourcePaths.Select(OpenRead).ToList();
            try
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(rangeTable);
                if (count < 0 || 4L + (long)count * EntrySize > rangeTable.Length)
                {
                    throw new Exception(@"TFC range table is malformed");
                }
                var pos = 4;
                for (int i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var kind = rangeTable[pos];
                    var source = BinaryPrimitives.ReadInt32LittleEndian(rangeTable.AsSpan(pos + 1));
                    var offset = BinaryPrimitives.ReadInt64LittleEndian(rangeTable.AsSpan(pos + 5));
                    var length = BinaryPrimitives.ReadInt64LittleEndian(rangeTable.AsSpan(pos + 13));
                    pos += EntrySize;
                    if (kind == Kind_Copy && (source < 0 || source >= sources.Count))
                    {
                        throw new Exception(@"TFC range points at a missing source");
                    }
                    CopyRange(kind == Kind_Copy ? sources[source] : data, offset, length, output);
                }
            }
            finally
            {
                foreach (var s in sources)
                {
                    s.Dispose();
                }
            }
        }

        private static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, (int)FileSize.MebiByte * 2);

        private static void CopyRange(Stream source, long offset, long length, Stream output)
        {
            var buf = new byte[Math.Min(length, (int)FileSize.MebiByte * 4)];
            source.Position = offset;
            while (length > 0)
            {
                var n = source.Read(buf, 0, (int)Math.Min(buf.Length, length));
                if (n == 0)
                {
                    throw new EndOfStreamException(@"TFC range runs out of bounds!");
                }
                output.Write(buf, 0, n);
                length -= n;
            }
        }
    }
}
