using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Text;

internal sealed class StartupEntry
{
    internal readonly ushort Id;
    internal readonly string Description;
    internal readonly Guid Partition;
    internal readonly bool MacLoader;
    internal readonly byte[] Data;
    internal string FilePath = "";

    private StartupEntry(ushort id, string description, Guid partition, bool macLoader, byte[] data)
    {
        Id = id;
        Description = description;
        Partition = partition;
        MacLoader = macLoader;
        Data = data;
    }

    public override string ToString()
    {
        return "Boot" + Id.ToString("X4") + " · " + Description;
    }

    internal static StartupEntry Parse(ushort id, byte[] data)
    {
        if (data.Length < 8)
            throw new InvalidDataException("The EFI boot option header is incomplete.");

        int endName = 6;
        while (endName + 1 < data.Length && BitConverter.ToUInt16(data, endName) != 0)
            endName += 2;
        if (endName + 1 >= data.Length)
            throw new InvalidDataException("The EFI boot description is unterminated.");

        string description = Encoding.Unicode.GetString(data, 6, endName - 6);
        int pathStart = endName + 2;
        int pathEnd = pathStart + BitConverter.ToUInt16(data, 4);
        if (pathEnd > data.Length)
            throw new InvalidDataException("The EFI device path exceeds the boot option length.");

        var filePath = new StringBuilder();
        Guid partition = Guid.Empty;
        bool ended = false;
        bool singlePath = true;
        for (int offset = pathStart; offset < pathEnd;)
        {
            if (pathEnd - offset < 4)
                throw new InvalidDataException("The EFI device path header is incomplete.");
            int length = BitConverter.ToUInt16(data, offset + 2);
            if (length < 4 || length > pathEnd - offset)
                throw new InvalidDataException("The EFI device path node has an invalid length.");

            int type = data[offset], subtype = data[offset + 1];
            if (type == 0x7F)
            {
                ended = subtype == 0xFF && length == 4 && offset + length == pathEnd;
                if (!ended)
                    singlePath = false;
            }
            else if (type == 4 && subtype == 1 && length == 42 && data[offset + 41] == 2)
            {
                if (partition != Guid.Empty)
                    singlePath = false;
                var signature = new byte[16];
                Buffer.BlockCopy(data, offset + 24, signature, 0, signature.Length);
                partition = new Guid(signature);
            }
            else if (type == 4 && subtype == 4)
            {
                if (length < 6 || length % 2 != 0 || BitConverter.ToUInt16(data, offset + length - 2) != 0)
                    throw new InvalidDataException("The EFI file path is malformed.");
                string name = Encoding.Unicode.GetString(data, offset + 4, length - 6);
                if (name.Contains("\0"))
                    throw new InvalidDataException("The EFI file path contains an embedded terminator.");
                filePath.Append(name);
            }
            offset += length;
        }

        bool active = (BitConverter.ToUInt32(data, 0) & 1) != 0;
        string path = filePath.ToString();
        bool macLoader = active && ended && singlePath && partition != Guid.Empty
            && path.EndsWith(@"\System\Library\CoreServices\boot.efi", StringComparison.OrdinalIgnoreCase);
        return new StartupEntry(id, description, partition, macLoader, data) { FilePath = path };
    }

    internal static HashSet<Guid> ApplePartitions()
    {
        Guid apfs = new Guid("7c3457ef-0000-11aa-aa11-00306543ecac");
        Guid hfs = new Guid("48465300-0000-11aa-aa11-00306543ecac");
        var result = new HashSet<Guid>();
        using (var search = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
            "SELECT Guid, GptType FROM MSFT_Partition"))
        using (var partitions = search.Get())
            foreach (ManagementObject partition in partitions)
                using (partition)
                {
                    Guid kind, id;
                    if (Guid.TryParse(Convert.ToString(partition["GptType"]), out kind)
                        && (kind == apfs || kind == hfs)
                        && Guid.TryParse(Convert.ToString(partition["Guid"]), out id))
                        result.Add(id);
                }
        return result;
    }
}
