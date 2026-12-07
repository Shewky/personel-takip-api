using System.Globalization;
using System.Text;

static class BinaryExcel
{
    private const int SectorSize = 512;
    private const uint FreeSector = 0xFFFFFFFF;
    private const uint LastSector = 0xFFFFFFFE;
    private const uint FatSector = 0xFFFFFFFD;
    private const int BiffLimit = 8224;
    private const ushort DefaultStyle = 15;
    private const ushort BoldStyle = 16;
    private const ushort CenterStyle = 17;
    private const ushort BoldCenterStyle = 18;
    private const ushort GreenCenterStyle = 19;

    public static byte[] Write(IReadOnlyList<object[]> rows, int selected)
    {
        if (rows.Count > 65536) throw new ApiFailure(400, "Rapor XLS satır sınırını aşıyor.");
        using var workbook = new MemoryStream();
        using var writer = new BinaryWriter(workbook, Encoding.Unicode, true);
        var strings = new List<string>();
        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        var total = 0;
        foreach (var row in rows)
            foreach (var cell in row)
                if (cell is string value && value.Length > 0)
                {
                    total++;
                    if (indexes.TryAdd(value, strings.Count)) strings.Add(value);
                }

        Start(writer, 5);
        Record(writer, 0x0042, w => w.Write((ushort)1200)); // Unicode code page
        Record(writer, 0x003D, w => {
            foreach (var value in new ushort[]{0,0,17000,10000,0x0038,0,0,1,600}) w.Write(value);
        });
        Font(writer,false); Font(writer,true);
        for (var index = 0; index <= GreenCenterStyle; index++) Format(writer, index);
        Record(writer, 0x0293, w => { w.Write((ushort)0x8000); w.Write((byte)0); w.Write((byte)0xFF); });
        var sheetOffset = workbook.Position + 4;
        Record(writer, 0x0085, w => {
            w.Write(0u); w.Write((ushort)0); w.Write((byte)5); w.Write((byte)1);
            w.Write(Encoding.Unicode.GetBytes("Mesai"));
        });
        StringTable(writer, strings, total);
        Record(writer, 0x000A, _ => { });
        var sheet = workbook.Position;
        workbook.Position = sheetOffset;
        writer.Write((uint)sheet);
        workbook.Position = sheet;

        Start(writer,0x0010);
        Record(writer,0x0200,w=> {
            w.Write(0u);w.Write((uint)rows.Count);w.Write((ushort)0);
            w.Write((ushort)rows[0].Length);w.Write((ushort)0);
        });
        Record(writer,0x007D,w=>{
            w.Write((ushort)0);w.Write((ushort)0);w.Write((ushort)(35*256));w.Write((ushort)15);
            w.Write((ushort)0);w.Write((ushort)0);
        });
        for (var i=0;i<rows.Count;i++)
            for (var j=0;j<rows[i].Length;j++)
            {
                var cell=rows[i][j];
                var bold = i == 0 && (j == 0 || j == selected);
                if (cell is decimal number)
                    Record(writer,0x0203,w=>{w.Write((ushort)i);w.Write((ushort)j);w.Write(CenterStyle);w.Write((double)number);});
                else if (cell is string text && text.Length>0)
                {
                    var numeric = j > 0 && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out _);
                    ushort xf = j > 0 && (text == "✓" || (numeric && text.StartsWith('+'))) ? GreenCenterStyle
                        : numeric ? (bold ? BoldCenterStyle : CenterStyle)
                        : bold ? BoldStyle : DefaultStyle;
                    Record(writer,0x00FD,w=>{w.Write((ushort)i);w.Write((ushort)j);w.Write(xf);w.Write(indexes[text]);});
                }
            }
        Record(writer,0x023E,w=>{
            w.Write((ushort)0x06B6);w.Write((ushort)0);w.Write((ushort)0);w.Write(0u);
            w.Write((ushort)0);w.Write((ushort)0);w.Write(0u);
        });
        Record(writer,0x000A,_=>{});
        writer.Flush();
        return CompoundFile(workbook.ToArray());
    }

    private static void Start(BinaryWriter writer, ushort type) => Record(writer,0x0809,w=>{
        w.Write((ushort)0x0600);w.Write(type);w.Write((ushort)0x0DBB);w.Write((ushort)0x07CC);
        w.Write(0x41u);w.Write(6u);
    });

    private static void Font(BinaryWriter writer, bool bold) => Record(writer,0x0031,w=>{
        w.Write((ushort)220);w.Write((ushort)0);w.Write((ushort)0x7FFF);
        w.Write((ushort)(bold?700:400));w.Write((ushort)0);w.Write(0u);
        w.Write((byte)5);w.Write((byte)1);w.Write(Encoding.Unicode.GetBytes("Arial"));
    });

    private static void Format(BinaryWriter writer, int index) => Record(writer,0x00E0,w=>{
        var bold = index is BoldStyle or BoldCenterStyle;
        var centered = index is CenterStyle or BoldCenterStyle or GreenCenterStyle;
        var green = index == GreenCenterStyle;
        w.Write((ushort)(bold ? 1 : 0));
        w.Write((ushort)0);
        w.Write((ushort)(index < DefaultStyle ? 0xFFF5 : 1));
        w.Write((byte)(centered ? 2 : 0));
        w.Write((ushort)0);
        w.Write((byte)((bold ? 0x08 : 0) | (centered ? 0x10 : 0) | (green ? 0x40 : 0)));
        w.Write(0u);
        w.Write(green ? 1u << 26 : 0u); // Solid fill pattern.
        w.Write((ushort)(green ? 0x20AA : 0x20C0)); // Light green foreground (default palette).
    });

    private static void StringTable(BinaryWriter workbook, List<string> strings, int total)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer,Encoding.Unicode,true);
        writer.Write(total);writer.Write(strings.Count);
        ushort kind = 0x00FC;
        foreach (var value in strings)
        {
            var bytes = Encoding.Unicode.GetBytes(value);
            if (buffer.Length + bytes.Length + 3 > BiffLimit)
            {
                Record(workbook,kind,w=>w.Write(buffer.ToArray()));
                buffer.SetLength(0);
                kind=0x003C;
            }
            writer.Write((ushort)value.Length);writer.Write((byte)1);writer.Write(bytes);
        }
        Record(workbook,kind,w=>w.Write(buffer.ToArray()));
    }

    private static void Record(BinaryWriter writer, ushort type, Action<BinaryWriter> write)
    {
        var start=writer.BaseStream.Position;
        writer.Write(type);writer.Write((ushort)0);
        write(writer);
        var end=writer.BaseStream.Position;
        writer.BaseStream.Position=start+2;
        writer.Write(checked((ushort)(end-start-4)));
        writer.BaseStream.Position=end;
    }

    private static byte[] CompoundFile(byte[] workbook)
    {
        // Pad small workbooks to normal FAT storage; the container therefore needs no MiniFAT.
        var size=Math.Max(4096,workbook.Length);
        var sectors=(size+SectorSize-1)/SectorSize;
        var directory=(uint)sectors;
        var fatCount=1;
        while (fatCount*128<sectors+1+fatCount) fatCount++;
        if(fatCount>109) throw new ApiFailure(400,"Rapor XLS dosya boyutu sınırını aşıyor.");
        var result=new byte[(1+sectors+1+fatCount)*SectorSize];
        using var stream=new MemoryStream(result);
        using var writer=new BinaryWriter(stream,Encoding.Unicode,true);
        writer.Write(new byte[]{0xD0,0xCF,0x11,0xE0,0xA1,0xB1,0x1A,0xE1});
        stream.Position=24;
        writer.Write((ushort)0x3E);writer.Write((ushort)3);writer.Write((ushort)0xFFFE);
        writer.Write((ushort)9);writer.Write((ushort)6);
        stream.Position=40;
        writer.Write(0u);writer.Write((uint)fatCount);writer.Write(directory);writer.Write(0u);
        writer.Write(4096u);writer.Write(LastSector);writer.Write(0u);writer.Write(LastSector);writer.Write(0u);
        for(var i=0;i<109;i++) writer.Write(i<fatCount?directory+1+(uint)i:FreeSector);
        writer.Write(workbook);
        stream.Position=(directory+1)*SectorSize;
        Entry(writer,"Root Entry",5,1,LastSector,0);
        Entry(writer,"Workbook",2,FreeSector,0,(ulong)size);
        stream.Position=(directory+2)*SectorSize;
        for(uint i=0;i<(uint)(128*fatCount);i++)
            writer.Write(i<directory ? (i+1==directory?LastSector:i+1) :
                i==directory ? LastSector : i<=directory+fatCount ? FatSector : FreeSector);
        return result;
    }

    private static void Entry(BinaryWriter writer,string name,byte type,uint child,uint start,ulong size)
    {
        var offset=writer.BaseStream.Position;
        var text=Encoding.Unicode.GetBytes(name+"\0");
        writer.Write(text);
        writer.BaseStream.Position=offset+64;
        writer.Write((ushort)text.Length);writer.Write(type);writer.Write((byte)1);
        writer.Write(FreeSector);writer.Write(FreeSector);writer.Write(child);
        writer.BaseStream.Position=offset+116;
        writer.Write(start);writer.Write(size);
    }
}