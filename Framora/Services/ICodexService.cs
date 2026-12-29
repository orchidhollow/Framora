using Framora.Models;

namespace Framora.Services;

public sealed record SelectionRequest(string Instruction, long DurationMs, double SourceFps,
    FrameRange Current, OutputOptions Output, byte[]? Storyboard = null);

public sealed record SelectionProposal(FrameRange Range, OutputOptions Output, string Explanation);

public interface ICodexService
{
    Task<byte[]> GenerateImageAsync(string prompt, IReadOnlyList<byte[]> images, CancellationToken ct);
    Task<bool> CheckAsync(CancellationToken ct);
    Task<BatchProposal> PlanBatchAsync(BatchRequest request, CancellationToken ct);
    Task<SelectionProposal> SelectAsync(SelectionRequest request, CancellationToken ct);
}
