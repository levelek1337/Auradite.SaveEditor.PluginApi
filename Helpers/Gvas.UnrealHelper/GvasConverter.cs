using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Gvas.UnrealHelper
{
    public static class GvasConverter
    {
        public static int FindGvasOffset(byte[] data)
        {
            if (data == null || data.Length < 20) return -1;
            int limit = Math.Min(data.Length - 20, 256);
            for (int i = 0; i <= limit; i++)
            {
                if (data[i] == 0x47 && data[i + 1] == 0x56 && data[i + 2] == 0x41 && data[i + 3] == 0x53)
                    return i;
            }
            return -1;
        }

        public static bool IsGvas(byte[] data)
        {
            return FindGvasOffset(data) >= 0;
        }

        public static string ToJson(byte[] gvasBytes, Formatting formatting = Formatting.Indented)
        {
            int gvasOffset = FindGvasOffset(gvasBytes);
            if (gvasOffset < 0)
                throw new InvalidDataException("Data does not contain a valid GVAS header.");

            byte[] prefixBytes = null;
            if (gvasOffset > 0)
            {
                prefixBytes = new byte[gvasOffset];
                Buffer.BlockCopy(gvasBytes, 0, prefixBytes, 0, gvasOffset);
            }

            using (var ms = new MemoryStream(gvasBytes, gvasOffset, gvasBytes.Length - gvasOffset))
            using (var r = new BinaryReader(ms, Encoding.UTF8))
            {
                int saveGameVersion, packageVersion;
                string engineVersionStr, saveClass;
                long headerEnd = ParseHeader(r, out saveGameVersion, out packageVersion, out engineVersionStr, out saveClass);

                byte[] headerBytes = new byte[headerEnd];
                Buffer.BlockCopy(gvasBytes, gvasOffset, headerBytes, 0, (int)headerEnd);

                JObject props = ReadPropertiesSafe(r, ms.Length, out bool terminatedWithNone);

                byte[] trailing = null;
                if (ms.Position < ms.Length)
                    trailing = r.ReadBytes((int)(ms.Length - ms.Position));

                var root = new JObject
                {
                    ["_gvas"] = new JObject
                    {
                        ["saveGameVersion"] = saveGameVersion,
                        ["packageVersion"] = packageVersion,
                        ["engineVersion"] = engineVersionStr,
                        ["saveGameClass"] = saveClass,
                        ["terminatedWithNone"] = terminatedWithNone,
                        ["prefixBase64"] = prefixBytes != null ? Convert.ToBase64String(prefixBytes) : "",
                        ["headerBase64"] = Convert.ToBase64String(headerBytes),
                        ["trailingBase64"] = trailing != null ? Convert.ToBase64String(trailing) : ""
                    },
                    ["properties"] = props
                };

                return root.ToString(formatting);
            }
        }

        private static long ParseHeader(BinaryReader r, out int saveGameVersion, out int packageVersion, out string engineVersionStr, out string saveClass)
        {
            long start = r.BaseStream.Position;
            r.ReadBytes(4); // GVAS
            saveGameVersion = r.ReadInt32();
            packageVersion = r.ReadInt32();

            // Try standard layout first (UE5 has extra 4-byte PackageFileUE5Version when saveGameVersion >= 3)
            bool[] tryUe5Extra = saveGameVersion >= 3 ? new[] { true, false } : new[] { false, true };
            Exception lastErr = null;

            foreach (bool hasUe5Extra in tryUe5Extra)
            {
                try
                {
                    r.BaseStream.Position = start + 12;
                    if (hasUe5Extra)
                        r.ReadInt32(); // PackageFileUE5Version

                    ushort major = r.ReadUInt16();
                    ushort minor = r.ReadUInt16();
                    ushort patch = r.ReadUInt16();
                    uint changelist = r.ReadUInt32();
                    string branch = ReadFString(r);

                    if (saveGameVersion >= 2)
                    {
                        int customVerFmt = r.ReadInt32();
                        int customVerCount = r.ReadInt32();
                        if (customVerCount < 0 || customVerCount > 10000)
                            throw new InvalidDataException($"Invalid customVersionCount {customVerCount}.");

                        for (int i = 0; i < customVerCount; i++)
                        {
                            if (customVerFmt == 1)
                            {
                                r.ReadBytes(16);
                                r.ReadInt32();
                                ReadFString(r);
                            }
                            else if (customVerFmt == 2)
                            {
                                r.ReadInt32();
                                r.ReadInt32();
                            }
                            else
                            {
                                r.ReadBytes(16);
                                r.ReadInt32();
                            }
                        }
                    }

                    saveClass = ReadFString(r);
                    engineVersionStr = $"{major}.{minor}.{patch}-{changelist} ({branch})";
                    return r.BaseStream.Position;
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                }
            }

            throw new InvalidDataException($"GVAS header parse failed (ver={saveGameVersion}, pkg={packageVersion}): {lastErr?.Message}");
        }

        public static byte[] FromJson(string json)
        {
            JObject root = JObject.Parse(json);
            JObject meta = root["_gvas"] as JObject;
            JObject props = root["properties"] as JObject;
            if (meta == null || props == null)
                throw new InvalidDataException("JSON does not contain '_gvas' metadata and 'properties'.");

            string prefixB64 = meta["prefixBase64"]?.ToString();
            byte[] prefix = string.IsNullOrEmpty(prefixB64) ? null : Convert.FromBase64String(prefixB64);
            byte[] headerBytes = Convert.FromBase64String(meta["headerBase64"]?.ToString() ?? "");
            string trailingB64 = meta["trailingBase64"]?.ToString();
            byte[] trailing = string.IsNullOrEmpty(trailingB64) ? null : Convert.FromBase64String(trailingB64);
            bool writeNone = meta["terminatedWithNone"]?.Value<bool>() ?? true;

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                if (prefix != null && prefix.Length > 0)
                    w.Write(prefix);
                w.Write(headerBytes);
                WriteProperties(w, props, writeNone);
                if (trailing != null && trailing.Length > 0)
                    w.Write(trailing);
                w.Flush();
                return ms.ToArray();
            }
        }

        #region Binary Readers

        private static JObject ReadPropertiesSafe(BinaryReader r, long streamEnd, out bool terminatedWithNone)
        {
            terminatedWithNone = false;
            var obj = new JObject();
            while (r.BaseStream.Position + 4 <= streamEnd)
            {
                long propStart = r.BaseStream.Position;
                try
                {
                    string name = ReadFString(r);
                    if (name == "None")
                    {
                        terminatedWithNone = true;
                        break;
                    }
                    if (string.IsNullOrEmpty(name))
                    {
                        r.BaseStream.Position = propStart;
                        break;
                    }

                    string type = ReadFString(r);
                    if (r.BaseStream.Position + 8 > streamEnd)
                        throw new EndOfStreamException();

                    int size = r.ReadInt32();
                    int arrayIndex = r.ReadInt32();
                    if (size < 0 || size > streamEnd - r.BaseStream.Position)
                        throw new InvalidDataException($"Invalid property size {size} for '{name}' ({type}).");

                    JObject propObj = ReadTypedProperty(r, type, size, arrayIndex, streamEnd);
                    string key = arrayIndex == 0 && obj[name] == null ? name : $"{name}[{arrayIndex}]";
                    if (obj[key] != null)
                        key = $"{name}@{propStart:X}";
                    obj[key] = propObj;
                }
                catch
                {
                    // Rewind to the start of the unparsed property so trailingBase64 preserves it bit-for-bit
                    r.BaseStream.Position = propStart;
                    break;
                }
            }
            return obj;
        }

        private static JObject ReadPropertiesStrict(BinaryReader r, long streamEnd)
        {
            var obj = new JObject();
            while (r.BaseStream.Position + 4 <= streamEnd)
            {
                string name = ReadFString(r);
                if (name == "None")
                    break;
                if (string.IsNullOrEmpty(name))
                    throw new InvalidDataException("Empty property name.");

                string type = ReadFString(r);
                int size = r.ReadInt32();
                int arrayIndex = r.ReadInt32();
                if (size < 0 || size > streamEnd - r.BaseStream.Position)
                    throw new InvalidDataException($"Invalid nested property size {size}.");

                JObject propObj = ReadTypedProperty(r, type, size, arrayIndex, streamEnd);
                string key = arrayIndex == 0 && obj[name] == null ? name : $"{name}[{arrayIndex}]";
                obj[key] = propObj;
            }
            return obj;
        }

        private static byte ReadGuidFlag(BinaryReader r, out byte[] propGuid)
        {
            propGuid = null;
            byte flag = r.ReadByte();
            if (flag != 0)
                propGuid = r.ReadBytes(16);
            return flag;
        }

        private static JObject ReadTypedProperty(BinaryReader r, string type, int size, int arrayIndex, long streamEnd)
        {
            var entry = new JObject { ["type"] = type };
            if (arrayIndex != 0)
                entry["arrayIndex"] = arrayIndex;

            byte[] propGuid;
            byte guidFlag;

            switch (type)
            {
                case "BoolProperty":
                {
                    bool val = r.ReadByte() != 0;
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    entry["value"] = val;
                    return entry;
                }
                case "IntProperty":
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    long pStart = r.BaseStream.Position;
                    entry["value"] = r.ReadInt32();
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "UInt32Property":
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    long pStart = r.BaseStream.Position;
                    entry["value"] = r.ReadUInt32();
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "Int64Property":
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    long pStart = r.BaseStream.Position;
                    entry["value"] = r.ReadInt64();
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "UInt64Property":
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    long pStart = r.BaseStream.Position;
                    entry["value"] = r.ReadUInt64();
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "Int16Property":
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    long pStart = r.BaseStream.Position;
                    entry["value"] = r.ReadInt16();
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "UInt16Property":
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    long pStart = r.BaseStream.Position;
                    entry["value"] = r.ReadUInt16();
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "Int8Property":
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    long pStart = r.BaseStream.Position;
                    entry["value"] = r.ReadSByte();
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "FloatProperty":
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    long pStart = r.BaseStream.Position;
                    entry["value"] = r.ReadSingle();
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "DoubleProperty":
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    long pStart = r.BaseStream.Position;
                    entry["value"] = r.ReadDouble();
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "StrProperty":
                case "NameProperty":
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    long pStart = r.BaseStream.Position;
                    try
                    {
                        entry["value"] = ReadFString(r);
                        if (r.BaseStream.Position == pStart + size)
                            return entry;
                    }
                    catch { }
                    r.BaseStream.Position = pStart;
                    entry.Remove("value");
                    entry["rawBase64"] = Convert.ToBase64String(r.ReadBytes(size));
                    return entry;
                }
                case "ByteProperty":
                {
                    string enumType = ReadFString(r);
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    entry["enumType"] = enumType;
                    long pStart = r.BaseStream.Position;
                    if (enumType == "None" && size == 1)
                        entry["value"] = r.ReadByte();
                    else
                        entry["value"] = ReadFString(r);
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "EnumProperty":
                {
                    string enumType = ReadFString(r);
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    entry["enumType"] = enumType;
                    long pStart = r.BaseStream.Position;
                    entry["value"] = ReadFString(r);
                    r.BaseStream.Position = pStart + size;
                    return entry;
                }
                case "StructProperty":
                {
                    string structType = ReadFString(r);
                    byte[] guid = r.ReadBytes(16);
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    entry["structType"] = structType;
                    entry["guidBase64"] = Convert.ToBase64String(guid);

                    long startPos = r.BaseStream.Position;
                    long endPos = Math.Min(streamEnd, startPos + size);
                    try
                    {
                        if (structType == "Vector" || structType == "Rotator")
                        {
                            if (size == 12)
                            {
                                entry["value"] = new JObject { ["x"] = r.ReadSingle(), ["y"] = r.ReadSingle(), ["z"] = r.ReadSingle() };
                                return entry;
                            }
                            if (size == 24)
                            {
                                entry["value"] = new JObject { ["x"] = r.ReadDouble(), ["y"] = r.ReadDouble(), ["z"] = r.ReadDouble() };
                                return entry;
                            }
                        }
                        else if (structType == "Guid" && size == 16)
                        {
                            entry["value"] = new Guid(r.ReadBytes(16)).ToString();
                            return entry;
                        }
                        else
                        {
                            JObject nested = ReadPropertiesStrict(r, endPos);
                            if (r.BaseStream.Position == endPos)
                            {
                                entry["value"] = nested;
                                return entry;
                            }
                        }
                    }
                    catch { }

                    r.BaseStream.Position = startPos;
                    entry["rawBase64"] = Convert.ToBase64String(r.ReadBytes((int)(endPos - startPos)));
                    return entry;
                }
                case "ArrayProperty":
                {
                    string innerType = ReadFString(r);
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    entry["innerType"] = innerType;
                    long startPos = r.BaseStream.Position;
                    long endPos = Math.Min(streamEnd, startPos + size);
                    try
                    {
                        int count = r.ReadInt32();
                        if (count < 0 || count > 1000000) throw new InvalidDataException();
                        var arr = new JArray();

                        if (innerType == "IntProperty")
                            for (int i = 0; i < count; i++) arr.Add(r.ReadInt32());
                        else if (innerType == "UInt32Property")
                            for (int i = 0; i < count; i++) arr.Add(r.ReadUInt32());
                        else if (innerType == "Int64Property")
                            for (int i = 0; i < count; i++) arr.Add(r.ReadInt64());
                        else if (innerType == "FloatProperty")
                            for (int i = 0; i < count; i++) arr.Add(r.ReadSingle());
                        else if (innerType == "DoubleProperty")
                            for (int i = 0; i < count; i++) arr.Add(r.ReadDouble());
                        else if (innerType == "BoolProperty")
                            for (int i = 0; i < count; i++) arr.Add(r.ReadByte() != 0);
                        else if (innerType == "ByteProperty")
                            for (int i = 0; i < count; i++) arr.Add(r.ReadByte());
                        else if (innerType == "StrProperty" || innerType == "NameProperty" || innerType == "EnumProperty")
                            for (int i = 0; i < count; i++) arr.Add(ReadFString(r));
                        else if (innerType == "StructProperty" && count > 0)
                        {
                            string innerName = ReadFString(r);
                            string innerPropType = ReadFString(r);
                            int innerSize = r.ReadInt32();
                            int innerArrayIdx = r.ReadInt32();
                            string structType = ReadFString(r);
                            byte[] guid = r.ReadBytes(16);
                            ReadGuidFlag(r, out _);

                            entry["structHeader"] = new JObject
                            {
                                ["innerName"] = innerName,
                                ["innerPropType"] = innerPropType,
                                ["innerArrayIndex"] = innerArrayIdx,
                                ["structType"] = structType,
                                ["guidBase64"] = Convert.ToBase64String(guid)
                            };

                            for (int i = 0; i < count; i++)
                                arr.Add(ReadPropertiesStrict(r, endPos));
                        }
                        else if (count == 0)
                        {
                            // empty array
                        }
                        else
                        {
                            throw new NotSupportedException();
                        }

                        if (r.BaseStream.Position == endPos)
                        {
                            entry["value"] = arr;
                            return entry;
                        }
                    }
                    catch { }

                    r.BaseStream.Position = startPos;
                    entry["rawBase64"] = Convert.ToBase64String(r.ReadBytes((int)(endPos - startPos)));
                    return entry;
                }
                case "SetProperty":
                {
                    string elemType = ReadFString(r);
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    int toRead = (int)Math.Min(size, streamEnd - r.BaseStream.Position);
                    entry["elementType"] = elemType;
                    entry["rawBase64"] = Convert.ToBase64String(r.ReadBytes(toRead));
                    return entry;
                }
                case "MapProperty":
                {
                    string keyType = ReadFString(r);
                    string valType = ReadFString(r);
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    int toRead = (int)Math.Min(size, streamEnd - r.BaseStream.Position);
                    entry["keyType"] = keyType;
                    entry["valueType"] = valType;
                    entry["rawBase64"] = Convert.ToBase64String(r.ReadBytes(toRead));
                    return entry;
                }
                default:
                {
                    guidFlag = ReadGuidFlag(r, out propGuid);
                    StoreGuidMeta(entry, guidFlag, propGuid);
                    int toRead = (int)Math.Min(size, streamEnd - r.BaseStream.Position);
                    entry["rawBase64"] = Convert.ToBase64String(r.ReadBytes(toRead));
                    return entry;
                }
            }
        }

        private static void StoreGuidMeta(JObject entry, byte flag, byte[] propGuid)
        {
            if (flag != 0)
            {
                entry["guidFlag"] = flag;
                if (propGuid != null)
                    entry["propGuidBase64"] = Convert.ToBase64String(propGuid);
            }
        }

        private static string ReadFString(BinaryReader r)
        {
            if (r.BaseStream.Position + 4 > r.BaseStream.Length)
                throw new EndOfStreamException("Unexpected end of stream reading FString length.");

            int len = r.ReadInt32();
            if (len == 0) return string.Empty;
            if (len < -131072 || len > 131072)
                throw new InvalidDataException($"Invalid FString length {len} at 0x{r.BaseStream.Position - 4:X}.");

            if (len < 0)
            {
                int byteCount = (-len) * 2;
                if (r.BaseStream.Position + byteCount > r.BaseStream.Length)
                    throw new EndOfStreamException($"Unexpected end of stream reading UTF-16 FString ({byteCount} bytes).");
                byte[] bytes = r.ReadBytes(byteCount);
                return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
            }
            else
            {
                if (r.BaseStream.Position + len > r.BaseStream.Length)
                    throw new EndOfStreamException($"Unexpected end of stream reading UTF-8 FString ({len} bytes).");
                byte[] bytes = r.ReadBytes(len);
                return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
            }
        }

        #endregion

        #region Binary Writers

        private static void WriteProperties(BinaryWriter w, JObject props, bool writeNone = true)
        {
            foreach (var kv in props)
            {
                string propName = kv.Key;
                int bracket = propName.IndexOf('[');
                if (bracket > 0) propName = propName.Substring(0, bracket);
                int atIdx = propName.IndexOf('@');
                if (atIdx > 0) propName = propName.Substring(0, atIdx);

                WriteFString(w, propName);
                WriteTypedProperty(w, (JObject)kv.Value);
            }
            if (writeNone)
                WriteFString(w, "None");
        }

        private static void WriteGuidFlag(BinaryWriter w, JObject entry)
        {
            byte flag = entry["guidFlag"]?.Value<byte>() ?? (byte)0;
            w.Write(flag);
            if (flag != 0)
            {
                byte[] g = Convert.FromBase64String(entry["propGuidBase64"]?.ToString() ?? "");
                w.Write(g);
            }
        }

        private static void WriteTypedProperty(BinaryWriter w, JObject entry)
        {
            string type = entry["type"]?.ToString();
            int arrayIndex = entry["arrayIndex"]?.Value<int>() ?? 0;
            WriteFString(w, type);

            if (entry["rawBase64"] != null && type != "StructProperty" && type != "ArrayProperty" && type != "SetProperty" && type != "MapProperty")
            {
                byte[] raw = Convert.FromBase64String(entry["rawBase64"].ToString());
                w.Write(raw.Length);
                w.Write(arrayIndex);
                WriteGuidFlag(w, entry);
                w.Write(raw);
                return;
            }

            switch (type)
            {
                case "BoolProperty":
                    w.Write(0);
                    w.Write(arrayIndex);
                    w.Write((byte)(entry["value"].Value<bool>() ? 1 : 0));
                    WriteGuidFlag(w, entry);
                    break;
                case "IntProperty":
                    w.Write(4); w.Write(arrayIndex); WriteGuidFlag(w, entry); w.Write(entry["value"].Value<int>()); break;
                case "UInt32Property":
                    w.Write(4); w.Write(arrayIndex); WriteGuidFlag(w, entry); w.Write(entry["value"].Value<uint>()); break;
                case "Int64Property":
                    w.Write(8); w.Write(arrayIndex); WriteGuidFlag(w, entry); w.Write(entry["value"].Value<long>()); break;
                case "UInt64Property":
                    w.Write(8); w.Write(arrayIndex); WriteGuidFlag(w, entry); w.Write(entry["value"].Value<ulong>()); break;
                case "Int16Property":
                    w.Write(2); w.Write(arrayIndex); WriteGuidFlag(w, entry); w.Write(entry["value"].Value<short>()); break;
                case "UInt16Property":
                    w.Write(2); w.Write(arrayIndex); WriteGuidFlag(w, entry); w.Write(entry["value"].Value<ushort>()); break;
                case "Int8Property":
                    w.Write(1); w.Write(arrayIndex); WriteGuidFlag(w, entry); w.Write(entry["value"].Value<sbyte>()); break;
                case "FloatProperty":
                    w.Write(4); w.Write(arrayIndex); WriteGuidFlag(w, entry); w.Write(entry["value"].Value<float>()); break;
                case "DoubleProperty":
                    w.Write(8); w.Write(arrayIndex); WriteGuidFlag(w, entry); w.Write(entry["value"].Value<double>()); break;
                case "StrProperty":
                case "NameProperty":
                {
                    byte[] payload = BuildFStringBytes(entry["value"]?.ToString() ?? "");
                    w.Write(payload.Length);
                    w.Write(arrayIndex);
                    WriteGuidFlag(w, entry);
                    w.Write(payload);
                    break;
                }
                case "ByteProperty":
                {
                    string enumType = entry["enumType"]?.ToString() ?? "None";
                    byte[] payload = enumType == "None"
                        ? new[] { entry["value"].Value<byte>() }
                        : BuildFStringBytes(entry["value"]?.ToString() ?? "");
                    w.Write(payload.Length);
                    w.Write(arrayIndex);
                    WriteFString(w, enumType);
                    WriteGuidFlag(w, entry);
                    w.Write(payload);
                    break;
                }
                case "EnumProperty":
                {
                    string enumType = entry["enumType"]?.ToString() ?? "";
                    byte[] payload = BuildFStringBytes(entry["value"]?.ToString() ?? "");
                    w.Write(payload.Length);
                    w.Write(arrayIndex);
                    WriteFString(w, enumType);
                    WriteGuidFlag(w, entry);
                    w.Write(payload);
                    break;
                }
                case "SetProperty":
                {
                    byte[] raw = Convert.FromBase64String(entry["rawBase64"]?.ToString() ?? "");
                    w.Write(raw.Length);
                    w.Write(arrayIndex);
                    WriteFString(w, entry["elementType"]?.ToString() ?? "");
                    WriteGuidFlag(w, entry);
                    w.Write(raw);
                    break;
                }
                case "MapProperty":
                {
                    byte[] raw = Convert.FromBase64String(entry["rawBase64"]?.ToString() ?? "");
                    w.Write(raw.Length);
                    w.Write(arrayIndex);
                    WriteFString(w, entry["keyType"]?.ToString() ?? "");
                    WriteFString(w, entry["valueType"]?.ToString() ?? "");
                    WriteGuidFlag(w, entry);
                    w.Write(raw);
                    break;
                }
                case "StructProperty":
                {
                    string structType = entry["structType"]?.ToString() ?? "";
                    byte[] guid = Convert.FromBase64String(entry["guidBase64"]?.ToString() ?? "");
                    byte[] payload;
                    if (entry["rawBase64"] != null)
                    {
                        payload = Convert.FromBase64String(entry["rawBase64"].ToString());
                    }
                    else
                    {
                        using (var pms = new MemoryStream())
                        using (var pw = new BinaryWriter(pms, Encoding.UTF8))
                        {
                            if ((structType == "Vector" || structType == "Rotator") && entry["value"] is JObject vec)
                            {
                                pw.Write(vec["x"].Value<float>());
                                pw.Write(vec["y"].Value<float>());
                                pw.Write(vec["z"].Value<float>());
                            }
                            else if (structType == "Guid")
                            {
                                pw.Write(new Guid(entry["value"].ToString()).ToByteArray());
                            }
                            else
                            {
                                WriteProperties(pw, (JObject)entry["value"], true);
                            }
                            pw.Flush();
                            payload = pms.ToArray();
                        }
                    }
                    w.Write(payload.Length);
                    w.Write(arrayIndex);
                    WriteFString(w, structType);
                    w.Write(guid);
                    WriteGuidFlag(w, entry);
                    w.Write(payload);
                    break;
                }
                case "ArrayProperty":
                {
                    string innerType = entry["innerType"]?.ToString() ?? "";
                    byte[] payload;
                    if (entry["rawBase64"] != null)
                    {
                        payload = Convert.FromBase64String(entry["rawBase64"].ToString());
                    }
                    else
                    {
                        var arr = (JArray)entry["value"];
                        using (var pms = new MemoryStream())
                        using (var pw = new BinaryWriter(pms, Encoding.UTF8))
                        {
                            pw.Write(arr.Count);
                            if (innerType == "IntProperty") foreach (var item in arr) pw.Write(item.Value<int>());
                            else if (innerType == "UInt32Property") foreach (var item in arr) pw.Write(item.Value<uint>());
                            else if (innerType == "Int64Property") foreach (var item in arr) pw.Write(item.Value<long>());
                            else if (innerType == "FloatProperty") foreach (var item in arr) pw.Write(item.Value<float>());
                            else if (innerType == "DoubleProperty") foreach (var item in arr) pw.Write(item.Value<double>());
                            else if (innerType == "BoolProperty") foreach (var item in arr) pw.Write((byte)(item.Value<bool>() ? 1 : 0));
                            else if (innerType == "ByteProperty") foreach (var item in arr) pw.Write(item.Value<byte>());
                            else if (innerType == "StrProperty" || innerType == "NameProperty" || innerType == "EnumProperty")
                                foreach (var item in arr) WriteFString(pw, item.ToString());
                            else if (innerType == "StructProperty" && arr.Count > 0)
                            {
                                var sh = (JObject)entry["structHeader"];
                                byte[] elemsBytes;
                                using (var ems = new MemoryStream())
                                using (var ew = new BinaryWriter(ems, Encoding.UTF8))
                                {
                                    foreach (var item in arr)
                                        WriteProperties(ew, (JObject)item, true);
                                    ew.Flush();
                                    elemsBytes = ems.ToArray();
                                }

                                WriteFString(pw, sh["innerName"]?.ToString() ?? "");
                                WriteFString(pw, sh["innerPropType"]?.ToString() ?? "StructProperty");
                                pw.Write(elemsBytes.Length);
                                pw.Write(sh["innerArrayIndex"]?.Value<int>() ?? 0);
                                WriteFString(pw, sh["structType"]?.ToString() ?? "");
                                pw.Write(Convert.FromBase64String(sh["guidBase64"]?.ToString() ?? ""));
                                pw.Write((byte)0);
                                pw.Write(elemsBytes);
                            }
                            pw.Flush();
                            payload = pms.ToArray();
                        }
                    }
                    w.Write(payload.Length);
                    w.Write(arrayIndex);
                    WriteFString(w, innerType);
                    WriteGuidFlag(w, entry);
                    w.Write(payload);
                    break;
                }
            }
        }

        private static byte[] BuildFStringBytes(string value)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteFString(w, value);
                w.Flush();
                return ms.ToArray();
            }
        }

        private static void WriteFString(BinaryWriter w, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                w.Write(0);
                return;
            }

            bool isAscii = true;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] > 0x7F) { isAscii = false; break; }
            }

            if (isAscii)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(value + "\0");
                w.Write(bytes.Length);
                w.Write(bytes);
            }
            else
            {
                byte[] bytes = Encoding.Unicode.GetBytes(value + "\0");
                w.Write(-(bytes.Length / 2));
                w.Write(bytes);
            }
        }

        #endregion
    }
}
