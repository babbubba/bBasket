using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Storage;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// GEO G1/G2 offline replay (opt-in, private data never in the repository). Set BBASKET_GEO_REPLAY_DIR to a folder of stored
/// extraction diagnostics (one sub-folder per job with layout-parsed-t*.json and, for the receipt, original-p0.webp) and
/// BBASKET_GEO_REPLAY_OUT to a private output folder. The test rebuilds the tiles exactly as the pipeline does, runs the row
/// detector, the box refiner and the tile merge on the stored layouts, and writes counts and overlays to the output folder only:
/// no printed text is written anywhere. Without the variables the test does nothing.
/// </summary>
public sealed class ReceiptGeometryReplayTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public void Replay_private_diagnostics_when_configured()
    {
        var root = Environment.GetEnvironmentVariable("BBASKET_GEO_REPLAY_DIR");
        var output = Environment.GetEnvironmentVariable("BBASKET_GEO_REPLAY_OUT");
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(output) || !Directory.Exists(root)) return;
        Directory.CreateDirectory(output);
        var report = new StringBuilder();
        foreach (var job in Directory.GetDirectories(root).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(job);
            var original = Path.Combine(job, "original-p0.webp");
            if (!File.Exists(original))
                original = Directory.GetDirectories(root).Select(other => Path.Combine(other, "original-p0.webp"))
                    .FirstOrDefault(path => File.Exists(path) && Path.GetFileName(Path.GetDirectoryName(path))!.Split('-')[1] == name.Split('-')[1]) ?? "";
            if (!File.Exists(original)) continue;
            report.AppendLine(CultureInfo.InvariantCulture, $"== {name}");
            ReplayJob(job, original, name, output, report);
        }
        File.WriteAllText(Path.Combine(output, "replay.txt"), report.ToString());
    }

    private static AiReceiptLayout Layout(string path)
        => JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("content").Deserialize<AiReceiptLayout>(Json)!;

    private static string Sha(string path)
        => JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("content")[0].GetProperty("sha256").GetString()!;

    private static void ReplayJob(string job, string original, string name, string output, StringBuilder report)
    {
        using var stream = File.OpenRead(original);
        var decoded = ReceiptImageDecoder.Decode(stream, null);
        var bands = new ReceiptTranscriptionOptions().Plan(decoded.DerivedWidth, decoded.DerivedHeight);
        var crops = ReceiptExtractionTiles.CropBands(decoded.Bytes, bands);
        var tiles = new List<TileLayout>();
        var parsedTiles = new List<TileLayout>();
        ReportCuts(decoded.Bytes, bands, report);
        var refinedTotal = 0;
        var estimatedTotal = 0;
        for (var tile = 0; tile < bands.Count; tile++)
        {
            var parsedPath = Path.Combine(job, $"layout-parsed-t{tile}.json");
            if (!File.Exists(parsedPath)) break;
            var sameImage = File.Exists(Path.Combine(job, $"tile-image-t{tile}.json")) &&
                Sha(Path.Combine(job, $"tile-image-t{tile}.json")) == Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(crops[tile]));
            var parsed = Layout(parsedPath);
            var stored = Layout(Path.Combine(job, $"layout-refined-t{tile}.json"));
            var refined = ReceiptBoxRefiner.Refine(crops[tile], parsed);
            tiles.Add(new TileLayout(bands[tile], refined));
            parsedTiles.Add(new TileLayout(bands[tile], parsed));
            var estimatedBefore = parsed.Lines.Count(line => line.Quality == AiBoxQuality.Estimated);
            var refinedNow = refined.Lines.Count(line => line.Quality == AiBoxQuality.Refined);
            var both = stored.Lines.Zip(refined.Lines).Where(pair => pair.First.Quality == AiBoxQuality.Refined && pair.Second.Quality == AiBoxQuality.Refined).ToArray();
            if (both.Length > 0)
                report.AppendLine(CultureInfo.InvariantCulture, $"  refined before and now: {both.Length}, min IoU {both.Min(pair => Iou(pair.First.Bbox!, pair.Second.Bbox!)):0.00}");
            refinedTotal += refinedNow;
            estimatedTotal += estimatedBefore;
            report.AppendLine(CultureInfo.InvariantCulture,
                $"tile {tile}: band {bands[tile].Top}+{bands[tile].Height}, image identical to the stored tile: {sameImage}; lines {parsed.Lines.Count}, " +
                $"estimated before {estimatedBefore}, refined before {stored.Lines.Count(line => line.Quality == AiBoxQuality.Refined)}, refined now {refinedNow}, " +
                $"detected unchanged {parsed.Lines.Zip(refined.Lines).Where(pair => pair.First.Quality != AiBoxQuality.Estimated).All(pair => pair.First == pair.Second)}");
            using var data = SKData.CreateCopy(crops[tile]);
            using var bitmap = SKBitmap.Decode(data);
            var gray = GrayImage.FromBitmap(bitmap);
            var model = ReceiptRowDetector.Detect(gray);
            report.AppendLine(CultureInfo.InvariantCulture, $"  detector whole tile: rows {model.Rows.Count}, pitch {model.Pitch:0.00}, angle {model.AngleDegrees:0.00}");
            foreach (var region in Regions(parsed))
            {
                var rect = new PixelRect((int)Math.Floor((double)region.X * gray.Width), (int)Math.Floor((double)region.Y * gray.Height),
                    (int)Math.Ceiling((double)region.Width * gray.Width), (int)Math.Ceiling((double)region.Height * gray.Height));
                var local = ReceiptRowDetector.Detect(gray, rect);
                report.AppendLine(CultureInfo.InvariantCulture,
                    $"  region y {rect.Y}..{rect.Y + rect.Height} x {rect.X}..{rect.X + rect.Width}: rows {local.Rows.Count}, pitch {local.Pitch:0.00}, angle {local.AngleDegrees:0.00}, amount ink {local.Rows.Count(row => row.AmountColumnInk)}");
                report.AppendLine("    centres " + string.Join(' ', local.Rows.Select(row => ((row.Top + row.Bottom) / 2).ToString("0.0", CultureInfo.InvariantCulture) + (row.AmountColumnInk ? "$" : "") + "@" + row.AngleDegrees.ToString("0.0", CultureInfo.InvariantCulture) + "^" + row.Left.ToString("0") + "-" + row.Right.ToString("0"))));
            }
            var allRows = Regions(parsed).SelectMany(region => ReceiptRowDetector.Detect(gray, new PixelRect((int)Math.Floor((double)region.X * gray.Width),
                (int)Math.Floor((double)region.Y * gray.Height), (int)Math.Ceiling((double)region.Width * gray.Width), (int)Math.Ceiling((double)region.Height * gray.Height))).Rows).ToList();
            var assignment = new StringBuilder("  lines:");
            for (var index = 0; index < parsed.Lines.Count; index++)
            {
                if (parsed.Lines[index].Quality != AiBoxQuality.Estimated) continue;
                var box = refined.Lines[index].Bbox!;
                var (y0, y1) = ((double)box.Y * gray.Height, (double)(box.Y + box.Height) * gray.Height);
                var covered = allRows.Select((row, at) => (row, at)).Where(item => (item.row.Top + item.row.Bottom) / 2 >= y0 && (item.row.Top + item.row.Bottom) / 2 <= y1).Select(item => item.at.ToString(CultureInfo.InvariantCulture));
                assignment.Append(CultureInfo.InvariantCulture, $" {index}:{(refined.Lines[index].Quality == AiBoxQuality.Refined ? "R" : "e")}[{string.Join(',', covered)}]");
            }
            report.AppendLine(assignment.ToString());
            var regionRows = Regions(parsed).SelectMany(region => ReceiptRowDetector.Detect(gray, new PixelRect((int)Math.Floor((double)region.X * gray.Width),
                (int)Math.Floor((double)region.Y * gray.Height), (int)Math.Ceiling((double)region.Width * gray.Width), (int)Math.Ceiling((double)region.Height * gray.Height))).Rows).ToList();
            Overlay(bitmap, parsed, refined, model with { Rows = regionRows.Count > 0 ? regionRows : model.Rows }, Path.Combine(output, $"{name}-t{tile}.png"));
        }
        report.AppendLine(CultureInfo.InvariantCulture, $"refined {refinedTotal} of {estimatedTotal} estimated lines");
        if (tiles.Count == bands.Count && tiles.Count > 1)
        {
            report.AppendLine("merge parsed: " + MergeSummary(ReceiptTranscription.Merge(parsedTiles, decoded.DerivedHeight)) + " (stored boxes, merge by sequence)");
            var merged = ReceiptTranscription.Merge(tiles, decoded.DerivedHeight);
            report.AppendLine("merge now:    " + MergeSummary(merged) + " (refined boxes, merge by sequence)");
            var stored = Path.Combine(job, "layout-merged.json");
            if (File.Exists(stored)) report.AppendLine("merge stored: " + MergeSummary(Layout(stored)));
        }
    }

    /// <summary>
    /// G2 cut validation: the planned cut edges against the whitespace cuts of tiles-v2, as the number of printed rows (whole
    /// segment detector, ink extent widened by tilt) each horizontal edge crosses.
    /// </summary>
    private static void ReportCuts(byte[] segment, IReadOnlyList<TranscriptionBand> planned, StringBuilder report)
    {
        if (planned.Count < 2) return;
        using var data = SKData.CreateCopy(segment);
        using var bitmap = SKBitmap.Decode(data);
        var gray = GrayImage.FromBitmap(bitmap);
        var (bands, trace) = ReceiptTileCuts.Place(gray, planned, new ReceiptTranscriptionOptions());
        var model = ReceiptRowDetector.Detect(gray);
        int Crossed(double y) => model.Rows.Count(row =>
        {
            var drift = Math.Abs(Math.Tan((row.Confidence > 0 ? row.AngleDegrees : 8) * Math.PI / 180)) * (row.Right - row.Left) / 2;
            return y > row.Top - drift && y < row.Bottom + drift;
        });
        string Edges(IReadOnlyList<TranscriptionBand> tiles) => string.Join(' ', Enumerable.Range(0, tiles.Count - 1).Select(index =>
        {
            var (bottom, top) = (tiles[index].Top + tiles[index].Height, tiles[index + 1].Top);
            return $"[{top}..{bottom} overlap {bottom - top}, rows crossed {Crossed(top)}/{Crossed(bottom)}]";
        }));
        report.AppendLine(CultureInfo.InvariantCulture, $"cuts planned: {Edges(planned)}");
        report.AppendLine(CultureInfo.InvariantCulture, $"cuts {trace.Version}: {Edges(bands)} {string.Join(',', trace.Cuts)}; segment rows {model.Rows.Count}, " +
            $"curled rows {model.Rows.Count(row => row.Confidence == 0)}");
    }

    private static double Iou(AiBoundingBox a, AiBoundingBox b)
    {
        var ix = Math.Max(0, Math.Min((double)(a.X + a.Width), (double)(b.X + b.Width)) - Math.Max((double)a.X, (double)b.X));
        var iy = Math.Max(0, Math.Min((double)(a.Y + a.Height), (double)(b.Y + b.Height)) - Math.Max((double)a.Y, (double)b.Y));
        var inter = ix * iy;
        return inter / ((double)(a.Width * a.Height) + (double)(b.Width * b.Height) - inter);
    }

    /// <summary>Counts only: lines, tiles, conflicts by code, and rows printed twice (same text kept from both tiles).</summary>
    private static string MergeSummary(AiReceiptLayout layout)
    {
        var conflicts = layout.Lines.SelectMany(line => line.Conflicts ?? []).GroupBy(conflict => conflict.Code)
            .Select(group => $"{group.Key}={group.Count()}");
        // The same printed row kept from both tiles: equal description (the words without digits), from different tiles.
        static string Description(string text) => string.Join(' ', text.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => !word.Any(char.IsDigit)));
        var duplicates = layout.Lines.Select((line, index) => (line, index)).Count(item => Description(item.line.Text).Length > 0 && layout.Lines.Skip(item.index + 1)
            .Any(other => other.TileIndex != item.line.TileIndex && Description(other.Text) == Description(item.line.Text)));
        var where = string.Join(' ', layout.Lines.Select((line, index) => (line, index)).Where(item => item.line.Conflicts is { Count: > 0 })
            .Select(item => $"#{item.index}t{item.line.TileIndex}{item.line.Quality.ToString()[0]}:{string.Join('+', item.line.Conflicts!.Select(conflict => conflict.Code))}"));
        return $"lines {layout.Lines.Count}, incomplete {layout.Incomplete}, same text from two tiles {duplicates}, conflicts [{string.Join(", ", conflicts)}] {where}, " +
            $"refined {layout.Lines.Count(line => line.Quality == AiBoxQuality.Refined)}, estimated {layout.Lines.Count(line => line.Quality == AiBoxQuality.Estimated)}";
    }

    private static IEnumerable<AiBoundingBox> Regions(AiReceiptLayout layout)
    {
        AiBoundingBox? current = null;
        foreach (var line in layout.Lines)
        {
            if (line.Quality != AiBoxQuality.Estimated || line.Bbox is not { } box) continue;
            if (current is not null && Math.Abs(current.X - box.X) < 0.001m && box.Y <= current.Y + current.Height + 0.001m)
            {
                current = current with { Height = box.Y + box.Height - current.Y };
                continue;
            }
            if (current is not null) yield return current;
            current = box;
        }
        if (current is not null) yield return current;
    }

    /// <summary>Zoomed windows (x2) of the tile with the refined boxes (green Refined, orange Estimated, grey Detected) and the detected rows (blue).</summary>
    private static void Overlay(SKBitmap bitmap, AiReceiptLayout parsed, AiReceiptLayout refined, PrintedRowModel model, string path)
    {
        _ = parsed;
        const int window = 260;
        const int scale = 2;
        var left = model.Rows.Count == 0 ? 0 : Math.Max(0, (int)model.Rows.Min(row => row.Left) - 20);
        var right = model.Rows.Count == 0 ? bitmap.Width : Math.Min(bitmap.Width, (int)model.Rows.Max(row => row.Right) + 20);
        for (var top = 0; top < bitmap.Height; top += window - 20)
        {
            var height = Math.Min(window, bitmap.Height - top);
            using var surface = new SKBitmap((right - left) * scale, height * scale);
            using var canvas = new SKCanvas(surface);
            canvas.Scale(scale);
            canvas.Translate(-left, -top);
            canvas.DrawBitmap(bitmap, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
            using var estimated = new SKPaint { Color = new SKColor(230, 120, 0), Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
            using var precise = new SKPaint { Color = new SKColor(0, 160, 60), Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
            using var detected = new SKPaint { Color = new SKColor(120, 120, 120), Style = SKPaintStyle.Stroke, StrokeWidth = 1 };
            using var row = new SKPaint { Color = new SKColor(40, 80, 220, 200), Style = SKPaintStyle.Stroke, StrokeWidth = 0.5f };
            foreach (var line in refined.Lines)
                if (line.Bbox is { } box)
                    canvas.DrawRect((float)box.X * bitmap.Width, (float)box.Y * bitmap.Height, (float)box.Width * bitmap.Width,
                        (float)box.Height * bitmap.Height, line.Quality switch
                        {
                            AiBoxQuality.Estimated => estimated, AiBoxQuality.Refined => precise, _ => detected
                        });
            foreach (var printed in model.Rows)
            {
                var slope = (float)Math.Tan(printed.AngleDegrees * Math.PI / 180);
                var middle = (float)((printed.Left + printed.Right) / 2);
                foreach (var y in new[] { (float)printed.Top, (float)printed.Bottom })
                    canvas.DrawLine((float)printed.Left - 8, y + slope * ((float)printed.Left - 8 - middle), (float)printed.Left, y + slope * ((float)printed.Left - middle), row);
                var center = (float)((printed.Top + printed.Bottom) / 2);
                canvas.DrawLine((float)printed.Right, center + slope * ((float)printed.Right - middle), (float)printed.Right + 10, center + slope * ((float)printed.Right + 10 - middle), row);
            }
            using var image = SKImage.FromBitmap(surface);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path.Replace(".png", $"-y{top:0000}.png", StringComparison.Ordinal), png.ToArray());
        }
    }
}
