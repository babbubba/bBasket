using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using RapidOcrNet;
using SkiaSharp;

const int cpuThreads = 8;
const string usage = "ReceiptOcr <v6-medium|v6-small|v5-latin> <warm|cold> <v6-model-dir> <temp-output-dir> <R1=image> [R2=image ...]";

var stage = "arguments";
try
{
    if (args.Length < 5 || args[1] is not ("warm" or "cold"))
        throw new ArgumentException();

    var model = args[0];
    var preset = model switch
    {
        "v6-medium" => RapidOcrModelSet.PPOCRv6Medium,
        "v6-small" => RapidOcrModelSet.PPOCRv6Small,
        "v5-latin" => RapidOcrModelSet.PPOCRv5Latin,
        _ => throw new ArgumentException()
    };

    var tempRoot = Path.GetFullPath(Path.GetTempPath());
    var outputRoot = Path.GetFullPath(args[3]);
    var relativeOutput = Path.GetRelativePath(tempRoot, outputRoot);
    if (relativeOutput is "." or ".." || Path.IsPathRooted(relativeOutput)
        || relativeOutput.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        throw new ArgumentException();

    var samples = args[4..].Select(argument => argument.Split('=', 2)).ToArray();
    if (samples.Any(sample => sample.Length != 2 || !Regex.IsMatch(sample[0], @"\AR[1-6](?:-annotated)?\z"))
        || samples.Select(sample => sample[0]).Distinct().Count() != samples.Length)
        throw new ArgumentException();

    var v6 = model != "v5-latin";
    var v6ModelDir = Path.GetFullPath(args[2]);
    var models = preset with
    {
        DetModelPath = ModelPath(preset.DetModelPath, v6),
        ClsModelPath = ModelPath(preset.ClsModelPath, false),
        RecModelPath = ModelPath(preset.RecModelPath, v6),
        KeysPath = ModelPath(preset.KeysPath, v6)
    };
    var options = (v6 ? RapidOcrOptions.PPOCRv6 : RapidOcrOptions.Default) with { ReturnWordBox = true };
    var rawDirectory = Directory.CreateDirectory(Path.Combine(outputRoot, model)).FullName;
    var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

    stage = "init";
    var total = Stopwatch.StartNew();
    using var process = Process.GetCurrentProcess();
    var baseline = Memory(process);
    using var ocr = new RapidOcr();
    using var session = RapidOcr.GetDefaultSessionOptions(cpuThreads);
    session.LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR;
    var stopwatch = Stopwatch.StartNew();
    ocr.InitModels(models, session);
    var initMs = stopwatch.Elapsed.TotalMilliseconds;
    var afterInit = Memory(process);

    stage = "warmup";
    Timing? warmup = args[1] == "warm" ? Read(samples[0][1], ocr, options).Timing : null;
    MemoryUsage? afterWarmup = warmup is not null ? Memory(process) : null;
    var measurements = new List<Measurement>();
    foreach (var sample in samples)
    {
        var (sampleId, imagePath) = (sample[0], sample[1]);
        stage = sampleId;
        var (image, timing, result) = Read(imagePath, ocr, options);
        var memory = Memory(process);
        var lines = result.TextBlocks.Select((block, index) => new
        {
            id = $"L{index + 1:D3}",
            block.Text,
            polygon = Polygon(block.BoxPoints),
            detectorScore = block.BoxScore,
            block.AngleIndex,
            block.AngleScore,
            angleMs = block.AngleTime,
            recognitionMs = block.CrnnTime,
            blockMs = block.BlockTime,
            block.Chars,
            block.CharScores,
            words = (block.WordResults ?? []).Select(word => new
            {
                word.Text,
                word.Score,
                polygon = Polygon(word.BoxPoints)
            }).ToArray()
        }).ToArray();
        var polygons = lines.Select(line => line.polygon)
            .Concat(lines.SelectMany(line => line.words.Select(word => word.polygon))).ToArray();
        var measurement = new Measurement(
            sampleId, image, timing, memory, lines.Length, lines.Sum(line => line.words.Length),
            Mean(lines.Select(line => line.detectorScore)),
            Mean(lines.SelectMany(line => line.CharScores ?? [])),
            Mean(lines.SelectMany(line => line.words.Select(word => word.Score))),
            polygons.Count(points => points.Any(point => point.X < 0 || point.X >= image.Width
                || point.Y < 0 || point.Y >= image.Height)),
            polygons.Count(points => points.Length != 4 || TwiceArea(points) == 0));
        measurements.Add(measurement);

        var document = new { sampleId, model, image, timing, memory, lines, fullText = result.StrRes };
        var resultPath = Path.Combine(rawDirectory, sampleId + ".json");
        var pendingPath = resultPath + ".partial";
        using (var stream = File.Create(pendingPath))
            JsonSerializer.Serialize(stream, document, json);
        File.Move(pendingPath, resultPath, overwrite: true);
        Console.WriteLine(JsonSerializer.Serialize(measurement, json));
    }

    stage = "finish";
    var afterBatch = Memory(process);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        model, cpuThreads, initMs, warmup,
        sumPageMs = measurements.Sum(sample => sample.Timing.PageMs),
        totalMs = total.Elapsed.TotalMilliseconds,
        baseline, afterInit, afterWarmup, afterBatch,
        sampleCount = measurements.Count
    }, json));
    return 0;

    string ModelPath(string presetPath, bool external) => external
        ? Path.Combine(v6ModelDir, Path.GetFileName(presetPath))
        : Path.Combine(AppContext.BaseDirectory, presetPath);
}
catch (Exception error)
{
    Console.Error.WriteLine($"OCR probe failed at {stage} ({error.GetType().Name}).");
    if (stage == "arguments")
        Console.Error.WriteLine(usage);
    return 1;
}

