using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AssetStudio
{
    public class OffsetStream : Stream
    {
        private const int BufferSize = 0x10000;

        private readonly Stream _baseStream;
        private long _offset;

        public override bool CanRead => _baseStream.CanRead;
        public override bool CanSeek => _baseStream.CanSeek;
        public override bool CanWrite => false;

        public long Offset
        {
            get => _offset;
            set
            {
                if (value < 0 || value > _baseStream.Length)
                {
                    throw new IOException($"{nameof(Offset)} is out of stream bound");
                }
                _offset = value;
                Seek(0, SeekOrigin.Begin);
            }
        }
        public long AbsolutePosition => _baseStream.Position;
        public long Remaining => Length - Position;

        public override long Length => _baseStream.Length - _offset;
        public override long Position
        {
            get => _baseStream.Position - _offset;
            set => Seek(value, SeekOrigin.Begin);
        }

        public OffsetStream(Stream stream, long offset)
        {
            _baseStream = stream;

            Offset = offset;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            if (offset > _baseStream.Length)
            {
                throw new IOException("Unable to seek beyond stream bound");
            }

            var target = origin switch
            {
                SeekOrigin.Begin => offset + _offset,
                SeekOrigin.Current => offset + Position,
                SeekOrigin.End => offset + _baseStream.Length,
                _ => throw new NotSupportedException()
            };

            _baseStream.Seek(target, SeekOrigin.Begin);
            return Position;
        }
        public override int Read(byte[] buffer, int offset, int count) => _baseStream.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => throw new NotImplementedException();
        public override void SetLength(long value) => throw new NotImplementedException();
        public override void Flush() => throw new NotImplementedException();
        public IEnumerable<long> GetOffsets(string path)
        {
            if (AssetsHelper.TryGet(path, out var offsets))
            {
                foreach (var offset in offsets)
                {
                    Offset = offset;
                    yield return offset;
                }
            }
            else
            {
                while (Remaining > 0)
                {
                    var position = AbsolutePosition;
                    // Some containers pad each bundle header with NUL bytes. Those bytes are
                    // not part of the bundle, and counting them as bundle content shifts every
                    // 16-byte alignment inside UnityFS (version >= 7) by the padding length.
                    var skipped = 0;
                    var buffer = new byte[16];
                    _baseStream.Position = position;
                    var read = _baseStream.Read(buffer, 0, buffer.Length);
                    while (skipped < Math.Min(read, 8) && buffer[skipped] == 0)
                    {
                        skipped++;
                    }
                    if (skipped > 0 && skipped < read && IsUnityFsSignature(buffer, skipped))
                    {
                        position += skipped;
                    }

                    Offset = position;
                    yield return position;
                    if (Offset == AbsolutePosition)
                    {
                        break;
                    }
                }
            }
        }

        private static bool IsUnityFsSignature(byte[] buffer, int offset)
        {
            // "UnityFS\0"
            if (buffer.Length - offset < 8) return false;
            return buffer[offset] == 0x55 && buffer[offset + 1] == 0x6E && buffer[offset + 2] == 0x69 &&
                   buffer[offset + 3] == 0x74 && buffer[offset + 4] == 0x79 && buffer[offset + 5] == 0x46 &&
                   buffer[offset + 6] == 0x53 && buffer[offset + 7] == 0x00;
        }
    }
}
