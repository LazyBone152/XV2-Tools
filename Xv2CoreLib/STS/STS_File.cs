using System;
using System.Collections.Generic;
using System.IO;
using YAXLib;

namespace Xv2CoreLib.STS
{
    /// <summary>
    /// Reader/writer for the STS files (for example data/system/shenron_thunder_setting.sts).
    /// The file is a small section table followed by six fixed-layout sections.
    /// The six sections are two waves, each with its own groups, entries and
    /// positions: wave 0 = sections 1-3, wave 1 = sections 4-6.
    /// </summary>
    [YAXSerializeAs("STS")]
    public class STS_File
    {
        public const uint STS_SIGNATURE = 0x53545323; // "#STS"
        public const int HEADER_SIZE = 0x38;
        public const int SECTION_COUNT = 6;
        public const int WAVE_COUNT = 2;
        public const ushort STS_VERSION = 0xFFFE;

        // Record sizes of the six sections, in file order.
        private static readonly int[] SectionRecordSizes = { 0x28, 8, 16, 0x28, 8, 16 };

        [YAXAttributeForClass]
        [YAXSerializeAs("Version")]
        public uint Version { get; set; } = STS_VERSION;

        /// <summary>
        /// The two waves. Wave 0 is written to sections 1-3 and wave 1 to sections 4-6.
        /// </summary>
        [YAXCollection(YAXCollectionSerializationTypes.RecursiveWithNoContainingElement, EachElementName = "Wave")]
        public List<STS_Wave> Waves { get; set; } = new List<STS_Wave>();

        #region LoadSave
        public static STS_File Parse(string path, bool writeXml)
        {
            STS_File file = Parse(File.ReadAllBytes(path));

            if (writeXml)
            {
                YAXSerializer serializer = new YAXSerializer(typeof(STS_File));
                serializer.SerializeToFile(file, path + ".xml");
            }

            return file;
        }

        [FileLoad]
        public static STS_File Parse(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            if (bytes.Length < HEADER_SIZE) throw new InvalidDataException("STS: file is smaller than the header.");

            if (ReadU32(bytes, 0) != STS_SIGNATURE)
                throw new InvalidDataException("STS: invalid signature (expected #STS).");

            STS_File file = new STS_File();
            file.Version = ReadU32(bytes, 4);

            uint[] counts = new uint[SECTION_COUNT];
            uint[] offsets = new uint[SECTION_COUNT];

            for (int i = 0; i < SECTION_COUNT; i++)
            {
                counts[i] = ReadU32(bytes, 8 + i * 8);
                offsets[i] = ReadU32(bytes, 12 + i * 8);
            }

            ValidateSectionTable(counts, offsets, bytes.Length);

            for (int wave = 0; wave < WAVE_COUNT; wave++)
            {
                int first = wave * 3;
                STS_Wave item = new STS_Wave();
                item.Index = wave;
                item.Groups = ReadGroups(bytes, (int)offsets[first], (int)counts[first]);
                item.Entries = ReadEntries(bytes, (int)offsets[first + 1], (int)counts[first + 1]);
                item.Positions = ReadPositions(bytes, (int)offsets[first + 2], (int)counts[first + 2]);
                file.Waves.Add(item);
            }

            return file;
        }

        /// <summary>
        /// Parse the XML at the specified path and write the binary .sts next to it (same name, without .xml).
        /// </summary>
        public static void Write(string xmlPath)
        {
            string saveLocation = Path.Combine(Path.GetDirectoryName(xmlPath) ?? string.Empty, Path.GetFileNameWithoutExtension(xmlPath));
            YAXSerializer serializer = new YAXSerializer(typeof(STS_File), YAXSerializationOptions.DontSerializeNullObjects);
            STS_File file = (STS_File)serializer.DeserializeFromFile(xmlPath);

            File.WriteAllBytes(saveLocation, file.SaveToBytes());
        }

        public void Save(string path)
        {
            File.WriteAllBytes(path, SaveToBytes());
        }

