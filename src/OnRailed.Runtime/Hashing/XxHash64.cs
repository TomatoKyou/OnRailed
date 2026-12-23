using System;
using System.Text;

namespace OnRailed.Runtime.Hashing
{
    /// <summary>
    /// Standard 64-bit xxHash (XXH64) implementation matching the official Yann Collet specification.
    /// </summary>
    public sealed class XxHash64
    {
        private const ulong Prime1 = 11400714785074694791UL;
        private const ulong Prime2 = 14029467366897019727UL;
        private const ulong Prime3 = 1609587929392839161UL;
        private const ulong Prime4 = 9650029242287828579UL;
        private const ulong Prime5 = 2870177450012600261UL;

        private readonly ulong _seed;
        private ulong _v1;
        private ulong _v2;
        private ulong _v3;
        private ulong _v4;
        private ulong _totalLen;
        private readonly byte[] _mem = new byte[32];
        private int _memSize;

        public XxHash64(ulong seed = 0UL)
        {
            _seed = seed;
            Reset();
        }

        public void Reset()
        {
            unchecked
            {
                _v1 = _seed + Prime1 + Prime2;
                _v2 = _seed + Prime2;
                _v3 = _seed;
                _v4 = _seed - Prime1;
                _totalLen = 0UL;
                _memSize = 0;
            }
        }

        public void Update(byte[] data, int offset, int length)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0 || length < 0 || offset > data.Length || length > data.Length - offset)
            {
                throw new ArgumentOutOfRangeException();
            }
            if (length == 0)
            {
                return;
            }

