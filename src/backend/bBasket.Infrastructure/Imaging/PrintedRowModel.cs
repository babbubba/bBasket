namespace bBasket.Infrastructure.Imaging;

// GEO-UX contract A (docs/execution/GEO-UX-CONTRACTS.md §2): signatures are binding; ReceiptRowDetector produces them.

/// <summary>A rectangle in pixels of the analysed image.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// <summary>
/// One printed row in pixel space of the analysed image. Top/Bottom are measured at the horizontal centre of the row
/// ((Left + Right) / 2); AngleDegrees is the local slope (positive = going down to the right). AmountColumnInk: glyph ink in
/// the right fifth of the analysed region. Confidence (0..1): how cleanly the row stands out from the whitespace around it.
/// </summary>
public sealed record PrintedRow(int Index, double Top, double Bottom, double Left, double Right, double AngleDegrees,
    double Confidence, bool AmountColumnInk);

/// <summary>
/// Whitespace between two consecutive rows (useful to cut tiles, G2), measured at the horizontal centre of the analysed region.
/// AboveRow is the index of the row above. Top == Bottom when the rows were separated at an ink valley without blank paper.
/// </summary>
public readonly record struct RowGap(double Top, double Bottom, int AboveRow);

/// <summary>Physical rows of an analysed region: rows top to bottom, the gaps between them, the median pitch and the median angle.</summary>
public sealed record PrintedRowModel(string Version, IReadOnlyList<PrintedRow> Rows, IReadOnlyList<RowGap> Gaps,
    double Pitch, double AngleDegrees);