        [FileSave]
        public byte[] SaveToBytes()
        {
            if (Waves == null || Waves.Count != WAVE_COUNT)
                throw new InvalidDataException($"STS: the file must contain exactly {WAVE_COUNT} waves.");

            for (int wave = 0; wave < WAVE_COUNT; wave++)
            {
                if (Waves[wave] == null) throw new InvalidDataException($"STS: wave {wave} is null.");
                Waves[wave].EnsureSections();
            }

            List<byte> bytes = new List<byte>();

            // Header: signature, version, then six (count, offset) pairs.
            bytes.AddRange(BitConverter.GetBytes(STS_SIGNATURE));
            bytes.AddRange(BitConverter.GetBytes(Version));

            uint offsetCursor = HEADER_SIZE;
            uint[] counts = new uint[SECTION_COUNT];

            for (int wave = 0; wave < WAVE_COUNT; wave++)
            {
                counts[wave * 3 + 0] = (uint)Waves[wave].Groups.Count;
                counts[wave * 3 + 1] = (uint)Waves[wave].Entries.Count;
                counts[wave * 3 + 2] = (uint)Waves[wave].Positions.Count;
            }

            for (int i = 0; i < SECTION_COUNT; i++)
            {
                bytes.AddRange(BitConverter.GetBytes(counts[i]));
                bytes.AddRange(BitConverter.GetBytes(offsetCursor));
                offsetCursor += counts[i] * (uint)SectionRecordSizes[i];
            }

            // Sections 1-3 (wave 0) and 4-6 (wave 1), in file order.
            foreach (STS_Wave wave in Waves)
            {
                foreach (STS_Group group in wave.Groups)
                {
                    if (group == null) throw new InvalidDataException("STS: a Group is null.");
                    WriteGroupRecord(bytes, group.Index, group.Letter, group.RestartDelay, group.EntryIds, "Group");
                }

                foreach (STS_Entry entry in wave.Entries)
                {
                    if (entry == null) throw new InvalidDataException("STS: an Entry is null.");
                    bytes.AddRange(BitConverter.GetBytes(entry.Index));
                    bytes.AddRange(BitConverter.GetBytes(entry.BacEntryID));
                    bytes.AddRange(BitConverter.GetBytes(entry.PositionId));
                    bytes.AddRange(BitConverter.GetBytes(entry.DelayFrames));
                }

                foreach (STS_Position position in wave.Positions)
                {
                    if (position == null) throw new InvalidDataException("STS: a Position is null.");
                    if (position.X == null || position.Y == null || position.Z == null)
                        throw new InvalidDataException("STS: a Position is missing one of its X/Y/Z ranges.");
                    bytes.AddRange(BitConverter.GetBytes(position.Index));
                    bytes.AddRange(BitConverter.GetBytes(position.I_02));
                    bytes.AddRange(BitConverter.GetBytes(position.X.Min));
                    bytes.AddRange(BitConverter.GetBytes(position.X.Max));
                    bytes.AddRange(BitConverter.GetBytes(position.Y.Min));
                    bytes.AddRange(BitConverter.GetBytes(position.Y.Max));
                    bytes.AddRange(BitConverter.GetBytes(position.Z.Min));
                    bytes.AddRange(BitConverter.GetBytes(position.Z.Max));
                }
            }

            if (bytes.Count != offsetCursor)
                throw new InvalidDataException("STS: internal size mismatch while writing the file.");

            return bytes.ToArray();
        }

        private static void WriteGroupRecord(List<byte> bytes, ushort index, string letter, ushort restartDelay, List<STS_EntryId> entryIds, string context)
        {
            if (entryIds == null) entryIds = new List<STS_EntryId>();
            if (entryIds.Count > 16)
                throw new InvalidDataException($"STS: {context} {index} has {entryIds.Count} entries; the fixed record allows at most 16.");
            if (string.IsNullOrEmpty(letter) || letter.Length != 1)
                throw new InvalidDataException($"STS: {context} {index} has an invalid letter (expected one character).");

            bytes.AddRange(BitConverter.GetBytes(index));
            bytes.AddRange(BitConverter.GetBytes((ushort)letter[0]));
            bytes.AddRange(BitConverter.GetBytes((ushort)entryIds.Count));
            bytes.AddRange(BitConverter.GetBytes(restartDelay));

            foreach (STS_EntryId item in entryIds)
                bytes.AddRange(BitConverter.GetBytes(item.Value));

            for (int i = 8 + entryIds.Count * 2; i < 0x28; i++)
                bytes.Add(0xFF);
        }