            unchecked
            {
                _totalLen += (ulong)length;
                int index = offset;
                int end = offset + length;

                if (_memSize + length < 32)
                {
                    Buffer.BlockCopy(data, index, _mem, _memSize, length);
                    _memSize += length;
                    return;
                }

                if (_memSize > 0)
                {
                    int fill = 32 - _memSize;
                    Buffer.BlockCopy(data, index, _mem, _memSize, fill);
                    _v1 = Round(_v1, ReadUInt64LE(_mem, 0));
                    _v2 = Round(_v2, ReadUInt64LE(_mem, 8));
                    _v3 = Round(_v3, ReadUInt64LE(_mem, 16));
                    _v4 = Round(_v4, ReadUInt64LE(_mem, 24));
                    index += fill;
                    _memSize = 0;
                }

                if (index <= end - 32)
                {
                    int limit = end - 32;
                    ulong v1 = _v1;
                    ulong v2 = _v2;
                    ulong v3 = _v3;
                    ulong v4 = _v4;

                    do
                    {
                        v1 = Round(v1, ReadUInt64LE(data, index));
                        v2 = Round(v2, ReadUInt64LE(data, index + 8));
                        v3 = Round(v3, ReadUInt64LE(data, index + 16));
                        v4 = Round(v4, ReadUInt64LE(data, index + 24));
                        index += 32;
                    }
                    while (index <= limit);

                    _v1 = v1;
                    _v2 = v2;
                    _v3 = v3;
                    _v4 = v4;
                }

                if (index < end)
                {
                    Buffer.BlockCopy(data, index, _mem, 0, end - index);
                    _memSize = end - index;
                }
            }
        }

        public void Update(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            Update(data, 0, data.Length);
        }

        public void UpdateUtf8(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                UpdateInt32LE(0);
                return;
            }

            byte[] bytes = Encoding.UTF8.GetBytes(text);
            UpdateInt32LE(bytes.Length);
            Update(bytes, 0, bytes.Length);
        }

        public void UpdateByte(byte value)
        {
            Update(new[] { value }, 0, 1);
        }

        public void UpdateInt32LE(int value)
        {
            unchecked
            {
                uint u = (uint)value;
                var buf = new byte[4];
                buf[0] = (byte)u;
                buf[1] = (byte)(u >> 8);
                buf[2] = (byte)(u >> 16);
                buf[3] = (byte)(u >> 24);
                Update(buf, 0, 4);
            }
        }

        public void UpdateSingleLE(float value)
        {
            // Canonicalize -0.0f to +0.0f so platform float sign-zero differences never affect hash determinism
            if (value == 0f)
            {
                value = 0f;
            }

            byte[] bytes = BitConverter.GetBytes(value);
            if (!BitConverter.IsLittleEndian)
            {
                Array.Reverse(bytes);
            }
            Update(bytes, 0, 4);
        }

        public ulong Digest()
        {
            unchecked
            {
                ulong h64;
                if (_totalLen >= 32UL)
                {
                    ulong v1 = _v1;
                    ulong v2 = _v2;
                    ulong v3 = _v3;
                    ulong v4 = _v4;

                    h64 = RotateLeft(v1, 1) + RotateLeft(v2, 7) + RotateLeft(v3, 12) + RotateLeft(v4, 18);
                    h64 = MergeRound(h64, v1);
                    h64 = MergeRound(h64, v2);
                    h64 = MergeRound(h64, v3);
                    h64 = MergeRound(h64, v4);
                }
                else
                {
                    h64 = _seed + Prime5;
                }

                h64 += _totalLen;

                int index = 0;
                while (index <= _memSize - 8)
                {
                    ulong k1 = Round(0UL, ReadUInt64LE(_mem, index));
                    h64 ^= k1;
                    h64 = RotateLeft(h64, 27) * Prime1 + Prime4;
                    index += 8;
                }

                if (index <= _memSize - 4)
                {
                    h64 ^= ReadUInt32LE(_mem, index) * Prime1;
                    h64 = RotateLeft(h64, 23) * Prime2 + Prime3;
                    index += 4;
                }

                while (index < _memSize)
                {
                    h64 ^= _mem[index] * Prime5;
                    h64 = RotateLeft(h64, 11) * Prime1;
                    index++;
                }

                h64 ^= h64 >> 33;
                h64 *= Prime2;
                h64 ^= h64 >> 29;
                h64 *= Prime3;
                h64 ^= h64 >> 32;

                return h64;
            }
        }

        public string DigestHex() => Digest().ToString("x16");

        public static ulong Compute(byte[] data, ulong seed = 0UL)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var hasher = new XxHash64(seed);
            hasher.Update(data, 0, data.Length);
            return hasher.Digest();
        }

        public static string ComputeHex(byte[] data, ulong seed = 0UL) => Compute(data, seed).ToString("x16");

        private static ulong Round(ulong acc, ulong input)
        {
            unchecked
            {
                acc += input * Prime2;
                acc = RotateLeft(acc, 31);
                acc *= Prime1;
                return acc;
            }
        }

        private static ulong MergeRound(ulong acc, ulong val)
        {
            unchecked
            {
                val = Round(0UL, val);
                acc ^= val;
                acc = acc * Prime1 + Prime4;
                return acc;
            }
        }

        private static ulong RotateLeft(ulong value, int count) => (value << count) | (value >> (64 - count));

        private static ulong ReadUInt64LE(byte[] buf, int offset)
        {
            unchecked
            {
                return (ulong)buf[offset]
                     | ((ulong)buf[offset + 1] << 8)
                     | ((ulong)buf[offset + 2] << 16)
                     | ((ulong)buf[offset + 3] << 24)
                     | ((ulong)buf[offset + 4] << 32)
                     | ((ulong)buf[offset + 5] << 40)
                     | ((ulong)buf[offset + 6] << 48)
                     | ((ulong)buf[offset + 7] << 56);
            }
        }

        private static ulong ReadUInt32LE(byte[] buf, int offset)
        {
            unchecked
            {
                return (ulong)buf[offset]
                     | ((ulong)buf[offset + 1] << 8)
                     | ((ulong)buf[offset + 2] << 16)
                     | ((ulong)buf[offset + 3] << 24);
            }
        }
    }
}
