namespace Redish.Server.Storage.Sqlite
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using RedisResp;
    using Redish.Server.Models;

    /// <summary>
    /// Encodes Redish values for SQLite storage: a versioned, length-prefixed binary format that round-trips every
    /// value exactly, including binary data. The expiration is stored in its own column, not here.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Layout: a format version byte (1), the value type byte, then the type's items. Each byte string is a form byte,
    /// a 32-bit length, and the bytes. Form 0 is raw bytes: values are written as they are stored, and names (hash and
    /// stream field names, stream ids), which are strings of one character per byte, as those bytes.
    /// </para>
    /// <para>
    /// Compatibility with v0.5.0 and earlier, which held values as strings: those versions wrote a string whose
    /// characters were all at most U+00FF in form 0 as Latin-1, which is exactly the bytes the client sent and the
    /// bytes Redish sent back, so such data decodes to the same bytes. Form 1 (UTF-16) was written only for a string
    /// with a character above U+00FF, which only the embedder API (<c>RedishServer.Set(string, string)</c>) could
    /// store; it decodes to the UTF-8 bytes of that text, which <c>GetString</c> returns unchanged. The format version
    /// is unchanged, so files written now are also readable by v0.5.0.
    /// </para>
    /// </remarks>
    public static class RedisValueCodec
    {

        #region Public-Members

        #endregion


        #region Private-Members

        private const byte FormatVersion = 1;
        private const byte FormRaw = 0;
        private const byte FormUtf16 = 1;
        private const int StringHeader = 2 + 1 + 4;

        #endregion


        #region Constructors-and-Factories

        #endregion


        #region Public-Methods

        /// <summary>
        /// Encodes a value.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>The encoded bytes.</returns>
        /// <exception cref="NotSupportedException">Thrown for a value type the codec does not know.</exception>
        public static byte[] Encode(RedisValue value)
        {
            // A string value, the common and possibly large case, is written straight into an array of its size.
            if (value is StringValue stringValue)
            {
                byte[] data = stringValue.Data;
                byte[] encoded = GC.AllocateUninitializedArray<byte>(StringHeader + data.Length);
                encoded[0] = FormatVersion;
                encoded[1] = (byte)RedisValueType.String;
                encoded[2] = FormRaw;
                BitConverter.TryWriteBytes(encoded.AsSpan(3, 4), data.Length);
                if (!BitConverter.IsLittleEndian) encoded.AsSpan(3, 4).Reverse();
                data.AsSpan().CopyTo(encoded.AsSpan(StringHeader));
                return encoded;
            }

            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(FormatVersion);
                w.Write((byte)value.Type);
                switch (value)
                {
                    case ListValue l:
                        w.Write(l.Elements.Count);
                        foreach (byte[] element in l.Elements) WriteBytes(w, element);
                        break;
                    case SetValue set:
                        w.Write(set.Members.Count);
                        foreach (byte[] member in set.Members) WriteBytes(w, member);
                        break;
                    case HashValue h:
                        List<KeyValuePair<string, byte[]>> fields = new List<KeyValuePair<string, byte[]>>(h.Fields);
                        w.Write(fields.Count);
                        foreach (KeyValuePair<string, byte[]> field in fields)
                        {
                            WriteName(w, field.Key);
                            WriteBytes(w, field.Value);
                        }
                        break;
                    case SortedSetValue z:
                        w.Write(z.Members.Count);
                        foreach (KeyValuePair<byte[], double> member in z.Members)
                        {
                            WriteBytes(w, member.Key);
                            w.Write(member.Value);
                        }
                        break;
                    case StreamValue x:
                        w.Write(x.LastId);
                        w.Write(x.Entries.Count);
                        foreach (StreamEntry entry in x.Entries)
                        {
                            WriteName(w, entry.Id);
                            w.Write(entry.Fields.Count);
                            foreach (KeyValuePair<string, byte[]> field in entry.Fields)
                            {
                                WriteName(w, field.Key);
                                WriteBytes(w, field.Value);
                            }
                        }
                        break;
                    case JsonValue j:
                        WriteBytes(w, j.Data);
                        break;
                    default:
                        throw new NotSupportedException("Cannot encode a value of type " + value.GetType().Name + ".");
                }

                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Decodes a value, including values written by earlier versions (see the class remarks).
        /// </summary>
        /// <param name="data">The encoded bytes.</param>
        /// <param name="expiresAt">The expiration to set, or null.</param>
        /// <returns>The value.</returns>
        /// <exception cref="InvalidDataException">Thrown for data in an unknown format.</exception>
        public static RedisValue Decode(byte[] data, DateTime? expiresAt)
        {
            using (MemoryStream ms = new MemoryStream(data, false))
            using (BinaryReader r = new BinaryReader(ms))
            {
                byte version = r.ReadByte();
                if (version != FormatVersion) throw new InvalidDataException("Unknown value format version " + version + ".");
                RedisValueType type = (RedisValueType)r.ReadByte();
                RedisValue value;
                switch (type)
                {
                    case RedisValueType.String:
                        value = new StringValue(ReadBytes(r));
                        break;
                    case RedisValueType.List:
                        ListValue list = new ListValue();
                        int listCount = r.ReadInt32();
                        for (int i = 0; i < listCount; i++) list.Elements.Add(ReadBytes(r));
                        value = list;
                        break;
                    case RedisValueType.Set:
                        SetValue set = new SetValue();
                        int setCount = r.ReadInt32();
                        for (int i = 0; i < setCount; i++) set.Members.Add(ReadBytes(r));
                        value = set;
                        break;
                    case RedisValueType.Hash:
                        HashValue hash = new HashValue();
                        int hashCount = r.ReadInt32();
                        for (int i = 0; i < hashCount; i++)
                        {
                            string field = ReadName(r);
                            hash.Fields[field] = ReadBytes(r);
                        }
                        value = hash;
                        break;
                    case RedisValueType.SortedSet:
                        SortedSetValue zset = new SortedSetValue();
                        int zsetCount = r.ReadInt32();
                        for (int i = 0; i < zsetCount; i++)
                        {
                            byte[] member = ReadBytes(r);
                            zset.Members[member] = r.ReadDouble();
                        }
                        value = zset;
                        break;
                    case RedisValueType.Stream:
                        StreamValue stream = new StreamValue();
                        stream.LastId = r.ReadInt64();
                        int entryCount = r.ReadInt32();
                        for (int i = 0; i < entryCount; i++)
                        {
                            StreamEntry entry = new StreamEntry { Id = ReadName(r) };
                            int fieldCount = r.ReadInt32();
                            for (int f = 0; f < fieldCount; f++)
                            {
                                string field = ReadName(r);
                                entry.Fields[field] = ReadBytes(r);
                            }
                            stream.Entries.Add(entry);
                        }
                        value = stream;
                        break;
                    case RedisValueType.Json:
                        value = new JsonValue(ReadBytes(r));
                        break;
                    default:
                        throw new InvalidDataException("Unknown value type " + (int)type + ".");
                }

                value.ExpiresAt = expiresAt;
                return value;
            }
        }

        #endregion


        #region Private-Methods

        private static void WriteBytes(BinaryWriter w, byte[]? value)
        {
            value = value ?? Array.Empty<byte>();
            w.Write(FormRaw);
            w.Write(value.Length);
            w.Write(value);
        }

        private static void WriteName(BinaryWriter w, string? name)
        {
            // Names are strings of one character per byte (Latin-1): their bytes are those characters.
            WriteBytes(w, Encoding.Latin1.GetBytes(name ?? ""));
        }

        private static byte[] ReadBytes(BinaryReader r)
        {
            byte form = r.ReadByte();
            int length = r.ReadInt32();
            if (length < 0) throw new InvalidDataException("Negative length.");
            byte[] bytes = r.ReadBytes(length);
            if (bytes.Length != length) throw new InvalidDataException("Truncated value.");
            if (form == FormRaw) return bytes;

            // v0.5.0 and earlier: text with a character above U+00FF, stored as UTF-16; it becomes its UTF-8 bytes.
            if (form == FormUtf16) return Encoding.UTF8.GetBytes(Encoding.Unicode.GetString(bytes));
            throw new InvalidDataException("Unknown string form " + form + ".");
        }

        private static string ReadName(BinaryReader r)
        {
            return Encoding.Latin1.GetString(ReadBytes(r));
        }

        #endregion

    }
}