        private static void ValidateSectionTable(uint[] counts, uint[] offsets, int fileLength)
        {
            uint expectedOffset = HEADER_SIZE;

            for (int i = 0; i < SECTION_COUNT; i++)
            {
                if (offsets[i] != expectedOffset)
                    throw new InvalidDataException($"STS: section {i + 1} starts at 0x{offsets[i]:X}, expected 0x{expectedOffset:X}.");

                ulong sectionSize = (ulong)counts[i] * (ulong)SectionRecordSizes[i];

                if (sectionSize > int.MaxValue || expectedOffset + sectionSize > int.MaxValue)
                    throw new InvalidDataException($"STS: section {i + 1} is too large.");

                expectedOffset += (uint)sectionSize;
            }

            if (expectedOffset != fileLength)
                throw new InvalidDataException($"STS: file length is 0x{fileLength:X}, expected 0x{expectedOffset:X} (trailing data or truncated file).");
        }

        private static List<STS_Group> ReadGroups(byte[] bytes, int offset, int count)
        {
            List<STS_Group> result = new List<STS_Group>();

            for (int i = 0; i < count; i++)
            {
                int recordOffset = offset + i * 0x28;
                STS_Group group = new STS_Group();
                group.Index = ReadU16(bytes, recordOffset);
                group.Letter = ReadLetter(bytes, recordOffset + 2);
                int entryCount = ReadU16(bytes, recordOffset + 4);

                if (entryCount > 16)
                    throw new InvalidDataException($"STS: Group {group.Index} has an invalid entry count ({entryCount}).");

                group.RestartDelay = ReadU16(bytes, recordOffset + 6);
                group.EntryIds = ReadEntryIds(bytes, recordOffset + 8, entryCount);
                ValidatePadding(bytes, recordOffset + 8 + entryCount * 2, recordOffset + 0x28, $"Group {group.Index}");

                result.Add(group);
            }

            return result;
        }

        private static List<STS_Entry> ReadEntries(byte[] bytes, int offset, int count)
        {
            List<STS_Entry> result = new List<STS_Entry>();

            for (int i = 0; i < count; i++)
            {
                int recordOffset = offset + i * 8;
                STS_Entry entry = new STS_Entry();
                entry.Index = ReadU16(bytes, recordOffset);
                entry.BacEntryID = ReadU16(bytes, recordOffset + 2);
                entry.PositionId = ReadU16(bytes, recordOffset + 4);
                entry.DelayFrames = ReadU16(bytes, recordOffset + 6);
                result.Add(entry);
            }

            return result;
        }

        private static List<STS_Position> ReadPositions(byte[] bytes, int offset, int count)
        {
            List<STS_Position> result = new List<STS_Position>();

            for (int i = 0; i < count; i++)
            {
                int recordOffset = offset + i * 16;
                STS_Position position = new STS_Position();
                position.Index = ReadU16(bytes, recordOffset);
                position.I_02 = ReadI16(bytes, recordOffset + 2);
                position.X = new STS_Range { Min = ReadI16(bytes, recordOffset + 4), Max = ReadI16(bytes, recordOffset + 6) };
                position.Y = new STS_Range { Min = ReadI16(bytes, recordOffset + 8), Max = ReadI16(bytes, recordOffset + 10) };
                position.Z = new STS_Range { Min = ReadI16(bytes, recordOffset + 12), Max = ReadI16(bytes, recordOffset + 14) };
                result.Add(position);
            }

            return result;
        }

        private static string ReadLetter(byte[] bytes, int offset)
        {
            ushort value = ReadU16(bytes, offset);

            if (value == 0 || value > 0x7F)
                throw new InvalidDataException($"STS: invalid group letter at 0x{offset:X} (0x{value:X}).");

            return ((char)value).ToString();
        }

        private static List<STS_EntryId> ReadEntryIds(byte[] bytes, int offset, int count)
        {
            List<STS_EntryId> result = new List<STS_EntryId>(count);

            for (int i = 0; i < count; i++)
                result.Add(new STS_EntryId { Value = ReadU16(bytes, offset + i * 2) });

            return result;
        }

