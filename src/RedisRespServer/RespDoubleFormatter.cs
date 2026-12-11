namespace RedisResp
{
    using System;
    using System.Buffers.Text;

    /// <summary>
    /// Formats a double the way Redis 7.2 and later do in replies (<c>d2string</c> in <c>util.c</c>): <c>nan</c>,
    /// <c>inf</c>, <c>-inf</c>, <c>0</c> and <c>-0</c> spelled out; integral values within half the range of a 64-bit
    /// integer as integers; everything else with <c>fpconv_dtoa</c>, a Grisu2 shortest-digits conversion, and its
    /// layout rules. The digits are those Grisu2 produces, which are the shortest round-trip digits except in rare
    /// cases (for example 1e23 is <c>99999999999999990000000</c>), so the output matches Redis byte for byte.
    /// </summary>
    internal static class RespDoubleFormatter
    {

        #region Public-Members

        /// <summary>
        /// The longest text <see cref="Format"/> writes is 24 bytes (<c>-2.2250738585072014e-308</c>); a destination
        /// of this size always fits.
        /// </summary>
        internal const int MaxLength = 32;

        #endregion


        #region Private-Members

        private const ulong FracMask = 0x000FFFFFFFFFFFFFUL;
        private const ulong ExpMask = 0x7FF0000000000000UL;
        private const ulong HiddenBit = 0x0010000000000000UL;
        private const ulong SignMask = 0x8000000000000000UL;
        private const int ExpBias = 1023 + 52;
        private const int PowerCount = 87;
        private const int PowerStep = 8;
        private const int FirstPower = -348;
        private const int ExpMax = -32;
        private const int ExpMin = -60;

        // Redis's double2ll bound: (double)(LLONG_MAX / 2).
        private const double IntegerLimit = 4611686018427387903.0;

        private static readonly ulong[] _Tens = new ulong[]
        {
            10000000000000000000UL, 1000000000000000000UL, 100000000000000000UL,
            10000000000000000UL, 1000000000000000UL, 100000000000000UL,
            10000000000000UL, 1000000000000UL, 100000000000UL,
            10000000000UL, 1000000000UL, 100000000UL,
            10000000UL, 1000000UL, 100000UL,
            10000UL, 1000UL, 100UL,
            10UL, 1UL
        };

        // The cached powers of ten 10^(-348 + 8i), as a normalized 64-bit significand and a binary exponent.
        private static readonly ulong[] _PowerFracs = new ulong[]
        {
            0xFA8FD5A0081C0288UL, 0xBAAEE17FA23EBF76UL, 0x8B16FB203055AC76UL,
            0xCF42894A5DCE35EAUL, 0x9A6BB0AA55653B2DUL, 0xE61ACF033D1A45DFUL,
            0xAB70FE17C79AC6CAUL, 0xFF77B1FCBEBCDC4FUL, 0xBE5691EF416BD60CUL,
            0x8DD01FAD907FFC3CUL, 0xD3515C2831559A83UL, 0x9D71AC8FADA6C9B5UL,
            0xEA9C227723EE8BCBUL, 0xAECC49914078536DUL, 0x823C12795DB6CE57UL,
            0xC21094364DFB5637UL, 0x9096EA6F3848984FUL, 0xD77485CB25823AC7UL,
            0xA086CFCD97BF97F4UL, 0xEF340A98172AACE5UL, 0xB23867FB2A35B28EUL,
            0x84C8D4DFD2C63F3BUL, 0xC5DD44271AD3CDBAUL, 0x936B9FCEBB25C996UL,
            0xDBAC6C247D62A584UL, 0xA3AB66580D5FDAF6UL, 0xF3E2F893DEC3F126UL,
            0xB5B5ADA8AAFF80B8UL, 0x87625F056C7C4A8BUL, 0xC9BCFF6034C13053UL,
            0x964E858C91BA2655UL, 0xDFF9772470297EBDUL, 0xA6DFBD9FB8E5B88FUL,
            0xF8A95FCF88747D94UL, 0xB94470938FA89BCFUL, 0x8A08F0F8BF0F156BUL,
            0xCDB02555653131B6UL, 0x993FE2C6D07B7FACUL, 0xE45C10C42A2B3B06UL,
            0xAA242499697392D3UL, 0xFD87B5F28300CA0EUL, 0xBCE5086492111AEBUL,
            0x8CBCCC096F5088CCUL, 0xD1B71758E219652CUL, 0x9C40000000000000UL,
            0xE8D4A51000000000UL, 0xAD78EBC5AC620000UL, 0x813F3978F8940984UL,
            0xC097CE7BC90715B3UL, 0x8F7E32CE7BEA5C70UL, 0xD5D238A4ABE98068UL,
            0x9F4F2726179A2245UL, 0xED63A231D4C4FB27UL, 0xB0DE65388CC8ADA8UL,
            0x83C7088E1AAB65DBUL, 0xC45D1DF942711D9AUL, 0x924D692CA61BE758UL,
            0xDA01EE641A708DEAUL, 0xA26DA3999AEF774AUL, 0xF209787BB47D6B85UL,
            0xB454E4A179DD1877UL, 0x865B86925B9BC5C2UL, 0xC83553C5C8965D3DUL,
            0x952AB45CFA97A0B3UL, 0xDE469FBD99A05FE3UL, 0xA59BC234DB398C25UL,
            0xF6C69A72A3989F5CUL, 0xB7DCBF5354E9BECEUL, 0x88FCF317F22241E2UL,
            0xCC20CE9BD35C78A5UL, 0x98165AF37B2153DFUL, 0xE2A0B5DC971F303AUL,
            0xA8D9D1535CE3B396UL, 0xFB9B7CD9A4A7443CUL, 0xBB764C4CA7A44410UL,
            0x8BAB8EEFB6409C1AUL, 0xD01FEF10A657842CUL, 0x9B10A4E5E9913129UL,
            0xE7109BFBA19C0C9DUL, 0xAC2820D9623BF429UL, 0x80444B5E7AA7CF85UL,
            0xBF21E44003ACDD2DUL, 0x8E679C2F5E44FF8FUL, 0xD433179D9C8CB841UL,
            0x9E19DB92B4E31BA9UL, 0xEB96BF6EBADF77D9UL, 0xAF87023B9BF0EE6BUL
        };

        private static readonly short[] _PowerExps = new short[]
        {
            -1220, -1193, -1166, -1140, -1113, -1087, -1060, -1034, -1007, -980, -954, -927,
            -901, -874, -847, -821, -794, -768, -741, -715, -688, -661, -635, -608,
            -582, -555, -529, -502, -475, -449, -422, -396, -369, -343, -316, -289,
            -263, -236, -210, -183, -157, -130, -103, -77, -50, -24, 3, 30,
            56, 83, 109, 136, 162, 189, 216, 242, 269, 295, 322, 348,
            375, 402, 428, 455, 481, 508, 534, 561, 588, 614, 641, 667,
            694, 720, 747, 774, 800, 827, 853, 880, 907, 933, 960, 986,
            1013, 1039, 1066
        };

        #endregion


        #region Public-Methods

        /// <summary>
        /// Writes the text of a double.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <param name="destination">Where to write; at least <see cref="MaxLength"/> bytes.</param>
        /// <returns>The bytes written.</returns>
        internal static int Format(double value, Span<byte> destination)
        {
            if (Double.IsNaN(value))
            {
                destination[0] = (byte)'n';
                destination[1] = (byte)'a';
                destination[2] = (byte)'n';
                return 3;
            }

            if (Double.IsInfinity(value))
            {
                int at = 0;
                if (value < 0) destination[at++] = (byte)'-';
                destination[at++] = (byte)'i';
                destination[at++] = (byte)'n';
                destination[at++] = (byte)'f';
                return at;
            }

            if (value == 0)
            {
                if (Double.IsNegative(value))
                {
                    destination[0] = (byte)'-';
                    destination[1] = (byte)'0';
                    return 2;
                }

                destination[0] = (byte)'0';
                return 1;
            }

            if (!(value < -IntegerLimit || value > IntegerLimit))
            {
                long integral = (long)value;
                if (integral == value)
                {
                    Utf8Formatter.TryFormat(integral, destination, out int written);
                    return written;
                }
            }

            return Dtoa(value, destination);
        }

        #endregion


        #region Private-Methods

        private static int Dtoa(double value, Span<byte> destination)
        {
            Span<byte> digits = stackalloc byte[32];
            ulong bits = (ulong)BitConverter.DoubleToInt64Bits(value);
            int length = 0;
            bool negative = false;
            if ((bits & SignMask) != 0)
            {
                destination[0] = (byte)'-';
                length = 1;
                negative = true;
            }

            int k = 0;
            int count = Grisu2(bits, digits, ref k);
            length += EmitDigits(digits, count, destination.Slice(length), k, negative);
            return length;
        }

        private static int Grisu2(ulong bits, Span<byte> digits, ref int decimalExponent)
        {
            // build_fp
            ulong wFrac = bits & FracMask;
            int wExp = (int)((bits & ExpMask) >> 52);
            if (wExp != 0)
            {
                wFrac += HiddenBit;
                wExp -= ExpBias;
            }
            else
            {
                wExp = -ExpBias + 1;
            }

            // get_normalized_boundaries
            ulong upperFrac = (wFrac << 1) + 1;
            int upperExp = wExp - 1;
            while ((upperFrac & (HiddenBit << 1)) == 0)
            {
                upperFrac <<= 1;
                upperExp--;
            }

            int upperShift = 64 - 52 - 2;
            upperFrac <<= upperShift;
            upperExp -= upperShift;

            int lowerShift = wFrac == HiddenBit ? 2 : 1;
            ulong lowerFrac = (wFrac << lowerShift) - 1;
            int lowerExp = wExp - lowerShift;
            lowerFrac <<= lowerExp - upperExp;

            // normalize
            while ((wFrac & HiddenBit) == 0)
            {
                wFrac <<= 1;
                wExp--;
            }

            int shift = 64 - 52 - 1;
            wFrac <<= shift;
            wExp -= shift;

            // find_cachedpow10
            const double oneLogTen = 0.30102999566398114;
            int approx = (int)(-(upperExp + PowerCount) * oneLogTen);
            int index = (approx - FirstPower) / PowerStep;
            while (true)
            {
                int current = upperExp + _PowerExps[index] + 64;
                if (current < ExpMin)
                {
                    index++;
                    continue;
                }

                if (current > ExpMax)
                {
                    index--;
                    continue;
                }

                break;
            }

            int powerK = FirstPower + index * PowerStep;
            ulong powerFrac = _PowerFracs[index];
            int powerExp = _PowerExps[index];

            wFrac = Multiply(wFrac, powerFrac);
            upperFrac = Multiply(upperFrac, powerFrac);
            lowerFrac = Multiply(lowerFrac, powerFrac);
            upperExp = upperExp + powerExp + 64;

            lowerFrac++;
            upperFrac--;

            decimalExponent = -powerK;
            return GenerateDigits(wFrac, upperFrac, upperExp, lowerFrac, digits, ref decimalExponent);
        }

        private static ulong Multiply(ulong a, ulong b)
        {
            const ulong loMask = 0x00000000FFFFFFFFUL;
            ulong ahBl = (a >> 32) * (b & loMask);
            ulong alBh = (a & loMask) * (b >> 32);
            ulong alBl = (a & loMask) * (b & loMask);
            ulong ahBh = (a >> 32) * (b >> 32);

            ulong tmp = (ahBl & loMask) + (alBh & loMask) + (alBl >> 32);
            tmp += 1UL << 31;

            return ahBh + (ahBl >> 32) + (alBh >> 32) + (tmp >> 32);
        }

        private static int GenerateDigits(ulong wFrac, ulong upperFrac, int upperExp, ulong lowerFrac, Span<byte> digits, ref int decimalExponent)
        {
            ulong wDistance = upperFrac - wFrac;
            ulong delta = upperFrac - lowerFrac;

            int oneShift = -upperExp;
            ulong oneFrac = 1UL << oneShift;

            ulong part1 = upperFrac >> oneShift;
            ulong part2 = upperFrac & (oneFrac - 1);

            int count = 0;
            int kappa = 10;
            for (int divIndex = 10; kappa > 0; divIndex++)
            {
                ulong div = _Tens[divIndex];
                uint digit = (uint)(part1 / div);
                if (digit != 0 || count != 0) digits[count++] = (byte)(digit + '0');

                part1 -= digit * div;
                kappa--;

                ulong tmp = (part1 << oneShift) + part2;
                if (tmp <= delta)
                {
                    decimalExponent += kappa;
                    RoundDigit(digits, count, delta, tmp, div << oneShift, wDistance);
                    return count;
                }
            }

            int unitIndex = 18;
            while (true)
            {
                part2 *= 10;
                delta *= 10;
                kappa--;

                uint digit = (uint)(part2 >> oneShift);
                if (digit != 0 || count != 0) digits[count++] = (byte)(digit + '0');

                part2 &= oneFrac - 1;
                if (part2 < delta)
                {
                    decimalExponent += kappa;
                    RoundDigit(digits, count, delta, part2, oneFrac, wDistance * _Tens[unitIndex]);
                    return count;
                }

                unitIndex--;
            }
        }

        private static void RoundDigit(Span<byte> digits, int count, ulong delta, ulong rem, ulong kappa, ulong frac)
        {
            while (rem < frac && delta - rem >= kappa && (rem + kappa < frac || frac - rem > rem + kappa - frac))
            {
                digits[count - 1]--;
                rem += kappa;
            }
        }

        private static int EmitDigits(Span<byte> digits, int count, Span<byte> destination, int k, bool negative)
        {
            int exp = Math.Abs(k + count - 1);

            // A plain integer.
            if (k >= 0 && exp < count + 7)
            {
                digits.Slice(0, count).CopyTo(destination);
                destination.Slice(count, k).Fill((byte)'0');
                return count + k;
            }

            // A decimal without an exponent.
            if (k < 0 && (k > -7 || exp < 4))
            {
                int offset = count - Math.Abs(k);
                if (offset <= 0)
                {
                    offset = -offset;
                    destination[0] = (byte)'0';
                    destination[1] = (byte)'.';
                    destination.Slice(2, offset).Fill((byte)'0');
                    digits.Slice(0, count).CopyTo(destination.Slice(offset + 2));
                    return count + 2 + offset;
                }

                digits.Slice(0, offset).CopyTo(destination);
                destination[offset] = (byte)'.';
                digits.Slice(offset, count - offset).CopyTo(destination.Slice(offset + 1));
                return count + 1;
            }

            // Scientific notation.
            count = Math.Min(count, 18 - (negative ? 1 : 0));
            int at = 0;
            destination[at++] = digits[0];
            if (count > 1)
            {
                destination[at++] = (byte)'.';
                digits.Slice(1, count - 1).CopyTo(destination.Slice(at));
                at += count - 1;
            }

            destination[at++] = (byte)'e';
            destination[at++] = (k + count - 1 < 0) ? (byte)'-' : (byte)'+';

            int cent = 0;
            if (exp > 99)
            {
                cent = exp / 100;
                destination[at++] = (byte)(cent + '0');
                exp -= cent * 100;
            }

            if (exp > 9)
            {
                int dec = exp / 10;
                destination[at++] = (byte)(dec + '0');
                exp -= dec * 10;
            }
            else if (cent != 0)
            {
                destination[at++] = (byte)'0';
            }

            destination[at++] = (byte)(exp % 10 + '0');
            return at;
        }

        #endregion

    }
}
