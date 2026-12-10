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
    public static class RedisValueCodec
    {

        #region Private-Members

        private const byte FormatVersion = 1;
        private const byte StringLatin1 = 0;
        private const byte StringUtf16 = 1;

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
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(FormatVersion);
                w.Write((byte)value.Type);
                switch (value)
                {
                    case StringValue s:
                        WriteString(w, s.Data);
                        break;
                    case ListValue l:
                        w.Write(l.Elements.Count);
                        foreach (string element in l.Elements) WriteString(w, element);
                        break;
                    case SetValue set:
                        w.Write(set.Members.Count);
                        foreach (string member in set.Members) WriteString(w, member);
                        break;
                    case HashValue h:
                        List<KeyValuePair<string, string>> fields = new List<KeyValuePair<string, string>>(h.Fields);
                        w.Write(fields.Count);
                        foreach (KeyValuePair<string, string> field in fields)
                        {
                            WriteString(w, field.Key);
                            WriteString(w, field.Value);
                        }
                        break;
                    case SortedSetValue z:
                        w.Write(z.Members.Count);
                        foreach (KeyValuePair<string, double> member in z.Members)
                        {
                            WriteString(w, member.Key);
                            w.Write(member.Value);
                        }
                        break;
                    case StreamValue x:
                        w.Write(x.LastId);
                        w.Write(x.Entries.Count);
                        foreach (StreamEntry entry in x.Entries)
                        {
                            WriteString(w, entry.Id);
                            w.Write(entry.Fields.Count);
                            foreach (KeyValuePair<string, string> field in entry.Fields)
                            {
                                WriteString(w, field.Key);
                                WriteString(w, field.Value);
                            }
                        }
                        break;
                    case JsonValue j:
                        WriteString(w, j.Data);
                        break;
                    default:
                        throw new NotSupportedException("Cannot encode a value of type " + value.GetType().Name + ".");
                }

                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Decodes a value.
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
                        value = new StringValue(ReadString(r));
                        break;
                    case RedisValueType.List:
                        ListValue list = new ListValue();
                        int listCount = r.ReadInt32();
                        for (int i = 0; i < listCount; i++) list.Elements.Add(ReadString(r));
                        value = list;
                        break;
                    case RedisValueType.Set:
                        SetValue set = new SetValue();
                        int setCount = r.ReadInt32();
                        for (int i = 0; i < setCount; i++) set.Members.Add(ReadString(r));
                        value = set;
                        break;
                    case RedisValueType.Hash:
                        HashValue hash = new HashValue();
                        int hashCount = r.ReadInt32();
                        for (int i = 0; i < hashCount; i++)
                        {
                            string field = ReadString(r);
                            hash.Fields[field] = ReadString(r);
                        }
                        value = hash;
                        break;
                    case RedisValueType.SortedSet:
                        SortedSetValue zset = new SortedSetValue();
                        int zsetCount = r.ReadInt32();
                        for (int i = 0; i < zsetCount; i++)
                        {
                            string member = ReadString(r);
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
                            StreamEntry entry = new StreamEntry { Id = ReadString(r) };
                            int fieldCount = r.ReadInt32();
                            for (int f = 0; f < fieldCount; f++)
                            {
                                string field = ReadString(r);
                                entry.Fields[field] = ReadString(r);
                            }
                            stream.Entries.Add(entry);
                        }
                        value = stream;
                        break;
                    case RedisValueType.Json:
                        value = new JsonValue(ReadString(r));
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

        private static void WriteString(BinaryWriter w, string? value)
        {
            value = value ?? "";

            // Values are strings whose chars are bytes (Latin-1): store them as one byte each. Anything else (text a
            // handler produced) is stored as UTF-16 so it still round-trips exactly.
            bool latin1 = true;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] > 'ÿ')
                {
                    latin1 = false;
                    break;
                }
            }

            byte[] bytes = latin1 ? Encoding.Latin1.GetBytes(value) : Encoding.Unicode.GetBytes(value);
            w.Write(latin1 ? StringLatin1 : StringUtf16);
            w.Write(bytes.Length);
            w.Write(bytes);
        }

        private static string ReadString(BinaryReader r)
        {
            byte form = r.ReadByte();
            int length = r.ReadInt32();
            byte[] bytes = r.ReadBytes(length);
            if (bytes.Length != length) throw new InvalidDataException("Truncated value.");
            if (form == StringLatin1) return Encoding.Latin1.GetString(bytes);
            if (form == StringUtf16) return Encoding.Unicode.GetString(bytes);
            throw new InvalidDataException("Unknown string form " + form + ".");
        }

        #endregion

    }
}
