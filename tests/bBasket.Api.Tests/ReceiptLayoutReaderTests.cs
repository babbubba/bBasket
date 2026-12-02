using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>Native layout annotation of the transcriber into printed rows: all fixtures are invented, generic and synthetic.</summary>
public sealed class ReceiptLayoutReaderTests
{
    private static AiReceiptLayout Read(string text) => ReceiptLayoutReader.Parse(text).Value!;

    [Fact]
    public void Identical_consecutive_rows_stay_separate_rows_each_with_its_own_box()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 320]
            <fcel>ARTICOLO UNO<fcel>10,0%<fcel>1,49<nl>
            <fcel>ARTICOLO UNO<fcel>10,0%<fcel>1,49<nl>
            <fcel>ARTICOLO UNO<fcel>10,0%<fcel>1,49<nl>
            """);
        Assert.Equal(3, layout.Lines.Count);
        Assert.All(layout.Lines, line =>
        {
            Assert.Equal(("ARTICOLO UNO 10,0% 1,49", AiLayoutRole.TableRow), (line.Text, line.Role));
            Assert.Equal(["ARTICOLO UNO", "10,0%", "1,49"], line.Cells);
        });
        Assert.Equal([.2m, .24m, .28m], layout.Lines.Select(line => line.Bbox!.Y));
        Assert.All(layout.Lines, line => Assert.Equal(.04m, line.Bbox!.Height));
    }

    [Fact]
    public void A_lone_multiplication_sign_shares_the_box_of_the_next_row_and_does_not_shift_the_rows_below()
    {
        // «6 x 0,24» transcribed as two rows «x» and «6 0,24»: three printed rows, four transcribed rows.
        var layout = Read("""
            image_index=0 table [100, 200, 900, 320]
            <ecel><fcel>x<ecel><nl>
            <fcel>6<ecel><fcel>0,24<nl>
            <fcel>ARTICOLO UNO<fcel>22,0%<fcel>1,44<nl>
            <fcel>ARTICOLO DUE<fcel>22,0%<fcel>2,25<nl>
            """);
        Assert.Equal(["x", "6 0,24", "ARTICOLO UNO 22,0% 1,44", "ARTICOLO DUE 22,0% 2,25"], layout.Lines.Select(line => line.Text));
        Assert.Equal([.2m, .2m, .24m, .28m], layout.Lines.Select(line => line.Bbox!.Y));
        Assert.All(layout.Lines, line => Assert.Equal(.04m, line.Bbox!.Height));
        Assert.All(layout.Lines, line => Assert.Equal(AiBoxQuality.Estimated, line.Quality));
    }

    [Fact]
    public void A_multiplication_sign_on_the_last_row_keeps_its_own_share()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 280]
            <fcel>ARTICOLO UNO<fcel>22,0%<fcel>1,44<nl>
            <fcel>x<nl>
            """);
        Assert.Equal([.2m, .24m], layout.Lines.Select(line => line.Bbox!.Y));
    }

    [Fact]
    public void Identical_rows_separated_by_annotations_without_amounts_keep_every_row()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 400]
            <fcel>ARTICOLO UNO<fcel>10,0%<fcel>1,49<nl>
            <fcel>Promo generica<ecel><ecel><nl>
            <fcel>ARTICOLO UNO<fcel>10,0%<fcel>1,49<nl>
            <fcel>Promo generica<lcel><lcel><nl>
            """);
        Assert.Equal(["ARTICOLO UNO 10,0% 1,49", "Promo generica", "ARTICOLO UNO 10,0% 1,49", "Promo generica"],
            layout.Lines.Select(line => line.Text));
        Assert.All(layout.Lines, line => Assert.Equal(AiLayoutRole.TableRow, line.Role));
        Assert.Equal(["Promo generica", "", ""], layout.Lines[1].Cells);
        Assert.Equal(["Promo generica", "", ""], layout.Lines[3].Cells);
        Assert.Equal(4, layout.Lines.Select(line => line.Bbox!.Y).Distinct().Count());
    }

    [Fact]
    public void Annotation_rows_without_amounts_are_rows_of_their_own_and_none_is_lost()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 360]
            <fcel>Nota uno<ecel><ecel><nl>
            <fcel>Nota due<lcel><lcel><nl>
            <fcel>Nota tre<ecel><ecel><nl>
            <fcel>Nota quattro<lcel><lcel><nl>
            """);
        Assert.Equal(["Nota uno", "Nota due", "Nota tre", "Nota quattro"], layout.Lines.Select(line => line.Text));
        Assert.All(layout.Lines, line => Assert.Equal(3, line.Cells!.Count));
        Assert.False(layout.Incomplete);
    }

    [Fact]
    public void Column_header_cells_make_a_header_row()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 320]
            <ched>DESCRIZIONE<ched>IVA<ched>PREZZO<nl>
            <fcel>ARTICOLO UNO<fcel>10,0%<fcel>1,49<nl>
            <fcel>ARTICOLO DUE<fcel>22,0%<fcel>0,10<nl>
            """);
        Assert.Equal([AiLayoutRole.TableHeader, AiLayoutRole.TableRow, AiLayoutRole.TableRow], layout.Lines.Select(line => line.Role));
        Assert.Equal("DESCRIZIONE IVA PREZZO", layout.Lines[0].Text);
        Assert.Equal(["DESCRIZIONE", "IVA", "PREZZO"], layout.Lines[0].Cells);
    }

    [Fact]
    public void Row_header_cells_make_a_header_row_only_when_the_whole_row_is_a_header()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 320]
            <rhed>RIGA UNO<fcel>1,00<nl>
            <rhed>RIGA DUE<rhed>X<nl>
            """);
        Assert.Equal([AiLayoutRole.TableRow, AiLayoutRole.TableHeader], layout.Lines.Select(line => line.Role));
    }

    [Fact]
    public void A_heading_printed_inside_the_first_data_row_becomes_its_own_header_row()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 360]
            <fcel>ARTICOLO 33<fcel>IVA<fcel>PREZZO<nl>
            <fcel>ARTICOLO DUE<fcel>10,0%<fcel>1,49<nl>
            <fcel>ARTICOLO TRE<fcel>22,0%<fcel>0,10<nl>
            """);
        Assert.Equal([AiLayoutRole.TableHeader, AiLayoutRole.TableRow, AiLayoutRole.TableRow, AiLayoutRole.TableRow],
            layout.Lines.Select(line => line.Role));
        Assert.Equal("IVA PREZZO", layout.Lines[0].Text);
        Assert.Equal(["", "IVA", "PREZZO"], layout.Lines[0].Cells);
        // The data row keeps what is left of it, empty where the heading cells moved; the rows after it are untouched.
        Assert.Equal("ARTICOLO 33", layout.Lines[1].Text);
        Assert.Equal(["ARTICOLO 33", "", ""], layout.Lines[1].Cells);
        Assert.Equal("ARTICOLO DUE 10,0% 1,49", layout.Lines[2].Text);
        Assert.Equal([.2m, .24m, .28m, .32m], layout.Lines.Select(line => line.Bbox!.Y));
    }

    [Fact]
    public void A_first_row_made_only_of_words_over_numeric_columns_is_the_whole_heading_row()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 320]
            <fcel>DESCRIZIONE<fcel>IVA<fcel>PREZZO<nl>
            <fcel>ARTICOLO DUE<fcel>10,0%<fcel>1,49<nl>
            <fcel>ARTICOLO TRE<fcel>22,0%<fcel>0,10<nl>
            """);
        Assert.Equal([AiLayoutRole.TableHeader, AiLayoutRole.TableRow, AiLayoutRole.TableRow], layout.Lines.Select(line => line.Role));
        Assert.Equal("DESCRIZIONE IVA PREZZO", layout.Lines[0].Text);
        Assert.Equal(["DESCRIZIONE", "IVA", "PREZZO"], layout.Lines[0].Cells);

        // Only the amount column is numeric (the middle column holds letters): the row is still the heading row, not a data row.
        var letters = Read("""
            image_index=0 table [100, 200, 900, 320]
            <fcel>DESCRIZIONE<fcel>IVA<fcel>PREZZO<nl>
            <fcel>ARTICOLO DUE<fcel>v<fcel>1,49<nl>
            <fcel>ARTICOLO TRE<fcel>v<fcel>0,10<nl>
            """);
        Assert.Equal([AiLayoutRole.TableHeader, AiLayoutRole.TableRow, AiLayoutRole.TableRow], letters.Lines.Select(line => line.Role));
    }

    [Fact]
    public void Words_in_a_text_column_or_a_numeric_cell_are_never_taken_for_a_heading()
    {
        var textColumn = Read("""
            image_index=0 table [100, 200, 900, 280]
            <fcel>ALFA<fcel>nota<fcel>1,00<nl>
            <fcel>BETA<fcel>altra<fcel>2,00<nl>
            """);
        Assert.Equal([AiLayoutRole.TableRow, AiLayoutRole.TableRow], textColumn.Lines.Select(line => line.Role));
        Assert.Equal(["ALFA nota 1,00", "BETA altra 2,00"], textColumn.Lines.Select(line => line.Text));

        var numbers = Read("""
            image_index=0 table [100, 200, 900, 280]
            <fcel>ALFA<fcel>10,0%<fcel>1,00<nl>
            <fcel>BETA<fcel>22,0%<fcel>2,00<nl>
            """);
        Assert.All(numbers.Lines, line => Assert.Equal(AiLayoutRole.TableRow, line.Role));
    }

    [Fact]
    public void Empty_cells_keep_their_column_and_do_not_shift_the_rows_that_follow()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 360]
            <fcel>ALFA<ecel><fcel>1,49<nl>
            <fcel>BETA<fcel>10,0%<ecel><nl>
            <fcel>GAMMA<ecel><ecel><nl>
            <fcel>DELTA<fcel>22,0%<fcel>0,10<nl>
            """);
        Assert.Equal(["ALFA 1,49", "BETA 10,0%", "GAMMA", "DELTA 22,0% 0,10"], layout.Lines.Select(line => line.Text));
        Assert.Equal([new[] { "ALFA", "", "1,49" }, new[] { "BETA", "10,0%", "" }, new[] { "GAMMA", "", "" }, new[] { "DELTA", "22,0%", "0,10" }],
            layout.Lines.Select(line => line.Cells!.ToArray()));
        Assert.Equal([.2m, .24m, .28m, .32m], layout.Lines.Select(line => line.Bbox!.Y));
    }

    [Fact]
    public void Merged_cells_continue_the_cell_next_to_them_and_keep_the_column_slot()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 360]
            <srow>REPARTO FREDDO<lcel><lcel><nl>
            <fcel>ALFA<lcel><fcel>1,00<nl>
            <ucel><fcel>BETA<xcel><nl>
            <fcel>GAMMA<fcel>2,00<fcel>3,00<nl>
            """);
        Assert.Equal(["REPARTO FREDDO", "ALFA 1,00", "BETA", "GAMMA 2,00 3,00"], layout.Lines.Select(line => line.Text));
        Assert.All(layout.Lines, line => Assert.Equal(AiLayoutRole.TableRow, line.Role));
        Assert.Equal([new[] { "REPARTO FREDDO", "", "" }, new[] { "ALFA", "", "1,00" }, new[] { "", "BETA", "" }, new[] { "GAMMA", "2,00", "3,00" }],
            layout.Lines.Select(line => line.Cells!.ToArray()));
    }

    [Fact]
    public void Untagged_table_text_is_one_cell_and_rows_without_any_text_are_not_rows()
    {
        var layout = Read("""
            image_index=0 table [100, 200, 900, 300]
            <otsl>
            PLAIN ROW 1,00<nl>
            <ecel><ecel><nl>
            <fcel>SECOND ROW<ecel><nl>
            </otsl>
            """);
        Assert.Equal(["PLAIN ROW 1,00", "SECOND ROW"], layout.Lines.Select(line => line.Text));
        Assert.Equal(["PLAIN ROW 1,00"], layout.Lines[0].Cells);
    }

    [Theory]
    [InlineData("[0, 0, 1001, 10]", true, 1, .01)]
    [InlineData("[0, 0, 1005, 1003]", true, 1, 1)]
    [InlineData("[3, 990, 1004, 1000]", true, .997, .01)]
    [InlineData("[0, 0, 1006, 10]", false, 0, 0)]
    [InlineData("[1002, 0, 1004, 10]", false, 0, 0)]
    public void Coordinates_a_little_over_the_grid_are_clamped_not_a_reason_to_distrust_the_page(string box, bool boxed, double width, double height)
    {
        var layout = Read($"image_index=0 page_footer {box}\nFOOTER");
        Assert.Equal(!boxed, layout.Incomplete);
        var line = Assert.Single(layout.Lines);
        Assert.Equal(boxed, line.Bbox is not null);
        if (!boxed) return;
        Assert.Equal((decimal)width, line.Bbox!.Width);
        Assert.Equal((decimal)height, line.Bbox.Height);
        Assert.True(line.Bbox.X + line.Bbox.Width <= 1m && line.Bbox.Y + line.Bbox.Height <= 1m);
    }

    [Fact]
    public void Box_quality_tells_a_region_of_its_own_from_a_share_of_a_taller_region()
    {
        var layout = Read("""
            image_index=0 text [100, 10, 500, 30]
            SINGLE LINE

            image_index=0 text [100, 40, 500, 80]
            FIRST OF TWO
            SECOND OF TWO

            image_index=0 table [100, 100, 900, 120]
            <fcel>ONLY<fcel>1,00<nl>

            image_index=0 table [100, 130, 900, 170]
            <fcel>ONE<fcel>1,00<nl>
            <fcel>TWO<fcel>2,00<nl>
            """);
        Assert.Equal([AiBoxQuality.Detected, AiBoxQuality.Estimated, AiBoxQuality.Estimated, AiBoxQuality.Detected, AiBoxQuality.Estimated,
                AiBoxQuality.Estimated], layout.Lines.Select(line => line.Quality));
        Assert.Equal([AiLayoutRole.Text, AiLayoutRole.Text, AiLayoutRole.Text, AiLayoutRole.TableRow, AiLayoutRole.TableRow, AiLayoutRole.TableRow],
            layout.Lines.Select(line => line.Role));
        Assert.Null(layout.Lines[0].Cells);
    }

    [Fact]
    public void A_region_without_a_usable_box_keeps_its_text_unboxed_and_marks_the_layout_incomplete()
    {
        var layout = Read("image_index=0 table [600, 300, 100, 200]\n<fcel>ALFA<fcel>1,00<nl>\n<fcel>BETA<ecel><nl>");
        Assert.True(layout.Incomplete);
        Assert.Equal(["ALFA 1,00", "BETA"], layout.Lines.Select(line => line.Text));
        Assert.All(layout.Lines, line => Assert.Null(line.Bbox));
    }
}