        private static void ValidatePadding(byte[] bytes, int start, int end, string context)
        {
            for (int i = start; i < end; i++)
            {
                if (bytes[i] != 0xFF)
                    throw new InvalidDataException($"STS: {context} has non-FF padding at 0x{i:X}.");
            }
        }

        private static ushort ReadU16(byte[] bytes, int offset)
        {
            if (offset < 0 || offset + 2 > bytes.Length)
                throw new InvalidDataException($"STS: read outside the file (0x{offset:X}).");

            return BitConverter.ToUInt16(bytes, offset);
        }

        private static short ReadI16(byte[] bytes, int offset)
        {
            if (offset < 0 || offset + 2 > bytes.Length)
                throw new InvalidDataException($"STS: read outside the file (0x{offset:X}).");

            return BitConverter.ToInt16(bytes, offset);
        }

        private static uint ReadU32(byte[] bytes, int offset)
        {
            if (offset < 0 || offset + 4 > bytes.Length)
                throw new InvalidDataException($"STS: read outside the file (0x{offset:X}).");

            return BitConverter.ToUInt32(bytes, offset);
        }
        #endregion
    }

    [YAXSerializeAs("Wave")]
    public class STS_Wave
    {
        [YAXAttributeForClass]
        [YAXSerializeAs("Index")]
        public int Index { get; set; }

        [YAXSerializeAs("Groups")]
        public List<STS_Group> Groups { get; set; } = new List<STS_Group>();

        [YAXSerializeAs("Entries")]
        public List<STS_Entry> Entries { get; set; } = new List<STS_Entry>();

        [YAXSerializeAs("Positions")]
        public List<STS_Position> Positions { get; set; } = new List<STS_Position>();

        public void EnsureSections()
        {
            if (Groups == null) Groups = new List<STS_Group>();
            if (Entries == null) Entries = new List<STS_Entry>();
            if (Positions == null) Positions = new List<STS_Position>();
        }
    }

    [YAXSerializeAs("Group")]
    public class STS_Group
    {
        [YAXAttributeForClass]
        [YAXSerializeAs("Index")]
        public ushort Index { get; set; }

        [YAXAttributeFor("Letter")]
        [YAXSerializeAs("value")]
        public string Letter { get; set; }

        [YAXAttributeFor("RestartDelay")]
        [YAXSerializeAs("value")]
        public ushort RestartDelay { get; set; }

        [YAXSerializeAs("EntryIds")]
        [YAXCollection(YAXCollectionSerializationTypes.Recursive, EachElementName = "EntryId")]
        public List<STS_EntryId> EntryIds { get; set; } = new List<STS_EntryId>();
    }

    [YAXSerializeAs("EntryId")]
    public class STS_EntryId
    {
        [YAXAttributeForClass]
        [YAXSerializeAs("value")]
        public ushort Value { get; set; }
    }

    [YAXSerializeAs("Entry")]
    public class STS_Entry
    {
        [YAXAttributeForClass]
        [YAXSerializeAs("Index")]
        public ushort Index { get; set; }

        [YAXAttributeFor("BacEntryID")]
        [YAXSerializeAs("value")]
        public ushort BacEntryID { get; set; }

        [YAXAttributeFor("PositionId")]
        [YAXSerializeAs("value")]
        public ushort PositionId { get; set; }

        [YAXAttributeFor("DelayFrames")]
        [YAXSerializeAs("value")]
        public ushort DelayFrames { get; set; }
    }

    [YAXSerializeAs("Position")]
    public class STS_Position
    {
        [YAXAttributeForClass]
        [YAXSerializeAs("Index")]
        public ushort Index { get; set; }

        [YAXAttributeFor("I_02")]
        [YAXSerializeAs("value")]
        public short I_02 { get; set; }

        [YAXSerializeAs("X")]
        public STS_Range X { get; set; } = new STS_Range();

        [YAXSerializeAs("Y")]
        public STS_Range Y { get; set; } = new STS_Range();

        [YAXSerializeAs("Z")]
        public STS_Range Z { get; set; } = new STS_Range();
    }

    [YAXSerializeAs("Range")]
    public class STS_Range
    {
        [YAXAttributeForClass]
        [YAXSerializeAs("Min")]
        public short Min { get; set; }

        [YAXAttributeForClass]
        [YAXSerializeAs("Max")]
        public short Max { get; set; }
    }
}