static (ImageSize Image, Timing Timing, OcrResult Result) Read(string path, RapidOcr ocr, RapidOcrOptions options)
{
    var clock = Stopwatch.StartNew();
    using var codec = SKCodec.Create(path) ?? throw new InvalidDataException();
    using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException();
    var image = new ImageSize(bitmap.Width, bitmap.Height, codec.EncodedOrigin.ToString());
    if (codec.EncodedOrigin != SKEncodedOrigin.TopLeft)
        throw new InvalidDataException();

    var decodeMs = clock.Elapsed.TotalMilliseconds;
    var result = ocr.Detect(bitmap, options);
    var pageMs = clock.Elapsed.TotalMilliseconds;
    return (image, new(decodeMs, pageMs - decodeMs, pageMs, result.DbNetTime, result.DetectTime), result);
}

static PixelPoint[] Polygon(SKPointI[] points) => points.Select(point => new PixelPoint(point.X, point.Y)).ToArray();

static long TwiceArea(PixelPoint[] points)
{
    var area = 0L;
    for (var index = 0; index < points.Length; index++)
    {
        var current = points[index];
        var next = points[(index + 1) % points.Length];
        area += (long)current.X * next.Y - (long)next.X * current.Y;
    }
    return Math.Abs(area);
}

static double? Mean(IEnumerable<float> scores) => scores.Select(score => (double?)score).Average();

static MemoryUsage Memory(Process process)
{
    process.Refresh();
    return new(process.WorkingSet64, process.PeakWorkingSet64, process.PrivateMemorySize64);
}

internal sealed record ImageSize(int Width, int Height, string EncodedOrigin);
internal sealed record PixelPoint(int X, int Y);
internal sealed record Timing(double DecodeMs, double OcrMs, double PageMs, float DetectorMs, float LibraryMs);
internal sealed record MemoryUsage(long WorkingSetBytes, long PeakWorkingSetBytes, long PrivateBytes);
internal sealed record Measurement(string SampleId, ImageSize Image, Timing Timing, MemoryUsage Memory,
    int LineCount, int WordCount, double? MeanDetectorScore, double? MeanCharacterScore, double? MeanWordScore,
    int OutOfRasterPolygons, int DegeneratePolygons);
