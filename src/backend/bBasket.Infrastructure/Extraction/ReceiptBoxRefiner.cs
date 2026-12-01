using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Deterministic refinement of Estimated layout boxes against the image actually sent to the transcriber (bands of printed
/// ink). Contract: returns a layout with the same lines in the same order and the same text; a line may only change from
/// Estimated to Refined, and only when the refinement is coherent. Detected boxes and lines without a box are never changed.
/// Coordinates are normalized to the given image. X2 contract stub: identity until the refiner is implemented.
/// </summary>
internal static class ReceiptBoxRefiner
{
    public static AiReceiptLayout Refine(byte[] jpeg, AiReceiptLayout layout) => layout;
}
