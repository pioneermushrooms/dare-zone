using System.Text;
using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// Experimental extension 128: the zone table window's bytes, which the client parses (zone_table.rs keeps the same vector).
public sealed class ZoneTableTests
{
    [Fact]
    public void a_table_is_title_foot_columns_then_rows_each_with_its_command()
    {
        var b = ZoneTable.Table(1, "Top", "F", [new("#", 3, true), new("Pilot", 20)], [new TableRow(["1", "Kim"], "?rank Kim")]);
        byte[] want =
        [
            0x3F, 0x80, 0x01, 1,
            3, (byte)'T', (byte)'o', (byte)'p',
            1, (byte)'F',
            2, 1, (byte)'#', 3, 1, 5, .. "Pilot"u8, 20, 0,
            1, 9, .. "?rank Kim"u8, 1, (byte)'1', 3, .. "Kim"u8,
        ];
        Assert.Equal(want, b);
        Assert.Equal("3F800101" + "03546F70" + "0146" + "0201230301" + "0550696C6F741400" + "01093F72616E6B204B696D" + "0131" + "034B696D", Convert.ToHexString(want));
    }

    [Fact]
    public void cells_are_cut_on_a_character_boundary_and_missing_cells_are_empty()
    {
        var b = ZoneTable.Table(2, "", "", [new("A", 4), new("B", 4)], [new TableRow([new string('é', 40)])]);
        // after: id, title 0, foot 0, 2 cols (A,4,0)(B,4,0), 1 row, command 0
        var i = 4 + 1 + 1 + 1 + (1 + 1 + 2) * 2 + 1 + 1;
        Assert.Equal(48 - 48 % 2, b[i]); // 48 bytes = 24 é
        Assert.Equal(new string('é', 24), Encoding.UTF8.GetString(b, i + 1, b[i]));
        Assert.Equal(0, b[i + 1 + b[i]]);
        Assert.Equal([0x3F, 0x80, 0x02, 7], ZoneTable.Close(7));
    }
}
