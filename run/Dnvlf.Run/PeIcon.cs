using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;

namespace Dnvlf.Run;

/// <summary>
/// Extracts the application icon of a Windows exe: the first RT_GROUP_ICON resource and the RT_ICON
/// images it lists, assembled into the bytes of an .ico file.
/// </summary>
internal static class PeIcon
{
    /// <summary>Resource type id of an icon image.</summary>
    private const int IconType = 3;

    /// <summary>Resource type id of an icon group, the directory of the images of one icon.</summary>
    private const int GroupIconType = 14;

    /// <summary>Size of IMAGE_RESOURCE_DIRECTORY, the header of a resource directory.</summary>
    private const int DirectoryHeaderSize = 16;

    /// <summary>Size of IMAGE_RESOURCE_DIRECTORY_ENTRY.</summary>
    private const int DirectoryEntrySize = 8;

    /// <summary>Offset of the entry counts inside the directory header.</summary>
    private const int DirectoryCountsOffset = 12;

    /// <summary>Bit that marks an entry's offset as pointing to a subdirectory.</summary>
    private const uint SubdirectoryFlag = 0x80000000;

    /// <summary>Bit that marks an entry's name field as a string offset instead of an id.</summary>
    private const uint NamedEntryFlag = 0x80000000;

    /// <summary>Size of the GRPICONDIR header and of the ICONDIR header (reserved, type, count).</summary>
    private const int IconDirectoryHeaderSize = 6;

    /// <summary>Size of a GRPICONDIRENTRY in the resource.</summary>
    private const int GroupEntrySize = 14;

    /// <summary>Size of an ICONDIRENTRY in an .ico file.</summary>
    private const int IconFileEntrySize = 16;

    /// <summary>Number of leading bytes that GRPICONDIRENTRY and ICONDIRENTRY share (size, colors, planes, bits, image size).</summary>
    private const int SharedEntryBytes = 12;

    /// <summary>Offset of the resource id of the image inside a GRPICONDIRENTRY.</summary>
    private const int GroupEntryIdOffset = 12;

    /// <summary>Offset of the image size inside a GRPICONDIRENTRY.</summary>
    private const int GroupEntrySizeOffset = 8;

    /// <summary>
    /// Reads the application icon of an exe.
    /// </summary>
    /// <param name="exePath">Path of the exe.</param>
    /// <param name="ico">The icon as the bytes of an .ico file; null when the exe has no icon.</param>
    /// <returns>True when the exe has an icon.</returns>
    public static bool TryRead(string exePath, out byte[] ico)
    {
        ico = null;
        using (FileStream stream = File.OpenRead(exePath))
        using (PEReader reader = new PEReader(stream))
        {
            if (reader.PEHeaders.PEHeader == null || reader.PEHeaders.PEHeader.ResourceTableDirectory.Size == 0)
            {
                return false;
            }
            int rootRva = reader.PEHeaders.PEHeader.ResourceTableDirectory.RelativeVirtualAddress;
            ImmutableArray<byte> root = reader.GetSectionData(rootRva).GetContent();
            if (!TryFindData(reader, root, GroupIconType, -1, out byte[] group))
            {
                return false;
            }
            int count = BitConverter.ToUInt16(group, 4);
            byte[][] images = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                int imageId = BitConverter.ToUInt16(group, IconDirectoryHeaderSize + i * GroupEntrySize + GroupEntryIdOffset);
                if (!TryFindData(reader, root, IconType, imageId, out images[i]))
                {
                    return false;
                }
            }
            ico = Assemble(group, images);
            return true;
        }
    }

    /// <summary>Builds an .ico file from the icon group resource and the image resources it lists.</summary>
    /// <param name="group">The RT_GROUP_ICON resource.</param>
    /// <param name="images">The RT_ICON resources in the order of the group's entries.</param>
    /// <returns>The bytes of the .ico file.</returns>
    public static byte[] Assemble(byte[] group, byte[][] images)
    {
        int count = images.Length;
        MemoryStream file = new MemoryStream();
        file.Write(group, 0, IconDirectoryHeaderSize);
        int imageOffset = IconDirectoryHeaderSize + count * IconFileEntrySize;
        for (int i = 0; i < count; i++)
        {
            file.Write(group, IconDirectoryHeaderSize + i * GroupEntrySize, SharedEntryBytes);
            file.Write(BitConverter.GetBytes(imageOffset), 0, sizeof(int));
            imageOffset += images[i].Length;
        }
        foreach (byte[] image in images)
        {
            file.Write(image, 0, image.Length);
        }
        return file.ToArray();
    }

    /// <summary>
    /// Finds the data of a resource in the resource tree (type, then name or id, then language). Takes
    /// the first entry at the second and third level.
    /// </summary>
    /// <param name="reader">The PE file.</param>
    /// <param name="root">The resource section from the start of the resource tree.</param>
    /// <param name="type">Resource type id.</param>
    /// <param name="id">Resource id wanted at the second level, or -1 for the first one.</param>
    /// <param name="data">The bytes of the resource; null when it is not found.</param>
    /// <returns>True when the resource was found.</returns>
    public static bool TryFindData(PEReader reader, ImmutableArray<byte> root, int type, int id, out byte[] data)
    {
        data = null;
        byte[] tree = root.ToArray();
        if (!TryFindEntry(tree, 0, type, out uint typeOffset) || (typeOffset & SubdirectoryFlag) == 0)
        {
            return false;
        }
        if (!TryFindEntry(tree, (int)(typeOffset & ~SubdirectoryFlag), id, out uint nameOffset) || (nameOffset & SubdirectoryFlag) == 0)
        {
            return false;
        }
        if (!TryFindEntry(tree, (int)(nameOffset & ~SubdirectoryFlag), -1, out uint dataEntryOffset))
        {
            return false;
        }
        int dataRva = BitConverter.ToInt32(tree, (int)dataEntryOffset);
        int size = BitConverter.ToInt32(tree, (int)dataEntryOffset + sizeof(int));
        data = reader.GetSectionData(dataRva).GetContent(0, size).ToArray();
        return true;
    }

    /// <summary>Finds an entry of a resource directory by id, or the first entry when id is -1.</summary>
    /// <param name="tree">The resource section from the start of the resource tree.</param>
    /// <param name="directoryOffset">Offset of the directory inside the tree.</param>
    /// <param name="id">Id wanted, or -1 for the first entry.</param>
    /// <param name="offset">The offset field of the entry (with the subdirectory flag).</param>
    /// <returns>True when an entry was found.</returns>
    public static bool TryFindEntry(byte[] tree, int directoryOffset, int id, out uint offset)
    {
        int named = BitConverter.ToUInt16(tree, directoryOffset + DirectoryCountsOffset);
        int ids = BitConverter.ToUInt16(tree, directoryOffset + DirectoryCountsOffset + sizeof(ushort));
        int first = directoryOffset + DirectoryHeaderSize;
        for (int i = 0; i < named + ids; i++)
        {
            int entry = first + i * DirectoryEntrySize;
            uint name = BitConverter.ToUInt32(tree, entry);
            bool isNamed = (name & NamedEntryFlag) != 0;
            if (id == -1 || (!isNamed && name == id))
            {
                offset = BitConverter.ToUInt32(tree, entry + sizeof(uint));
                return true;
            }
        }
        offset = 0;
        return false;
    }
}
