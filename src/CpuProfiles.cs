using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;

internal sealed class CpuProfile
{
    internal readonly string Name;
    internal readonly uint PluggedIn;
    internal readonly uint Battery;

    internal CpuProfile(string name, uint pluggedIn, uint battery)
    {
        Name = name;
        PluggedIn = pluggedIn;
        Battery = battery;
    }

    public override string ToString() { return Name; }
}

internal sealed class CpuProfileStore
{
    private readonly string path;

    internal CpuProfileStore(string path)
    {
        this.path = path;
    }

    internal List<CpuProfile> Load()
    {
        var result = new List<CpuProfile>();
        if (!File.Exists(path))
            return result;

        var document = new XmlDocument { XmlResolver = null };
        using (var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 65536
        }))
            document.Load(reader);

        if (document.DocumentElement == null || document.DocumentElement.Name != "cpuProfiles")
            throw new InvalidDataException("The CPU profile file has an invalid format.");
        foreach (XmlElement node in document.DocumentElement.SelectNodes("profile"))
        {
            string name = node.GetAttribute("name");
            uint ac, dc;
            if (!UInt32.TryParse(node.GetAttribute("pluggedIn"), NumberStyles.None, CultureInfo.InvariantCulture, out ac)
                || !UInt32.TryParse(node.GetAttribute("battery"), NumberStyles.None, CultureInfo.InvariantCulture, out dc)
                || !Valid(name, ac, dc))
                throw new InvalidDataException("The CPU profile file contains invalid limits or a missing profile name.");
            result.Add(new CpuProfile(name, ac, dc));
        }
        result.Sort((first, second) => StringComparer.CurrentCultureIgnoreCase.Compare(first.Name, second.Name));
        return result;
    }

    internal List<CpuProfile> Update(string name, uint ac, uint dc, bool remove)
    {
        name = (name ?? "").Trim();
        if (!Valid(name, ac, dc))
            throw new ArgumentException("Enter a profile name up to 40 characters and limits from 0% to 100%.");

        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using (new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            List<CpuProfile> values = Load();
            values.RemoveAll(value => String.Equals(value.Name, name, StringComparison.OrdinalIgnoreCase));
            if (!remove)
                values.Add(new CpuProfile(name, ac, dc));

            if (values.Count > 128)
                throw new InvalidOperationException("The profile list can hold up to 128 profiles.");

            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var writer = XmlWriter.Create(temporary, new XmlWriterSettings { Indent = true }))
                {
                    writer.WriteStartElement("cpuProfiles");
                    foreach (CpuProfile profile in values)
                    {
                        writer.WriteStartElement("profile");
                        writer.WriteAttributeString("name", profile.Name);
                        writer.WriteAttributeString("pluggedIn", profile.PluggedIn.ToString(CultureInfo.InvariantCulture));
                        writer.WriteAttributeString("battery", profile.Battery.ToString(CultureInfo.InvariantCulture));
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                }
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            finally { File.Delete(temporary); }
            return Load();
        }
    }

    private static bool Valid(string name, uint ac, uint dc)
    {
        return !String.IsNullOrWhiteSpace(name) && name.Length <= 40 && ac <= 100 && dc <= 100;
    }
}
